using Atoo.Billing.Api.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atoo.Billing.Api.Operations;

/// <summary>
/// « Prêt à servir ? » : la base répond. Sans elle, aucun compte ni aucune facture ne
/// peut aboutir ; mieux vaut que l'hébergeur arrête d'envoyer du trafic que
/// de laisser chaque requête échouer.
/// </summary>
/// <remarks>
/// Volontairement limité à la base. Le service Réservation n'en
/// fait pas partie : s'il tombe, ce service reste utile (lister et
/// encaisser sur un compte déjà ouvert) et le dit par un code clair
/// (<c>RESERVATION_SERVICE_UNAVAILABLE</c>). Le retirer du trafic pour une
/// panne qui n'est pas la sienne aggraverait la situation.
/// </remarks>
public sealed class ReadinessCheck(BillingDbContext db) : IHealthCheck
{
    public const string Tag = "ready";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            // Aucun détail dans la réponse : la sonde est publique.
            : HealthCheckResult.Unhealthy();
}
