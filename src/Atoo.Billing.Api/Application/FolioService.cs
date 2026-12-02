using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>Une ligne inscrite (ou retrouvée, si c'était une répétition) et le compte qui la porte.</summary>
/// <param name="Created">Faux : la même opération avait déjà été inscrite, rien n'est ajouté.</param>
public sealed record RecordedEntry(FolioEntry Entry, LoadedFolio Loaded, bool Created);

/// <summary>
/// Les lignes du compte : lecture, encaissements à la réception, et ce que
/// rapportent les autres services (paiements, remboursements, services livrés).
/// </summary>
/// <remarks>
/// <b>Rien ne compte deux fois.</b> Chaque mouvement porte une origine unique
/// (identifiant du paiement, du service, ou clé d'idempotence de la caisse).
/// La même origine envoyée de nouveau renvoie la ligne existante ; envoyée
/// avec un autre montant, elle est refusée (<c>IDEMPOTENCY_CONFLICT</c>).
/// </remarks>
public sealed class FolioService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics)
{
    public async Task<FolioView> GetAsync(string reference, Requester requester, CancellationToken ct) =>
        FolioView.Of(await ConflictRetry.RunAsync(db, () => folios.LoadAsync(reference, requester, requireCurrentStay: false, ct)),
            forHotel: requester.HotelId is not null);

    public Task<BalanceView> GetBalanceAsync(string reference, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () => BalanceView.Of(await folios.LoadAsync(reference, Requester.Service, requireCurrentStay: false, ct)));

    /// <summary>Encaissement à la réception, par un employé de l'hôtel du séjour.</summary>
    public Task<RecordedEntry> RecordCounterPaymentAsync(
        Guid hotelId, Guid employeeId, string reference, Guid idempotencyKey, CounterPaymentBody body, CancellationToken ct)
    {
        // Saisie vérifiée AVANT d'interroger Réservation : une requête mal
        // formée ne coûte pas un appel réseau.
        var amount = -BillingRules.PositiveAmount(body.Amount);
        BillingRules.ParseCounterMethod(body.Method);

        return RecordOnceAsync(reference, Requester.Hotel(hotelId), Folio.CounterSource(idempotencyKey), EntryKind.Payment, amount,
            folio => folio.RecordCounterPayment(idempotencyKey, body.Method, body.Amount, body.Reference, employeeId, clock.GetUtcNow()), ct);
    }

    /// <summary>Paiement en ligne reçu, rapporté par le service Paiement.</summary>
    public Task<RecordedEntry> RecordOnlinePaymentAsync(string reference, OnlinePaymentBody body, CancellationToken ct)
    {
        var paymentId = RequiredId(body.PaymentId, "paymentId");
        var amount = -BillingRules.PositiveAmount(body.Amount);
        BillingRules.ParseProvider(body.Provider);

        return RecordOnceAsync(reference, Requester.Service, Folio.PaymentSource(paymentId), EntryKind.Payment, amount,
            folio => folio.RecordOnlinePayment(paymentId, body.Provider, body.Amount, clock.GetUtcNow()), ct);
    }

    /// <summary>Remboursement effectué, rapporté par le service Paiement.</summary>
    public Task<RecordedEntry> RecordRefundAsync(string reference, RefundBody body, CancellationToken ct)
    {
        var refundId = RequiredId(body.RefundId, "refundId");
        var amount = BillingRules.PositiveAmount(body.Amount);
        BillingRules.ParseProvider(body.Provider);

        return RecordOnceAsync(reference, Requester.Service, Folio.RefundSource(refundId), EntryKind.Refund, amount,
            folio => folio.RecordRefund(refundId, body.Provider, body.Amount, clock.GetUtcNow()), ct);
    }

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
            var loaded = await folios.LoadAsync(reference, requester, requireCurrentStay: false, ct);

            var existing = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.SourceKey == sourceKey, ct);
            if (existing is not null)
            {
                return existing.IsSameOperation(loaded.Folio.Id, kind, signedAmount)
                    ? new RecordedEntry(existing, loaded, Created: false)
                    : throw new RuleException(RuleCode.IdempotencyConflict,
                        "Cette opération a déjà été enregistrée avec d'autres valeurs : utilisez un nouvel identifiant.");
            }

            var entry = record(loaded.Folio);
            await db.SaveChangesAsync(ct);
            metrics.EntryRecorded(entry.Kind);
            return new RecordedEntry(entry, loaded, Created: true);
        });

    private static Guid RequiredId(Guid? id, string field) =>
        id is { } value && value != Guid.Empty
            ? value
            : throw new RuleException(RuleCode.InvalidRequest, $"{field} requis (UUID).");
}
