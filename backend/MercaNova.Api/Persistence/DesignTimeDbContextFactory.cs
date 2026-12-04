using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pgvector.EntityFrameworkCore;

namespace MercaNova.Api.Persistence;

/// <summary>
/// Solo para `dotnet ef migrations add/script`: esos comandos no se conectan a la base, así que alcanza
/// con una cadena ficticia. Para `dotnet ef database update` se usa ConnectionStrings__Default si existe.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<MercaNovaDbContext>
{
    public MercaNovaDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Database=mercanova_design;Username=design;Password=design";
        var options = new DbContextOptionsBuilder<MercaNovaDbContext>()
            .UseNpgsql(connectionString, options => options.UseVector())
            .Options;
        return new MercaNovaDbContext(options);
    }
}
