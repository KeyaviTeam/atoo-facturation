using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Application;

/// <summary>Réglages du règlement depuis l'application (section <c>Billing</c>).</summary>
public sealed class SettlementOptions
{
    public const string SectionName = "Billing";

    /// <summary>
    /// Vrai : « Wave » règle la note tout de suite, sans argent réel, et la
    /// ligne s'appelle « Paiement en ligne (MOCK) ». À n'activer QUE sur le
    /// serveur de dev, en attendant un agrégateur de paiement. Faux par défaut.
    /// </summary>
    public bool SimulatedOnlinePayments { get; set; }
}

/// <summary>
/// « Régler » depuis l'application : le voyageur paie ses services en ligne
/// (simulé pour l'instant) une fois le séjour payé, ou annonce des espèces que la réception
/// confirme dans Business (Finances › Encaissements).
/// </summary>
/// <remarks>
/// <para>
/// Ces règlements ne passent pas par le service Paiement : sans agrégateur,
/// il n'y a pas d'argent en ligne à suivre, et des espèces confirmées par
/// l'hôtel sont un fait que seul ce compte a besoin de connaître. Quand un
/// agrégateur sera branché, le paiement en ligne arrivera par
/// <c>payment.succeeded</c> comme les autres.
/// </para>
/// <para>
/// <b>Rien ne compte deux fois.</b> La ligne de paiement porte l'origine
/// unique <c>settlement:{id}</c>, et un règlement ne peut être confirmé
/// qu'une fois (état + version de la ligne).
/// </para>
/// </remarks>
public sealed class SettlementService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics,
    IOptions<SettlementOptions> options)
{
    /// <summary>Garde-fou de taille de réponse.</summary>
    public const int PendingListLimit = 200;

    /// <summary>Le voyageur règle sa note. Renvoie son compte à jour (avec l'annonce en attente, s'il y en a une).</summary>
    public Task<FolioView> RequestAsync(Guid guestId, string reference, SettlementBody body, CancellationToken ct)
    {
        var method = MethodOf(body.Method);
        if (method == SettlementMethod.Wave && !options.Value.SimulatedOnlinePayments)
        {
            throw new RuleException(RuleCode.PaymentMethodUnavailable, "Le paiement en ligne n'est pas encore disponible.");
        }

        return ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () =>
        {
            var folio = await folios.LoadAsync(reference, Requester.Guest(guestId), ct);
            var pending = await db.Settlements
                .SingleOrDefaultAsync(s => s.FolioId == folio.Id && s.Status == SettlementStatus.Pending, ct);
            var now = clock.GetUtcNow();

            if (method == SettlementMethod.Cash)
            {
                // Déjà annoncées : même réponse, aucune seconde annonce.
                if (pending is null)
                {
                    pending = Settlement.Request(folio, guestId, SettlementMethod.Cash, now);
                    db.Settlements.Add(pending);
                    await db.SaveChangesAsync(ct);
                }
                return FolioView.Of(folio, forHotel: false, options.Value.SimulatedOnlinePayments, PendingCashView.Of(pending));
            }

            // En ligne (simulé) : réglé tout de suite ; une annonce d'espèces devient sans objet.
            var settlement = Settlement.Request(folio, guestId, SettlementMethod.Wave, now);
            // Le séjour d'abord, par le service Paiement : inscrit ici seulement,
            // Hébergement ne saurait pas qu'il est payé et refuserait le départ.
            if (folio.StayShareDue > 0)
            {
                throw new RuleException(RuleCode.StayNotPaid, "Payez d'abord le solde de votre séjour : les services se règlent ensuite.");
            }
            pending?.Withdraw(now);
            db.Settlements.Add(settlement);
            var entry = folio.RecordSettlement(settlement, recordedBy: null, now);
            await db.SaveChangesAsync(ct);
            metrics.EntryRecorded(entry.Kind);
            return FolioView.Of(folio, forHotel: false, options.Value.SimulatedOnlinePayments);
        });
    }

    /// <summary>Les espèces annoncées à l'hôtel, les plus anciennes d'abord.</summary>
    public async Task<IReadOnlyList<SettlementView>> ListPendingAsync(Guid hotelId, CancellationToken ct)
    {
        var pending = await db.Settlements.AsNoTracking()
            .Where(s => s.EstablishmentId == hotelId && s.Status == SettlementStatus.Pending)
            .OrderBy(s => s.CreatedAt)
            .Take(PendingListLimit)
            .ToListAsync(ct);
        var folioIds = pending.Select(s => s.FolioId).ToList();
        var accounts = await db.Folios.AsNoTracking().Include(f => f.Entries)
            .Where(f => folioIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, ct);
        return [.. pending.Select(s => SettlementView.Of(s, accounts[s.FolioId]))];
    }

    /// <summary>
    /// La réception confirme (l'argent devient une ligne du compte) ou dit ne
    /// rien avoir reçu. Les deux écritures partent ensemble ou pas du tout.
    /// </summary>
    /// <remarks>
    /// Le prix du séjour s'encaisse par le service Paiement, comme toute somme
    /// reçue au comptoir : sinon Hébergement ne saurait pas qu'il est payé, le
    /// réclamerait encore et refuserait le départ. Seul le reste (les services)
    /// est inscrit ici, pour qu'aucune somme ne compte deux fois.
    /// </remarks>
    public Task<SettlementView> DecideAsync(Guid hotelId, Guid employeeId, Guid settlementId, SettlementDecisionBody body, CancellationToken ct)
    {
        var received = body.Received ?? throw new RuleException(RuleCode.InvalidRequest, "received requis (true ou false).");
        var atCounter = received ? body.CounterAmount ?? 0 : 0;

        return ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () =>
        {
            // Filtré par hôtel : le règlement d'un autre hôtel est « introuvable ».
            var settlement = await db.Settlements
                .SingleOrDefaultAsync(s => s.Id == settlementId && s.EstablishmentId == hotelId, ct)
                ?? throw new RuleException(RuleCode.SettlementNotFound, "Règlement introuvable.");
            var folio = await db.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == settlement.FolioId, ct);
            var now = clock.GetUtcNow();

            if (!received)
            {
                settlement.MarkNotReceived(employeeId, now);
                await db.SaveChangesAsync(ct);
                return SettlementView.Of(settlement, folio);
            }

            if (atCounter < 0 || atCounter > settlement.Amount)
            {
                throw new RuleException(RuleCode.InvalidAmount, "counterAmount doit être compris entre 0 et le montant annoncé.");
            }

            settlement.MarkReceived(employeeId, now);
            var entry = atCounter < settlement.Amount
                ? folio.RecordSettlement(settlement, employeeId, now, atCounter)
                : null;
            await db.SaveChangesAsync(ct);
            if (entry is not null)
            {
                metrics.EntryRecorded(entry.Kind);
            }
            return SettlementView.Of(settlement, folio);
        });
    }

    private static SettlementMethod MethodOf(string? method) => method?.Trim().ToUpperInvariant() switch
    {
        "WAVE" => SettlementMethod.Wave,
        "CASH" => SettlementMethod.Cash,
        _ => throw new RuleException(RuleCode.InvalidRequest, "method doit valoir WAVE ou CASH."),
    };
}
