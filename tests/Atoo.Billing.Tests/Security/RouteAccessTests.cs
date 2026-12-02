using System.Net;
using System.Net.Http.Json;
using Atoo.Billing.Tests.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Chaque route, appelée par chaque type d'appelant. Ce test vérifie le
/// BRANCHEMENT des politiques sur les routes ; ce que fait chaque politique
/// est testé à part (<see cref="PolicyTests"/>, <see cref="ServiceKeyTests"/>).
/// </summary>
/// <remarks>
/// Pour un appelant autorisé, on vérifie seulement qu'il n'est PAS refusé à
/// l'entrée (ni 401 ni 403) : la suite (400, 404, 409…) relève des règles
/// métier, testées ailleurs.
/// </remarks>
[Collection(PostgresTestGroup.Name)]
public sealed class RouteAccessTests(PostgresFixture database)
{
    /// <summary>Les appelants possibles.</summary>
    public enum Caller
    {
        Anonymous,
        Guest,
        Receptionist,
        Manager,
        Housekeeping,
        AtooAgent,
        PaymentService,
        StayServicesService,
        ReservationService,
    }

    private static readonly Caller[] People = [Caller.Guest, Caller.Receptionist, Caller.Manager, Caller.Housekeeping, Caller.AtooAgent];
    private static readonly Caller[] Services = [Caller.PaymentService, Caller.StayServicesService, Caller.ReservationService];

    /// <summary>Une route, et qui a le droit d'y entrer.</summary>
    private sealed record Route(string Name, HttpMethod Method, string Path, Caller[] Allowed)
    {
        /// <summary>Route interne : seule une clé de service peut s'y authentifier.</summary>
        public bool IsInternal => Path.Contains("/internal/", StringComparison.Ordinal);
    }

    private static readonly string Ref = "ACCES-" + Guid.NewGuid().ToString("N")[..8];
    private static readonly string Id = Guid.NewGuid().ToString();
    private const string P = BillingScenario.Prefix;

    private static readonly Caller[] GuestOnly = [Caller.Guest];
    private static readonly Caller[] Collectors = [Caller.Receptionist, Caller.Manager];
    private static readonly Caller[] Managers = [Caller.Manager];

    private static readonly Route[] Routes =
    [
        new("client folio", HttpMethod.Get, $"{P}/client/stays/{Ref}/folio", GuestOnly),
        new("client facture (lire)", HttpMethod.Get, $"{P}/client/stays/{Ref}/invoice", GuestOnly),
        new("client facture (émettre)", HttpMethod.Post, $"{P}/client/stays/{Ref}/invoice", GuestOnly),
        new("hôtel folio", HttpMethod.Get, $"{P}/hotel/stays/{Ref}/folio", Collectors),
        new("hôtel caisse", HttpMethod.Post, $"{P}/hotel/stays/{Ref}/payments", Collectors),
        new("hôtel corrections (lire)", HttpMethod.Get, $"{P}/hotel/stays/{Ref}/adjustments", Collectors),
        new("hôtel corrections (demander)", HttpMethod.Post, $"{P}/hotel/stays/{Ref}/adjustments", Collectors),
        new("hôtel facture (émettre)", HttpMethod.Post, $"{P}/hotel/stays/{Ref}/invoice", Collectors),
        new("hôtel factures (liste)", HttpMethod.Get, $"{P}/hotel/invoices", Collectors),
        new("hôtel facture (lire)", HttpMethod.Get, $"{P}/hotel/invoices/{Id}", Collectors),
        new("gérant corrections en attente", HttpMethod.Get, $"{P}/hotel/adjustments", Managers),
        new("gérant décision", HttpMethod.Post, $"{P}/hotel/adjustments/{Id}/decision", Managers),
        new("gérant avoir", HttpMethod.Post, $"{P}/hotel/invoices/{Id}/credit-note", Managers),
        new("interne paiement", HttpMethod.Post, $"{P}/internal/stays/{Ref}/payments", [Caller.PaymentService]),
        new("interne remboursement", HttpMethod.Post, $"{P}/internal/stays/{Ref}/refunds", [Caller.PaymentService]),
        new("interne service", HttpMethod.Post, $"{P}/internal/stays/{Ref}/charges", [Caller.StayServicesService]),
        new("interne reste dû", HttpMethod.Get, $"{P}/internal/stays/{Ref}/balance", [Caller.ReservationService]),
    ];

    public static TheoryData<string> RouteNames => new(Routes.Select(r => r.Name));

    [Theory]
    [MemberData(nameof(RouteNames))]
    public async Task Seuls_les_appelants_prevus_entrent(string routeName)
    {
        var route = Routes.Single(r => r.Name == routeName);
        using var api = new BillingApi(database);

        foreach (var caller in Enum.GetValues<Caller>())
        {
            using var client = ClientOf(api, caller);
            using var request = new HttpRequestMessage(route.Method, route.Path);
            if (route.Method == HttpMethod.Post)
            {
                request.Content = JsonContent.Create(new { });
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            }

            var status = (await client.SendAsync(request)).StatusCode;

            if (route.Allowed.Contains(caller))
            {
                Assert.True(status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden),
                    $"{route.Name} : {caller} devrait entrer, reçu {(int)status}.");
            }
            else
            {
                Assert.True(status == Refusal(route, caller),
                    $"{route.Name} : {caller} devrait être refusé ({(int)Refusal(route, caller)}), reçu {(int)status}.");
            }
        }
    }

    /// <summary>
    /// 401 : l'appelant n'est pas reconnu POUR CETTE ROUTE (sans rien, une
    /// personne sur une route interne, un service sur une route de personne).
    /// 403 : reconnu, mais sans le droit.
    /// </summary>
    private static HttpStatusCode Refusal(Route route, Caller caller)
    {
        if (caller == Caller.Anonymous)
        {
            return HttpStatusCode.Unauthorized;
        }
        var recognised = route.IsInternal ? Services.Contains(caller) : People.Contains(caller);
        return recognised ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized;
    }

    private static HttpClient ClientOf(BillingApi api, Caller caller) => caller switch
    {
        Caller.Anonymous => api.CreateClient(),
        Caller.Guest => api.ClientFor(TestTokens.Client()),
        Caller.Receptionist => api.ClientFor(TestTokens.Employee()),
        Caller.Manager => api.ClientFor(TestTokens.Manager()),
        Caller.Housekeeping => api.ClientFor(TestTokens.Employee(permissions: ["stay.requests", "calls.answer"])),
        Caller.AtooAgent => api.ClientFor(TestTokens.Backoffice(["support.conversations", "billing.collect", "billing.adjust"])),
        Caller.PaymentService => api.ServiceClient(TestServiceKeys.Payment),
        Caller.StayServicesService => api.ServiceClient(TestServiceKeys.StayServices),
        Caller.ReservationService => api.ServiceClient(TestServiceKeys.Reservation),
        _ => throw new ArgumentOutOfRangeException(nameof(caller)),
    };
}
