using System.Diagnostics;
using System.Text.Json;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Voice;

internal sealed record TranscriptionResponse(string Text, int DurationMs);

internal sealed class VoiceService(ISpeechTranscriber transcriber, IOptions<LlmOptions> options, ILogger<VoiceService> logger)
{
    public static ServiceError TooLarge() => new(StatusCodes.Status413PayloadTooLarge, ErrorCodes.AudioTooLarge,
        "Audio demasiado grande", "Grabá hasta 60 segundos y enviá un archivo de hasta 2 MB.");

    public static ServiceError UnsupportedAudio() => new(StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedAudioFormat,
        "Formato de audio no admitido", "Enviá un WAV PCM de 16 bits, mono y de 16 kHz.");

    public async Task<ServiceResult<TranscriptionResponse>> TranscribeAsync(IFormFile? file, string language, CancellationToken token)
    {
        if (file is null)
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["audio"] = ["Adjuntá una grabación."] });
        }

        if (file.Length > WavAudio.MaxBytes)
        {
            return TooLarge();
        }

        if (language.Length > 35 || !System.Text.RegularExpressions.Regex.IsMatch(language, @"\A[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*\z"))
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["language"] = ["Indicá un código de idioma válido."] });
        }

        using var audio = new MemoryStream((int)file.Length);
        await file.CopyToAsync(audio, token);
        var bytes = audio.ToArray();
        if (!WavAudio.TryGetDuration(bytes, out var durationMs))
        {
            return UnsupportedAudio();
        }
        if (durationMs > WavAudio.MaxDurationMs)
        {
            return TooLarge();
        }

        var started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
        try
        {
            var text = (await transcriber.TranscribeAsync(bytes, language, timeout.Token)).Trim();
            if (text.Length == 0)
            {
                logger.LogInformation("Transcription completed with {Code} for {DurationMs} ms of audio in {ElapsedMs} ms",
                    ErrorCodes.EmptyTranscription, durationMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return new ServiceError(StatusCodes.Status422UnprocessableEntity, ErrorCodes.EmptyTranscription,
                    "No detectamos voz", "Grabá de nuevo o escribí tu consulta.");
            }

            logger.LogInformation("Transcribed {DurationMs} ms of audio in {ElapsedMs} ms",
                durationMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return new TranscriptionResponse(text, durationMs);
        }
        catch (Exception exception) when (!token.IsCancellationRequested &&
            exception is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or IOException)
        {
            logger.LogWarning("Transcription failed with {Code} ({FailureType}) for {DurationMs} ms of audio in {ElapsedMs} ms",
                ErrorCodes.TranscriptionUnavailable, exception.GetType().Name, durationMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return new ServiceError(StatusCodes.Status503ServiceUnavailable, ErrorCodes.TranscriptionUnavailable,
                "Transcripción no disponible", "Podés seguir escribiendo tu consulta.");
        }
    }
}
