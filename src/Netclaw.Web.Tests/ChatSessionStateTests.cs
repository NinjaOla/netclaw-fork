// -----------------------------------------------------------------------
// <copyright file="ChatSessionStateTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Actors.Protocol;
using Xunit;
using static Netclaw.Actors.Sessions.SessionProtocol;

namespace Netclaw.Web.Tests;

public sealed class ChatSessionStateTests
{
    private readonly ChatSessionState _state = new();

    [Fact]
    public void Final_text_replaces_its_deltas_and_a_tool_call_starts_a_new_row()
    {
        Apply(SessionOutputTypes.TextDelta, o => o with { Text = "Let me " });
        Apply(SessionOutputTypes.TextDelta, o => o with { Text = "look" });
        Assert.True(Assert.Single(_state.Items).Pending);
        Apply(SessionOutputTypes.Text, o => o with { Text = "Let me look." });
        Apply(SessionOutputTypes.ToolCall, o => o with { CallId = "1", ToolName = "file_read" });
        Apply(SessionOutputTypes.ToolResult, o => o with { CallId = "1", Result = "content" });
        Apply(SessionOutputTypes.TextDelta, o => o with { Text = "Done" });
        Apply(SessionOutputTypes.Text, o => o with { Text = "Done." });
        Apply(SessionOutputTypes.TurnCompleted);

        Assert.Equal(["Let me look.", "content", "Done."], _state.Items.Select(item => item.Text));
        Assert.All(_state.Items, item => Assert.False(item.Pending));
    }

    [Fact]
    public void Thinking_snapshot_after_the_text_does_not_repeat_streamed_thinking()
    {
        Apply(SessionOutputTypes.ThinkingDelta, o => o with { Text = "hm" });
        Apply(SessionOutputTypes.TextDelta, o => o with { Text = "Hi" });
        Apply(SessionOutputTypes.Thinking, o => o with { Text = "hm" });
        Apply(SessionOutputTypes.Text, o => o with { Text = "Hi" });
        Assert.Equal([ChatItemKind.Thinking, ChatItemKind.Assistant], _state.Items.Select(item => item.Kind));
    }

    [Fact]
    public void History_loads_once_and_a_pipeline_restart_keeps_the_transcript()
    {
        void Join() => Apply(SessionOutputTypes.SessionJoined, o => o with
        {
            Title = "Build", RecentMessages = [new ChatMessageDto("user", "hi"), new ChatMessageDto("assistant", "hello")]
        });
        Join();
        Apply(SessionOutputTypes.Text, o => o with { Text = "more" });
        Join();
        Assert.Equal(["hi", "hello", "more"], _state.Items.Select(item => item.Text));
        Assert.Equal("Build", _state.Title);
    }

    [Fact]
    public void Reopened_chat_shows_its_stored_tool_calls_in_order()
    {
        Apply(SessionOutputTypes.SessionJoined, o => o with
        {
            RecentMessages =
            [
                new ChatMessageDto("user", "check") { ToolCalls = [new ChatToolCallDto("1", "file_read", "{}", "denied", true)] },
                new ChatMessageDto("assistant", "Done.")
            ]
        });

        Assert.Equal([ChatItemKind.User, ChatItemKind.Tool, ChatItemKind.Assistant], _state.Items.Select(item => item.Kind));
        Assert.Equal("denied", _state.Items[1].Text);
        Assert.True(_state.Items[1].Failed);
        Assert.False(_state.Items[1].Pending);
    }

    [Fact]
    public void Usage_row_shows_only_the_figures_that_the_provider_reported()
    {
        Apply(SessionOutputTypes.Usage, o => o with { InputTokens = 10824, OutputTokens = 72, PromptMs = 1500 });
        Assert.Equal("Model call: 10,824 tokens in · 72 tokens out · 1.5 s to read the prompt", Assert.Single(_state.Items).Text);
        Apply(SessionOutputTypes.Usage);
        Assert.Single(_state.Items);
    }

    [Theory]
    [InlineData(ChatSendStatus.Admitted, 1, false)]
    [InlineData(ChatSendStatus.Unconfirmed, 1, true)]
    [InlineData(ChatSendStatus.Rejected, 0, false)]
    internal void Admission_result_decides_the_user_row(ChatSendStatus status, int userRows, bool failed)
    {
        var item = _state.AddUserMessage("deploy", []);
        Assert.True(item.Pending);
        _state.CompleteUserMessage(item, new ChatSendResult(status, "reason"));
        Assert.Equal(userRows, _state.Items.Count(row => row.Kind == ChatItemKind.User));
        Assert.Equal(failed, item.Failed);
        Assert.Equal(status == ChatSendStatus.Rejected, _state.Items.Any(row => row.Kind == ChatItemKind.Error));
    }

    [Fact]
    public void Prompt_stays_open_after_the_turn_until_the_daemon_closes_it()
    {
        Apply(SessionOutputTypes.ToolInteraction, o => o with
        {
            CallId = "c", ToolName = "shell_execute", InteractionOptions = [new ToolInteractionOption(new ApprovalOptionKey("approve_once"), "Once")]
        });
        Apply(SessionOutputTypes.TurnCompleted);
        Assert.Equal("Once", Assert.Single(Assert.Single(_state.Prompts).Options).Label);
        Apply(SessionOutputTypes.ToolInteractionClosed, o => o with { CallId = "c", InteractionWithdrawReason = "TurnEnded" });
        Assert.Empty(_state.Prompts);
        Assert.Contains("TurnEnded", _state.Items[^1].Text);
    }

    [Fact]
    public void Prompt_without_options_shows_the_reason_and_waits_for_nothing()
    {
        Apply(SessionOutputTypes.ToolInteraction, o => o with
        {
            CallId = "c", ToolName = "shell_execute", InteractionOptions = [], InteractionNotes = "Set WebChannel.AllowApprovals"
        });
        Assert.Empty(_state.Prompts);
        Assert.Contains("WebChannel.AllowApprovals", Assert.Single(_state.Items).Text);
    }

    private void Apply(string type, Func<SessionOutputDto, SessionOutputDto>? configure = null)
    {
        var output = new SessionOutputDto { Type = type, SessionId = "signalr/test" };
        _state.Apply(configure?.Invoke(output) ?? output);
    }
}
