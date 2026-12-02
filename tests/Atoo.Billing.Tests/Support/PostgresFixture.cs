using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Un vrai PostgreSQL 17 (même version que la production), démarré dans
/// Docker pour la durée des tests puis détruit. Les migrations y sont
/// appliquées exactement comme en production.
/// </summary>
/// <remarks>
/// Pourquoi pas une base en mémoire ? Les garanties testées ici (index
/// uniques partiels, colonne <c>xmin</c>, fuseaux horaires) n'existent que
/// dans PostgreSQL. Une base simulée les ferait passer à tort.
/// </remarks>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var context = NewContext();
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>
    /// Un contexte neuf, sans rien en mémoire : comme une nouvelle requête
    /// HTTP. Deux contextes simulent deux requêtes simultanées.
    /// </summary>
    public BillingDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<BillingDbContext>();
        DatabaseSetup.Configure(options, ConnectionString);
        return new BillingDbContext(options.Options);
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresTestGroup : ICollectionFixture<PostgresFixture>
{
    public const string Name = "PostgreSQL";
}
