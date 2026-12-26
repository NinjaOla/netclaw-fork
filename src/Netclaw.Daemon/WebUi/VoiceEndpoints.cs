// -----------------------------------------------------------------------
// <copyright file="VoiceEndpoints.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Netclaw.Configuration;
using OpenAI;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// The server side of speech. The daemon calls the speech server, so its address and API key stay here.
/// Another vendor needs one more <see cref="SpeechProviders"/> value and one more client here.
/// </summary>
internal sealed class SpeechClients : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    public SpeechClients(VoiceConfig config)
    {
        if (config.SpeechToText is { Provider: SpeechProviders.OpenAiCompatible } stt)
            SpeechToText = CreateClient(stt).GetAudioClient(stt.ModelId).AsISpeechToTextClient();
        if (config.TextToSpeech is { Provider: SpeechProviders.OpenAiCompatible } tts)
            TextToSpeech = CreateClient(tts).GetAudioClient(tts.ModelId).AsITextToSpeechClient();
    }

    /// <summary>Null when the server does not transcribe: the provider is <c>none</c> or <c>browser</c>.</summary>
    public ISpeechToTextClient? SpeechToText { get; init; }

    /// <summary>Null when the server does not speak: the provider is <c>none</c> or <c>browser</c>.</summary>
    public ITextToSpeechClient? TextToSpeech { get; init; }

    public void Dispose()
    {
        SpeechToText?.Dispose();
        TextToSpeech?.Dispose();
    }

    private static OpenAIClient CreateClient(SpeechProviderConfig config)
        => new(
            // The SDK requires a key. A self-hosted server without authentication ignores the header.
            new ApiKeyCredential(config.ApiKey.IsNullOrEmpty() ? "not-required" : config.ApiKey.Value),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(config.Endpoint!),
                NetworkTimeout = RequestTimeout,
                // A late transcript is worse than a visible failure in a conversation.
                RetryPolicy = new ClientRetryPolicy(maxRetries: 0)
            });
}

internal static class VoiceEndpoints
{
    public const int MaxAudioBytes = 10 * 1024 * 1024;
    public const int MaxSpeechCharacters = 4_000;
    private const string WavMediaType = "audio/wav";

    public static void MapVoiceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/voice/transcriptions", TranscribeAsync)
            .RequireAuthorization(WebUiHosting.PolicyName)
            .WithName("TranscribeSpeech").WithSummary("Transcribe one WAV utterance of the web chat.").WithTags("Voice");
        app.MapPost("/api/voice/speech", SpeakAsync)
            .RequireAuthorization(WebUiHosting.PolicyName)
            .WithName("SynthesizeSpeech").WithSummary("Speak one text segment of the web chat.").WithTags("Voice");
    }

    private static async Task<IResult> TranscribeAsync(
        HttpRequest request, SpeechClients clients, VoiceConfig config, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (clients.SpeechToText is not { } client)
            return TypedResults.NotFound();
        if (!string.Equals(request.ContentType, WavMediaType, StringComparison.OrdinalIgnoreCase))
            return TypedResults.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (request.ContentLength > MaxAudioBytes)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);

        // A chunked request has no length, so the copy counts too. Audio stays in memory only.
        using var audio = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (audio.Length + read > MaxAudioBytes)
                return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
            audio.Write(buffer, 0, read);
        }

        audio.Position = 0;
        try
        {
            var response = await client.GetTextAsync(
                audio, new SpeechToTextOptions { SpeechLanguage = config.SpeechToText.Language }, cancellationToken);
            return TypedResults.Ok(new TranscriptionResponse(response.Text.Trim()));
        }
        catch (Exception ex) when (IsServerFailure(ex, cancellationToken))
        {
            return Failed(loggerFactory, ex, "Speech recognition");
        }
    }

    private static async Task<IResult> SpeakAsync(
        SpeechRequest request, SpeechClients clients, VoiceConfig config, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (clients.TextToSpeech is not { } client)
            return TypedResults.NotFound();
        if (string.IsNullOrWhiteSpace(request.Text))
            return TypedResults.BadRequest();
        if (request.Text.Length > MaxSpeechCharacters)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);

        try
        {
            var response = await client.GetAudioAsync(
                request.Text,
                new TextToSpeechOptions { VoiceId = config.TextToSpeech.VoiceId, Language = config.TextToSpeech.Language },
                cancellationToken);
            var audio = response.Contents.OfType<DataContent>().FirstOrDefault()
                        ?? throw new InvalidDataException("The speech server returned no audio.");
            return TypedResults.Bytes(audio.Data, audio.MediaType);
        }
        catch (Exception ex) when (IsServerFailure(ex, cancellationToken))
        {
            return Failed(loggerFactory, ex, "Speech output");
        }
    }

    private static bool IsServerFailure(Exception ex, CancellationToken cancellationToken)
        => !cancellationToken.IsCancellationRequested
           && ex is ClientResultException or HttpRequestException or InvalidDataException or OperationCanceledException or AggregateException;

    private static IResult Failed(ILoggerFactory loggerFactory, Exception ex, string operation)
    {
        // The exception can name the server address, so only the log gets it.
        loggerFactory.CreateLogger("Netclaw.Daemon.WebUi.Voice").LogWarning(ex, "{Operation} failed.", operation);
        return TypedResults.Json(
            new VoiceErrorResponse($"{operation} failed. The daemon log has the cause."),
            statusCode: StatusCodes.Status502BadGateway);
    }
}

internal sealed record TranscriptionResponse(string Text);

internal sealed record SpeechRequest(string Text);

internal sealed record VoiceErrorResponse(string Error);
