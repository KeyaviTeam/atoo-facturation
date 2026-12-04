using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Tests.Support;

/// <summary>Séjours et mouvements d'argent de test, tels que les messages les décriraient.</summary>
public static class TestStays
{
    public static readonly Guid Hotel = Guid.Parse(TestTokens.HotelPublicId);
    public static readonly Guid Guest = Guid.Parse(TestTokens.ClientSubject);

    /// <summary>Une référence neuve à chaque appel : les tests partagent la même base.</summary>
    public static string NewReference() => $"ATOO-{Guid.NewGuid():N}"[..24].ToUpperInvariant();

    /// <summary>Deux nuits à 50 000 FCFA, réservation confirmée.</summary>
    /// <param name="withoutAccount">Réservation prise sans compte voyageur (pas de <c>clientSubject</c>).</param>
    public static ConfirmedStay Stay(
        string? reference = null, long price = 100_000, Guid? guest = null, Guid? hotel = null,
        string guestName = "Awa Traoré", bool withoutAccount = false) =>
        new(Guid.NewGuid(), reference ?? NewReference(), hotel ?? Hotel,
            withoutAccount ? null : guest ?? Guest, guestName, "Hôtel Ivoire Lagune",
            price, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 5));

    /// <summary>Paiement en ligne (Wave par défaut) reçu pour ce séjour.</summary>
    public static ReceivedPayment Online(ConfirmedStay stay, long amount, Guid? paymentId = null, string provider = "WAVE") =>
        new(paymentId ?? Guid.NewGuid(), stay.ReservationId, stay.Reference, PaymentChannel.Online, CounterMethod.MobileMoney,
            provider, "TX-TEST", amount);

    /// <summary>Encaissement à la réception, rapporté par le service Paiement (pas de prestataire).</summary>
    public static ReceivedPayment AtCounter(ConfirmedStay stay, long amount, CounterMethod method = CounterMethod.Cash, string? receipt = null) =>
        new(Guid.NewGuid(), stay.ReservationId, stay.Reference, PaymentChannel.Counter, method, null, receipt, amount);

    /// <summary>Remboursement envoyé au voyageur pour ce séjour.</summary>
    public static SentRefund Refund(ConfirmedStay stay, long amount, Guid? refundId = null) =>
        new(refundId ?? Guid.NewGuid(), stay.ReservationId, stay.Reference, CounterMethod.MobileMoney, amount);
}
