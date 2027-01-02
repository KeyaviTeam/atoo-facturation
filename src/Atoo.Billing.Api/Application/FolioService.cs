using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Application;

/// <summary>Une ligne inscrite (ou retrouvée, si c'était une répétition) et le compte qui la porte.</summary>
/// <param name="Created">Faux : la même opération avait déjà été inscrite, rien n'est ajouté.</param>
public sealed record RecordedEntry(FolioEntry Entry, Folio Folio, bool Created);

/// <summary>
/// Les lignes du compte demandées en HTTP : lecture, services livrés
/// (rapportés par Services du séjour), et leur encaissement à la réception.
/// </summary>
/// <remarks>
/// <para>
/// Paiements du séjour (en ligne ou au comptoir), remboursements et étapes du
/// séjour arrivent par messages RabbitMQ : voir <see cref="StayEventsService"/>.
/// </para>
/// <b>Rien ne compte deux fois.</b> Chaque mouvement porte une origine unique
/// (l'identifiant du service livré, ou celui de l'encaissement). La même
/// origine envoyée de nouveau renvoie la ligne existante ; envoyée
/// avec un autre montant, elle est refusée (<c>IDEMPOTENCY_CONFLICT</c>).
/// </remarks>
public sealed class FolioService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics,
    IOptions<SettlementOptions> settlements)
{
    public async Task<FolioView> GetAsync(string reference, Requester requester, CancellationToken ct)
    {
        var folio = await ConflictRetry.RunAsync(db, orDuplicate: true, attempt: () => folios.LoadAsync(reference, requester, ct));
        // Les espèces annoncées se montrent avec le compte (« en attente de l'hôtel »), sans y compter.
        var pendingCash = await db.Settlements.AsNoTracking()
            .Where(s => s.FolioId == folio.Id && s.Status == SettlementStatus.Pending)
            .Select(s => new PendingCashView(s.Id, s.Amount, s.CreatedAt))
            .SingleOrDefaultAsync(ct);
        return FolioView.Of(folio, forHotel: requester.HotelId is not null, settlements.Value.SimulatedOnlinePayments, pendingCash);
    }

    public Task<BalanceView> GetBalanceAsync(string reference, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () => BalanceView.Of(await folios.LoadAsync(reference, Requester.Service, ct)));

    /// <summary>Service livré, rapporté par le service Services du séjour.</summary>
    public Task<RecordedEntry> AddChargeAsync(string reference, ChargeBody body, CancellationToken ct)
    {
        var sourceId = RequiredId(body.SourceId, "sourceId");
        var amount = BillingRules.PositiveAmount(body.Amount);
        BillingRules.Required(body.Description, BillingRules.DescriptionMaxLength, RuleCode.InvalidRequest, "Libellé");

        return RecordOnceAsync(reference, Requester.Service, Folio.ServiceSource(sourceId), EntryKind.Service, amount,
            folio => folio.AddServiceCharge(sourceId, body.Description, body.Amount, clock.GetUtcNow()), ct);
    }

    /// <summary>Garde-fou de taille de réponse.</summary>
    public const int ServicesListLimit = 200;

    /// <summary>Un séjour terminé et réglé reste visible le temps de sa journée, quelle que soit l'heure du départ.</summary>
    private static readonly TimeSpan SettledKept = TimeSpan.FromDays(1);

    /// <summary>Un départ sans payer les services reste à encaisser pendant ce délai.</summary>
    private static readonly TimeSpan UnpaidKept = TimeSpan.FromDays(30);

    /// <summary>
    /// Les services des séjours de l'hôtel : ce qui a été livré, ce qui a été
    /// payé, ce qui reste. Séjours en cours, et départs récents.
    /// </summary>
    public async Task<IReadOnlyList<StayServicesView>> ListServicesAsync(Guid hotelId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var settledSince = now - SettledKept;
        var unpaidSince = now - UnpaidKept;
        var stays = await db.Folios.AsNoTracking().Include(f => f.Entries)
            .Where(f => f.EstablishmentId == hotelId && f.StayStatus != StayStatus.Cancelled)
            .Where(f => f.Entries.Any(e => e.Amount > 0 && (e.Kind == EntryKind.Service || e.Kind == EntryKind.Adjustment)))
            .Where(f => f.CheckedOutAt == null || f.CheckedOutAt >= settledSince
                || (f.CheckedOutAt >= unpaidSince && f.Entries.Sum(e => e.Amount) > 0))
            .OrderByDescending(f => f.StayTo)
            .Take(ServicesListLimit)
            .ToListAsync(ct);
        return [.. stays.Select(StayServicesView.Of)];
    }

    /// <summary>
    /// La réception encaisse des services. Le prix du séjour n'est jamais
    /// encaissé ici : voir <see cref="Folio.RecordServicePayment"/>.
    /// </summary>
    public async Task<RecordedEntry> PayServicesAsync(
        Guid hotelId, Guid employeeId, string reference, ServicePaymentBody body, CancellationToken ct)
    {
        var paymentId = RequiredId(body.PaymentId, "paymentId");
        var amount = BillingRules.PositiveAmount(body.Amount);
        var method = BillingRules.CounterMethodOf(body.Method)
            ?? throw new RuleException(RuleCode.InvalidRequest, "method doit valoir CASH, CARD, MOBILE_MONEY ou BANK_TRANSFER.");
        var receipt = BillingRules.NeedsReference(method)
            ? BillingRules.Required(body.ExternalReference, BillingRules.ExternalReferenceMaxLength, RuleCode.InvalidRequest, "Référence")
            : BillingRules.Optional(body.ExternalReference, BillingRules.ExternalReferenceMaxLength, "Référence");

        return await RecordOnceAsync(reference, Requester.Hotel(hotelId), Folio.CounterSource(paymentId), EntryKind.Payment, -amount,
            folio => folio.RecordServicePayment(paymentId, amount, method, receipt, employeeId, clock.GetUtcNow()), ct);
    }

    /// <summary>
    /// Inscrit une ligne une seule fois. Si deux envois identiques arrivent
    /// au même instant, l'index unique de la base refuse le second, qui est
    /// rejoué et trouve alors la ligne du premier.
    /// </summary>
    private Task<RecordedEntry> RecordOnceAsync(
        string reference, Requester requester, string sourceKey, EntryKind kind, long signedAmount,
        Func<Folio, FolioEntry> record, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () =>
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
            await AnnouncedCash.FollowAsync(db, folio, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            metrics.EntryRecorded(entry.Kind);
            return new RecordedEntry(entry, folio, Created: true);
        });

    private static Guid RequiredId(Guid? id, string field) =>
        id is { } value && value != Guid.Empty
            ? value
            : throw new RuleException(RuleCode.InvalidRequest, $"{field} requis (UUID).");
}
