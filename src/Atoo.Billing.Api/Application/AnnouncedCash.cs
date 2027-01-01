using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>
/// Espèces annoncées dans l'application et pas encore reçues : elles suivent
/// ce qui reste dû. À appeler dès qu'une ligne fait baisser le compte, avant
/// l'enregistrement, pour que les deux changements partent ensemble.
/// </summary>
internal static class AnnouncedCash
{
    public static async Task FollowAsync(BillingDbContext db, Folio folio, DateTimeOffset now, CancellationToken ct)
    {
        var pending = await db.Settlements
            .SingleOrDefaultAsync(s => s.FolioId == folio.Id && s.Status == SettlementStatus.Pending, ct);
        pending?.FollowBalance(folio.BalanceDue, now);
    }
}
