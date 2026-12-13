using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Messaging;

/// <summary>Ce que le traitement d'un message a donné (pour les journaux et les métriques).</summary>
public enum MessageOutcome
{
    /// <summary>Porté au compte (ou aux droits).</summary>
    Processed,

    /// <summary>Déjà traité : ce message était un renvoi.</summary>
    Duplicate,

    /// <summary>Type que la facturation ne traite pas : confirmé sans rien faire.</summary>
    Ignored,
}

/// <summary>
/// Traite UN message, quelle que soit la file d'où il vient : lecture de
/// l'enveloppe, choix du traitement, et protection contre les doublons.
/// </summary>
/// <remarks>
/// <para>
/// <b>Exactement une fois.</b> RabbitMQ livre un message <i>au moins</i>
/// une fois. On note son identifiant dans <c>processed_messages</c> DANS LA
/// MÊME TRANSACTION que le traitement : soit les deux sont enregistrés, soit
/// aucun. Un renvoi trouve la note et ne refait rien.
/// </para>
/// <para>
/// <b>Erreurs.</b> <see cref="InvalidMessageException"/> : inutilisable, file
/// d'erreur. <see cref="MessageNotReadyException"/> ou toute autre erreur
/// (base indisponible, écriture concurrente) : passagère, remise en file.
/// </para>
/// </remarks>
public sealed class MessageProcessor(BillingDbContext db, StayEventsService stays, StaffAccessService staff)
{
    /// <summary>Les types traités, leur version, et ce qu'on en fait.</summary>
    private Dictionary<string, (int Version, Func<MessageEnvelope, CancellationToken, Task> Handle)> Handlers => new(StringComparer.Ordinal)
    {
        ["reservation.confirmed"] = (1, (m, ct) => stays.ConfirmAsync(MessageData.Read<ReservationConfirmedV1>(m).ToFact(), ct)),
        ["reservation.cancelled"] = (1, (m, ct) =>
        {
            var (hotel, cancellation) = MessageData.Read<ReservationCancelledV1>(m).ToFact();
            return stays.CancelAsync(hotel, cancellation, ct);
        }),
        ["stay.checked_in"] = (1, (m, ct) =>
        {
            var data = MessageData.Read<StayCheckedInV1>(m);
            return stays.CheckInAsync(MessageData.Id(data.EstablishmentId, "establishmentId"), MessageData.Id(data.ReservationId, "reservationId"), data.CheckedInAt, ct);
        }),
        ["stay.checked_out"] = (1, (m, ct) =>
        {
            var data = MessageData.Read<StayCheckedOutV1>(m);
            return stays.CheckOutAsync(MessageData.Id(data.EstablishmentId, "establishmentId"), MessageData.Id(data.ReservationId, "reservationId"), data.CheckedOutAt, ct);
        }),
        ["stay.extended"] = (1, (m, ct) => stays.ExtendAsync(MessageData.Read<StayExtendedV1>(m).ToFact(), ct)),
        ["payment.succeeded"] = (1, (m, ct) => stays.RecordPaymentAsync(MessageData.Read<PaymentSucceededV1>(m).ToFact(), ct)),
        ["payment.refunded"] = (1, (m, ct) => stays.RecordRefundAsync(MessageData.Read<PaymentRefundedV1>(m).ToFact(), ct)),
        ["staff.access.updated"] = (1, async (m, ct) =>
        {
            try
            {
                await staff.ApplyAsync(MessageData.Read<StaffAccessUpdatedV1>(m).ToFact(), ct);
            }
            catch (ArgumentException invalid)
            {
                throw new InvalidMessageException(invalid.Message, invalid);
            }
        }),
    };

    public async Task<MessageOutcome> ProcessAsync(MessageEnvelope envelope, CancellationToken ct)
    {
        if (!Handlers.TryGetValue(envelope.Type, out var handler))
        {
            // Une file peut recevoir un type que ce code ne connaît pas encore.
            return MessageOutcome.Ignored;
        }
        if (envelope.Version != handler.Version)
        {
            throw new InvalidMessageException($"Version {envelope.Version} de {envelope.Type} non prise en charge.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var firstTime = await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO processed_messages (message_id, handler, processed_at) VALUES ({envelope.MessageId}, {envelope.Type}, now()) ON CONFLICT DO NOTHING",
            ct);
        if (firstTime == 0)
        {
            return MessageOutcome.Duplicate;
        }

        await handler.Handle(envelope, ct);
        await transaction.CommitAsync(ct);
        return MessageOutcome.Processed;
    }
}
