// -----------------------------------------------------------------------
// <copyright file="SessionRecentMessageExtractor.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Immutable;
using Netclaw.Actors.Protocol;

namespace Netclaw.Actors.Sessions;

internal static class SessionRecentMessageExtractor
{
    private const int MaxContentLength = 2000;

    // One turn can make many calls. The limit keeps the join message small.
    internal const int MaxToolCalls = 50;

    public static IReadOnlyList<ChatMessageDto>? Extract(
        ImmutableList<SerializableChatMessage> history,
        int maxMessages = 20)
    {
        if (history.Count == 0)
            return null;

        var results = new Dictionary<string, SerializableChatMessage>(StringComparer.Ordinal);
        foreach (var msg in history)
        {
            if (msg is { Role: ChatRole.Tool, ToolCallId: { } callId })
                results[callId.Value] = msg;
        }

        var callsToSkip = history.Sum(msg => msg.ToolCalls.Count) - MaxToolCalls;
        var candidates = new List<ChatMessageDto>();
        for (var i = 0; i < history.Count; i++)
        {
            var msg = history[i];

            if (msg.Role is not (ChatRole.User or ChatRole.Assistant))
                continue;

            if (msg.Role == ChatRole.Assistant
                && string.IsNullOrWhiteSpace(msg.Content)
                && msg.ToolCalls.Count > 0)
            {
                AttachToolCalls(msg);
                continue;
            }

            if (SessionState.IsSystemNudge(msg))
                continue;

            candidates.Add(new ChatMessageDto(
                msg.Role == ChatRole.User ? "user" : "assistant",
                Shorten(msg.Content)));
            AttachToolCalls(msg);
        }

        if (candidates.Count == 0)
            return null;

        if (candidates.Count > maxMessages)
            candidates = candidates.GetRange(candidates.Count - maxMessages, maxMessages);

        return candidates;

        // A call without text belongs to the message before it, so the client can keep the order.
        void AttachToolCalls(SerializableChatMessage msg)
        {
            foreach (var call in msg.ToolCalls)
            {
                // Compaction can remove the message that the call belongs to.
                if (callsToSkip-- > 0 || candidates.Count == 0)
                    continue;

                var result = results.GetValueOrDefault(call.CallId.Value);
                var stored = new ChatToolCallDto(call.CallId.Value, call.Name.Value, Shorten(call.ArgumentsJson),
                    result is null ? null : Shorten(result.Content), result?.ToolFailureCode is not null);
                candidates[^1] = candidates[^1] with { ToolCalls = [.. candidates[^1].ToolCalls ?? [], stored] };
            }
        }
    }

    private static string Shorten(string content)
        => content.Length > MaxContentLength
            ? string.Concat(content.AsSpan(0, MaxContentLength - 3), "...")
            : content;
}
