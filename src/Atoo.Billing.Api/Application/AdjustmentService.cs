using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>
/// Les corrections du compte : la réception demande, un responsable décide,
/// et seule une correction approuvée devient une ligne du compte.
/// </summary>
public sealed class AdjustmentService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics)
{
    /// <summary>Garde-fou de taille de réponse : un hôtel n'a jamais autant de corrections en attente.</summary>
    public const int PendingListLimit = 200;

    public async Task<IReadOnlyList<AdjustmentView>> ListForStayAsync(Guid hotelId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var adjustments = await db.AdjustmentRequests.AsNoTracking()
            .Where(a => a.EstablishmentId == hotelId && a.ReservationReference == key)
            .OrderByDescending(a => a.RequestedAt)
            .ToListAsync(ct);
        return [.. adjustments.Select(AdjustmentView.Of)];
    }

    /// <summary>L'écran du responsable : ce qui attend sa décision, les plus anciennes d'abord.</summary>
    public async Task<IReadOnlyList<AdjustmentView>> ListPendingAsync(Guid hotelId, CancellationToken ct)
    {
        var adjustments = await db.AdjustmentRequests.AsNoTracking()
            .Where(a => a.EstablishmentId == hotelId && a.Status == AdjustmentStatus.Pending)
            .OrderBy(a => a.RequestedAt)
            .Take(PendingListLimit)
            .ToListAsync(ct);
        return [.. adjustments.Select(AdjustmentView.Of)];
    }

    public Task<AdjustmentView> RequestAsync(Guid hotelId, Guid employeeId, string reference, AdjustmentBody body, CancellationToken ct)
    {
        BillingRules.SignedAmount(body.Amount);
        BillingRules.Required(body.Reason, BillingRules.ReasonMaxLength, RuleCode.ReasonRequired, "Motif de la correction");

        return ConflictRetry.RunAsync(db, async () =>
        {
            var loaded = await folios.LoadAsync(reference, Requester.Hotel(hotelId), requireCurrentStay: false, ct);
            var adjustment = AdjustmentRequest.Create(loaded.Folio, body.Amount, body.Reason, employeeId, clock.GetUtcNow());
            db.AdjustmentRequests.Add(adjustment);
            await db.SaveChangesAsync(ct);
            return AdjustmentView.Of(adjustment);
        });
    }

    /// <summary>
    /// Approuver (la correction devient une ligne du compte) ou refuser. Les
    /// deux écritures partent ensemble ou pas du tout : jamais une correction
    /// « approuvée » sans sa ligne, ni l'inverse.
    /// </summary>
    public Task<AdjustmentView> DecideAsync(Guid hotelId, Guid reviewerId, Guid adjustmentId, DecisionBody body, CancellationToken ct)
    {
        var approved = body.Approved ?? throw new RuleException(RuleCode.InvalidRequest, "approved requis (true ou false).");

        return ConflictRetry.RunAsync(db, async () =>
        {
            var adjustment = await db.AdjustmentRequests
                .SingleOrDefaultAsync(a => a.Id == adjustmentId && a.EstablishmentId == hotelId, ct)
                ?? throw new RuleException(RuleCode.AdjustmentNotFound, "Correction introuvable.");

            var now = clock.GetUtcNow();
            if (!approved)
            {
                adjustment.Reject(reviewerId, body.Note, now);
                await db.SaveChangesAsync(ct);
                return AdjustmentView.Of(adjustment);
            }

            var folio = await db.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == adjustment.FolioId, ct);
            adjustment.Approve(reviewerId, body.Note, now);
            var entry = folio.ApplyAdjustment(adjustment, now);
            await db.SaveChangesAsync(ct);
            metrics.EntryRecorded(entry.Kind);
            return AdjustmentView.Of(adjustment);
        });
    }
}
