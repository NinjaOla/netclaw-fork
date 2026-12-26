// -----------------------------------------------------------------------
// <copyright file="LinkedChatConnectionTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Threading.Channels;
using Netclaw.Actors.Protocol;
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class LinkedChatConnectionTests : IAsyncDisposable
{
    private readonly WebServerFixture _server = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Output_goes_in_order_to_the_chat_that_owns_it_until_the_chat_closes()
    {
        var daemon = await StartAsync("homelab");
        var (first, second) = (new ChatObserver(), new ChatObserver());
        await using var chat = _server.Links.Connect("homelab", first);
        await using var other = _server.Links.Connect("homelab", second);
        Assert.Equal("signalr/1", await chat.OpenAsync("signalr/1", Ct));
        var chatId = await daemon.Opened.Reader.ReadAsync(Ct);
        await other.OpenAsync(null, Ct);
        var otherId = await daemon.Opened.Reader.ReadAsync(Ct);

        for (var i = 0; i < 20; i++)
            await daemon.OutputAsync(chatId, Text($"{i}"), Ct);
        await daemon.OutputAsync(otherId, Text("other"), Ct);
        for (var i = 0; i < 20; i++)
            Assert.Equal($"{i}", (await first.Outputs.Reader.ReadAsync(Ct)).Text);
        Assert.Equal("other", (await second.Outputs.Reader.ReadAsync(Ct)).Text);

        await chat.DisposeAsync();
        Assert.Equal(chatId, await daemon.Closed.Reader.ReadAsync(Ct));
        await daemon.OutputAsync(chatId, Text("late"), Ct);
        Assert.False(first.Outputs.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Daemon_cannot_write_to_a_chat_of_another_daemon()
    {
        var daemon = await StartAsync("homelab");
        var stranger = await _server.ConnectAsync(await _server.JoinAsync("laptop"));
        var observer = new ChatObserver();
        await using var chat = _server.Links.Connect("homelab", observer);
        await chat.OpenAsync(null, Ct);
        var chatId = await daemon.Opened.Reader.ReadAsync(Ct);
        await stranger.OutputAsync(chatId, Text("forged"), Ct);
        Assert.False(observer.Outputs.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(WebLinkStatuses.Accepted, ChatSendStatus.Admitted)]
    [InlineData(WebLinkStatuses.Refused, ChatSendStatus.Rejected)]
    [InlineData(WebLinkStatuses.Unconfirmed, ChatSendStatus.Unconfirmed)]
    [InlineData("later", ChatSendStatus.Unconfirmed)]
    internal async Task Admission_result_passes_through(string status, ChatSendStatus expected)
    {
        var daemon = await StartAsync("homelab");
        await using var chat = _server.Links.Connect("homelab", new ChatObserver());
        await chat.OpenAsync(null, Ct);
        daemon.SendResult.SetResult(new WebLinkResult(status, "reason"));
        Assert.Equal(expected, (await chat.SendAsync("hello", Ct)).Status);
    }

    [Fact]
    public async Task Link_that_drops_during_a_send_leaves_the_message_unconfirmed()
    {
        var daemon = await StartAsync("homelab");
        var observer = new ChatObserver();
        await using var chat = _server.Links.Connect("homelab", observer);
        await chat.OpenAsync(null, Ct);
        var send = chat.SendAsync("deploy", Ct);
        Assert.Equal("deploy", await daemon.Messages.Reader.ReadAsync(Ct));

        await daemon.DisposeAsync();
        Assert.Equal(ChatSendStatus.Unconfirmed, (await send.WaitAsync(WebServerFixture.Wait, Ct)).Status);
        await observer.Dropped.Task.WaitAsync(WebServerFixture.Wait, Ct);
        Assert.Equal(DaemonState.Offline, Assert.Single(_server.Links.List()).State);
        // This text never left the web server, so the page can keep it in the input box.
        Assert.Equal(ChatSendStatus.Rejected, (await chat.SendAsync("again", Ct)).Status);
    }

    [Fact]
    public async Task Refusals_of_the_daemon_reach_the_page()
    {
        await StartAsync("homelab");
        await using var refused = _server.Links.Connect("homelab", new ChatObserver());
        Assert.Contains("not a local chat", (await Assert.ThrowsAsync<ChatConnectionException>(() => refused.OpenAsync("refused", Ct))).Message);
        await using var chat = _server.Links.Connect("homelab", new ChatObserver());
        await chat.OpenAsync(null, Ct);
        Assert.Equal("c/approve_once", (await Assert.ThrowsAsync<ChatConnectionException>(() => chat.RespondAsync("c", "approve_once", Ct))).Message);
    }

    [Fact]
    public async Task Offline_daemon_does_not_affect_another_one()
    {
        await StartAsync("homelab");
        await _server.JoinAsync("laptop");
        Assert.Contains("offline", (await Assert.ThrowsAsync<ChatConnectionException>(() => _server.Links.ListSessionsAsync("laptop", Ct))).Message);
        Assert.Empty(await _server.Links.ListSessionsAsync("homelab", Ct));
    }

    private async Task<FakeDaemon> StartAsync(string name)
    {
        await _server.StartAsync();
        return await _server.ConnectAsync(await _server.JoinAsync(name));
    }

    private static SessionOutputDto Text(string text)
        => new() { Type = SessionOutputTypes.TextDelta, SessionId = "signalr/1", Text = text };
}

internal sealed class ChatObserver : IChatConnectionObserver
{
    public Channel<SessionOutputDto> Outputs { get; } = Channel.CreateUnbounded<SessionOutputDto>();
    public TaskCompletionSource<string> Dropped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task OnOutputAsync(SessionOutputDto output)
    {
        Outputs.Writer.TryWrite(output);
        return Task.CompletedTask;
    }

    public Task OnDroppedAsync(string reason)
    {
        Dropped.TrySetResult(reason);
        return Task.CompletedTask;
    }
}
