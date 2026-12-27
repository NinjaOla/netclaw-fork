// -----------------------------------------------------------------------
// <copyright file="ChatSessionState.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Text;
using Netclaw.Actors.Protocol;
using static Netclaw.Actors.Sessions.SessionProtocol;

namespace Netclaw.Web;

public enum ChatItemKind { User, Assistant, Thinking, Tool, File, Usage, Notice, Error }

/// <summary>One visible row of the transcript.</summary>
public sealed class ChatItem(int id, ChatItemKind kind)
{
    private readonly StringBuilder _text = new();
    private string? _html;

    public int Id { get; } = id;
    public ChatItemKind Kind { get; } = kind;
    public string? Label { get; init; }
    public string? CallId { get; init; }
    public string? Detail { get; init; }

    /// <summary>The names of the files that the operator sent with this message.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>The row can still change: text streams, a tool runs, or admission is open.</summary>
    public bool Pending { get; set; }
    public bool Failed { get; set; }
    public string? Note { get; set; }

    public string Text => _text.ToString();

    // The page renders often during a stream. Only the row that changed pays for Markdown again.
    public string Html => _html ??= SafeMarkdown.ToHtml(Text);

    public void Append(string text)
    {
        _text.Append(text);
        _html = null;
    }

    public void Replace(string text)
    {
        _text.Clear();
        Append(text);
    }
}

internal sealed record ApprovalPrompt(
    string CallId, string ToolName, string DisplayText, string? Notes, string? WorkingDirectory,
    IReadOnlyList<ToolInteractionOption> Options);

/// <summary>Turns the output stream of one session into the state that the page shows. Circuit-local.</summary>
internal sealed class ChatSessionState
{
    private readonly List<ChatItem> _items = [];
    private readonly List<ApprovalPrompt> _prompts = [];
    private ChatItem? _openText;
    private ChatItem? _openThinking;
    private int _nextId;

    public IReadOnlyList<ChatItem> Items => _items;
    public IReadOnlyList<ApprovalPrompt> Prompts => _prompts;
    public string? Title { get; private set; }
    public bool Busy { get; private set; }
    public double? ContextUsedPercent { get; private set; }

    /// <summary>A message without a confirmation is only in this transcript, so the page must not discard it by itself.</summary>
    public bool HasUnconfirmedMessage => _items.Any(item => item is { Kind: ChatItemKind.User, Failed: true });

    /// <summary>Removes a prompt that the operator answered.</summary>
    public void CompletePrompt(string callId) => _prompts.RemoveAll(prompt => prompt.CallId == callId);

    /// <summary>
    /// Adds the operator text before admission, because reply output can arrive before the admission result.
    /// </summary>
    public ChatItem AddUserMessage(string text, IReadOnlyList<string> files)
    {
        CloseStreams();
        var item = Add(new ChatItem(_nextId++, ChatItemKind.User) { Pending = true, Files = files });
        item.Append(text);
        return item;
    }

    public void CompleteUserMessage(ChatItem item, ChatSendResult result)
    {
        item.Pending = false;
        switch (result.Status)
        {
            case ChatSendStatus.Admitted:
                return;
            case ChatSendStatus.Rejected:
                _items.Remove(item);
                AddNotice(ChatItemKind.Error, $"Message not sent: {result.Reason}");
                return;
            case ChatSendStatus.Unconfirmed:
                item.Failed = true;
                item.Note = "Delivery is unconfirmed. Check the session before you send it again.";
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(result), result.Status, null);
        }
    }

    public void AddError(string text) => AddNotice(ChatItemKind.Error, text);

    public void Apply(SessionOutputDto output)
    {
        switch (output.Type)
        {
            case SessionOutputTypes.SessionJoined:
                Title = output.Title;
                // A pipeline restart joins again. The page already shows a longer transcript then.
                if (_items.Count == 0)
                {
                    foreach (var message in output.RecentMessages ?? [])
                    {
                        var kind = message.Role == "user" ? ChatItemKind.User : ChatItemKind.Assistant;
                        Add(new ChatItem(_nextId++, kind)).Append(message.Content);
                        foreach (var call in message.ToolCalls ?? [])
                        {
                            Add(new ChatItem(_nextId++, ChatItemKind.Tool)
                            {
                                CallId = call.CallId,
                                Label = call.ToolName,
                                Detail = call.ArgumentsJson,
                                Failed = call.Failed
                            }).Append(call.Result ?? "The chat history has no result for this call.");
                        }
                    }
                }

                break;

            case SessionOutputTypes.SessionTitle:
                Title = output.Title;
                break;

            case SessionOutputTypes.ProcessingState:
                Busy = output.IsProcessing ?? false;
                break;

            case SessionOutputTypes.TextDelta:
                CloseThinking();
                _openText ??= Add(new ChatItem(_nextId++, ChatItemKind.Assistant) { Pending = true });
                _openText.Append(output.Text ?? string.Empty);
                break;

            case SessionOutputTypes.Text when output.Notice == true:
                AddNotice(ChatItemKind.Notice, output.Text ?? string.Empty);
                break;

            case SessionOutputTypes.Text:
                // The final text is a snapshot of the streamed deltas, so it replaces them.
                CloseThinking();
                var textItem = _openText ?? Add(new ChatItem(_nextId++, ChatItemKind.Assistant));
                textItem.Replace(output.Text ?? string.Empty);
                textItem.Pending = false;
                _openText = null;
                break;

            case SessionOutputTypes.ThinkingDelta:
                _openThinking ??= Add(new ChatItem(_nextId++, ChatItemKind.Thinking) { Pending = true });
                _openThinking.Append(output.Text ?? string.Empty);
                break;

            case SessionOutputTypes.Thinking:
                // The snapshot comes after the text. Deltas already showed the same thinking in its place.
                if (_openThinking is not null)
                    _openThinking.Replace(output.Text ?? string.Empty);
                else if (!HasThinkingInTurn())
                    Add(new ChatItem(_nextId++, ChatItemKind.Thinking)).Append(output.Text ?? string.Empty);
                CloseThinking();
                break;

            case SessionOutputTypes.ToolCall:
                CloseStreams();
                Add(new ChatItem(_nextId++, ChatItemKind.Tool)
                {
                    CallId = output.CallId,
                    Label = output.ToolName,
                    Detail = output.ArgumentsJson,
                    Pending = true
                });
                break;

            case SessionOutputTypes.ToolResult:
                if (_items.FindLast(item => item.Kind == ChatItemKind.Tool && item.CallId == output.CallId) is { } tool)
                {
                    tool.Replace(output.Result ?? string.Empty);
                    tool.Pending = false;
                    tool.Failed = output.ToolFailureCode is not null;
                }

                break;

            case SessionOutputTypes.File:
                CloseStreams();
                Add(new ChatItem(_nextId++, ChatItemKind.File) { Label = output.FileName, Detail = output.FilePath });
                break;

            case SessionOutputTypes.SubAgent:
                AddNotice(ChatItemKind.Notice, $"Agent {output.AgentName}: {output.SubAgentOutcome ?? output.Phase}");
                break;

            case SessionOutputTypes.Compaction:
                AddNotice(ChatItemKind.Notice, $"Context compacted: {output.MessagesBefore} to {output.MessagesAfter} messages.");
                break;

            case SessionOutputTypes.Usage:
                ContextUsedPercent = output.UsagePercent ?? ContextUsedPercent;
                if (DescribeUsage(output) is { Length: > 0 } usage)
                    Add(new ChatItem(_nextId++, ChatItemKind.Usage)).Append(usage);
                break;

            case SessionOutputTypes.Error:
                AddNotice(ChatItemKind.Error, output.ErrorMessage ?? "The daemon reported an error without a message.");
                break;

            case SessionOutputTypes.ToolInteraction when output.InteractionOptions is not { Count: > 0 }:
                // The daemon removed the options, because it does not accept this answer from the page.
                AddNotice(ChatItemKind.Error, $"Approval of {output.ToolName ?? "a tool"}: {output.InteractionNotes}");
                break;

            case SessionOutputTypes.ToolInteraction:
                _prompts.RemoveAll(prompt => prompt.CallId == output.CallId);
                _prompts.Add(new ApprovalPrompt(
                    output.CallId ?? string.Empty,
                    output.ToolName ?? "unknown",
                    output.InteractionDisplayText ?? string.Empty,
                    output.InteractionNotes,
                    output.InteractionCwd,
                    output.InteractionOptions));
                break;

            case SessionOutputTypes.ToolInteractionClosed:
                if (_prompts.RemoveAll(prompt => prompt.CallId == output.CallId) > 0
                    && output.InteractionWithdrawReason is { } withdrawn)
                    AddNotice(ChatItemKind.Notice, $"The approval prompt closed: {withdrawn}.");
                break;

            case SessionOutputTypes.TurnCompleted:
                CloseStreams();
                Busy = false;
                foreach (var item in _items.Where(item => item is { Kind: ChatItemKind.Tool, Pending: true }))
                    item.Pending = false;
                break;
        }
    }

    // A provider reports only some of these figures. An absent figure is not shown as zero.
    private static string DescribeUsage(SessionOutputDto usage)
    {
        var parts = new List<string>();
        void AddPart(IFormattable? value, string format, string label)
        {
            if (value is not null)
                parts.Add($"{value.ToString(format, CultureInfo.InvariantCulture)} {label}");
        }

        AddPart(usage.InputTokens, "N0", "tokens in");
        AddPart(usage.CachedInputTokens, "N0", "cached");
        AddPart(usage.OutputTokens, "N0", "tokens out");
        AddPart(usage.ReasoningTokens, "N0", "reasoning");
        AddPart(usage.PromptMs / 1000, "0.0", "s to read the prompt");
        AddPart(usage.PredictedPerSecond, "0.0", "tokens/s");
        return parts.Count == 0 ? string.Empty : $"Model call: {string.Join(" · ", parts)}";
    }

    private bool HasThinkingInTurn()
        => _items.AsEnumerable().Reverse().TakeWhile(item => item.Kind != ChatItemKind.User)
            .Any(item => item.Kind == ChatItemKind.Thinking);

    private void AddNotice(ChatItemKind kind, string text)
    {
        CloseStreams();
        Add(new ChatItem(_nextId++, kind)).Append(text);
    }

    private ChatItem Add(ChatItem item)
    {
        _items.Add(item);
        return item;
    }

    private void CloseThinking()
    {
        if (_openThinking is not null)
            _openThinking.Pending = false;
        _openThinking = null;
    }

    private void CloseStreams()
    {
        CloseThinking();
        if (_openText is not null)
            _openText.Pending = false;
        _openText = null;
    }
}
