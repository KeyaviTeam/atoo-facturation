using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>Ce que rapportent les autres services : paiements, remboursements, services livrés.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class InternalRouteTests(PostgresFixture database)
{
    [Fact]
    public async Task Un_paiement_Wave_rapporte_par_Paiement_reduit_le_du()
    {
        using var s = new BillingScenario(database);

        var response = await s.OnlinePay(30_000);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.ReadAsync<InternalEntryView>();
        Assert.Equal((s.Reference, 100_000L, 30_000L, 70_000L), (result.Reference, result.TotalCharges, result.TotalPaid, result.BalanceDue));
    }

    [Fact]
    public async Task Le_premier_acompte_ouvre_le_compte_meme_si_personne_ne_l_a_encore_lu()
    {
        using var s = new BillingScenario(database);

        (await s.OnlinePay(25_000)).EnsureSuccessStatusCode();

        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();
        Assert.Equal([EntryKind.Stay, EntryKind.Payment], folio.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task Le_meme_paiement_rapporte_deux_fois_ne_compte_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var paymentId = Guid.NewGuid();

        var first = await s.OnlinePay(30_000, paymentId);
        var again = await s.OnlinePay(30_000, paymentId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((await first.ReadAsync<InternalEntryView>()).EntryId, (await again.ReadAsync<InternalEntryView>()).EntryId);
        Assert.Equal(70_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_meme_paiement_envoye_au_meme_instant_ne_compte_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var paymentId = Guid.NewGuid();

        // Le service Paiement réessaie pendant que le premier envoi est en cours.
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => s.OnlinePay(30_000, paymentId)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));
        Assert.Equal(70_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_meme_identifiant_pour_un_autre_montant_est_refuse()
    {
        using var s = new BillingScenario(database);
        var paymentId = Guid.NewGuid();
        (await s.OnlinePay(30_000, paymentId)).EnsureSuccessStatusCode();

        var response = await s.OnlinePay(31_000, paymentId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_remboursement_remonte_le_du()
    {
        using var s = new BillingScenario(database);
        (await s.OnlinePay(120_000)).EnsureSuccessStatusCode();

        var result = await (await s.Refund(20_000)).ReadAsync<InternalEntryView>();

        Assert.Equal((100_000L, 0L), (result.TotalPaid, result.BalanceDue));
    }

    [Fact]
    public async Task Un_service_livre_s_ajoute_une_seule_fois()
    {
        using var s = new BillingScenario(database);
        var requestId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Created, (await s.Charge(12_000, sourceId: requestId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Charge(12_000, sourceId: requestId)).StatusCode);

        var folio = await s.HotelFolioViewAsync();
        var service = Assert.Single(folio.Entries, e => e.Kind == EntryKind.Service);
        Assert.Equal("Dîner en chambre", service.Description);
        Assert.Equal(112_000, folio.BalanceDue);
    }

    [Fact]
    public async Task Le_reste_du_se_lit_pour_Reservation()
    {
        using var s = new BillingScenario(database);
        (await s.OnlinePay(100_000)).EnsureSuccessStatusCode();

        var balance = await (await s.Balance()).ReadAsync<BalanceView>();

        Assert.Equal((0L, FolioStatus.Open, true), (balance.BalanceDue, balance.Status, balance.UpToDate));
    }

    [Fact]
    public async Task Chaque_service_n_a_que_son_droit()
    {
        using var s = new BillingScenario(database);

        // Services du séjour ne rapporte pas de paiement ; Paiement n'ajoute pas de service ;
        // Réservation ne fait que lire.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OnlinePay(1_000, who: s.StayServices)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Refund(1_000, who: s.StayServices)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Charge(1_000, who: s.Payment)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OnlinePay(1_000, who: s.ReservationReader)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Balance(s.Payment)).StatusCode);
        Assert.Equal(0, s.Api.Stays.Calls);
    }

    [Fact]
    public async Task Aucun_jeton_d_utilisateur_n_ouvre_une_route_interne()
    {
        using var s = new BillingScenario(database);
        using var owner = s.Api.ClientFor(TestTokens.Employee(isOwner: true));

        Assert.Equal(HttpStatusCode.Unauthorized, (await s.OnlinePay(1_000, who: owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Charge(1_000, who: s.Guest)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Balance(s.Manager)).StatusCode);
    }

    [Fact]
    public async Task Une_cle_de_service_n_ouvre_aucune_route_voyageur_ou_hotel()
    {
        using var s = new BillingScenario(database);

        Assert.Equal(HttpStatusCode.Unauthorized, (await s.GuestFolio(s.Payment)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.HotelFolio(s.Payment)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.CounterPay(1_000, who: s.Payment)).StatusCode);
    }

    [Theory]
    [InlineData("""{"provider":"WAVE","amount":1000}""", "INVALID_REQUEST")]
    [InlineData("""{"paymentId":"00000000-0000-0000-0000-000000000000","provider":"WAVE","amount":1000}""", "INVALID_REQUEST")]
    [InlineData("""{"paymentId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","provider":"wave pay","amount":1000}""", "INVALID_METHOD")]
    [InlineData("""{"paymentId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","provider":"WAVE","amount":0}""", "INVALID_AMOUNT")]
    public async Task Un_paiement_mal_forme_est_refuse_sans_appeler_Reservation(string body, string code)
    {
        using var s = new BillingScenario(database);

        var response = await s.Payment.PostAsync($"{BillingScenario.Prefix}/internal/stays/{s.Reference}/payments",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
        Assert.Equal(0, s.Api.Stays.Calls);
    }

    [Fact]
    public async Task Un_paiement_pour_une_reservation_inconnue_est_refuse()
    {
        using var s = new BillingScenario(database);

        var response = await s.Payment.PostAsJsonAsync($"{BillingScenario.Prefix}/internal/stays/ATOO-INCONNUE/payments",
            new { paymentId = Guid.NewGuid(), provider = "WAVE", amount = 1_000 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
