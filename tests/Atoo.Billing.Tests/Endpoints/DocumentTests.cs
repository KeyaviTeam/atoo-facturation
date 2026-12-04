using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.Billing.Api.Common;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Ce qui sort d'une facture : son annonce <c>invoice.generated</c> (écrite
/// dans l'outbox avec elle) et son PDF, réservé à ceux qui ont le droit de le lire.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class DocumentTests(PostgresFixture database)
{
    /// <summary>Les champs obligatoires de <c>invoice.generated</c> v1 (atoo-contracts).</summary>
    private static readonly string[] ContractFields =
    [
        "documentId", "documentType", "number", "reservationId", "reference", "establishmentId",
        "totalAmount", "currency", "issuedAt", "downloadPath", "contact",
    ];

    private static BillingScenario WithOwnHotel(PostgresFixture database, out Guid hotel)
    {
        hotel = Guid.NewGuid();
        var s = new BillingScenario(database, hotel: hotel);
        s.MoveStaffTo(hotel);
        return s;
    }

    /// <summary>Le séjour est réglé, puis la réception émet la facture en citant cet identifiant de trace.</summary>
    private static async Task<InvoiceView> IssuedAsync(BillingScenario s, string traceId = "essai-facture-1")
    {
        await s.SettleAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BillingScenario.Prefix}/hotel/stays/{s.Reference}/invoice")
        {
            Content = JsonContent.Create(new { }),
        };
        request.Headers.Add(TraceIds.Header, traceId);
        var response = await s.Receptionist.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<InvoiceView>();
    }

    /// <summary>Les messages de l'outbox qui concernent ce séjour, dans l'ordre d'écriture.</summary>
    private async Task<List<OutboxMessage>> OutboxForAsync(string reference)
    {
        await using var db = database.NewContext();
        return await db.Outbox
            .FromSql($"SELECT * FROM outbox_events WHERE payload -> 'data' ->> 'reference' = {reference.ToUpperInvariant()}")
            .OrderBy(m => m.CreatedAt)
            .ToListAsync();
    }

    [Fact]
    public async Task Une_facture_emise_est_annoncee_avec_tout_le_contrat()
    {
        using var s = WithOwnHotel(database, out var hotel);

        var invoice = await IssuedAsync(s, "essai-facture-1");

        var message = Assert.Single(await OutboxForAsync(s.Reference));
        Assert.Equal(("atoo.billing", "invoice.generated.v1", "invoice.generated", "essai-facture-1"),
            (message.Exchange, message.RoutingKey, message.Type, message.CorrelationId));
        Assert.Null(message.PublishedAt);

        using var envelope = JsonDocument.Parse(message.Payload);
        var root = envelope.RootElement;
        Assert.Equal(message.MessageId, root.GetProperty("messageId").GetGuid());
        Assert.Equal(("invoice.generated", 1, "billing-service", "essai-facture-1"),
            (root.GetProperty("type").GetString(), root.GetProperty("version").GetInt32(),
             root.GetProperty("producer").GetString(), root.GetProperty("correlationId").GetString()));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", root.GetProperty("occurredAt").GetString());

        var data = root.GetProperty("data");
        Assert.Equal(ContractFields.Order(), data.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(invoice.Id, data.GetProperty("documentId").GetGuid());
        Assert.Equal(("INVOICE", "F-000001", "XOF", 100_000L),
            (data.GetProperty("documentType").GetString(), data.GetProperty("number").GetString(),
             data.GetProperty("currency").GetString(), data.GetProperty("totalAmount").GetInt64()));
        Assert.Equal(s.Stay.ReservationId, data.GetProperty("reservationId").GetGuid());
        Assert.Equal(hotel, data.GetProperty("establishmentId").GetGuid());
        Assert.Equal(s.Reference.ToUpperInvariant(), data.GetProperty("reference").GetString());
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", data.GetProperty("issuedAt").GetString());
        Assert.Equal(invoice.PdfPath, data.GetProperty("downloadPath").GetString());
        Assert.Equal($"/api/v1/billing/documents/{invoice.Id}/pdf", invoice.PdfPath);

        // Les coordonnées viennent de reservation.confirmed (TestMessages).
        var contact = data.GetProperty("contact");
        Assert.Equal((s.Stay.GuestName, "awa@example.test", "+2250700000000"),
            (contact.GetProperty("name").GetString(), contact.GetProperty("email").GetString(), contact.GetProperty("phone").GetString()));
    }

    [Fact]
    public async Task Redemander_la_facture_ne_l_annonce_pas_deux_fois()
    {
        using var s = WithOwnHotel(database, out _);
        await IssuedAsync(s);

        Assert.Equal(HttpStatusCode.OK, (await s.HotelIssueInvoice()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.HotelIssueInvoice()).StatusCode);

        Assert.Single(await OutboxForAsync(s.Reference));
    }

    [Fact]
    public async Task L_avoir_est_annonce_comme_un_document_a_part()
    {
        using var s = WithOwnHotel(database, out _);
        var invoice = await IssuedAsync(s);

        var cancelled = await (await s.CreditNote(invoice.Id, "Payeur erroné")).ReadAsync<InvoiceView>();

        var messages = await OutboxForAsync(s.Reference);
        Assert.Equal(2, messages.Count);
        // Même instant pour les deux (horloge de test figée) : on les distingue par leur nature.
        var documents = messages.Select(m => JsonDocument.Parse(m.Payload).RootElement.GetProperty("data").Clone()).ToList();
        Assert.Equal(["CREDIT_NOTE", "INVOICE"], documents.Select(d => d.GetProperty("documentType").GetString()).Order());
        var data = documents.Single(d => d.GetProperty("documentType").GetString() == "CREDIT_NOTE");
        Assert.Equal(("AV-000001", 100_000L), (data.GetProperty("number").GetString(), data.GetProperty("totalAmount").GetInt64()));
        Assert.NotEqual(invoice.Id, data.GetProperty("documentId").GetGuid());
        Assert.Equal(cancelled.CreditNote!.PdfPath, data.GetProperty("downloadPath").GetString());
        Assert.Equal(cancelled.PdfPath, invoice.PdfPath);
    }

    [Fact]
    public async Task Sans_coordonnees_connues_le_contact_les_porte_a_null()
    {
        // Réservation prise par téléphone, sans e-mail ni numéro exploitables.
        var hotel = Guid.NewGuid();
        using var s = new BillingScenario(database, hotel: hotel);
        s.MoveStaffTo(hotel);
        var stay = TestStays.Stay(hotel: hotel);
        var confirmed = JsonSerializer.SerializeToNode(TestMessages.Confirmed(stay))!;
        confirmed["contact"] = JsonSerializer.SerializeToNode(new { name = stay.GuestName, email = "pas-un-email", phone = "0707" });
        await s.Api.PublishAsync("reservation.confirmed", confirmed);
        var due = (await (await s.HotelFolio(reference: stay.Reference)).ReadAsync<FolioView>()).BalanceDue;
        await s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.AtCounter(stay, due)));

        (await s.Receptionist.PostAsJsonAsync($"{BillingScenario.Prefix}/hotel/stays/{stay.Reference}/invoice", new { }))
            .EnsureSuccessStatusCode();

        using var envelope = JsonDocument.Parse(Assert.Single(await OutboxForAsync(stay.Reference)).Payload);
        var contact = envelope.RootElement.GetProperty("data").GetProperty("contact");
        Assert.Equal(JsonValueKind.Null, contact.GetProperty("email").ValueKind);
        Assert.Equal(JsonValueKind.Null, contact.GetProperty("phone").ValueKind);
    }

    [Fact]
    public async Task Le_voyageur_et_la_reception_telechargent_le_PDF()
    {
        using var s = WithOwnHotel(database, out _);
        var invoice = await IssuedAsync(s);

        foreach (var who in new[] { s.Guest, s.Receptionist })
        {
            var response = await who.GetAsync(invoice.PdfPath);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("F-000001.pdf", response.Content.Headers.ContentDisposition?.FileName);
            Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString((await response.Content.ReadAsByteArrayAsync())[..5]));
        }
    }

    [Fact]
    public async Task L_avoir_a_son_PDF_et_la_facture_annulee_garde_le_sien()
    {
        using var s = WithOwnHotel(database, out _);
        var invoice = await IssuedAsync(s);
        var cancelled = await (await s.CreditNote(invoice.Id, "Payeur erroné")).ReadAsync<InvoiceView>();

        var creditNote = await s.Guest.GetAsync(cancelled.CreditNote!.PdfPath);
        var original = await s.Receptionist.GetAsync(cancelled.PdfPath);

        Assert.Equal(("AV-000001.pdf", HttpStatusCode.OK), (creditNote.Content.Headers.ContentDisposition?.FileName, creditNote.StatusCode));
        Assert.Equal(("F-000001.pdf", HttpStatusCode.OK), (original.Content.Headers.ContentDisposition?.FileName, original.StatusCode));
    }

    [Fact]
    public async Task Personne_d_autre_ne_lit_le_PDF()
    {
        using var s = WithOwnHotel(database, out var hotel);
        var invoice = await IssuedAsync(s);
        using var stranger = s.Api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));
        using var otherHotel = s.Api.ClientFor(TestTokens.Manager(Guid.NewGuid().ToString()));
        using var housekeeping = s.Api.ClientFor(
            TestTokens.Employee(hotel.ToString(), ["stay.requests"], subject: Guid.NewGuid().ToString()));
        using var anonymous = s.Api.CreateClient();

        // Un document d'un autre est « introuvable », jamais « interdit » : on
        // n'apprend même pas qu'il existe.
        Assert.Equal("INVOICE_NOT_FOUND", await (await stranger.GetAsync(invoice.PdfPath)).ProblemCodeAsync());
        Assert.Equal("INVOICE_NOT_FOUND", await (await otherHotel.GetAsync(invoice.PdfPath)).ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await housekeeping.GetAsync(invoice.PdfPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.ReservationReader.GetAsync(invoice.PdfPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(invoice.PdfPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await s.Guest.GetAsync(BillingEndpoints.DocumentPdfPath(Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task Un_employe_sans_hotel_choisi_ne_lit_pas_le_PDF()
    {
        using var s = WithOwnHotel(database, out _);
        var invoice = await IssuedAsync(s);
        s.Receptionist.DefaultRequestHeaders.Remove(Atoo.Billing.Api.Security.StaffHeaders.Establishment);

        var response = await s.Receptionist.GetAsync(invoice.PdfPath);

        Assert.Equal((HttpStatusCode.Forbidden, "ESTABLISHMENT_REQUIRED"), (response.StatusCode, await response.ProblemCodeAsync()));
    }
}
