using System.Net.Http.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Messaging;
using Atoo.Billing.Api.Security;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Un séjour prêt à jouer : le vrai service sur un vrai PostgreSQL, une
/// réservation confirmée (par message, comme en vrai), un voyageur, une
/// réception, un gérant, et les trois services appelants, chacun avec le
/// jeton de son compte de service.
/// </summary>
public sealed class BillingScenario : IDisposable
{
    public const string Prefix = BillingEndpoints.Prefix;
    public const string InternalPrefix = BillingEndpoints.InternalPrefix;

    /// <param name="hotel">Hôtel du séjour ; celui des jetons de test par défaut.</param>
    /// <param name="settings">Réglages en plus du service (RabbitMQ activé, par exemple).</param>
    public BillingScenario(
        PostgresFixture database, long price = 100_000, Guid? hotel = null, IReadOnlyDictionary<string, string>? settings = null)
    {
        Api = new BillingApi(database, settings);
        Stay = TestStays.Stay(price: price, hotel: hotel);
        Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(Stay)).GetAwaiter().GetResult();

        Guest = Api.ClientFor(TestTokens.Client());
        Receptionist = Api.ClientFor(TestTokens.Employee());
        Manager = Api.ClientFor(TestTokens.Manager());
        Payment = Api.ServiceClient(TestTokens.Service("paiement-service"));
        StayServices = Api.ServiceClient(TestTokens.Service("sejour-service"));
        ReservationReader = Api.ServiceClient(TestTokens.Service("hebergement-service"));
    }

    public BillingApi Api { get; }
    public ConfirmedStay Stay { get; }
    public string Reference => Stay.Reference;

    public HttpClient Guest { get; }
    public HttpClient Receptionist { get; }
    public HttpClient Manager { get; }
    /// <summary>Jeton de paiement-service : plus aucune route HTTP ne l'accepte (il passe par messages).</summary>
    public HttpClient Payment { get; }
    public HttpClient StayServices { get; }
    public HttpClient ReservationReader { get; }

    /// <summary>
    /// La réception et le gérant travaillent désormais pour un autre hôtel :
    /// leurs droits y sont enregistrés, et leur appli envoie ce nouvel hôtel.
    /// </summary>
    public void MoveStaffTo(Guid hotel)
    {
        Api.GrantAsync(hotel, Guid.Parse(TestTokens.EmployeeSubject), TestTokens.Receptionist).GetAwaiter().GetResult();
        Api.GrantAsync(hotel, Guid.Parse(TestTokens.ManagerSubject), TestTokens.ManagerPermissions).GetAwaiter().GetResult();
        foreach (var client in new[] { Receptionist, Manager })
        {
            client.DefaultRequestHeaders.Remove(StaffHeaders.Establishment);
            client.DefaultRequestHeaders.Add(StaffHeaders.Establishment, hotel.ToString());
        }
    }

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

    public Task<HttpResponseMessage> RequestAdjustment(long amount, string reason = "Climatisation en panne", HttpClient? who = null) =>
        (who ?? Receptionist).PostAsJsonAsync($"{Prefix}/hotel/stays/{Reference}/adjustments", new { amount, reason });

    public Task<HttpResponseMessage> Decide(Guid adjustmentId, bool approved, HttpClient? who = null, string? note = null) =>
        (who ?? Manager).PostAsJsonAsync($"{Prefix}/hotel/adjustments/{adjustmentId}/decision", new { approved, note });

    public Task<HttpResponseMessage> HotelIssueInvoice(HttpClient? who = null, object? body = null) =>
        (who ?? Receptionist).PostAsJsonAsync($"{Prefix}/hotel/stays/{Reference}/invoice", body ?? new { });

    public Task<HttpResponseMessage> CreditNote(Guid invoiceId, string reason = "Mauvais payeur", HttpClient? who = null) =>
        (who ?? Manager).PostAsJsonAsync($"{Prefix}/hotel/invoices/{invoiceId}/credit-note", new { reason });

    // --- Messages des autres services ----------------------------------

    /// <summary><c>payment.succeeded</c> : paiement en ligne reçu par Paiement.</summary>
    public Task<MessageOutcome> OnlinePay(long amount, Guid? paymentId = null, string provider = "WAVE") =>
        Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(Stay, amount, paymentId, provider)));

    /// <summary><c>payment.succeeded</c> au comptoir : la réception a encaissé, Paiement le rapporte.</summary>
    public Task<MessageOutcome> CounterPay(long amount, CounterMethod method = CounterMethod.Cash, string? receipt = null) =>
        Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.AtCounter(Stay, amount, method, receipt)));

    /// <summary><c>payment.refunded</c> : argent rendu au voyageur.</summary>
    public Task<MessageOutcome> Refund(long amount, Guid? refundId = null) =>
        Api.PublishAsync("payment.refunded", TestMessages.Refunded(TestStays.Refund(Stay, amount, refundId)));

    public Task<MessageOutcome> CheckIn() => Api.PublishAsync("stay.checked_in", TestMessages.CheckedIn(Stay));

    /// <summary><c>stay.checked_out</c> : le voyageur est parti, il peut obtenir sa facture.</summary>
    public Task<MessageOutcome> CheckOut() => Api.PublishAsync("stay.checked_out", TestMessages.CheckedOut(Stay));

    /// <summary><c>stay.extended</c> : l'hôtel prolonge le séjour (sans nuit : départ tardif).</summary>
    public Task<MessageOutcome> Extend(int addedNights, long addedAmount, long total) =>
        Api.PublishAsync("stay.extended", TestMessages.Extended(Stay, addedNights, addedAmount, total));

    public Task<MessageOutcome> Cancel(long paid, long refund) =>
        Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(Stay, paid, refund));

    // --- Services internes (HTTP) --------------------------------------

    public Task<HttpResponseMessage> Charge(long amount, string description = "Dîner en chambre", Guid? sourceId = null, HttpClient? who = null) =>
        (who ?? StayServices).PostAsJsonAsync($"{InternalPrefix}/stays/{Reference}/charges",
            new { sourceId = sourceId ?? Guid.NewGuid(), description, amount });

    public Task<HttpResponseMessage> Balance(HttpClient? who = null) =>
        (who ?? ReservationReader).GetAsync($"{InternalPrefix}/stays/{Reference}/balance");

    // --- Lecture ---------------------------------------------------------

    public async Task<FolioView> HotelFolioViewAsync() => await (await HotelFolio()).ReadAsync<FolioView>();

    /// <summary>Paie tout ce qui reste, au comptoir : le séjour devient facturable.</summary>
    public async Task SettleAsync()
    {
        var due = (await HotelFolioViewAsync()).BalanceDue;
        if (due > 0)
        {
            await CounterPay(due);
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
