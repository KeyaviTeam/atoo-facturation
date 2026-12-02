using Atoo.Billing.Api.Stays;

namespace Atoo.Billing.Tests.Support;

/// <summary>Séjours de test, tels que Réservation les décrirait.</summary>
public static class TestStays
{
    public static readonly Guid Hotel = Guid.Parse(TestTokens.HotelPublicId);
    public static readonly Guid Guest = Guid.Parse(TestTokens.ClientSubject);

    /// <summary>Une référence neuve à chaque appel : les tests partagent la même base.</summary>
    public static string NewReference() => $"ATOO-{Guid.NewGuid():N}"[..24].ToUpperInvariant();

    /// <summary>Deux nuits à 50 000 FCFA, voyageur arrivé, pas encore parti.</summary>
    public static StaySnapshot Stay(
        string? reference = null, long price = 100_000, Guid? guest = null, Guid? hotel = null,
        bool departed = false, string guestName = "Awa Traoré") =>
        new(reference ?? NewReference(), hotel ?? Hotel, guest ?? Guest, guestName, "Hôtel Ivoire Lagune",
            price, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 5), departed);
}
