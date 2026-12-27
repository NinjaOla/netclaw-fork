// -----------------------------------------------------------------------
// <copyright file="Chat.razor.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using Netclaw.Actors.Protocol;

namespace Netclaw.Web.Components;

/// <summary>A file that the script holds until the send ends.</summary>
public sealed record SelectedFile(string Id, string Name, string Type, long Size);

/// <summary>A part of a download. The script asks for the next part until it has <paramref name="Length"/> bytes.</summary>
public sealed record DownloadPart(byte[] Data, long Length);

/// <summary>The chat page. All its state belongs to one circuit.</summary>
public sealed partial class Chat : IAsyncDisposable
{
    private const int MaxMessageCharacters = 100_000;
    private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SentenceSplitter _splitter = new();
    private ChatSessionState _state = new();
    private IReadOnlyList<DaemonSummary> _daemons = [];
    private IReadOnlyList<ChatSessionSummary> _sessions = [];
    private IChatConnection? _connection;
    private Observer? _observer;
    private IJSObjectReference? _module;
    private DotNetObjectReference<Chat>? _self;
    private ElementReference _transcript;
    private ElementReference _composer;
    private string? _daemon;
    private EnrollmentCode? _joinCode;
    private bool _joinOpen;
    private bool _confirmRemove;
    private bool _settingsOpen;
    private string? _sessionId;
    private string? _answering;
    private string? _listError;
    private string? _fatal;
    private string? _voiceError;
    private bool _sidebarOpen;
    private bool _showDetails = true;
    private bool _voiceOn;
    private bool _voiceMuted;
    private bool _streamedText;
    private bool _renderScheduled;

    [Inject] private DaemonLinks Links { get; set; } = null!;
    [Inject] private DaemonEnrollment Enrollment { get; set; } = null!;
    [Inject] private DaemonJoinInfo JoinInfo { get; set; } = null!;
    [Inject] private WebServerConfig Config { get; set; } = null!;
    [Inject] private VoiceConfig Voice { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private TimeProvider Time { get; set; } = null!;
    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private ILogger<Chat> Logger { get; set; } = null!;

    private bool VoiceAvailable => Voice.SpeechToText.Provider != SpeechProviders.None;
    private bool SpeechAvailable => Voice.TextToSpeech.Provider != SpeechProviders.None;

    private DaemonSummary? Selected => _daemons.FirstOrDefault(daemon => daemon.Name == _daemon);

    private bool AttachmentsAvailable => Selected?.AllowsAttachments == true;

    private bool ShowSettings => _settingsOpen && Selected is not null;

    private string StatusText => _connection is null
        ? "Not connected"
        : _state.ContextUsedPercent is { } used ? $"Context {used:0}%" : string.Empty;

    private string HintText => _voiceOn ? string.Empty : "Enter sends. Shift+Enter adds a line.";

    protected override async Task OnInitializedAsync()
    {
        Links.Changed += OnLinksChanged;
        _daemons = Links.List();
        var query = QueryHelpers.ParseQuery(new Uri(Navigation.Uri).Query);
        if (query.TryGetValue("d", out var requested) && requested.ToString() is { Length: > 0 } name)
        {
            _daemon = _daemons.FirstOrDefault(daemon => string.Equals(daemon.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;
            if (_daemon is null)
            {
                _fatal = $"No daemon has the name '{name}'.";
                return;
            }
        }

        _daemon ??= DefaultDaemon();
        await RefreshSessionsAsync();
        if (query.TryGetValue("s", out var session) && session.ToString() is { Length: > 0 } sessionId)
            await OpenSessionAsync(sessionId);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _self = DotNetObjectReference.Create(this);
        try
        {
            _module = await Js.InvokeAsync<IJSObjectReference>("import", _lifetime.Token, "/webui/app.js");
            await _module.InvokeVoidAsync("attach", _lifetime.Token, _composer, _transcript, _self, new
            {
                stt = Voice.SpeechToText.Provider,
                tts = Voice.TextToSpeech.Provider,
                sttLanguage = Voice.SpeechToText.Language,
                ttsLanguage = Voice.TextToSpeech.Language,
                ttsVoice = Voice.TextToSpeech.Provider == SpeechProviders.Browser ? Voice.TextToSpeech.VoiceId : null
            });
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException)
        {
            Logger.LogDebug(ex, "The page closed before its script loaded.");
        }
    }

    // ── Daemons ──

    private string? DefaultDaemon()
        => (_daemons.FirstOrDefault(daemon => daemon.State == DaemonState.Online) ?? _daemons.FirstOrDefault())?.Name;

    private void OnLinksChanged() => _ = InvokeAsync(UpdateDaemonsAsync);

    private async Task UpdateDaemonsAsync()
    {
        var wasOnline = Selected?.State == DaemonState.Online;
        var known = _daemons.Count;
        _daemons = Links.List();
        if (_daemons.Count > known)
        {
            // The join used the code.
            _joinOpen = false;
            _joinCode = null;
        }

        if (_daemon is null || Selected is null)
        {
            await SelectDaemonAsync(DefaultDaemon());
        }
        else if (!wasOnline && Selected.State == DaemonState.Online)
        {
            await RefreshSessionsAsync();
            // Open the chat again, unless that would remove a message that the daemon perhaps did not get.
            if (_sessionId is not null && _connection is null && _observer is null && !_state.HasUnconfirmedMessage)
                await OpenSessionAsync(_sessionId);
        }

        StateHasChanged();
    }

    private Task ChangeDaemonAsync(ChangeEventArgs args)
        => args.Value?.ToString() is { } name && _daemons.Any(daemon => daemon.Name == name)
            ? SelectDaemonAsync(name)
            : Task.CompletedTask;

    private async Task SelectDaemonAsync(string? name)
    {
        await CloseConnectionAsync();
        _daemon = name;
        _confirmRemove = false;
        _sessions = [];
        ResetTranscript(sessionId: null);
        await RefreshSessionsAsync();
    }

    private void ToggleSettings()
    {
        _settingsOpen = !_settingsOpen;
        _sidebarOpen = false;
    }

    private void OpenJoin()
    {
        _settingsOpen = false;
        _joinOpen = true;
        _joinCode = JoinInfo.Fingerprint is null ? null : Enrollment.CreateCode();
    }

    private void RemoveDaemon()
    {
        _confirmRemove = false;
        if (_daemon is not null)
            Links.Remove(_daemon);
    }

    private static string Describe(DaemonState state) => state switch
    {
        DaemonState.Online => string.Empty,
        DaemonState.Incompatible => " (needs an update)",
        _ => " (offline)"
    };

    // ── Sessions ──

    private async Task NewChatAsync()
    {
        _settingsOpen = false;
        _sidebarOpen = false;
        await CloseConnectionAsync();
        ResetTranscript(sessionId: null);
    }

    private async Task OpenSessionAsync(string sessionId)
    {
        _sidebarOpen = false;
        await CloseConnectionAsync();
        ResetTranscript(sessionId);
        await TryConnectAsync();
    }

    private async Task ReconnectAsync()
    {
        await CloseConnectionAsync();
        ResetTranscript(_sessionId);
        await RefreshSessionsAsync();
        if (_sessionId is not null)
            await TryConnectAsync();
    }

    private void ResetTranscript(string? sessionId)
    {
        _state = new ChatSessionState();
        _sessionId = sessionId;
        _fatal = null;
        _answering = null;
        _splitter.Clear();
        UpdateAddress();
    }

    private void UpdateAddress()
        => Navigation.NavigateTo(
            Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
            {
                ["d"] = _daemon,
                ["s"] = _sessionId
            }),
            replace: true);

    private Task ShowSessionAsync(string sessionId)
    {
        _settingsOpen = false;
        return OpenSessionAsync(sessionId);
    }

    private async Task RefreshSessionsAsync()
    {
        if (Selected is not { State: DaemonState.Online } daemon)
        {
            _listError = Selected?.Reason;
            return;
        }

        try
        {
            var sessions = await Links.ListSessionsAsync(daemon.Name, _lifetime.Token);
            if (daemon.Name != _daemon)
                return;
            _sessions = sessions;
            _listError = null;
        }
        catch (Exception ex) when (ex is ChatConnectionException or OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not list the sessions of daemon {Daemon}.", daemon.Name);
            if (daemon.Name == _daemon)
                _listError = ex.Message;
        }
    }

    /// <summary>Attaches to the selected session, or creates one. Returns false and shows the cause on failure.</summary>
    private async Task<bool> TryConnectAsync()
    {
        if (_connection is not null)
            return true;
        if (_daemon is not { } daemon)
        {
            _fatal = "No daemon is connected. Add a daemon first.";
            return false;
        }

        IChatConnection? connection = null;
        var observer = new Observer(this);
        _observer = observer;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(OpenTimeout);
            connection = Links.Connect(daemon, observer);
            var sessionId = await connection.OpenAsync(_sessionId, timeout.Token);
            if (!ReferenceEquals(_observer, observer))
            {
                // The operator selected something else during the wait.
                await connection.DisposeAsync();
                return false;
            }

            _connection = connection;
            _sessionId = sessionId;
            _fatal = null;
            UpdateAddress();
            return true;
        }
        catch (Exception ex) when (ex is ChatConnectionException or OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not open a session on daemon {Daemon}.", daemon);
            if (connection is not null)
                await connection.DisposeAsync();
            if (ReferenceEquals(_observer, observer))
            {
                _observer = null;
                _fatal = ex is OperationCanceledException
                    ? $"Daemon '{daemon}' did not open the chat in time."
                    : $"Could not open the chat. {ex.Message}";
            }

            return false;
        }
    }

    private async Task CloseConnectionAsync()
    {
        // Clear the observer first, so output that is already on its way cannot reach the next transcript.
        _observer = null;
        var connection = _connection;
        _connection = null;
        await StopSpeechAsync();
        if (connection is not null)
            await connection.DisposeAsync();
    }

    // ── Input ──

    /// <summary>Called by the composer. Returns false when the page must keep the text in the input box.</summary>
    [JSInvokable]
    public async Task<bool> SubmitAsync(string text, SelectedFile[] files)
    {
        if ((string.IsNullOrWhiteSpace(text) && files.Length == 0) || text.Length > MaxMessageCharacters)
            return false;

        var isNew = _sessionId is null;
        if (!await TryConnectAsync() || _connection is not { } connection)
        {
            StateHasChanged();
            return false;
        }

        var state = _state;
        var item = state.AddUserMessage(text, files.Select(file => file.Name).ToList());
        _voiceMuted = false;
        _splitter.Clear();
        StateHasChanged();

        var opened = new ConcurrentBag<IJSStreamReference>();
        ChatSendResult result;
        try
        {
            result = await connection.SendAsync(text, files.Select(file => Outgoing(file, opened)).ToList(), _lifetime.Token);
        }
        finally
        {
            await ReleaseAsync(opened);
        }

        state.CompleteUserMessage(item, result);
        if (isNew)
            await RefreshSessionsAsync();
        StateHasChanged();
        return result.Status != ChatSendStatus.Rejected;
    }

    private OutgoingFile Outgoing(SelectedFile file, ConcurrentBag<IJSStreamReference> opened)
        => new(file.Name, file.Type, file.Size, async cancellationToken =>
        {
            // The daemon asks for the file on the thread of its link, and the script runs on the circuit.
            var stream = Stream.Null;
            await InvokeAsync(async () =>
            {
                try
                {
                    var reference = await _module!.InvokeAsync<IJSStreamReference>("openFile", cancellationToken, file.Id);
                    opened.Add(reference);
                    stream = await reference.OpenReadStreamAsync(file.Size, cancellationToken);
                }
                catch (JSException ex)
                {
                    // The daemon sees a failed transfer. The text of a script error stays on this server.
                    Logger.LogWarning(ex, "The page did not open a file of its message.");
                    throw new IOException("The page did not open the file.", ex);
                }
            });
            return stream;
        });

    private async Task ReleaseAsync(IEnumerable<IJSStreamReference> references)
    {
        try
        {
            foreach (var reference in references)
                await reference.DisposeAsync();
        }
        catch (JSDisconnectedException ex)
        {
            Logger.LogDebug(ex, "The page closed before it released its files.");
        }
    }

    /// <summary>Called by the script for each part. Returns null after a failure, and the row shows the reason.</summary>
    [JSInvokable]
    public async Task<DownloadPart?> DownloadAsync(int itemId, long offset, long? expectedLength)
    {
        if (_state.Items.FirstOrDefault(item => item.Id == itemId && item.Kind == ChatItemKind.File) is not { Detail: { } path } item)
            return null;

        try
        {
            if (_connection is not { } connection)
                throw new ChatConnectionException("The chat is not connected.");
            var chunk = await connection.ReadFileAsync(path, offset, _lifetime.Token);
            // An empty part before the end would also make the script ask forever.
            if ((expectedLength ?? chunk.Length) != chunk.Length || (chunk.Data!.Length == 0 && offset < chunk.Length))
                throw new ChatConnectionException("The file changed during the download. Try again.");
            item.Note = null;
            return new DownloadPart(chunk.Data, chunk.Length);
        }
        catch (ChatConnectionException ex)
        {
            item.Note = $"Not downloaded: {ex.Message}";
            return null;
        }
        finally
        {
            StateHasChanged();
        }
    }

    private async Task AnswerAsync(ApprovalPrompt prompt, string key)
    {
        if (_connection is not { } connection || _answering is not null)
            return;

        _answering = prompt.CallId;
        try
        {
            var state = _state;
            await connection.RespondAsync(prompt.CallId, key, _lifetime.Token);
            // The daemon sends a close event only for a prompt of a child run, or for a prompt that it withdraws.
            state.CompletePrompt(prompt.CallId);
        }
        catch (ChatConnectionException ex)
        {
            _state.AddError($"The answer was not sent: {ex.Message}");
        }
        finally
        {
            _answering = null;
        }
    }

    // ── Output ──

    private async Task HandleOutputAsync(Observer source, SessionOutputDto output)
    {
        if (!ReferenceEquals(source, _observer))
            return;

        _state.Apply(output);
        if (_voiceOn)
            await SpeakOutputAsync(output);
        if (output.Type is SessionOutputTypes.SessionTitle)
            await RefreshSessionsAsync();
        ScheduleRender();
    }

    private void HandleDropped(Observer source, string reason)
    {
        if (!ReferenceEquals(source, _observer))
            return;
        Logger.LogInformation("Daemon {Daemon} dropped the chat connection: {Reason}", _daemon, reason);
        _connection = null;
        _observer = null;
        _fatal = $"The chat closed. {reason}";
        StateHasChanged();
    }

    // Deltas can arrive faster than a browser needs them, so one render covers a short interval.
    private void ScheduleRender()
    {
        if (_renderScheduled)
            return;
        _renderScheduled = true;
        _ = RenderLaterAsync();
    }

    private async Task RenderLaterAsync()
    {
        try
        {
            await Task.Delay(RenderInterval, Time, _lifetime.Token);
            _renderScheduled = false;
            StateHasChanged();
        }
        catch (OperationCanceledException ex) when (_lifetime.IsCancellationRequested)
        {
            Logger.LogDebug(ex, "The page closed.");
        }
    }

    // ── Voice ──

    [JSInvokable]
    public void VoiceChanged(bool on, string? error)
    {
        _voiceOn = on;
        _voiceError = error;
        _voiceMuted = false;
        _splitter.Clear();
        StateHasChanged();
    }

    [JSInvokable]
    public void VoiceFailed(string error)
    {
        _voiceError = error;
        StateHasChanged();
    }

    /// <summary>The operator spoke over the reply. The rest of that reply stays silent.</summary>
    [JSInvokable]
    public void VoiceInterrupted()
    {
        _voiceMuted = true;
        _splitter.Clear();
    }

    [JSInvokable]
    public async Task VoiceTranscriptAsync(string text)
    {
        if (!_voiceOn || string.IsNullOrWhiteSpace(text))
            return;

        // Speech never answers a prompt, and it does not queue behind one either: "yes" would look like consent.
        if (_state.Prompts.Count > 0)
        {
            await SpeakAsync(["An approval waits for your click."]);
            return;
        }

        if (!await SubmitAsync(text, []))
            VoiceFailed($"The spoken message was not sent: {text}");
    }

    private async Task SpeakOutputAsync(SessionOutputDto output)
    {
        switch (output.Type)
        {
            case SessionOutputTypes.TextDelta when !_voiceMuted:
                _streamedText = true;
                await SpeakAsync(_splitter.Push(output.Text ?? string.Empty));
                break;
            case SessionOutputTypes.Text when !_voiceMuted:
                // A snapshot after deltas repeats spoken text. Without deltas it is the only text.
                if (!_streamedText)
                    await SpeakAsync(_splitter.Push(output.Text ?? string.Empty));
                await SpeakAsync(_splitter.Flush());
                _streamedText = false;
                break;
            case SessionOutputTypes.Text:
                _streamedText = false;
                break;
            case SessionOutputTypes.ToolInteraction when _state.Prompts.Count > 0:
                await SpeakAsync(["An approval waits for your click."]);
                break;
            case SessionOutputTypes.Error:
                await SpeakAsync(["The turn failed. The page shows the error."]);
                break;
            case SessionOutputTypes.TurnCompleted:
                if (!_voiceMuted)
                    await SpeakAsync(_splitter.Flush());
                _streamedText = false;
                _voiceMuted = false;
                break;
        }
    }

    private async Task SpeakAsync(IReadOnlyList<string> sentences)
    {
        if (sentences.Count == 0 || !SpeechAvailable || _module is null)
            return;
        await InvokeModuleAsync("speak", sentences);
    }

    private Task StopSpeechAsync() => InvokeModuleAsync("stopSpeech");

    private async Task InvokeModuleAsync(string function, params object?[] args)
    {
        if (_module is null)
            return;
        try
        {
            await _module.InvokeVoidAsync(function, _lifetime.Token, args);
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException)
        {
            // The browser is gone. The session continues without it.
            Logger.LogDebug(ex, "The page closed before {Function}.", function);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Links.Changed -= OnLinksChanged;
        await CloseConnectionAsync();
        await _lifetime.CancelAsync();
        _self?.Dispose();
        if (_module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException ex)
            {
                Logger.LogDebug(ex, "The page closed before its script.");
            }
        }

        _lifetime.Dispose();
    }

    /// <summary>Moves daemon output to the circuit, and marks which attachment sent it.</summary>
    private sealed class Observer(Chat page) : IChatConnectionObserver
    {
        public Task OnOutputAsync(SessionOutputDto output)
            => page.InvokeAsync(() => page.HandleOutputAsync(this, output));

        public Task OnDroppedAsync(string reason)
            => page.InvokeAsync(() => page.HandleDropped(this, reason));
    }
}
