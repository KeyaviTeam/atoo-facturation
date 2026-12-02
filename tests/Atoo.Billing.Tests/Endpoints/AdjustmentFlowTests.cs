using System.Net;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>Les corrections : la réception demande, un autre décide.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class AdjustmentFlowTests(PostgresFixture database)
{
    private static async Task<AdjustmentView> RequestedAsync(BillingScenario s, long amount, HttpClient? who = null)
    {
        var response = await s.RequestAdjustment(amount, who: who);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<AdjustmentView>();
    }

    [Fact]
    public async Task Une_correction_ne_change_le_compte_qu_une_fois_approuvee()
    {
        using var s = new BillingScenario(database);

        var adjustment = await RequestedAsync(s, -10_000);
        Assert.Equal(AdjustmentStatus.Pending, adjustment.Status);
        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);

        var decided = await (await s.Decide(adjustment.Id, approved: true, note: "Accordé")).ReadAsync<AdjustmentView>();

        Assert.Equal(AdjustmentStatus.Approved, decided.Status);
        Assert.Equal(Guid.Parse(TestTokens.ManagerSubject), decided.ReviewedBy);
        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(90_000, folio.BalanceDue);
        var line = Assert.Single(folio.Entries, e => e.Kind == EntryKind.Adjustment);
        Assert.Equal(Guid.Parse(TestTokens.ManagerSubject), line.RecordedBy);
    }

    /// <summary>
    /// La liste des corrections d'un séjour ne passe pas par Réservation :
    /// le filtre par hôtel est la seule barrière. Un autre hôtel ne voit rien.
    /// </summary>
    [Fact]
    public async Task Un_autre_hotel_ne_voit_pas_les_corrections_du_sejour()
    {
        using var s = new BillingScenario(database);
        await RequestedAsync(s, -5_000);
        using var otherHotel = s.Api.ClientFor(TestTokens.Employee(hotelPublicId: Guid.NewGuid().ToString(), permissions: TestTokens.Receptionist));

        var path = $"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/adjustments";
        var seenByOther = await (await otherHotel.GetAsync(path)).ReadAsync<List<AdjustmentView>>();
        var seenByOwn = await (await s.Receptionist.GetAsync(path)).ReadAsync<List<AdjustmentView>>();

        Assert.Empty(seenByOther);
        Assert.Single(seenByOwn);
    }

    [Fact]
    public async Task Le_gerant_d_un_autre_hotel_n_a_rien_a_approuver_ici()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, -5_000);
        using var otherManager = s.Api.ClientFor(TestTokens.Manager(hotelPublicId: Guid.NewGuid().ToString()));

        var pending = await (await otherManager.GetAsync($"{BillingScenario.Prefix}/hotel/adjustments")).ReadAsync<List<AdjustmentView>>();
        var decision = await s.Decide(adjustment.Id, approved: true, who: otherManager);

        Assert.Empty(pending);
        Assert.Equal(HttpStatusCode.NotFound, decision.StatusCode);
        Assert.Equal("ADJUSTMENT_NOT_FOUND", await decision.ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_correction_refusee_ne_change_rien()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, 5_000);

        (await s.Decide(adjustment.Id, approved: false, note: "Pas de minibar dans cette chambre")).EnsureSuccessStatusCode();

        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_receptionniste_ne_decide_pas()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, -10_000);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Decide(adjustment.Id, true, s.Receptionist)).StatusCode);
    }

    [Fact]
    public async Task Le_gerant_ne_s_approuve_pas_lui_meme_mais_peut_retirer_sa_demande()
    {
        using var s = new BillingScenario(database);
        var own = await RequestedAsync(s, -10_000, s.Manager);

        var approve = await s.Decide(own.Id, approved: true);
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("SELF_APPROVAL_FORBIDDEN", await approve.ProblemCodeAsync());

        Assert.Equal(HttpStatusCode.OK, (await s.Decide(own.Id, approved: false)).StatusCode);
    }

    [Fact]
    public async Task Une_correction_ne_se_decide_qu_une_fois_meme_a_deux_au_meme_instant()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, -10_000);
        using var owner = s.Api.ClientFor(TestTokens.Employee(isOwner: true, subject: Guid.NewGuid().ToString()));

        var responses = await Task.WhenAll(s.Decide(adjustment.Id, true), s.Decide(adjustment.Id, true, owner));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var second = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK);
        Assert.Equal("ADJUSTMENT_ALREADY_DECIDED", await second.ProblemCodeAsync());
        // Une seule ligne de correction.
        Assert.Equal(90_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_gerant_d_un_autre_hotel_ne_trouve_pas_la_correction()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, -10_000);
        using var otherManager = s.Api.ClientFor(TestTokens.Manager(Guid.NewGuid().ToString()));

        var response = await s.Decide(adjustment.Id, true, otherManager);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("ADJUSTMENT_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_gerant_voit_ce_qui_attend_sa_decision()
    {
        using var s = new BillingScenario(database);
        var pending = await RequestedAsync(s, -1_000);
        var decided = await RequestedAsync(s, -2_000);
        (await s.Decide(decided.Id, false)).EnsureSuccessStatusCode();

        var list = await (await s.Manager.GetAsync($"{BillingScenario.Prefix}/hotel/adjustments")).ReadAsync<List<AdjustmentView>>();

        Assert.Contains(list, a => a.Id == pending.Id);
        Assert.DoesNotContain(list, a => a.Id == decided.Id);
        Assert.All(list, a => Assert.Equal(AdjustmentStatus.Pending, a.Status));
    }

    [Fact]
    public async Task La_reception_voit_les_corrections_du_sejour()
    {
        using var s = new BillingScenario(database);
        await RequestedAsync(s, -1_000);

        var list = await (await s.Receptionist.GetAsync($"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/adjustments"))
            .ReadAsync<List<AdjustmentView>>();

        Assert.Single(list);
    }

    [Theory]
    [InlineData(0L, "Motif", "INVALID_AMOUNT")]
    [InlineData(1_000L, "", "REASON_REQUIRED")]
    public async Task Une_correction_mal_formee_est_refusee(long amount, string reason, string code)
    {
        using var s = new BillingScenario(database);

        var response = await s.RequestAdjustment(amount, reason);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Approuver_apres_facturation_est_refuse_et_rien_ne_change()
    {
        using var s = new BillingScenario(database);
        var adjustment = await RequestedAsync(s, -10_000);
        await s.SettleAsync();
        (await s.HotelIssueInvoice()).EnsureSuccessStatusCode();

        var response = await s.Decide(adjustment.Id, true);

        Assert.Equal("FOLIO_CLOSED", await response.ProblemCodeAsync());
        var list = await (await s.Receptionist.GetAsync($"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/adjustments"))
            .ReadAsync<List<AdjustmentView>>();
        Assert.Equal(AdjustmentStatus.Pending, Assert.Single(list).Status);
    }
}
