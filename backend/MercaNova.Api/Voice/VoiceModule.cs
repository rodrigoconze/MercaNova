using MercaNova.Api.Common;
using Microsoft.AspNetCore.Http.Features;

namespace MercaNova.Api.Voice;

internal static class VoiceModule
{
    public static void AddVoiceModule(this IServiceCollection services)
    {
        services.AddHttpClient<ISpeechTranscriber, GeminiSpeechTranscriber>();
        services.AddScoped<VoiceService>();
    }

    public static void MapVoiceEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/voice/transcriptions", TranscribeAsync).WithName("TranscribeVoice");
    }

    private static async Task<IResult> TranscribeAsync(HttpRequest request, VoiceService voice, CancellationToken token)
    {
        if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return VoiceService.UnsupportedAudio().ToResult();
        }
        if (request.ContentLength > WavAudio.MaxRequestBytes)
        {
            return VoiceService.TooLarge().ToResult();
        }
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = WavAudio.MaxRequestBytes;
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = WavAudio.MaxRequestBytes,
                BufferBody = true,
                BufferBodyLengthLimit = WavAudio.MaxRequestBytes,
            }, token);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return VoiceService.TooLarge().ToResult();
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["audio"] = ["La grabación no se pudo leer."] },
                StatusCodes.Status400BadRequest).ToResult();
        }

        var language = form["language"].ToString().Trim();
        return (await voice.TranscribeAsync(form.Files.GetFile("audio"), language.Length == 0 ? "es" : language, token))
            .ToResult(Results.Ok);
    }
}
