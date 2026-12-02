using System.Net;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>Factures et avoirs : émis seulement sur un compte juste, numérotés sans trou, figés.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class InvoiceFlowTests(PostgresFixture database)
{
    /// <summary>Chaque test a son propre hôtel : la numérotation repart de 1.</summary>
    private static BillingScenario WithOwnHotel(PostgresFixture database)
    {
        var s = new BillingScenario(database);
        var hotel = Guid.NewGuid();
        s.Api.Stays.Update(s.Reference, stay => stay with { EstablishmentId = hotel });
        s.Receptionist.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Employee(hotel.ToString()));
        s.Manager.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Manager(hotel.ToString()));
        return s;
    }

    private static async Task<InvoiceView> IssuedAsync(BillingScenario s)
    {
        await s.SettleAsync();
        var response = await s.HotelIssueInvoice();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<InvoiceView>();
    }

    [Fact]
    public async Task Pas_de_facture_tant_qu_il_reste_a_payer()
    {
        using var s = WithOwnHotel(database);

        var response = await s.HotelIssueInvoice();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("BALANCE_NOT_SETTLED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task La_facture_reprend_tout_le_compte()
    {
        using var s = WithOwnHotel(database);
        (await s.OnlinePay(30_000)).EnsureSuccessStatusCode();
        (await s.Charge(12_000)).EnsureSuccessStatusCode();

        var invoice = await IssuedAsync(s);

        Assert.Equal("F-000001", invoice.Number);
        Assert.Equal(InvoiceStatus.Issued, invoice.Status);
        Assert.Equal((112_000L, 112_000L), (invoice.TotalCharges, invoice.TotalPaid));
        Assert.Equal([EntryKind.Stay, EntryKind.Payment, EntryKind.Service, EntryKind.Payment], invoice.Lines.Select(l => l.Kind));
        Assert.Equal("Awa Traoré", invoice.PayerName);
        Assert.Equal("Hôtel Ivoire Lagune", invoice.EstablishmentName);
        Assert.Equal(FolioStatus.Invoiced, (await s.HotelFolioViewAsync()).Status);
    }

    [Fact]
    public async Task Le_voyageur_ne_voit_pas_quel_employe_a_facture()
    {
        using var s = WithOwnHotel(database);
        var issued = await IssuedAsync(s);

        var seenByGuest = await (await s.GuestInvoice()).ReadAsync<InvoiceView>();

        Assert.Equal(Guid.Parse(TestTokens.EmployeeSubject), issued.IssuedBy);
        Assert.Equal(issued.Number, seenByGuest.Number);
        Assert.Null(seenByGuest.IssuedBy);
    }

    [Fact]
    public async Task Redemander_la_facture_rend_la_meme()
    {
        using var s = WithOwnHotel(database);
        var first = await IssuedAsync(s);

        var again = await s.HotelIssueInvoice();

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.Id, (await again.ReadAsync<InvoiceView>()).Id);
    }

    [Fact]
    public async Task Deux_emissions_au_meme_instant_donnent_une_seule_facture_et_aucun_trou()
    {
        using var s = WithOwnHotel(database);
        await s.SettleAsync();

        var responses = await Task.WhenAll(s.HotelIssueInvoice(), s.HotelIssueInvoice(), s.HotelIssueInvoice());

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));
        var numbers = await Task.WhenAll(responses.Select(async r => (await r.ReadAsync<InvoiceView>()).Number));
        Assert.All(numbers, n => Assert.Equal("F-000001", n));

        // Le numéro suivant de l'hôtel est bien 2 : les essais perdants n'en ont pas consommé.
        var invoice = await (await s.HotelIssueInvoice()).ReadAsync<InvoiceView>();
        (await s.CreditNote(invoice.Id)).EnsureSuccessStatusCode();
        var next = await (await s.HotelIssueInvoice()).ReadAsync<InvoiceView>();
        Assert.Equal("F-000002", next.Number);
    }

    [Fact]
    public async Task Une_facture_exige_le_prix_a_jour()
    {
        using var s = WithOwnHotel(database);
        await s.SettleAsync();
        s.Api.Stays.IsDown = true;

        var response = await s.HotelIssueInvoice();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Une_prolongation_juste_avant_la_facture_bloque_jusqu_au_paiement()
    {
        using var s = WithOwnHotel(database);
        await s.SettleAsync();
        s.Api.Stays.Update(s.Reference, stay => stay with { TotalAmount = 150_000 });

        var response = await s.HotelIssueInvoice();

        Assert.Equal("BALANCE_NOT_SETTLED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_sejour_sans_rien_a_facturer_n_a_pas_de_facture()
    {
        using var s = WithOwnHotel(database);
        s.Api.Stays.Update(s.Reference, stay => stay with { TotalAmount = 0 });

        Assert.Equal("NOTHING_TO_INVOICE", await (await s.HotelIssueInvoice()).ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_compte_facture_refuse_encaissements_services_et_corrections()
    {
        using var s = WithOwnHotel(database);
        await IssuedAsync(s);

        Assert.Equal("FOLIO_CLOSED", await (await s.Charge(5_000)).ProblemCodeAsync());
        Assert.Equal("FOLIO_CLOSED", await (await s.RequestAdjustment(-1_000)).ProblemCodeAsync());
        // Encaisser : il n'y a de toute façon plus rien à payer.
        Assert.Equal(HttpStatusCode.Conflict, (await s.CounterPay(1)).StatusCode);
    }

    [Fact]
    public async Task Le_payeur_peut_etre_une_societe()
    {
        using var s = WithOwnHotel(database);
        await s.SettleAsync();

        var invoice = await (await s.HotelIssueInvoice(body: new { payerName = "Orange Côte d'Ivoire", payerTaxId = "CI-0012345" }))
            .ReadAsync<InvoiceView>();

        Assert.Equal(("Orange Côte d'Ivoire", "CI-0012345", "Awa Traoré"), (invoice.PayerName, invoice.PayerTaxId, invoice.GuestName));
    }

    [Fact]
    public async Task La_facture_emise_ne_change_plus_quand_la_reservation_change()
    {
        using var s = WithOwnHotel(database);
        var issued = await IssuedAsync(s);
        s.Api.Stays.Update(s.Reference, stay => stay with { GuestName = "Awa Koné", EstablishmentName = "Nouveau nom" });
        await s.HotelFolio();

        var invoice = await (await s.Receptionist.GetAsync($"{BillingScenario.Prefix}/hotel/invoices/{issued.Id}")).ReadAsync<InvoiceView>();

        Assert.Equal(("Awa Traoré", "Hôtel Ivoire Lagune"), (invoice.GuestName, invoice.EstablishmentName));
    }

    [Fact]
    public async Task Le_voyageur_obtient_sa_facture_lui_meme_apres_son_depart()
    {
        using var s = WithOwnHotel(database);
        await s.SettleAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await s.GuestInvoice()).StatusCode);

        var early = await s.GuestIssueInvoice();
        Assert.Equal("STAY_NOT_DEPARTED", await early.ProblemCodeAsync());

        s.Api.Stays.Update(s.Reference, stay => stay with { HasDeparted = true });
        var issued = await s.GuestIssueInvoice();
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var view = await issued.ReadAsync<InvoiceView>();
        // Ce qui ne regarde que l'hôtel n'est pas montré au voyageur.
        Assert.Null(view.IssuedBy);

        var read = await s.GuestInvoice();
        Assert.Equal(view.Number, (await read.ReadAsync<InvoiceView>()).Number);
    }

    [Fact]
    public async Task Le_voyageur_ne_lit_pas_la_facture_d_un_autre()
    {
        using var s = WithOwnHotel(database);
        await IssuedAsync(s);
        using var stranger = s.Api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.NoContent, (await s.GuestInvoice(stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestIssueInvoice(stranger)).StatusCode);
    }

    [Fact]
    public async Task Un_autre_hotel_ne_lit_ni_n_annule_la_facture()
    {
        using var s = WithOwnHotel(database);
        var invoice = await IssuedAsync(s);
        using var otherManager = s.Api.ClientFor(TestTokens.Manager(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.NotFound, (await otherManager.GetAsync($"{BillingScenario.Prefix}/hotel/invoices/{invoice.Id}")).StatusCode);
        Assert.Equal("INVOICE_NOT_FOUND", await (await s.CreditNote(invoice.Id, who: otherManager)).ProblemCodeAsync());
        var list = await (await otherManager.GetAsync($"{BillingScenario.Prefix}/hotel/invoices")).ReadAsync<List<InvoiceSummaryView>>();
        Assert.DoesNotContain(list, i => i.Id == invoice.Id);
    }

    [Fact]
    public async Task L_avoir_annule_rouvre_et_permet_une_nouvelle_facture()
    {
        using var s = WithOwnHotel(database);
        var invoice = await IssuedAsync(s);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.CreditNote(invoice.Id, who: s.Receptionist)).StatusCode);

        var cancelled = await (await s.CreditNote(invoice.Id, "Payeur erroné")).ReadAsync<InvoiceView>();
        Assert.Equal(InvoiceStatus.Cancelled, cancelled.Status);
        Assert.Equal(("AV-000001", "Payeur erroné"), (cancelled.CreditNote!.Number, cancelled.CreditNote.Reason));
        Assert.Equal(FolioStatus.Open, (await s.HotelFolioViewAsync()).Status);
        Assert.Equal("INVOICE_ALREADY_CANCELLED", await (await s.CreditNote(invoice.Id)).ProblemCodeAsync());

        // Le compte rouvert se corrige, puis se refacture sous un nouveau numéro.
        (await s.Charge(5_000)).EnsureSuccessStatusCode();
        await s.SettleAsync();
        var second = await (await s.HotelIssueInvoice()).ReadAsync<InvoiceView>();
        Assert.Equal(("F-000002", 105_000L), (second.Number, second.TotalCharges));

        var list = await (await s.Receptionist.GetAsync($"{BillingScenario.Prefix}/hotel/invoices")).ReadAsync<List<InvoiceSummaryView>>();
        Assert.Equal(["F-000002", "F-000001"], list.Select(i => i.Number));
        Assert.Equal("AV-000001", list[1].CreditNoteNumber);
    }

    [Fact]
    public async Task Un_avoir_exige_un_motif()
    {
        using var s = WithOwnHotel(database);
        var invoice = await IssuedAsync(s);

        var response = await s.CreditNote(invoice.Id, " ");

        Assert.Equal("REASON_REQUIRED", await response.ProblemCodeAsync());
    }
}
