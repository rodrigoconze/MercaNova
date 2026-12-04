using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using MercaNova.Api.Importer;
using MercaNova.Api.Observability;
using MercaNova.Api.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Logs estructurados en JSON (D15).
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    options.UseUtcTimestamp = true;
});

// Configuración del LLM (D3): validada al arrancar para fallar temprano con un mensaje claro.
builder.Services.AddOptions<LlmOptions>()
    .Bind(builder.Configuration.GetSection(LlmOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection(GeminiOptions.SectionName));
builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection(OllamaOptions.SectionName));

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException(
        "Falta la cadena de conexión 'ConnectionStrings:Default' (variable ConnectionStrings__Default).");
builder.Services.AddPersistenceModule(connectionString);
builder.Services.AddImporterModule(builder.Configuration);
builder.Services.AddCatalogModule();

// Errores como application/problem+json (RFC 9457), con traceId.
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
});

var app = builder.Build();

// Migraciones + importación del dataset si la base está vacía (D18).
await app.InitializeDatabaseAsync();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapHealthEndpoints();

// Todas las rutas de negocio exigen X-Session-Id (D12); /api/health queda afuera.
var api = app.MapGroup("/api").RequireSession();
api.MapCatalogEndpoints();

app.Run();

/// <summary>Expuesto para WebApplicationFactory en los tests de integración.</summary>
public partial class Program;
