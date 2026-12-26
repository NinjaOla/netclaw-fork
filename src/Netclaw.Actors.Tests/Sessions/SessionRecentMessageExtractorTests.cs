// -----------------------------------------------------------------------
// <copyright file="SessionRecentMessageExtractorTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Immutable;
using Netclaw.Actors.Protocol;
using Netclaw.Actors.Sessions;
using Netclaw.Tools;
using Xunit;

namespace Netclaw.Actors.Tests.Sessions;

public sealed class SessionRecentMessageExtractorTests
{
    [Fact]
    public void Tool_calls_attach_to_the_message_before_them_with_their_results()
    {
        var messages = SessionRecentMessageExtractor.Extract(
        [
            Text(ChatRole.User, "check"),
            Call("", "1"), Result("1", "ok", null),
            Call("Again.", "2"), Result("2", "denied", "access_denied"),
            Call("", "3"),
            Text(ChatRole.Assistant, "Done.")
        ]);

        Assert.NotNull(messages);
        Assert.Equal(["check", "Again.", "Done."], messages.Select(message => message.Content));
        Assert.Equal([new ChatToolCallDto("1", "shell_execute", "{}", "ok", false)], messages[0].ToolCalls);
        Assert.Equal(
            [new ChatToolCallDto("2", "shell_execute", "{}", "denied", true), new ChatToolCallDto("3", "shell_execute", "{}", null, false)],
            messages[1].ToolCalls);
        Assert.Null(messages[2].ToolCalls);
    }

    [Fact]
    public void Only_the_latest_tool_calls_stay_and_a_call_without_a_message_is_dropped()
    {
        const int extra = 5;
        var history = ImmutableList.Create(Call("", "orphan"), Text(ChatRole.User, "go"))
            .AddRange(Enumerable.Range(0, SessionRecentMessageExtractor.MaxToolCalls + extra).Select(i => Call("", $"{i}")));

        var message = Assert.Single(SessionRecentMessageExtractor.Extract(history)!);

        Assert.Equal(SessionRecentMessageExtractor.MaxToolCalls, message.ToolCalls!.Count);
        Assert.Equal($"{extra}", message.ToolCalls[0].CallId);
    }

    private static SerializableChatMessage Text(ChatRole role, string content) => new() { Role = role, Content = content };

    private static SerializableChatMessage Call(string content, string id) => new()
    {
        Role = ChatRole.Assistant,
        Content = content,
        ToolCalls = [new SerializableToolCall { CallId = new ToolCallId(id), Name = new ToolName("shell_execute"), ArgumentsJson = "{}" }]
    };

    private static SerializableChatMessage Result(string id, string content, string? failure) => new()
    {
        Role = ChatRole.Tool,
        Content = content,
        ToolCallId = new ToolCallId(id),
        ToolFailureCode = failure
    };
}
