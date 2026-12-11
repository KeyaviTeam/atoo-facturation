using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>Une ligne inscrite (ou retrouvée, si c'était une répétition) et le compte qui la porte.</summary>
/// <param name="Created">Faux : la même opération avait déjà été inscrite, rien n'est ajouté.</param>
public sealed record RecordedEntry(FolioEntry Entry, Folio Folio, bool Created);

/// <summary>
/// Les lignes du compte demandées en HTTP : lecture, et services livrés
/// (rapportés par Services du séjour).
/// </summary>
/// <remarks>
/// <para>
/// Paiements (en ligne ou au comptoir), remboursements et étapes du séjour
/// arrivent par messages RabbitMQ : voir <see cref="StayEventsService"/>.
/// </para>
/// <b>Rien ne compte deux fois.</b> Chaque mouvement porte une origine unique
/// (ici, l'identifiant du service livré chez Services du séjour). La même
/// origine envoyée de nouveau renvoie la ligne existante ; envoyée
/// avec un autre montant, elle est refusée (<c>IDEMPOTENCY_CONFLICT</c>).
/// </remarks>
public sealed class FolioService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics)
{
    public async Task<FolioView> GetAsync(string reference, Requester requester, CancellationToken ct)
    {
        var folio = await ConflictRetry.RunAsync(db, () => folios.LoadAsync(reference, requester, ct));
        // Les espèces annoncées se montrent avec le compte (« en attente de l'hôtel »), sans y compter.
        var pendingCash = await db.Settlements.AsNoTracking()
            .Where(s => s.FolioId == folio.Id && s.Status == SettlementStatus.Pending)
            .Select(s => new PendingCashView(s.Id, s.Amount, s.CreatedAt))
            .SingleOrDefaultAsync(ct);
        return FolioView.Of(folio, forHotel: requester.HotelId is not null, pendingCash);
    }

    public Task<BalanceView> GetBalanceAsync(string reference, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () => BalanceView.Of(await folios.LoadAsync(reference, Requester.Service, ct)));

    /// <summary>Service livré, rapporté par le service Services du séjour.</summary>
    public Task<RecordedEntry> AddChargeAsync(string reference, ChargeBody body, CancellationToken ct)
    {
        var sourceId = RequiredId(body.SourceId, "sourceId");
        var amount = BillingRules.PositiveAmount(body.Amount);
        BillingRules.Required(body.Description, BillingRules.DescriptionMaxLength, RuleCode.InvalidRequest, "Libellé");

        return RecordOnceAsync(reference, Requester.Service, Folio.ServiceSource(sourceId), EntryKind.Service, amount,
            folio => folio.AddServiceCharge(sourceId, body.Description, body.Amount, clock.GetUtcNow()), ct);
    }

    /// <summary>
    /// Inscrit une ligne une seule fois. Si deux envois identiques arrivent
    /// au même instant, l'index unique de la base refuse le second, qui est
    /// rejoué et trouve alors la ligne du premier.
    /// </summary>
    private Task<RecordedEntry> RecordOnceAsync(
        string reference, Requester requester, string sourceKey, EntryKind kind, long signedAmount,
        Func<Folio, FolioEntry> record, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var folio = await folios.LoadAsync(reference, requester, ct);

            var existing = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.SourceKey == sourceKey, ct);
            if (existing is not null)
            {
                return existing.IsSameOperation(folio.Id, kind, signedAmount)
                    ? new RecordedEntry(existing, folio, Created: false)
                    : throw new RuleException(RuleCode.IdempotencyConflict,
                        "Cette opération a déjà été enregistrée avec d'autres valeurs : utilisez un nouvel identifiant.");
            }

            var entry = record(folio);
            await db.SaveChangesAsync(ct);
            metrics.EntryRecorded(entry.Kind);
            return new RecordedEntry(entry, folio, Created: true);
        });

    private static Guid RequiredId(Guid? id, string field) =>
        id is { } value && value != Guid.Empty
            ? value
            : throw new RuleException(RuleCode.InvalidRequest, $"{field} requis (UUID).");
}
