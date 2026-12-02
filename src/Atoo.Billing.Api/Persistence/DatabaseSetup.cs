using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Persistence;

/// <summary>
/// Chaîne de connexion. Section <c>ConnectionStrings</c>, clé
/// <c>Billing</c> (variable d'environnement
/// <c>ConnectionStrings__Billing</c>).
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "ConnectionStrings";

    public string Billing { get; set; } = string.Empty;
}

public static class DatabaseSetup
{
    public static IServiceCollection AddBillingDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour le secret JWT : sans base configurée, le service refuse
        // de démarrer au lieu d'échouer au premier encaissement.
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Billing),
                $"{DatabaseOptions.SectionName}:Billing est absent.")
            .ValidateOnStart();

        services.AddDbContext<BillingDbContext>((provider, options) =>
            Configure(options, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.Billing));

        return services;
    }

    /// <summary>Réglages communs au service et à l'outil de migration.</summary>
    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();
}

/// <summary>
/// Utilisé uniquement par l'outil <c>dotnet ef</c> pour générer les
/// migrations. Il n'ouvre aucune connexion : générer une migration compare
/// le modèle C# au dernier instantané, sans toucher à une base.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<BillingDbContext>
{
    public BillingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BillingDbContext>();
        DatabaseSetup.Configure(options, "Host=localhost;Database=atoo_billing_design");
        return new BillingDbContext(options.Options);
    }
}
