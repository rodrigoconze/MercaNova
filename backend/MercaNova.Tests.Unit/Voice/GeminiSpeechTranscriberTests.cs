using System.Net;
using System.Text;
using System.Text.Json;
using MercaNova.Api.Configuration;
using MercaNova.Api.Voice;
using Microsoft.Extensions.Options;

namespace MercaNova.Tests.Unit.Voice;

public class GeminiSpeechTranscriberTests
{
    [Fact]
    public async Task Transcribe_UsesInteractionsWithInlineWavAndReadsModelOutput()
    {
        using var handler = new FakeGemini();
        using var client = new HttpClient(handler);
        var transcriber = new GeminiSpeechTranscriber(client, Options.Create(new GeminiOptions { ApiKey = "test-key" }));

        var text = await transcriber.TranscribeAsync([1, 2, 3], "es", TestContext.Current.CancellationToken);

        Assert.Equal("Busco auriculares.", text);
    }

    private sealed class FakeGemini : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1beta/interactions", request.RequestUri!.AbsolutePath);
            Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root = body.RootElement;
            Assert.Equal("gemini-3.5-transcribe", root.GetProperty("model").GetString());
            Assert.False(root.GetProperty("store").GetBoolean());
            var audio = root.GetProperty("input")[0];
            Assert.Equal("audio/wav", audio.GetProperty("mime_type").GetString());
            Assert.Equal("AQID", audio.GetProperty("data").GetString());
            Assert.Equal("es-419", root.GetProperty("generation_config").GetProperty("transcription_config")
                .GetProperty("language_codes")[0].GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":"Busco auriculares."}]}]}
                    """, Encoding.UTF8, "application/json"),
            };
        }
    }
}
