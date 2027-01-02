using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Atoo.Kernel;

/// <summary>Ce qui sert à exploiter le service : sondes, limites, métriques.</summary>
public static class OperationsSetup
{
    /// <summary>Variable standard OpenTelemetry : l'adresse du collecteur de métriques.</summary>
    public const string OtlpEndpointKey = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>Meters publiés : les nôtres, et ceux qu'ASP.NET Core et .NET fournissent déjà.</summary>
    private static readonly string[] Meters =
    [
        ServiceMetrics.MeterName,
        "Microsoft.AspNetCore.Hosting",            // requêtes HTTP : nombre, durée, statut
        "Microsoft.AspNetCore.Server.Kestrel",     // connexions
        "Microsoft.AspNetCore.Http.Connections",   // connexions temps réel (SignalR)
        "Microsoft.AspNetCore.RateLimiting",       // requêtes refusées pour excès
        "System.Net.Http",                         // appels sortants (Keycloak, autres services)
    ];

    public static IServiceCollection AddOperations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHealthChecks()
            .AddCheck<ReadinessCheck>("database", tags: [ReadinessCheck.Tag], timeout: TimeSpan.FromSeconds(3));

        services.AddSingleton<ServiceMetrics>();
        services.AddRequestLimits(configuration);

        // L'export n'est activé que si un collecteur est désigné (Grafana,
        // SigNoz, Datadog… tous lisent OTLP). Sans lui, rien ne part du
        // serveur : le choix de l'outil de supervision reste ouvert.
        if (!string.IsNullOrWhiteSpace(configuration[OtlpEndpointKey]))
        {
            services.AddOpenTelemetry()
                .ConfigureResource(resource => resource.AddService(ServiceIdentity.TelemetryName))
                .WithMetrics(metrics => metrics.AddMeter(Meters).AddOtlpExporter());
        }
        return services;
    }

    public static IEndpointRouteBuilder MapHealthProbes(this IEndpointRouteBuilder routes)
    {
        // Vivant : le processus répond. Aucune dépendance vérifiée ici, sinon
        // une base lente ferait redémarrer un service en bonne santé.
        routes.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        // Prêt : la base répond. 503 sinon, et l'hébergeur retire le service du trafic.
        routes.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadinessCheck.Tag) })
            .AllowAnonymous();
        return routes;
    }
}
