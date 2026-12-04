using System.Net.Http.Json;
using System.Text.Json;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Voice;

internal interface ISpeechTranscriber
{
    Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken);
}

internal sealed class GeminiSpeechTranscriber(HttpClient http, IOptions<GeminiOptions> options) : ISpeechTranscriber
{
    public async Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.HasTranscriptionConfiguration)
        {
            throw new InvalidOperationException("Gemini transcription is not configured.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/interactions");
        request.Headers.Add("x-goog-api-key", settings.ApiKey);
        request.Content = JsonContent.Create(new
        {
            model = settings.TranscriptionModel,
            store = false,
            input = new[] { new { type = "audio", mime_type = "audio/wav", data = audio } },
            generation_config = new
            {
                transcription_config = new { language_codes = new[] { language.Equals("es", StringComparison.OrdinalIgnoreCase) ? "es-419" : language } },
            },
        });
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var interaction = await response.Content.ReadFromJsonAsync<Interaction>(cancellationToken);
        if (interaction?.Status != "completed" || interaction.Steps is null)
        {
            throw new JsonException("Gemini returned an incomplete interaction.");
        }

        return string.Join(" ", interaction.Steps.Where(step => step.Type == "model_output")
            .SelectMany(step => step.Content ?? []).Where(part => part.Type == "text").Select(part => part.Text));
    }

    private sealed record Interaction(string? Status, Step[]? Steps);
    private sealed record Step(string? Type, ContentPart[]? Content);
    private sealed record ContentPart(string? Type, string? Text);
}
