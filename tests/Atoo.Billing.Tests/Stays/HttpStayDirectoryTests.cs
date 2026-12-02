using System.Net;
using System.Text;
using Atoo.Billing.Api.Stays;
using Atoo.Billing.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Tests.Stays;

/// <summary>
/// La lecture d'un séjour chez Réservation : ce qu'on envoie, et surtout ce
/// qu'on refuse de croire. Une réponse douteuse n'entre jamais dans un compte.
/// </summary>
public sealed class HttpStayDirectoryTests
{
    private static readonly Guid Hotel = Guid.NewGuid();
    private static readonly Guid Guest = Guid.NewGuid();

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(respond(request));
        }
    }

    private static (HttpStayDirectory Directory, StubHandler Handler, TestMetrics Metrics) With(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://reservation.atoo.test") };
        var options = Options.Create(new ReservationServiceOptions
        {
            BaseUrl = "https://reservation.atoo.test",
            ServiceKey = TestServiceKeys.Outgoing,
            DepartedStatuses = ["CHECKED_OUT"],
        });
        var metrics = new TestMetrics();
        return (new HttpStayDirectory(http, options, NullLogger<HttpStayDirectory>.Instance, metrics.Metrics), handler, metrics);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Stay(
        string reference = "ATOO-42", string status = "CHECKED_IN", string amount = "100000", string currency = "XOF",
        Guid? hotel = null, Guid? guest = null, string checkOut = "2026-12-05", string? guestName = "Mariam Koné") =>
        $$"""
        {
          "reference": "{{reference}}",
          "establishmentPublicId": "{{hotel ?? Hotel}}",
          "guestPublicId": "{{guest ?? Guest}}",
          "guestName": {{(guestName is null ? "null" : $"\"{guestName}\"")}},
          "establishmentName": "Hôtel Ivoire Lagune",
          "status": "{{status}}",
          "totalAmount": {{amount}},
          "currency": "{{currency}}",
          "checkIn": "2026-12-03",
          "checkOut": "{{checkOut}}"
        }
        """;

    private static async Task<RuleCode> FailureAsync(HttpStayDirectory directory, string reference = "ATOO-42") =>
        (await Assert.ThrowsAsync<RuleException>(() => directory.FindAsync(reference, CancellationToken.None))).Code;

    [Fact]
    public async Task Lit_le_sejour_avec_la_cle_de_service_du_service()
    {
        var (directory, handler, metrics) = With(_ => Json(Stay()));
        using var _ = metrics;

        var stay = await directory.FindAsync("ATOO-42", CancellationToken.None);

        Assert.Equal("/api/v1/internal/reservations/ATOO-42", handler.Last!.RequestUri!.AbsolutePath);
        Assert.Equal(TestServiceKeys.Outgoing, handler.Last.Headers.GetValues(ReservationServiceOptions.ServiceKeyHeader).Single());
        // Aucun jeton d'utilisateur ne part vers Réservation.
        Assert.Null(handler.Last.Headers.Authorization);
        Assert.NotNull(stay);
        Assert.Equal((Hotel, Guest, "Mariam Koné", 100_000L), (stay.EstablishmentId, stay.GuestId, stay.GuestName, stay.TotalAmount));
        Assert.Equal((new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 5)), (stay.StayFrom, stay.StayTo));
        Assert.False(stay.HasDeparted);
    }

    [Theory]
    [InlineData("CHECKED_OUT", true)]
    [InlineData("checked_out", true)]
    [InlineData("CHECKED_IN", false)]
    [InlineData("STATUT_INVENTE", false)]
    public async Task Le_depart_se_lit_dans_le_statut(string status, bool departed)
    {
        var (directory, _, metrics) = With(_ => Json(Stay(status: status)));
        using var _ = metrics;

        Assert.Equal(departed, (await directory.FindAsync("ATOO-42", CancellationToken.None))!.HasDeparted);
    }

    [Fact]
    public async Task La_reference_est_encodee_dans_l_URL()
    {
        var (directory, handler, metrics) = With(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var _ = metrics;

        await directory.FindAsync("../admin", CancellationToken.None);

        Assert.Equal("/api/v1/internal/reservations/..%2Fadmin", handler.Last!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Inexistante_donne_null()
    {
        var (directory, _, metrics) = With(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var _ = metrics;

        Assert.Null(await directory.FindAsync("ATOO-42", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Une_cle_refusee_ou_une_panne_est_une_indisponibilite(HttpStatusCode status)
    {
        var (directory, _, metrics) = With(_ => new HttpResponseMessage(status));
        using var collector = metrics.Collect("atoo.reservation_service.failures");

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
        Assert.Equal(1, collector.GetMeasurementSnapshot().Sum(m => m.Value));
        metrics.Dispose();
    }

    [Fact]
    public async Task Injoignable_est_une_indisponibilite()
    {
        var (directory, _, metrics) = With(_ => throw new HttpRequestException("connexion refusée"));
        using var _ = metrics;

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Theory]
    [InlineData("reference")]
    [InlineData("fraction")]
    [InlineData("negatif")]
    [InlineData("enorme")]
    [InlineData("monnaie")]
    [InlineData("hotel")]
    [InlineData("voyageur")]
    [InlineData("nom")]
    [InlineData("dates")]
    [InlineData("illisible")]
    public async Task Une_reponse_douteuse_n_entre_jamais_dans_un_compte(string flaw)
    {
        var body = flaw switch
        {
            "reference" => Stay(reference: "ATOO-99"),
            "fraction" => Stay(amount: "100000.5"),
            "negatif" => Stay(amount: "-1"),
            "enorme" => Stay(amount: "1000000001"),
            "monnaie" => Stay(currency: "EUR"),
            "hotel" => Stay(hotel: Guid.Empty),
            "voyageur" => Stay(guest: Guid.Empty),
            "nom" => Stay(guestName: null),
            "dates" => Stay(checkOut: "2026-12-01"),
            _ => "{ pas du json",
        };
        var (directory, _, metrics) = With(_ => Json(body));
        using var _ = metrics;

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Fact]
    public async Task Un_nom_trop_long_est_coupe_pas_refuse()
    {
        var (directory, _, metrics) = With(_ => Json(Stay(guestName: new string('a', 300))));
        using var _ = metrics;

        Assert.Equal(200, (await directory.FindAsync("ATOO-42", CancellationToken.None))!.GuestName.Length);
    }
}
