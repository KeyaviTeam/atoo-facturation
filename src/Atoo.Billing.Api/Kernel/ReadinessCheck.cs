using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atoo.Kernel;

/// <summary>
/// « Prêt à servir ? » : la base répond. Sans elle, rien ne peut
/// aboutir ; mieux vaut que l'hébergeur arrête d'envoyer du trafic que
/// de laisser chaque requête échouer.
/// </summary>
/// <remarks>
/// Volontairement limité à la base. RabbitMQ (et LiveKit pour les appels)
/// n'en font pas partie : s'ils tombent, les messages attendent dans leurs
/// files et le service reste utile ; il se reconnecte seul. Le retirer du
/// trafic pour une panne qui n'est pas la sienne aggraverait la situation.
/// </remarks>
public sealed class ReadinessCheck(ServiceDbContext db) : IHealthCheck
{
    public const string Tag = "ready";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            // Aucun détail dans la réponse : la sonde est publique.
            : HealthCheckResult.Unhealthy();
}
