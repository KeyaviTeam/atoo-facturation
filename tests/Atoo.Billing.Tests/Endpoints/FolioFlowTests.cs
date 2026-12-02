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
        Assert.True(folio.UpToDate);
        var stay = Assert.Single(folio.Entries);
        Assert.Equal(EntryKind.Stay, stay.Kind);
    }

    [Fact]
    public async Task Les_enumerations_s_ecrivent_en_majuscules_dans_le_JSON()
    {
        using var s = new BillingScenario(database);
        (await s.CounterPay(1_000, "MOBILE_MONEY")).EnsureSuccessStatusCode();

        var json = await (await s.HotelFolio()).Content.ReadAsStringAsync();

        Assert.Contains("\"status\":\"OPEN\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"PAYMENT\"", json, StringComparison.Ordinal);
        Assert.Contains("\"channel\":\"COUNTER\"", json, StringComparison.Ordinal);
        Assert.Contains("\"method\":\"MOBILE_MONEY\"", json, StringComparison.Ordinal);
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
    public async Task Un_etranger_ne_peut_pas_ouvrir_le_compte_d_un_sejour_qui_n_en_a_pas_encore()
    {
        using var s = new BillingScenario(database);
        using var stranger = s.Api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio(stranger)).StatusCode);

        // Et le compte n'a pas été créé au passage : le vrai voyageur l'ouvre normalement.
        Assert.Equal(HttpStatusCode.OK, (await s.GuestFolio()).StatusCode);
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
        (await s.CounterPay(1_000)).EnsureSuccessStatusCode();

        var folio = await (await s.GuestFolio(reference: s.Reference.ToLowerInvariant())).ReadAsync<FolioView>();

        Assert.Equal(99_000, folio.BalanceDue);
    }

    [Fact]
    public async Task Une_prolongation_ajoute_l_ecart_une_seule_fois()
    {
        using var s = new BillingScenario(database);
        (await s.GuestFolio()).EnsureSuccessStatusCode();
        s.Api.Stays.Update(s.Reference, stay => stay with { TotalAmount = 150_000, StayTo = stay.StayTo.AddDays(1) });

        await s.GuestFolio();
        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();

        Assert.Equal([100_000, 50_000], folio.Entries.Select(e => e.Amount));
        Assert.Equal(new DateOnly(2026, 12, 6), folio.StayTo);
    }

    /// <summary>
    /// Réservation dit soudain que le séjour est à quelqu'un d'autre : on ne
    /// devine pas qui croire. Ni l'ancien ni le nouveau voyageur ne voient le
    /// compte, et l'hôtel comme les services sont arrêtés (rien ne s'inscrit)
    /// jusqu'à ce que l'équipe tranche.
    /// </summary>
    [Fact]
    public async Task Un_sejour_qui_change_de_voyageur_bloque_le_compte()
    {
        using var s = new BillingScenario(database);
        (await s.GuestFolio()).EnsureSuccessStatusCode();
        (await s.OnlinePay(20_000)).EnsureSuccessStatusCode();
        var newcomer = Guid.NewGuid();
        s.Api.Stays.Update(s.Reference, stay => stay with { GuestId = newcomer });
        using var newGuest = s.Api.ClientFor(TestTokens.Client(subject: newcomer.ToString()));

        var byHotel = await s.HotelFolio();
        var payment = await s.OnlinePay(5_000);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, byHotel.StatusCode);
        Assert.Equal("RESERVATION_SERVICE_UNAVAILABLE", await byHotel.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, payment.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio(newGuest)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio()).StatusCode);

        // Une fois Réservation corrigée, le compte n'a pas bougé.
        s.Api.Stays.Update(s.Reference, stay => stay with { GuestId = s.Stay.GuestId });
        Assert.Equal(80_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Reservation_en_panne_le_compte_reste_lisible_et_le_dit()
    {
        using var s = new BillingScenario(database);
        (await s.GuestFolio()).EnsureSuccessStatusCode();
        s.Api.Stays.IsDown = true;

        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();
        Assert.False(folio.UpToDate);
        Assert.Equal(100_000, folio.BalanceDue);

        // On peut encore encaisser sur le dernier prix connu.
        Assert.Equal(HttpStatusCode.Created, (await s.CounterPay(10_000)).StatusCode);
    }

    /// <summary>
    /// Réservation en panne : la seule barrière est le propriétaire enregistré
    /// sur le compte. Un autre voyageur ou un autre hôtel ne doit pas lire la
    /// copie gardée, ni encaisser dessus.
    /// </summary>
    [Fact]
    public async Task Reservation_en_panne_le_compte_garde_reste_cloisonne()
    {
        using var s = new BillingScenario(database);
        (await s.GuestFolio()).EnsureSuccessStatusCode();
        s.Api.Stays.IsDown = true;
        using var otherGuest = s.Api.ClientFor(TestTokens.Client(subject: Guid.NewGuid().ToString()));
        using var otherHotel = s.Api.ClientFor(TestTokens.Employee(hotelPublicId: Guid.NewGuid().ToString(), permissions: TestTokens.Receptionist));

        var byGuest = await s.GuestFolio(otherGuest);
        var byHotel = await s.HotelFolio(otherHotel);
        var payment = await s.CounterPay(10_000, who: otherHotel);

        Assert.Equal(HttpStatusCode.NotFound, byGuest.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await byGuest.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, byHotel.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, payment.StatusCode);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Reservation_en_panne_un_compte_jamais_ouvert_ne_peut_pas_l_etre()
    {
        using var s = new BillingScenario(database);
        s.Api.Stays.IsDown = true;

        var response = await s.GuestFolio();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("RESERVATION_SERVICE_UNAVAILABLE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_hotel_voit_qui_a_encaisse_le_voyageur_non()
    {
        using var s = new BillingScenario(database);
        (await s.CounterPay(5_000, "CARD", reference: "TPE-0042")).EnsureSuccessStatusCode();

        var hotel = (await s.HotelFolioViewAsync()).Entries.Single(e => e.Kind == EntryKind.Payment);
        var guest = (await (await s.GuestFolio()).ReadAsync<FolioView>()).Entries.Single(e => e.Kind == EntryKind.Payment);

        Assert.Equal(Guid.Parse(TestTokens.EmployeeSubject), hotel.RecordedBy);
        Assert.Equal("TPE-0042", hotel.ExternalReference);
        Assert.Null(guest.RecordedBy);
        Assert.Null(guest.ExternalReference);
    }

    [Fact]
    public async Task Un_encaissement_exige_une_cle_d_idempotence()
    {
        using var s = new BillingScenario(database);

        var response = await s.Receptionist.PostAsJsonAsync(
            $"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/payments", new { method = "CASH", amount = 1_000 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_KEY_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_encaissement_rejoue_avec_la_meme_cle_ne_compte_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var key = Guid.NewGuid();

        var first = await s.CounterPay(30_000, key: key);
        var again = await s.CounterPay(30_000, key: key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(70_000, (await again.ReadAsync<FolioView>()).BalanceDue);
    }

    [Fact]
    public async Task La_meme_cle_pour_un_autre_montant_est_refusee()
    {
        using var s = new BillingScenario(database);
        var key = Guid.NewGuid();
        (await s.CounterPay(30_000, key: key)).EnsureSuccessStatusCode();

        var response = await s.CounterPay(40_000, key: key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await response.ProblemCodeAsync());
        Assert.Equal(70_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Une_cle_deja_utilisee_sur_un_autre_sejour_est_refusee()
    {
        using var s = new BillingScenario(database);
        using var other = new BillingScenario(database);
        var key = Guid.NewGuid();
        (await s.CounterPay(10_000, key: key)).EnsureSuccessStatusCode();

        var response = await other.CounterPay(10_000, key: key);

        Assert.Equal("IDEMPOTENCY_CONFLICT", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task On_n_encaisse_pas_plus_que_le_reste_du()
    {
        using var s = new BillingScenario(database);

        var response = await s.CounterPay(100_001);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("AMOUNT_EXCEEDS_BALANCE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Deux_caissiers_au_meme_instant_ne_font_jamais_depasser_le_du()
    {
        using var s = new BillingScenario(database);
        (await s.HotelFolio()).EnsureSuccessStatusCode();

        // Trois encaissements de 40 000 sur 100 000 dus, envoyés ensemble :
        // deux passent, le troisième voit le reste dû à jour et est refusé.
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => s.CounterPay(40_000)));

        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var refused = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.Created);
        Assert.Equal("AMOUNT_EXCEEDS_BALANCE", await refused.ProblemCodeAsync());
        Assert.Equal(20_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Theory]
    [InlineData("CHEQUE", 1_000L, "INVALID_METHOD")]
    [InlineData("CASH", 0L, "INVALID_AMOUNT")]
    [InlineData("CASH", -500L, "INVALID_AMOUNT")]
    public async Task Une_saisie_de_caisse_invalide_est_refusee_sans_appeler_Reservation(string method, long amount, string code)
    {
        using var s = new BillingScenario(database);

        var response = await s.CounterPay(amount, method);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
        Assert.Equal(0, s.Api.Stays.Calls);
    }

    [Fact]
    public async Task Un_montant_a_virgule_est_refuse()
    {
        using var s = new BillingScenario(database);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/payments")
        {
            Content = new StringContent("""{"method":"CASH","amount":1000.5}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await s.Receptionist.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_voyageur_ne_peut_pas_encaisser_ni_un_employe_sans_permission()
    {
        using var s = new BillingScenario(database);
        using var housekeeping = s.Api.ClientFor(TestTokens.Employee(permissions: ["stay.requests"]));

        Assert.Equal(HttpStatusCode.Forbidden, (await s.CounterPay(1_000, who: s.Guest)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.CounterPay(1_000, who: housekeeping)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.HotelFolio(housekeeping)).StatusCode);
    }
}
