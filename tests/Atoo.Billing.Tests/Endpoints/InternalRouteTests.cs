using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Les deux routes encore appelées par d'autres services : services livrés
/// (Services du séjour) et reste dû (Hébergement). Paiements et
/// remboursements arrivent par messages (voir MessageFlowTests).
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class InternalRouteTests(PostgresFixture database)
{
    [Fact]
    public async Task Un_service_livre_s_ajoute_une_seule_fois()
    {
        using var s = new BillingScenario(database);
        var requestId = Guid.NewGuid();

        var first = await s.Charge(12_000, sourceId: requestId);
        var again = await s.Charge(12_000, sourceId: requestId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((await first.ReadAsync<InternalEntryView>()).EntryId, (await again.ReadAsync<InternalEntryView>()).EntryId);
        var folio = await s.HotelFolioViewAsync();
        var service = Assert.Single(folio.Entries, e => e.Kind == EntryKind.Service);
        Assert.Equal("Dîner en chambre", service.Description);
        Assert.Equal(112_000, folio.BalanceDue);
    }

    [Fact]
    public async Task Le_meme_service_envoye_au_meme_instant_ne_compte_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var requestId = Guid.NewGuid();

        // Services du séjour réessaie pendant que le premier envoi est en cours.
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => s.Charge(12_000, sourceId: requestId)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));
        Assert.Equal(112_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_meme_identifiant_pour_un_autre_montant_est_refuse()
    {
        using var s = new BillingScenario(database);
        var requestId = Guid.NewGuid();
        (await s.Charge(12_000, sourceId: requestId)).EnsureSuccessStatusCode();

        var response = await s.Charge(13_000, sourceId: requestId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_sejour_annule_ne_recoit_plus_de_services()
    {
        using var s = new BillingScenario(database);
        await s.Cancel(paid: 0, refund: 0);

        var response = await s.Charge(12_000);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("STAY_CANCELLED", await response.ProblemCodeAsync());
    }

    [Theory]
    [InlineData("""{"description":"Bar","amount":1000}""", "INVALID_REQUEST")]
    [InlineData("""{"sourceId":"00000000-0000-0000-0000-000000000000","description":"Bar","amount":1000}""", "INVALID_REQUEST")]
    [InlineData("""{"sourceId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","description":"  ","amount":1000}""", "INVALID_REQUEST")]
    [InlineData("""{"sourceId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","description":"Bar","amount":0}""", "INVALID_AMOUNT")]
    public async Task Un_service_mal_forme_est_refuse(string body, string code)
    {
        using var s = new BillingScenario(database);

        var response = await s.StayServices.PostAsync($"{BillingScenario.InternalPrefix}/stays/{s.Reference}/charges",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_service_pour_une_reservation_inconnue_est_refuse()
    {
        using var s = new BillingScenario(database);

        var response = await s.StayServices.PostAsJsonAsync($"{BillingScenario.InternalPrefix}/stays/ATOO-INCONNUE/charges",
            new { sourceId = Guid.NewGuid(), description = "Bar", amount = 1_000 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Le_reste_du_se_lit_pour_Hebergement()
    {
        using var s = new BillingScenario(database);
        await s.OnlinePay(100_000);

        var balance = await (await s.Balance()).ReadAsync<BalanceView>();

        Assert.Equal((0L, FolioStatus.Open), (balance.BalanceDue, balance.Status));
    }

    [Fact]
    public async Task Chaque_service_n_a_que_son_droit()
    {
        using var s = new BillingScenario(database);

        // Hébergement ne fait que lire ; Services du séjour ne lit pas le reste dû.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Charge(1_000, who: s.ReservationReader)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Balance(s.StayServices)).StatusCode);
        // Paiement n'est même plus un appelant HTTP connu : il passe par messages.
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Charge(1_000, who: s.Payment)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Balance(s.Payment)).StatusCode);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Theory]
    [InlineData("payments")]
    [InlineData("refunds")]
    public async Task Les_anciennes_routes_de_paiement_n_existent_plus(string route)
    {
        // Elles ont été remplacées par payment.succeeded et payment.refunded :
        // plus aucun chemin HTTP ne peut inscrire de l'argent en ligne.
        using var s = new BillingScenario(database);

        var response = await s.StayServices.PostAsJsonAsync($"{BillingScenario.InternalPrefix}/stays/{s.Reference}/{route}",
            new { paymentId = Guid.NewGuid(), refundId = Guid.NewGuid(), provider = "WAVE", amount = 1_000 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Aucun_jeton_d_utilisateur_n_ouvre_une_route_interne()
    {
        using var s = new BillingScenario(database);
        using var owner = s.Api.ClientFor(TestTokens.Employee(isOwner: true));

        // Reconnus (403 et non 401), mais une personne n'est jamais un service,
        // même le propriétaire de l'hôtel.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Charge(1_000, who: owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Charge(1_000, who: s.Guest)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Balance(s.Manager)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_de_service_n_ouvre_aucune_route_voyageur_ou_hotel()
    {
        using var s = new BillingScenario(database);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.GuestFolio(s.StayServices)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.HotelFolio(s.StayServices)).StatusCode);
    }
}
