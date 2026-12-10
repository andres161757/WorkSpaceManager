using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.MsSql;

namespace WorkSpaceManager.BookingService.IntegrationTests;

/// <summary>
/// Levanta el servicio real (Program.cs) contra un SQL Server efímero en Docker (Testcontainers).
/// Cada ejecución del job de integración tiene su propia base de datos aislada.
/// </summary>
public sealed class BookingApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder().Build();

    public string ConnectionString => _sql.GetConnectionString();

    public Task InitializeAsync() => _sql.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _sql.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = ConnectionString,
                ["Keycloak:Authority"] = "http://keycloak.invalid",
                ["Keycloak:Realm"] = "test",
                ["Keycloak:Audience"] = "workspace-manager-api",
            }));
    }
}

[CollectionDefinition(nameof(BookingApiCollection))]
public sealed class BookingApiCollection : ICollectionFixture<BookingApiFactory>;
