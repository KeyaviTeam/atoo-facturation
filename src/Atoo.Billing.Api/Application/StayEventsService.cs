using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Messaging;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>
/// Ce que les autres services annoncent, porté au compte du séjour :
/// confirmation, arrivée, prolongation, départ, annulation, paiements et remboursements.
/// </summary>
/// <remarks>
/// <para>
/// Chaque méthode est appelée une seule fois par message (voir
/// <c>MessageProcessor</c>, qui écarte les doublons), dans une transaction.
/// Elles restent quand même sûres si le même FAIT arrive dans deux messages
/// différents : chaque ligne a une origine unique (identifiant du paiement…).
/// </para>
/// <para>
/// <b>Une réservation à la fois.</b> Paiements et confirmations arrivent par
/// deux files différentes, donc en parallèle. Sans précaution, un paiement
/// pourrait voir « pas de compte », pendant que la confirmation ouvre le
/// compte et vide la salle d'attente ; le paiement s'y rangerait ensuite et
/// n'en sortirait jamais. Les deux prennent donc le même verrou PostgreSQL,
/// propre à la réservation et libéré à la fin de la transaction.
/// </para>
/// <para>
/// Une incohérence (le même paiement annoncé avec deux montants, une
/// réservation qui change d'hôtel) n'est jamais « arrangée » : le message
/// part en file d'erreur et l'équipe regarde.
/// </para>
/// </remarks>
public sealed partial class StayEventsService(
    BillingDbContext db,
    TimeProvider clock,
    BillingMetrics metrics,
    ILogger<StayEventsService> logger)
{
    /// <summary>Ouvre le compte, et y porte l'argent arrivé avant la confirmation.</summary>
    public async Task ConfirmAsync(ConfirmedStay stay, CancellationToken ct)
    {
        await LockReservationAsync(stay.ReservationId, ct);
        var existing = await db.Folios.AsNoTracking().SingleOrDefaultAsync(f => f.ReservationId == stay.ReservationId, ct);
        if (existing is not null)
        {
            // Une seconde confirmation (autre message pour le même fait) : rien
            // à faire, sauf si elle contredit la première.
            if (existing.EstablishmentId != stay.EstablishmentId || existing.GuestId != stay.GuestId)
            {
                LogOwnerChanged(logger, stay.ReservationId);
                throw new InvalidMessageException("Confirmation qui contredit le compte déjà ouvert (hôtel ou voyageur).");
            }
            return;
        }

        var now = clock.GetUtcNow();
        var folio = Folio.Open(stay, now);
        db.Folios.Add(folio);
        metrics.EntryRecorded(EntryKind.Stay);

        var waiting = await db.EarlyMovements.Where(m => m.ReservationId == stay.ReservationId).OrderBy(m => m.ReceivedAt).ToListAsync(ct);
        foreach (var movement in waiting)
        {
            if (!string.Equals(StayReference.Key(movement.Reference), folio.ReservationReference, StringComparison.Ordinal))
            {
                // Paiement annoncé avec une autre référence : on n'ouvre pas
                // moins le compte pour autant, mais ce mouvement reste en
                // attente, signalé, jusqu'à ce que l'équipe tranche.
                LogEarlyMovementMismatch(logger, movement.SourceKey);
                continue;
            }
            metrics.EntryRecorded(movement.ApplyTo(folio, now).Kind);
            db.EarlyMovements.Remove(movement);
        }

        // Annulée avant que sa confirmation n'arrive : le compte s'ouvre déjà annulé.
        var cancelled = await db.EarlyCancellations.SingleOrDefaultAsync(c => c.ReservationId == stay.ReservationId, ct);
        if (cancelled is not null)
        {
            if (cancelled.EstablishmentId != stay.EstablishmentId)
            {
                LogOwnerChanged(logger, stay.ReservationId);
                throw new InvalidMessageException("Hôtel différent de celui de l'annulation déjà reçue.");
            }
            folio.Cancel(cancelled.ToFact(), now);
            db.EarlyCancellations.Remove(cancelled);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Annulation : portée au compte. Sans compte et sans argent (le voyageur
    /// a renoncé avant la confirmation), elle est seulement notée.
    /// </summary>
    public async Task CancelAsync(Guid hotelId, CancelledStay cancellation, CancellationToken ct)
    {
        await LockReservationAsync(cancellation.ReservationId, ct);
        if (await IsCancelledBeforeOpeningAsync(cancellation, ct))
        {
            var known = await db.EarlyCancellations.AsNoTracking().SingleOrDefaultAsync(c => c.ReservationId == cancellation.ReservationId, ct);
            if (known is null)
            {
                db.EarlyCancellations.Add(EarlyCancellation.Of(hotelId, cancellation));
                await db.SaveChangesAsync(ct);
            }
            else if (known.EstablishmentId != hotelId)
            {
                LogOwnerChanged(logger, cancellation.ReservationId);
                throw new InvalidMessageException("Hôtel différent de celui de l'annulation déjà reçue.");
            }
            return;
        }

        var folio = await FolioOfAsync(cancellation.ReservationId, hotelId, ct);
        try
        {
            folio.Cancel(cancellation, clock.GetUtcNow());
        }
        catch (RuleException closed) when (closed.Code == RuleCode.FolioClosed)
        {
            // Annulée APRÈS sa facture : à régler à la main (avoir), jamais en silence.
            LogCancelledAfterInvoice(logger, cancellation.ReservationId);
            throw new InvalidMessageException("Annulation d'un séjour déjà facturé : un avoir est nécessaire.");
        }
        await UpdateAnnouncedCashAsync(folio, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task CheckInAsync(Guid hotelId, Guid reservationId, DateTimeOffset at, CancellationToken ct)
    {
        (await FolioOfAsync(reservationId, hotelId, ct)).CheckIn(at);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Séjour prolongé : les nuits de plus au compte, le départ avancé. Un
    /// renvoi, un message ancien ou un départ tardif ne changent rien.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Compte déjà facturé.</b> Une facture émise ne change pas en silence.
    /// Avec un supplément, le message part en file d'erreur, comme une
    /// annulation après facture : rien n'est noté comme traité, donc une fois
    /// l'avoir émis (le compte se rouvre), l'équipe le renvoie et il passe.
    /// Sans supplément (dates seules), il est simplement signalé et laissé.
    /// </para>
    /// <para>
    /// <b>Séjour annulé.</b> Hébergement ne prolonge qu'un séjour en cours ;
    /// si cela arrive quand même, c'est signalé et laissé, sans rien inscrire.
    /// </para>
    /// </remarks>
    public async Task ExtendAsync(ExtendedStay extension, CancellationToken ct)
    {
        // Même verrou que l'argent : une ligne d'argent s'ajoute au compte.
        await LockReservationAsync(extension.ReservationId, ct);
        var folio = await FolioOfAsync(extension.ReservationId, extension.EstablishmentId, ct);
        if (!string.Equals(folio.ReservationReference, StayReference.Key(extension.Reference), StringComparison.Ordinal))
        {
            throw new InvalidMessageException("La référence ne correspond pas à celle de la réservation.");
        }

        var charge = folio.ExtensionCharge(extension);
        try
        {
            if (!folio.Extend(extension, clock.GetUtcNow()))
            {
                return;
            }
        }
        catch (RuleException closed) when (closed.Code == RuleCode.FolioClosed)
        {
            if (charge > 0)
            {
                LogExtendedAfterInvoice(logger, extension.ReservationId, charge);
                throw new InvalidMessageException("Prolongation d'un séjour déjà facturé : un avoir est nécessaire avant d'ajouter les nuits.");
            }
            LogExtensionDatesIgnored(logger, extension.ReservationId);
            return;
        }
        catch (RuleException cancelled) when (cancelled.Code == RuleCode.StayCancelled)
        {
            LogExtensionOfCancelledStay(logger, extension.ReservationId);
            return;
        }

        await db.SaveChangesAsync(ct);
        if (charge > 0)
        {
            metrics.EntryRecorded(EntryKind.Stay);
        }
    }

    public async Task CheckOutAsync(Guid hotelId, Guid reservationId, DateTimeOffset at, CancellationToken ct)
    {
        (await FolioOfAsync(reservationId, hotelId, ct)).CheckOut(at);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Paiement reçu : au compte s'il est ouvert, sinon en attente de la confirmation.</summary>
    public Task RecordPaymentAsync(ReceivedPayment payment, CancellationToken ct) =>
        RecordMoneyAsync(payment.ReservationId, payment.Reference, Folio.PaymentSource(payment.PaymentId), EntryKind.Payment, -payment.Amount,
            folio => folio.RecordPayment(payment, clock.GetUtcNow()),
            () => EarlyMovement.Of(payment, clock.GetUtcNow()), ct);

    /// <summary>Remboursement effectué : même chemin qu'un paiement.</summary>
    public Task RecordRefundAsync(SentRefund refund, CancellationToken ct) =>
        RecordMoneyAsync(refund.ReservationId, refund.Reference, Folio.RefundSource(refund.RefundId), EntryKind.Refund, refund.Amount,
            folio => folio.RecordRefund(refund, clock.GetUtcNow()),
            () => EarlyMovement.Of(refund, clock.GetUtcNow()), ct);

    private async Task RecordMoneyAsync(
        Guid reservationId, string reference, string sourceKey, EntryKind kind, long signedAmount,
        Func<Folio, FolioEntry> record, Func<EarlyMovement> wait, CancellationToken ct)
    {
        await LockReservationAsync(reservationId, ct);
        var folio = await db.Folios.Include(f => f.Entries).SingleOrDefaultAsync(f => f.ReservationId == reservationId, ct);
        if (folio is null)
        {
            var waiting = await db.EarlyMovements.AsNoTracking().SingleOrDefaultAsync(m => m.SourceKey == sourceKey, ct);
            if (waiting is null)
            {
                db.EarlyMovements.Add(wait());
                await db.SaveChangesAsync(ct);
            }
            else if (waiting.ReservationId != reservationId || waiting.Kind != kind || waiting.Amount != Math.Abs(signedAmount))
            {
                throw Contradiction(sourceKey);
            }
            return;
        }

        if (!string.Equals(folio.ReservationReference, StayReference.Key(reference), StringComparison.Ordinal))
        {
            throw new InvalidMessageException("La référence ne correspond pas à celle de la réservation.");
        }

        var existing = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.SourceKey == sourceKey, ct);
        if (existing is not null)
        {
            if (!existing.IsSameOperation(folio.Id, kind, signedAmount))
            {
                throw Contradiction(sourceKey);
            }
            return;
        }

        var entry = record(folio);
        await UpdateAnnouncedCashAsync(folio, ct);
        await db.SaveChangesAsync(ct);
        metrics.EntryRecorded(entry.Kind);
    }

    /// <summary>Espèces annoncées et pas encore reçues : elles suivent ce qui reste dû.</summary>
    private async Task UpdateAnnouncedCashAsync(Folio folio, CancellationToken ct)
    {
        var pending = await db.Settlements
            .SingleOrDefaultAsync(s => s.FolioId == folio.Id && s.Status == SettlementStatus.Pending, ct);
        pending?.FollowBalance(folio.BalanceDue, clock.GetUtcNow());
    }

    /// <summary>
    /// Ni compte, ni argent annoncé, ni argent en attente. Dès qu'il y a de
    /// l'argent, l'annulation suit le chemin normal : réessayée, puis signalée.
    /// </summary>
    private async Task<bool> IsCancelledBeforeOpeningAsync(CancelledStay cancellation, CancellationToken ct) =>
        cancellation.PaidAmount == 0
        && !await db.Folios.AnyAsync(f => f.ReservationId == cancellation.ReservationId, ct)
        && !await db.EarlyMovements.AnyAsync(m => m.ReservationId == cancellation.ReservationId, ct);

    /// <summary>Le compte d'une réservation, dans l'hôtel annoncé par le message.</summary>
    private async Task<Folio> FolioOfAsync(Guid reservationId, Guid hotelId, CancellationToken ct)
    {
        var folio = await db.Folios.Include(f => f.Entries).SingleOrDefaultAsync(f => f.ReservationId == reservationId, ct)
            // La confirmation est devant, dans la même file : elle arrive
            // normalement d'abord. Sinon (redélivrée), on réessaie plus tard.
            ?? throw new MessageNotReadyException("Compte pas encore ouvert pour cette réservation.");
        if (folio.EstablishmentId != hotelId)
        {
            LogOwnerChanged(logger, reservationId);
            throw new InvalidMessageException("Hôtel différent de celui du compte.");
        }
        return folio;
    }

    /// <summary>
    /// Verrou PostgreSQL de transaction, propre à une réservation : les
    /// traitements d'une même réservation passent l'un après l'autre, ceux de
    /// réservations différentes en parallèle. Exige la transaction ouverte par
    /// <c>MessageProcessor</c> ; libéré automatiquement à sa fin.
    /// </summary>
    private async Task LockReservationAsync(Guid reservationId, CancellationToken ct)
    {
        // Une clé de 64 bits tirée de l'identifiant : deux réservations qui
        // tomberaient sur la même clé s'attendraient, sans autre effet.
        var key = BitConverter.ToInt64(reservationId.ToByteArray(), 0);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", ct);
    }

    private InvalidMessageException Contradiction(string sourceKey)
    {
        LogContradiction(logger, sourceKey);
        return new InvalidMessageException("Même opération déjà reçue avec d'autres valeurs.");
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Réservation {ReservationId} : hôtel ou voyageur différent de celui du compte.")]
    private static partial void LogOwnerChanged(ILogger logger, Guid reservationId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Réservation {ReservationId} annulée alors que son compte est facturé : avoir à émettre.")]
    private static partial void LogCancelledAfterInvoice(ILogger logger, Guid reservationId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Réservation {ReservationId} prolongée (+{Charge} FCFA) alors que son compte est facturé : avoir à émettre, puis message à renvoyer.")]
    private static partial void LogExtendedAfterInvoice(ILogger logger, Guid reservationId, long charge);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réservation {ReservationId} : nouveau départ sans supplément sur un compte facturé, laissé tel quel.")]
    private static partial void LogExtensionDatesIgnored(ILogger logger, Guid reservationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réservation {ReservationId} : prolongation d'un séjour annulé, ignorée.")]
    private static partial void LogExtensionOfCancelledStay(ILogger logger, Guid reservationId);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Mouvement en attente {SourceKey} : référence différente de la réservation confirmée, laissé en attente.")]
    private static partial void LogEarlyMovementMismatch(ILogger logger, string sourceKey);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Opération {SourceKey} reçue deux fois avec des valeurs différentes.")]
    private static partial void LogContradiction(ILogger logger, string sourceKey);
}
