// -----------------------------------------------------------------------
// <copyright file="VoiceEndpointTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class VoiceEndpointTests : IAsyncDisposable
{
    private readonly WebServerFixture _server = new();
    private readonly FakeSpeech _speech = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Voice_round_trip_passes_text_and_audio()
    {
        await StartAsync();
        using var transcript = await TranscribeAsync(new byte[2_000]);
        Assert.Equal("heard 2000", (await transcript.Content.ReadFromJsonAsync<TranscriptionResponse>(Ct))!.Text);
        using var speech = await SpeakAsync("Hello");
        Assert.Equal("audio/mpeg", speech.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Hello", System.Text.Encoding.UTF8.GetString(await speech.Content.ReadAsByteArrayAsync(Ct)));
    }

    [Fact]
    public async Task Voice_limits_apply_before_the_speech_server()
    {
        await StartAsync();
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await TranscribeAsync(new byte[VoiceEndpoints.MaxAudioBytes + 1])).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await TranscribeAsync(new byte[VoiceEndpoints.MaxAudioBytes + 1], chunked: true)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await TranscribeAsync(new byte[10], "text/plain")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SpeakAsync(new string('a', VoiceEndpoints.MaxSpeechCharacters + 1))).StatusCode);
        Assert.Equal(0, _speech.Calls);
    }

    [Fact]
    public async Task Speech_server_failure_is_visible_and_hides_the_server_address()
    {
        _speech.Failure = new HttpRequestException("connection refused (10.1.2.3:8000)");
        await StartAsync();
        foreach (var response in new[] { await TranscribeAsync(new byte[10]), await SpeakAsync("Hello") })
        {
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.DoesNotContain("10.1.2.3", await response.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task Foreign_page_gets_no_speech()
    {
        await StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await SpeakAsync("Hello", "http://evil.example")).StatusCode);
        Assert.Equal(0, _speech.Calls);
    }

    private Task StartAsync() => _server.StartAsync(services =>
        services.AddSingleton(new SpeechClients(new VoiceConfig()) { SpeechToText = _speech, TextToSpeech = _speech }));

    private Task<HttpResponseMessage> TranscribeAsync(byte[] audio, string type = "audio/wav", bool chunked = false)
    {
        HttpContent content = chunked ? new StreamContent(new UnknownLengthStream(audio)) : new ByteArrayContent(audio);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return PostAsync("/api/voice/transcriptions", content, origin: null);
    }

    private Task<HttpResponseMessage> SpeakAsync(string text, string? origin = null)
        => PostAsync("/api/voice/speech", JsonContent.Create(new { text }), origin);

    private Task<HttpResponseMessage> PostAsync(string path, HttpContent content, string? origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Add("Origin", origin ?? $"http://{_server.PageUrl.Authority}");
        return _server.Page.SendAsync(request, Ct);
    }

    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class FakeSpeech : ISpeechToTextClient, ITextToSpeechClient
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public Task<SpeechToTextResponse> GetTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, CancellationToken cancellationToken = default)
        {
            Record();
            return Task.FromResult(new SpeechToTextResponse($" heard {audioSpeechStream.Length} "));
        }

        public Task<TextToSpeechResponse> GetAudioAsync(string text, TextToSpeechOptions? options = null, CancellationToken cancellationToken = default)
        {
            Record();
            return Task.FromResult(new TextToSpeechResponse([new DataContent(System.Text.Encoding.UTF8.GetBytes(text), "audio/mpeg")]));
        }

        public IAsyncEnumerable<SpeechToTextResponseUpdate> GetStreamingTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<TextToSpeechResponseUpdate> GetStreamingAudioAsync(string text, TextToSpeechOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private void Record()
        {
            Calls++;
            if (Failure is not null)
                throw Failure;
        }
    }
}
