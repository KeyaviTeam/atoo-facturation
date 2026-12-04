using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>Le compte d'un séjour, lu par le voyageur et l'hôtel, et les encaissements à la réception.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class FolioFlowTests(PostgresFixture database)
{
    [Fact]
    public async Task Le_voyageur_voit_son_compte_ouvert_au_prix_du_sejour()
    {
        using var s = new BillingScenario(database);

        var response = await s.GuestFolio();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var folio = await response.ReadAsync<FolioView>();
        Assert.Equal((FolioStatus.Open, "XOF", 100_000L, 0L, 100_000L), (folio.Status, folio.Currency, folio.TotalCharges, folio.TotalPaid, folio.BalanceDue));
        Assert.Equal(StayStatus.Confirmed, folio.StayStatus);
        var stay = Assert.Single(folio.Entries);
        Assert.Equal(EntryKind.Stay, stay.Kind);
    }

    [Fact]
    public async Task Les_enumerations_s_ecrivent_en_majuscules_dans_le_JSON()
    {
        using var s = new BillingScenario(database);
        await s.CounterPay(1_000, CounterMethod.MobileMoney);

        var json = await (await s.HotelFolio()).Content.ReadAsStringAsync();

        Assert.Contains("\"status\":\"OPEN\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"PAYMENT\"", json, StringComparison.Ordinal);
        Assert.Contains("\"channel\":\"COUNTER\"", json, StringComparison.Ordinal);
        Assert.Contains("\"method\":\"MOBILE_MONEY\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stayStatus\":\"CONFIRMED\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Le_compte_d_un_autre_voyageur_est_introuvable_jamais_interdit()
    {
        using var s = new BillingScenario(database);
        (await s.GuestFolio()).EnsureSuccessStatusCode();
        using var stranger = s.Api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var response = await s.GuestFolio(stranger);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_autre_hotel_ne_voit_pas_le_compte()
    {
        using var s = new BillingScenario(database);
        using var otherHotel = s.Api.ClientFor(TestTokens.Employee(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.NotFound, (await s.HotelFolio(otherHotel)).StatusCode);
        (await s.HotelFolio()).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await s.HotelFolio(otherHotel)).StatusCode);
    }

    [Fact]
    public async Task Une_reservation_inconnue_est_introuvable_et_une_reference_bizarre_refusee()
    {
        using var s = new BillingScenario(database);

        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio(reference: "ATOO-INCONNUE")).StatusCode);
        var weird = await s.GuestFolio(reference: "ATOO%2E%2E");
        Assert.Equal(HttpStatusCode.BadRequest, weird.StatusCode);
        Assert.Equal("INVALID_REQUEST", await weird.ProblemCodeAsync());
    }

    [Fact]
    public async Task La_reference_se_lit_sans_tenir_compte_de_la_casse()
    {
        using var s = new BillingScenario(database);
        await s.CounterPay(1_000);

        var folio = await (await s.GuestFolio(reference: s.Reference.ToLowerInvariant())).ReadAsync<FolioView>();

        Assert.Equal(99_000, folio.BalanceDue);
    }

    [Fact]
    public async Task Le_compte_suit_les_etapes_du_sejour()
    {
        using var s = new BillingScenario(database);

        await s.CheckIn();
        Assert.Equal(StayStatus.CheckedIn, (await s.HotelFolioViewAsync()).StayStatus);

        await s.CheckOut();
        Assert.Equal(StayStatus.CheckedOut, (await s.HotelFolioViewAsync()).StayStatus);
    }

    [Fact]
    public async Task Une_reservation_sans_compte_voyageur_n_est_lisible_que_par_l_hotel()
    {
        // Réservation prise par téléphone : aucun voyageur connecté ne peut
        // revendiquer ce compte, pas même celui des tests.
        using var s = new BillingScenario(database);
        var walkIn = TestStays.Stay(withoutAccount: true);
        await s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(walkIn));

        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio(reference: walkIn.Reference)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.HotelFolio(reference: walkIn.Reference)).StatusCode);
    }

    [Fact]
    public async Task L_hotel_voit_la_reference_du_paiement_le_voyageur_non()
    {
        using var s = new BillingScenario(database);
        await s.CounterPay(5_000, CounterMethod.Card, receipt: "TPE-0042");

        var hotel = (await s.HotelFolioViewAsync()).Entries.Single(e => e.Kind == EntryKind.Payment);
        var guest = (await (await s.GuestFolio()).ReadAsync<FolioView>()).Entries.Single(e => e.Kind == EntryKind.Payment);

        Assert.Equal((PaymentChannel.Counter, "CARD", "TPE-0042"), (hotel.Channel, hotel.Method, hotel.ExternalReference));
        Assert.Equal("Encaissement à la réception (Carte bancaire)", hotel.Description);
        Assert.Null(guest.ExternalReference);
    }

    [Fact]
    public async Task L_hotel_n_encaisse_plus_ici_la_caisse_passe_par_Paiement()
    {
        // L'ancienne route de caisse n'existe plus : un encaissement passe
        // par paiement-service, qui l'annonce par message.
        using var s = new BillingScenario(database);

        var response = await s.Receptionist.PostAsJsonAsync(
            $"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/payments", new { method = "CASH", amount = 1_000 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_employe_sans_permission_ne_voit_pas_le_compte()
    {
        using var s = new BillingScenario(database);
        using var housekeeping = s.Api.ClientFor(TestTokens.Employee(permissions: ["stay.requests"]));

        Assert.Equal(HttpStatusCode.Forbidden, (await s.HotelFolio(housekeeping)).StatusCode);
    }
}
