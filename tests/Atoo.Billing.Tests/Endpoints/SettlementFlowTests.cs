using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// « Régler » depuis l'appli : en ligne (simulé, serveur de dev seulement),
/// ou espèces annoncées que seule la réception peut confirmer.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class SettlementFlowTests(PostgresFixture database)
{
    private const string P = BillingScenario.Prefix;

    private static readonly Dictionary<string, string> Simulated = new() { ["Billing:SimulatedOnlinePayments"] = "true" };

    private static Task<HttpResponseMessage> Settle(BillingScenario s, string method, HttpClient? who = null) =>
        (who ?? s.Guest).PostAsJsonAsync($"{P}/client/stays/{s.Reference}/settlements", new { method });

    /// <summary>Les espèces en attente de CE séjour : les scénarios partagent le même hôtel de test.</summary>
    private static async Task<List<SettlementView>> PendingAsync(BillingScenario s, HttpClient? who = null) =>
        [.. (await (await (who ?? s.Receptionist).GetAsync($"{P}/hotel/settlements")).ReadAsync<List<SettlementView>>())
            .Where(v => v.Reference == s.Reference)];

    private static Task<HttpResponseMessage> Decide(BillingScenario s, Guid id, bool received, HttpClient? who = null) =>
        (who ?? s.Receptionist).PostAsJsonAsync($"{P}/hotel/settlements/{id}/decision", new { received });

    // ------------------------------------------------------------ En ligne

    [Fact]
    public async Task Sans_simulation_le_paiement_en_ligne_est_refuse_et_rien_ne_bouge()
    {
        using var s = new BillingScenario(database);

        var response = await Settle(s, "WAVE");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("PAYMENT_METHOD_UNAVAILABLE", await response.ProblemCodeAsync());
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_sejour_ne_se_paie_pas_ici_en_ligne_et_rien_n_est_inscrit()
    {
        using var s = new BillingScenario(database, settings: Simulated);
        await s.OnlinePay(60_000);
        (await s.Charge(17_000)).EnsureSuccessStatusCode();
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        var response = await Settle(s, "WAVE");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("STAY_NOT_PAID", await response.ProblemCodeAsync());
        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();
        Assert.Equal(57_000, folio.BalanceDue);
        // L'appli sait quoi payer, et où.
        Assert.Equal((40_000, 17_000, true), (folio.StayDue, folio.ServicesDue, folio.ServicesOnline));
        // Les espèces annoncées restent valables.
        Assert.Equal(cash.Id, folio.PendingCash!.Id);
    }

    [Fact]
    public async Task Sans_simulation_l_appli_sait_que_les_services_ne_se_paient_pas_en_ligne()
    {
        using var s = new BillingScenario(database);

        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();

        Assert.Equal((100_000, 0, false), (folio.StayDue, folio.ServicesDue, folio.ServicesOnline));
    }

    [Fact]
    public async Task Le_sejour_paye_les_services_se_reglent_en_ligne_et_se_voient_comme_MOCK()
    {
        using var s = new BillingScenario(database, settings: Simulated);
        (await s.Charge(17_000)).EnsureSuccessStatusCode();
        await s.OnlinePay(100_000);

        var folio = await (await Settle(s, "WAVE")).ReadAsync<FolioView>();

        Assert.Equal(0, folio.BalanceDue);
        Assert.Null(folio.PendingCash);
        Assert.Equal((0, 0), (folio.StayDue, folio.ServicesDue));
        var line = Assert.Single(folio.Entries, e => e.Description == "Paiement en ligne (MOCK)");
        Assert.Equal(-17_000, line.Amount);
        Assert.Equal(PaymentChannel.Online, line.Channel);
        // Rien de plus à payer : un second appui est refusé, sans seconde ligne.
        var again = await Settle(s, "WAVE");
        Assert.Equal("NOTHING_DUE", await again.ProblemCodeAsync());
        Assert.Equal(2, (await s.HotelFolioViewAsync()).Entries.Count(e => e.Kind == EntryKind.Payment));
    }

    // ------------------------------------------------------------ Espèces

    [Fact]
    public async Task Des_especes_annoncees_ne_comptent_qu_une_fois_recues_par_la_reception()
    {
        using var s = new BillingScenario(database);

        var announced = await (await Settle(s, "CASH")).ReadAsync<FolioView>();

        // Annoncé n'est pas payé : le reste dû ne bouge pas.
        Assert.Equal(100_000, announced.BalanceDue);
        Assert.Equal(100_000, announced.PendingCash!.Amount);
        // Deux appuis : une seule annonce.
        var twice = await (await Settle(s, "CASH")).ReadAsync<FolioView>();
        Assert.Equal(announced.PendingCash.Id, twice.PendingCash!.Id);

        var pending = Assert.Single(await PendingAsync(s));
        Assert.Equal(SettlementMethod.Cash, pending.Method);
        Assert.Equal(s.Stay.GuestName, pending.GuestName);
        Assert.Equal(100_000, pending.TotalCharges);

        var decided = await (await Decide(s, pending.Id, received: true)).ReadAsync<SettlementView>();

        Assert.Equal(SettlementStatus.Received, decided.Status);
        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(0, folio.BalanceDue);
        Assert.Null(folio.PendingCash);
        var line = Assert.Single(folio.Entries, e => e.Kind == EntryKind.Payment);
        Assert.Equal("Encaissement à la réception (Espèces)", line.Description);
        Assert.Equal(PaymentChannel.Counter, line.Channel);
        Assert.Equal(Guid.Parse(TestTokens.EmployeeSubject), line.RecordedBy);
        Assert.Empty(await PendingAsync(s));

        // Confirmer deux fois n'encaisse pas deux fois.
        var again = await Decide(s, pending.Id, received: true);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("SETTLEMENT_ALREADY_DECIDED", await again.ProblemCodeAsync());
        Assert.Single((await s.HotelFolioViewAsync()).Entries, e => e.Kind == EntryKind.Payment);
    }

    [Fact]
    public async Task Especes_pas_recues_rien_n_est_inscrit_et_le_voyageur_peut_regler_a_nouveau()
    {
        using var s = new BillingScenario(database);
        var first = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        (await Decide(s, first.Id, received: false)).EnsureSuccessStatusCode();

        var folio = await (await s.GuestFolio()).ReadAsync<FolioView>();
        Assert.Equal(100_000, folio.BalanceDue);
        Assert.Null(folio.PendingCash);
        Assert.DoesNotContain(folio.Entries, e => e.Kind == EntryKind.Payment);
        var second = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task Payer_en_ligne_remplace_les_especes_annoncees()
    {
        using var s = new BillingScenario(database, settings: Simulated);
        await s.OnlinePay(100_000);
        (await s.Charge(17_000)).EnsureSuccessStatusCode();
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        (await Settle(s, "WAVE")).EnsureSuccessStatusCode();

        Assert.Empty(await PendingAsync(s));
        Assert.Equal("SETTLEMENT_ALREADY_DECIDED", await (await Decide(s, cash.Id, received: true)).ProblemCodeAsync());
        Assert.Equal(0, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    // ------------------------------------------------------------ Part du séjour, encaissée par Paiement

    private static Task<HttpResponseMessage> Receive(BillingScenario s, Guid id, long counterAmount) =>
        s.Receptionist.PostAsJsonAsync($"{P}/hotel/settlements/{id}/decision", new { received = true, counterAmount });

    [Fact]
    public async Task La_part_du_sejour_vient_de_Paiement_et_rien_ne_compte_deux_fois()
    {
        using var s = new BillingScenario(database);
        (await s.Charge(15_000)).EnsureSuccessStatusCode();
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        var decided = await (await Receive(s, cash.Id, counterAmount: 100_000)).ReadAsync<SettlementView>();

        // Seuls les services sont inscrits ; le séjour reste dû tant que Paiement ne l'a pas annoncé.
        Assert.Equal(SettlementStatus.Received, decided.Status);
        Assert.Equal(115_000, decided.Amount);
        Assert.Equal(100_000, decided.BalanceDue);

        await s.CounterPay(100_000);

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(0, folio.BalanceDue);
        Assert.Equal(115_000, folio.TotalPaid);
        Assert.Equal([-15_000L, -100_000L], folio.Entries.Where(e => e.Kind == EntryKind.Payment).Select(e => e.Amount));
    }

    [Fact]
    public async Task Tout_au_comptoir_n_inscrit_aucune_ligne_ici()
    {
        using var s = new BillingScenario(database);
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        (await Receive(s, cash.Id, counterAmount: 100_000)).EnsureSuccessStatusCode();

        Assert.DoesNotContain((await s.HotelFolioViewAsync()).Entries, e => e.Kind == EntryKind.Payment);
        Assert.Empty(await PendingAsync(s));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100_001)]
    public async Task Une_part_impossible_est_refusee_et_l_annonce_reste(long counterAmount)
    {
        using var s = new BillingScenario(database);
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        var response = await Receive(s, cash.Id, counterAmount);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_AMOUNT", await response.ProblemCodeAsync());
        Assert.Single(await PendingAsync(s));
    }

    // ------------------------------------------------------------ Annoncé, puis payé autrement

    [Fact]
    public async Task Paye_autrement_les_especes_annoncees_tombent()
    {
        using var s = new BillingScenario(database);
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        await s.OnlinePay(100_000);

        Assert.Empty(await PendingAsync(s));
        Assert.Null((await s.HotelFolioViewAsync()).PendingCash);
        // Un « Reçu » parti d'un écran pas encore relu n'inscrit rien.
        Assert.Equal("SETTLEMENT_ALREADY_DECIDED", await (await Decide(s, cash.Id, received: true)).ProblemCodeAsync());
        Assert.Equal(0, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Paye_en_partie_autrement_l_annonce_descend_au_reste()
    {
        using var s = new BillingScenario(database);
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;

        await s.CounterPay(40_000);

        Assert.Equal(60_000, Assert.Single(await PendingAsync(s)).Amount);
        (await Decide(s, cash.Id, received: true)).EnsureSuccessStatusCode();
        Assert.Equal(0, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_service_ajoute_ensuite_ne_change_pas_l_annonce()
    {
        using var s = new BillingScenario(database);
        await Settle(s, "CASH");
        (await s.Charge(15_000)).EnsureSuccessStatusCode();

        await s.CounterPay(5_000);

        // Il reste 110 000, mais le voyageur a annoncé 100 000.
        Assert.Equal(100_000, Assert.Single(await PendingAsync(s)).Amount);
    }

    [Fact]
    public async Task Annule_sans_rien_a_payer_l_annonce_tombe()
    {
        using var s = new BillingScenario(database);
        await Settle(s, "CASH");

        await s.Cancel(paid: 0, refund: 0);

        Assert.Empty(await PendingAsync(s));
    }

    // ------------------------------------------------------------ Barrières

    [Fact]
    public async Task Un_autre_hotel_ne_voit_ni_ne_confirme_les_especes()
    {
        using var s = new BillingScenario(database);
        var cash = (await (await Settle(s, "CASH")).ReadAsync<FolioView>()).PendingCash!;
        using var otherHotel = s.Api.ClientFor(TestTokens.Employee(hotelPublicId: Guid.NewGuid().ToString(), permissions: TestTokens.Receptionist));

        Assert.Empty(await PendingAsync(s, otherHotel));
        var decision = await Decide(s, cash.Id, received: true, who: otherHotel);

        // 404 et non 403 : on ne lui apprend pas que ce règlement existe.
        Assert.Equal(HttpStatusCode.NotFound, decision.StatusCode);
        Assert.Equal("SETTLEMENT_NOT_FOUND", await decision.ProblemCodeAsync());
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_autre_voyageur_ne_peut_rien_annoncer_sur_ce_sejour()
    {
        using var s = new BillingScenario(database);
        using var stranger = s.Api.ClientFor(TestTokens.Client(subject: Guid.NewGuid().ToString()));

        var response = await Settle(s, "CASH", stranger);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
        Assert.Empty(await PendingAsync(s));
    }

    [Fact]
    public async Task Rien_a_regler_quand_tout_est_paye()
    {
        using var s = new BillingScenario(database);
        await s.SettleAsync();

        var response = await Settle(s, "CASH");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOTHING_DUE", await response.ProblemCodeAsync());
    }

    [Theory]
    [InlineData("CARD")]
    [InlineData("")]
    public async Task Un_moyen_inconnu_est_refuse(string method)
    {
        using var s = new BillingScenario(database);

        var response = await Settle(s, method);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
    }
}
