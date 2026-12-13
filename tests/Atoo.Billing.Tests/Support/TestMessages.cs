using System.Text.Json;
using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Messages complets, enveloppe comprise, tels que les autres services les
/// publient (atoo-contracts). Tous les champs du contrat sont présents, même
/// ceux que la facturation ignore : c'est ce qui arrivera vraiment.
/// </summary>
public static class TestMessages
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>L'enveloppe commune, en octets, comme dans le corps d'un message RabbitMQ.</summary>
    public static byte[] Envelope(string type, object data, Guid? messageId = null, int version = 1, string producer = "test") =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            messageId = messageId ?? Guid.NewGuid(),
            type,
            version,
            occurredAt = DateTimeOffset.UtcNow,
            producer,
            correlationId = "test-" + Guid.NewGuid().ToString("N")[..8],
            data,
        }, Json);

    public static object Confirmed(ConfirmedStay stay, string currency = "XOF") => new
    {
        reservationId = stay.ReservationId,
        reference = stay.Reference,
        establishmentId = stay.EstablishmentId,
        clientSubject = stay.GuestId,
        checkIn = stay.StayFrom,
        checkOut = stay.StayTo,
        items = new[] { new { roomTypeId = Guid.NewGuid(), quantity = 1, unitPrice = stay.TotalAmount / 2, nights = 2 } },
        totalAmount = stay.TotalAmount,
        paidAmount = 0,
        currency,
        contact = new { name = stay.GuestName, email = "awa@example.test", phone = "+2250700000000" },
        establishment = new { name = stay.EstablishmentName, email = "reception@example.test" },
    };

    public static object Cancelled(ConfirmedStay stay, long paid, long refund, Guid? hotel = null) => new
    {
        reservationId = stay.ReservationId,
        reference = stay.Reference,
        establishmentId = hotel ?? stay.EstablishmentId,
        cancelledBy = "CLIENT",
        reason = "Changement de programme",
        cancelledAt = DateTimeOffset.UtcNow,
        paidAmount = paid,
        refundAmount = refund,
        currency = "XOF",
    };

    public static object CheckedIn(ConfirmedStay stay) => new
    {
        reservationId = stay.ReservationId,
        establishmentId = stay.EstablishmentId,
        checkedInAt = DateTimeOffset.UtcNow,
        checkOut = stay.StayTo,
        rooms = Array.Empty<object>(),
    };

    /// <summary>
    /// <c>stay.extended</c> : départ repoussé de <paramref name="addedNights"/>
    /// nuits après le départ CONFIRMÉ du séjour, au nouveau total
    /// <paramref name="total"/>. Sans nuit, c'est un départ tardif (même jour,
    /// heure plus tardive).
    /// </summary>
    public static object Extended(
        ConfirmedStay stay, int addedNights, long addedAmount, long total, Guid? hotel = null, string? reference = null)
    {
        var checkOut = stay.StayTo.AddDays(addedNights);
        return new
        {
            reservationId = stay.ReservationId,
            reference = reference ?? stay.Reference,
            establishmentId = hotel ?? stay.EstablishmentId,
            clientSubject = stay.GuestId,
            checkOut,
            departureAt = new DateTimeOffset(checkOut.ToDateTime(new TimeOnly(addedNights == 0 ? 15 : 11, 0)), TimeSpan.Zero),
            lateCheckout = addedNights == 0,
            addedNights,
            addedAmount,
            totalAmount = total,
            currency = "XOF",
            establishment = new { name = stay.EstablishmentName, email = "reception@example.test" },
        };
    }

    public static object CheckedOut(ConfirmedStay stay, Guid? hotel = null) => new
    {
        reservationId = stay.ReservationId,
        establishmentId = hotel ?? stay.EstablishmentId,
        checkedOutAt = DateTimeOffset.UtcNow,
    };

    public static object Succeeded(ReceivedPayment payment) => new
    {
        paymentId = payment.PaymentId,
        reservationId = payment.ReservationId,
        type = "DEPOSIT",
        channel = payment.Channel == PaymentChannel.Online ? "ONLINE" : "COUNTER",
        method = Code(payment.Method),
        provider = payment.Provider,
        providerReference = payment.ProviderReference,
        amount = payment.Amount,
        currency = "XOF",
        succeededAt = DateTimeOffset.UtcNow,
        reference = payment.Reference,
        clientSubject = TestStays.Guest,
    };

    public static object Refunded(SentRefund refund) => new
    {
        refundId = refund.RefundId,
        reservationId = refund.ReservationId,
        paymentId = (Guid?)null,
        amount = refund.Amount,
        currency = "XOF",
        method = Code(refund.Method),
        reason = "Annulation",
        refundedAt = DateTimeOffset.UtcNow,
        reference = refund.Reference,
        clientSubject = TestStays.Guest,
    };

    private static string Code(CounterMethod method) => method switch
    {
        CounterMethod.MobileMoney => "MOBILE_MONEY",
        CounterMethod.Card => "CARD",
        CounterMethod.Cash => "CASH",
        _ => "BANK_TRANSFER",
    };
}
