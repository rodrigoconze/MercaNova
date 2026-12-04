using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MercaNova.Tests.Integration;

/// <summary>API en memoria apuntando a la base indicada. Sin LLM real: los tests no usan red externa.</summary>
public sealed class MercaNovaApiFactory(string connectionString, string? geminiApiKey = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        builder.UseSetting("Llm:Provider", "gemini");
        builder.UseSetting("Gemini:ApiKey", geminiApiKey ?? string.Empty);
    }
}
