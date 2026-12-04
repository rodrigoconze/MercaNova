using MercaNova.Api.Configuration;
using MercaNova.Api.Observability;

namespace MercaNova.Tests.Unit;

public class HealthReportTests
{
    [Theory]
    [InlineData(true, true, HealthReport.Ok)]
    [InlineData(true, false, HealthReport.Degraded)]
    [InlineData(false, true, HealthReport.Degraded)]
    [InlineData(false, false, HealthReport.Degraded)]
    public void ComputeStatus_DatabaseAndLlmCombinations_ReturnsExpectedStatus(
        bool database, bool llmConfigured, string expected)
    {
        var status = HealthReport.ComputeStatus(database, llmConfigured);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("test-key", true)]
    public void IsLlmConfigured_GeminiProvider_DependsOnApiKey(string? apiKey, bool expected)
    {
        var llm = new LlmOptions { Provider = LlmProviders.Gemini };
        var gemini = new GeminiOptions { ApiKey = apiKey };

        var configured = HealthReport.IsLlmConfigured(llm, gemini, new OllamaOptions());

        Assert.Equal(expected, configured);
    }

    [Theory]
    [InlineData("http://ollama:11434", true)]
    [InlineData("not a url", false)]
    public void IsLlmConfigured_OllamaProvider_DependsOnBaseUrlAndIgnoresGeminiKey(string baseUrl, bool expected)
    {
        var llm = new LlmOptions { Provider = LlmProviders.Ollama };
        var ollama = new OllamaOptions { BaseUrl = baseUrl };

        var configured = HealthReport.IsLlmConfigured(llm, new GeminiOptions(), ollama);

        Assert.Equal(expected, configured);
    }
}
