using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Les services livrés et pas encore payés : la réception les voit par séjour
/// et les encaisse, sans jamais toucher au prix du séjour.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class ServicePaymentTests(PostgresFixture database)
{
    private const string P = BillingScenario.Prefix;

    /// <summary>Ce séjour dans la liste de l'hôtel : les scénarios partagent le même hôtel de test.</summary>
    private static async Task<StayServicesView?> Listed(BillingScenario s, HttpClient? who = null) =>
        (await (await (who ?? s.Receptionist).GetAsync($"{P}/hotel/services")).ReadAsync<List<StayServicesView>>())
            .SingleOrDefault(v => v.Reference == s.Reference);

    private static Task<HttpResponseMessage> Pay(
        BillingScenario s, long? amount, string? method = "CASH", string? externalReference = null, Guid? paymentId = null, HttpClient? who = null) =>
        (who ?? s.Receptionist).PostAsJsonAsync($"{P}/hotel/stays/{s.Reference}/services/payments",
            new { paymentId = paymentId ?? Guid.NewGuid(), amount, method, externalReference });

    /// <summary>Séjour payé dans l'appli, deux services livrés : 17 000 FCFA à encaisser.</summary>
    private async Task<BillingScenario> StayWithServicesAsync(long stayPaid = 100_000)
    {
        var s = new BillingScenario(database);
        if (stayPaid > 0)
        {
            await s.OnlinePay(stayPaid);
        }
        (await s.Charge(12_000, "Dîner en chambre")).EnsureSuccessStatusCode();
        (await s.Charge(5_000, "Blanchisserie")).EnsureSuccessStatusCode();
        return s;
    }

    // ------------------------------------------------------------ Lire

    [Fact]
    public async Task Un_sejour_sans_service_n_est_pas_liste()
    {
        using var s = new BillingScenario(database);

        Assert.Null(await Listed(s));
    }

    [Fact]
    public async Task Les_services_se_lisent_ligne_par_ligne_sans_le_prix_du_sejour()
    {
        using var s = await StayWithServicesAsync(stayPaid: 60_000);

        var stay = await Listed(s);

        // Le compte doit 57 000, dont 40 000 pour le séjour : Hébergement les réclame déjà.
        Assert.Equal(57_000, (await s.HotelFolioViewAsync()).BalanceDue);
        Assert.Equal(17_000, stay!.Due);
        Assert.Equal(s.Stay.GuestName, stay.GuestName);
        Assert.Equal(["Dîner en chambre", "Blanchisserie"], stay.Lines.Select(l => l.Description));
        Assert.Equal([12_000L, 5_000L], stay.Lines.Select(l => l.Due));
        Assert.Empty(stay.Payments);
    }

    [Fact]
    public async Task Une_remise_approuvee_baisse_ce_qui_reste_a_payer()
    {
        using var s = await StayWithServicesAsync();
        var asked = await (await s.RequestAdjustment(-7_000)).ReadAsync<AdjustmentView>();
        (await s.Decide(asked.Id, approved: true)).EnsureSuccessStatusCode();

        var stay = await Listed(s);

        Assert.Equal(10_000, stay!.Due);
        Assert.Equal(stay.Due, stay.Lines.Sum(l => l.Due));
    }

    [Fact]
    public async Task Le_sejour_paye_au_comptoir_ne_solde_pas_les_services()
    {
        using var s = await StayWithServicesAsync(stayPaid: 0);
        await s.CounterPay(100_000);

        Assert.Equal(17_000, (await Listed(s))!.Due);
    }

    [Fact]
    public async Task Apres_un_depart_sans_payer_les_services_restent_a_encaisser()
    {
        using var s = await StayWithServicesAsync();
        await s.CheckIn();
        await s.CheckOut();

        Assert.Equal(17_000, (await Listed(s))!.Due);
        Assert.Equal(HttpStatusCode.Created, (await Pay(s, 17_000)).StatusCode);
        Assert.Equal(0, (await Listed(s))!.Due);
    }

    [Fact]
    public async Task Un_sejour_annule_n_est_pas_liste()
    {
        using var s = await StayWithServicesAsync();
        await s.Cancel(paid: 100_000, refund: 0);

        Assert.Null(await Listed(s));
    }

    // ------------------------------------------------------------ Encaisser

    [Fact]
    public async Task Encaisser_solde_les_services_et_inscrit_une_ligne()
    {
        using var s = await StayWithServicesAsync();

        var stay = await (await Pay(s, 17_000, "MOBILE_MONEY", "TX-4815")).ReadAsync<StayServicesView>();

        Assert.Equal(0, stay.Due);
        Assert.All(stay.Lines, l => Assert.Equal(0, l.Due));
        var payment = Assert.Single(stay.Payments);
        Assert.Equal((17_000, "MOBILE_MONEY", "TX-4815"), (payment.Amount, payment.Method, payment.ExternalReference));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(0, folio.BalanceDue);
        var line = Assert.Single(folio.Entries, e => e.Kind == EntryKind.Payment && e.Channel == PaymentChannel.Counter);
        Assert.Equal("Encaissement à la réception (Mobile money)", line.Description);
        Assert.Equal(Guid.Parse(TestTokens.EmployeeSubject), line.RecordedBy);
    }

    [Fact]
    public async Task Une_partie_payee_solde_les_plus_anciens_et_un_nouveau_service_s_ajoute()
    {
        using var s = await StayWithServicesAsync(stayPaid: 60_000);

        var stay = await (await Pay(s, 13_000)).ReadAsync<StayServicesView>();
        Assert.Equal(4_000, stay.Due);
        Assert.Equal([0L, 4_000L], stay.Lines.Select(l => l.Due));

        (await s.Charge(3_500, "Petit-déjeuner")).EnsureSuccessStatusCode();
        Assert.Equal(7_500, (await Listed(s))!.Due);
        // Le séjour reste dû à part, comme avant.
        Assert.Equal(47_500, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_prix_du_sejour_ne_s_encaisse_jamais_ici()
    {
        using var s = await StayWithServicesAsync(stayPaid: 0);

        var response = await Pay(s, 17_001);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_AMOUNT", await response.ProblemCodeAsync());
        Assert.Equal(117_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Sans_service_a_payer_l_encaissement_est_refuse()
    {
        using var s = new BillingScenario(database);

        var response = await Pay(s, 1_000);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOTHING_DUE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_meme_encaissement_envoye_deux_fois_ne_compte_qu_une_fois()
    {
        using var s = await StayWithServicesAsync();
        var paymentId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Created, (await Pay(s, 5_000, paymentId: paymentId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Pay(s, 5_000, paymentId: paymentId)).StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await (await Pay(s, 6_000, paymentId: paymentId)).ProblemCodeAsync());

        Assert.Equal(12_000, (await Listed(s))!.Due);
    }

    [Fact]
    public async Task Deux_encaissements_au_meme_instant_ne_depassent_jamais_le_reste()
    {
        using var s = await StayWithServicesAsync();

        await Task.WhenAll(Pay(s, 17_000), Pay(s, 17_000));

        Assert.Single((await Listed(s))!.Payments);
        Assert.Equal(0, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Theory]
    [InlineData(0L, "CASH", null, "INVALID_AMOUNT")]
    [InlineData(-5_000L, "CASH", null, "INVALID_AMOUNT")]
    [InlineData(null, "CASH", null, "INVALID_AMOUNT")]
    [InlineData(5_000L, "WAVE", null, "INVALID_REQUEST")]
    [InlineData(5_000L, null, null, "INVALID_REQUEST")]
    [InlineData(5_000L, "MOBILE_MONEY", " ", "INVALID_REQUEST")]
    [InlineData(5_000L, "BANK_TRANSFER", null, "INVALID_REQUEST")]
    public async Task Une_saisie_incomplete_est_refusee(long? amount, string? method, string? externalReference, string code)
    {
        using var s = await StayWithServicesAsync();

        var response = await Pay(s, amount, method, externalReference);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
        Assert.Equal(17_000, (await Listed(s))!.Due);
    }

    // ------------------------------------------------------------ Espèces annoncées dans l'appli

    [Fact]
    public async Task Des_especes_annoncees_suivent_l_encaissement_des_services()
    {
        using var s = await StayWithServicesAsync();
        (await s.Guest.PostAsJsonAsync($"{P}/client/stays/{s.Reference}/settlements", new { method = "CASH" })).EnsureSuccessStatusCode();

        (await Pay(s, 12_000)).EnsureSuccessStatusCode();
        Assert.Equal(5_000, (await s.HotelFolioViewAsync()).PendingCash!.Amount);

        (await Pay(s, 5_000)).EnsureSuccessStatusCode();
        Assert.Null((await s.HotelFolioViewAsync()).PendingCash);
    }

    [Fact]
    public async Task Recu_pour_les_services_se_lit_aussi_comme_un_paiement_des_services()
    {
        using var s = await StayWithServicesAsync(stayPaid: 60_000);
        var announced = await (await s.Guest.PostAsJsonAsync($"{P}/client/stays/{s.Reference}/settlements", new { method = "CASH" })).ReadAsync<FolioView>();

        // Business encaisse les 40 000 du séjour par Paiement ; il reste 17 000 ici.
        (await s.Receptionist.PostAsJsonAsync($"{P}/hotel/settlements/{announced.PendingCash!.Id}/decision",
            new { received = true, counterAmount = 40_000 })).EnsureSuccessStatusCode();

        var stay = await Listed(s);
        Assert.Equal(0, stay!.Due);
        Assert.Equal(17_000, Assert.Single(stay.Payments).Amount);
    }

    // ------------------------------------------------------------ Accès

    [Fact]
    public async Task Un_autre_hotel_ne_voit_ni_n_encaisse_rien()
    {
        using var s = await StayWithServicesAsync();
        s.MoveStaffTo(Guid.NewGuid());

        Assert.Null(await Listed(s));
        var response = await Pay(s, 5_000);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_voyageur_ne_peut_pas_solder_ses_services()
    {
        using var s = await StayWithServicesAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await Pay(s, 17_000, who: s.Guest)).StatusCode);
        Assert.Equal(17_000, (await Listed(s))!.Due);
    }
}
