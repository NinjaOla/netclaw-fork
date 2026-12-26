// -----------------------------------------------------------------------
// <copyright file="Chat.razor.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;

namespace Netclaw.Daemon.WebUi.Components;

/// <summary>The chat page. All its state belongs to one circuit.</summary>
public sealed partial class Chat : IAsyncDisposable
{
    private const int MaxMessageCharacters = 100_000;
    private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SentenceSplitter _splitter = new();
    private ChatSessionState _state = new();
    private IReadOnlyList<ChatSessionSummary> _sessions = [];
    private IChatConnection? _connection;
    private Observer? _observer;
    private ClaimsPrincipal _principal = new();
    private IJSObjectReference? _module;
    private DotNetObjectReference<Chat>? _self;
    private ElementReference _transcript;
    private ElementReference _composer;
    private string _instance = WebUiConfig.HomeInstanceName;
    private string? _sessionId;
    private string? _answering;
    private string? _listError;
    private string? _fatal;
    private string? _voiceError;
    private bool _signedOut;
    private bool _remoteSignIn;
    private bool _sidebarOpen;
    private bool _showDetails = true;
    private bool _voiceOn;
    private bool _voiceMuted;
    private bool _streamedText;
    private bool _renderScheduled;

    [Inject] private ChatInstances Instances { get; set; } = null!;
    [Inject] private WebUiAccess Access { get; set; } = null!;
    [Inject] private VoiceConfig Voice { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private TimeProvider Time { get; set; } = null!;
    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private ILogger<Chat> Logger { get; set; } = null!;

    private bool VoiceAvailable => Voice.SpeechToText.Provider != SpeechProviders.None;
    private bool SpeechAvailable => Voice.TextToSpeech.Provider != SpeechProviders.None;

    private string StatusText => _connection is null
        ? "Not connected"
        : _state.ContextUsedPercent is { } used ? $"Context {used:0}%" : string.Empty;

    private string HintText => _voiceOn ? string.Empty : "Enter sends. Shift+Enter adds a line.";

    protected override async Task OnInitializedAsync()
    {
        Authentication.AuthenticationStateChanged += OnAuthenticationChanged;
        _principal = (await Authentication.GetAuthenticationStateAsync()).User;
        _remoteSignIn = _principal.HasClaim(claim => claim.Type == WebUiCookieAuthenticationHandler.DeviceCreatedClaim);
        if (_remoteSignIn)
            _ = CheckAccessLoopAsync();

        var query = QueryHelpers.ParseQuery(new Uri(Navigation.Uri).Query);
        if (query.TryGetValue("d", out var requested) && requested.ToString() is { Length: > 0 } instance)
        {
            if (!Instances.Contains(instance))
            {
                _fatal = $"No daemon has the name '{instance}'.";
                return;
            }

            _instance = instance;
        }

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

    private void OnAuthenticationChanged(Task<AuthenticationState> state)
        => _ = InvokeAsync(async () => _principal = (await state).User);

    // ── Sessions ──

    private async Task ChangeInstanceAsync(ChangeEventArgs args)
    {
        if (args.Value?.ToString() is not { } name || !Instances.Contains(name))
            return;
        await CloseConnectionAsync();
        _instance = name;
        _sessions = [];
        ResetTranscript(sessionId: null);
        await RefreshSessionsAsync();
    }

    private async Task NewChatAsync()
    {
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
                ["d"] = _instance == WebUiConfig.HomeInstanceName ? null : _instance,
                ["s"] = _sessionId
            }),
            replace: true);

    private async Task RefreshSessionsAsync()
    {
        var instance = _instance;
        try
        {
            var sessions = await Instances.ListSessionsAsync(instance, _lifetime.Token);
            if (instance != _instance)
                return;
            _sessions = sessions;
            _listError = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            Logger.LogWarning(ex, "Could not list the sessions of daemon {Instance}.", instance);
            if (instance == _instance)
                _listError = $"Daemon '{instance}' is unavailable.";
        }
    }

    /// <summary>Attaches to the selected session, or creates one. Returns false and shows the cause on failure.</summary>
    private async Task<bool> TryConnectAsync()
    {
        if (_connection is not null)
            return true;
        if (!await EnsureAccessAsync())
            return false;

        var observer = new Observer(this);
        var connection = Instances.Connect(_instance, _principal, observer);
        _observer = observer;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(OpenTimeout);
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
        catch (Exception ex) when (ex is HubException or HttpRequestException or OperationCanceledException
                                       or InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            Logger.LogWarning(ex, "Could not open a session on daemon {Instance}.", _instance);
            await connection.DisposeAsync();
            if (ReferenceEquals(_observer, observer))
            {
                _observer = null;
                _fatal = $"Could not connect to daemon '{_instance}'. {ex.Message}";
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
    public async Task<bool> SubmitAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxMessageCharacters)
            return false;

        var isNew = _sessionId is null;
        if (!await EnsureAccessAsync() || !await TryConnectAsync() || _connection is not { } connection)
        {
            StateHasChanged();
            return false;
        }

        var state = _state;
        var item = state.AddUserMessage(text);
        _voiceMuted = false;
        _splitter.Clear();
        StateHasChanged();

        var result = await connection.SendAsync(text, _lifetime.Token);
        state.CompleteUserMessage(item, result);
        if (isNew)
            await RefreshSessionsAsync();
        StateHasChanged();
        return result.Status != ChatSendStatus.Rejected;
    }

    private async Task AnswerAsync(ApprovalPrompt prompt, string key)
    {
        if (_connection is not { } connection || _answering is not null || !await EnsureAccessAsync())
            return;

        _answering = prompt.CallId;
        try
        {
            var state = _state;
            await connection.RespondAsync(prompt.CallId, key, _lifetime.Token);
            // The daemon sends a close event only for a prompt of a child run, or for a prompt that it withdraws.
            state.CompletePrompt(prompt.CallId);
        }
        catch (Exception ex) when (ex is HubException or InvalidOperationException)
        {
            _state.AddError($"The answer was not sent: {ex.Message}");
        }
        finally
        {
            _answering = null;
        }
    }

    // ── Access ──

    private async Task<bool> EnsureAccessAsync()
    {
        if (_signedOut)
            return false;
        if (await Access.IsValidAsync(_principal, _lifetime.Token))
            return true;

        _signedOut = true;
        await CloseConnectionAsync();
        _state = new ChatSessionState();
        _sessions = [];
        _fatal = "This browser is no longer a paired device.";
        return false;
    }

    private async Task CheckAccessLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(WebUiAccess.CheckInterval, Time);
            while (!_signedOut && await timer.WaitForNextTickAsync(_lifetime.Token))
                await InvokeAsync(async () =>
                {
                    if (!await EnsureAccessAsync())
                        StateHasChanged();
                });
        }
        catch (OperationCanceledException ex) when (_lifetime.IsCancellationRequested)
        {
            Logger.LogDebug(ex, "The page closed.");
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
        Logger.LogInformation("Daemon {Instance} dropped the chat connection: {Reason}", _instance, reason);
        _connection = null;
        _observer = null;
        _fatal = $"The connection to daemon '{_instance}' closed.";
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

        if (!await SubmitAsync(text))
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
            case SessionOutputTypes.ToolInteraction:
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
        Authentication.AuthenticationStateChanged -= OnAuthenticationChanged;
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
