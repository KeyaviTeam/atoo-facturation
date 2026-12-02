using System.Net.Http.Json;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Stays;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Un séjour prêt à jouer : le vrai service sur un vrai PostgreSQL, un
/// voyageur, une réception, un gérant, et les trois services appelants,
/// chacun avec sa clé.
/// </summary>
public sealed class BillingScenario : IDisposable
{
    public const string Prefix = BillingEndpoints.Prefix;

    public BillingScenario(PostgresFixture database, long price = 100_000)
    {
        Api = new BillingApi(database);
        Stay = TestStays.Stay(price: price);
        Api.Stays.Add(Stay);

        Guest = Api.ClientFor(TestTokens.Client());
        Receptionist = Api.ClientFor(TestTokens.Employee());
        Manager = Api.ClientFor(TestTokens.Manager());
        Payment = Api.ServiceClient(TestServiceKeys.Payment);
        StayServices = Api.ServiceClient(TestServiceKeys.StayServices);
        ReservationReader = Api.ServiceClient(TestServiceKeys.Reservation);
    }

    public BillingApi Api { get; }
    public StaySnapshot Stay { get; }
    public string Reference => Stay.Reference;

    public HttpClient Guest { get; }
    public HttpClient Receptionist { get; }
    public HttpClient Manager { get; }
    public HttpClient Payment { get; }
    public HttpClient StayServices { get; }
    public HttpClient ReservationReader { get; }

    // --- Voyageur -------------------------------------------------------

    public Task<HttpResponseMessage> GuestFolio(HttpClient? who = null, string? reference = null) =>
        (who ?? Guest).GetAsync($"{Prefix}/client/stays/{reference ?? Reference}/folio");

    public Task<HttpResponseMessage> GuestInvoice(HttpClient? who = null) =>
        (who ?? Guest).GetAsync($"{Prefix}/client/stays/{Reference}/invoice");

    public Task<HttpResponseMessage> GuestIssueInvoice(HttpClient? who = null) =>
        (who ?? Guest).PostAsJsonAsync($"{Prefix}/client/stays/{Reference}/invoice", new { });

    // --- Hôtel ----------------------------------------------------------

    public Task<HttpResponseMessage> HotelFolio(HttpClient? who = null, string? reference = null) =>
        (who ?? Receptionist).GetAsync($"{Prefix}/hotel/stays/{reference ?? Reference}/folio");

    public async Task<HttpResponseMessage> CounterPay(long amount, string method = "CASH", Guid? key = null, HttpClient? who = null, string? reference = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/hotel/stays/{Reference}/payments")
        {
            Content = JsonContent.Create(new { method, amount, reference }),
        };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return await (who ?? Receptionist).SendAsync(request);
    }

    public Task<HttpResponseMessage> RequestAdjustment(long amount, string reason = "Climatisation en panne", HttpClient? who = null) =>
        (who ?? Receptionist).PostAsJsonAsync($"{Prefix}/hotel/stays/{Reference}/adjustments", new { amount, reason });

    public Task<HttpResponseMessage> Decide(Guid adjustmentId, bool approved, HttpClient? who = null, string? note = null) =>
        (who ?? Manager).PostAsJsonAsync($"{Prefix}/hotel/adjustments/{adjustmentId}/decision", new { approved, note });

    public Task<HttpResponseMessage> HotelIssueInvoice(HttpClient? who = null, object? body = null) =>
        (who ?? Receptionist).PostAsJsonAsync($"{Prefix}/hotel/stays/{Reference}/invoice", body ?? new { });

    public Task<HttpResponseMessage> CreditNote(Guid invoiceId, string reason = "Mauvais payeur", HttpClient? who = null) =>
        (who ?? Manager).PostAsJsonAsync($"{Prefix}/hotel/invoices/{invoiceId}/credit-note", new { reason });

    // --- Services internes ---------------------------------------------

    public Task<HttpResponseMessage> OnlinePay(long amount, Guid? paymentId = null, string provider = "WAVE", HttpClient? who = null) =>
        (who ?? Payment).PostAsJsonAsync($"{Prefix}/internal/stays/{Reference}/payments",
            new { paymentId = paymentId ?? Guid.NewGuid(), provider, amount });

    public Task<HttpResponseMessage> Refund(long amount, Guid? refundId = null, HttpClient? who = null) =>
        (who ?? Payment).PostAsJsonAsync($"{Prefix}/internal/stays/{Reference}/refunds",
            new { refundId = refundId ?? Guid.NewGuid(), provider = "WAVE", amount });

    public Task<HttpResponseMessage> Charge(long amount, string description = "Dîner en chambre", Guid? sourceId = null, HttpClient? who = null) =>
        (who ?? StayServices).PostAsJsonAsync($"{Prefix}/internal/stays/{Reference}/charges",
            new { sourceId = sourceId ?? Guid.NewGuid(), description, amount });

    public Task<HttpResponseMessage> Balance(HttpClient? who = null) =>
        (who ?? ReservationReader).GetAsync($"{Prefix}/internal/stays/{Reference}/balance");

    // --- Lecture ---------------------------------------------------------

    public async Task<FolioView> HotelFolioViewAsync() => await (await HotelFolio()).ReadAsync<FolioView>();

    /// <summary>Paie tout ce qui reste, au comptoir : le séjour devient facturable.</summary>
    public async Task SettleAsync()
    {
        var due = (await HotelFolioViewAsync()).BalanceDue;
        if (due > 0)
        {
            (await CounterPay(due)).EnsureSuccessStatusCode();
        }
    }

    public void Dispose()
    {
        foreach (var client in new[] { Guest, Receptionist, Manager, Payment, StayServices, ReservationReader })
        {
            client.Dispose();
        }
        Api.Dispose();
    }
}
