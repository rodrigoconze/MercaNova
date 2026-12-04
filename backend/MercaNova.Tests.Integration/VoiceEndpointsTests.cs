using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using MercaNova.Api.Common;
using MercaNova.Api.Voice;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MercaNova.Tests.Integration;

public class VoiceEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transcribe_ReturnsDraftAndDuration_UsingDefaultLanguage()
    {
        var fake = new FakeTranscriber("  Busco una notebook  ");
        await using var factory = Factory(fake);
        using var client = Client(factory);
        using var form = Form(CreateWav(16_000));
        using var response = await client.PostAsync("/api/voice/transcriptions", form, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new TranscriptionResponse("Busco una notebook", 1000),
            await response.Content.ReadFromJsonAsync<TranscriptionResponse>(Ct));
        Assert.Equal("es", fake.Language);
    }

    [Theory]
    [InlineData(false, 16000, 2, HttpStatusCode.UnsupportedMediaType, ErrorCodes.UnsupportedAudioFormat)]
    [InlineData(false, 960001, 1, HttpStatusCode.RequestEntityTooLarge, ErrorCodes.AudioTooLarge)]
    [InlineData(true, 0, 0, HttpStatusCode.RequestEntityTooLarge, ErrorCodes.AudioTooLarge)]
    public async Task Transcribe_InvalidAudio_IsRejectedBeforeProvider(
        bool oversized, int samples, ushort channels, HttpStatusCode status, string code)
    {
        var fake = new FakeTranscriber("Unused");
        await using var factory = Factory(fake);
        using var client = Client(factory);
        using var form = Form(oversized ? new byte[WavAudio.MaxBytes + 1] : CreateWav(samples, channels));
        using var response = await client.PostAsync("/api/voice/transcriptions", form, Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ShopApi.ReadCodeAsync(response));
        Assert.Null(fake.Language);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.UnprocessableEntity, ErrorCodes.EmptyTranscription)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable, ErrorCodes.TranscriptionUnavailable)]
    public async Task Transcribe_EmptyOrUnavailable_ReturnsProblem(bool unavailable, HttpStatusCode status, string code)
    {
        await using var factory = Factory(unavailable ? null : new FakeTranscriber(" "));
        using var client = Client(factory);
        using var form = Form(CreateWav(800));
        using var response = await client.PostAsync("/api/voice/transcriptions", form, Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ShopApi.ReadCodeAsync(response));
    }

    private static MercaNovaApiFactory Factory() => new(
        "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2", migrateOnStartup: false);

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory(ISpeechTranscriber? transcriber) =>
        Factory().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            if (transcriber is not null)
            {
                services.RemoveAll<ISpeechTranscriber>();
                services.AddSingleton(transcriber);
            }
        }));

    private static HttpClient Client(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Session.HeaderName, Guid.NewGuid().ToString());
        return client;
    }

    private static MultipartFormDataContent Form(byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(bytes), "audio", "fixture.wav");
        return content;
    }

    private static byte[] CreateWav(int samples, ushort channels = 1)
    {
        var bytes = new byte[44 + samples * channels * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), channels);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 16_000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 32_000 * channels);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), (short)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), bytes.Length - 44);
        return bytes;
    }

    private sealed class FakeTranscriber(string result) : ISpeechTranscriber
    {
        public string? Language { get; private set; }

        public Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken)
        {
            Language = language;
            return Task.FromResult(result);
        }
    }
}
