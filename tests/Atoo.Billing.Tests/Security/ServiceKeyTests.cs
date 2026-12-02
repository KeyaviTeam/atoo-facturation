using System.Net;
using Atoo.Billing.Api.Common;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Security;
using Atoo.Billing.Api.Stays;
using Atoo.Billing.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Les routes internes ne s'ouvrent qu'avec une clé de service connue. Ces
/// tests s'arrêtent tous AVANT la base : un refus ne coûte rien au serveur.
/// </summary>
public sealed class ServiceKeyTests(BillingApiFactory factory) : IClassFixture<BillingApiFactory>
{
    private const string PaymentsUrl = "/api/v1/billing/internal/stays/ATOO-42/payments";

    private async Task<HttpResponseMessage> PostWithKeys(params string[] keys)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, PaymentsUrl)
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        if (keys.Length > 0)
        {
            request.Headers.TryAddWithoutValidation(ReservationServiceOptions.ServiceKeyHeader, keys);
        }
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Sans_cle_la_route_interne_est_fermee()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWithKeys()).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("une-cle-inventee-par-un-curieux-0123456789")]
    // L'empreinte elle-même (ce que contient la configuration) n'est pas la clé.
    [InlineData("hash")]
    public async Task Une_cle_inconnue_est_refusee(string key)
    {
        var sent = key == "hash" ? ServiceKeyHandler.Fingerprint(TestServiceKeys.Payment) : key;

        var response = await PostWithKeys(sent);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Une_cle_a_peine_differente_est_refusee()
    {
        var almost = TestServiceKeys.Payment[..^1] + "X";

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWithKeys(almost)).StatusCode);
    }

    [Fact]
    public async Task Deux_cles_dans_la_meme_requete_sont_refusees()
    {
        // Une bonne clé noyée parmi d'autres ne doit pas passer.
        var response = await PostWithKeys("cle-bidon-0123456789-0123456789-01", TestServiceKeys.Payment);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_d_utilisateur_n_ouvre_pas_une_route_interne()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Employee(isOwner: true));

        var response = await client.PostAsync(PaymentsUrl, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_qui_s_attribue_un_droit_de_service_n_ouvre_rien()
    {
        // Un jeton parfaitement signé qui contient le claim posé par la clé de
        // service : les routes internes ne regardent QUE la clé, jamais le jeton.
        var claims = TestTokens.EmployeeClaims(isOwner: true);
        claims[ServiceKeyHandler.ScopeClaim] = ServiceScopes.Payments;
        claims[ServiceKeyHandler.ServiceClaim] = "payment";
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Sign(claims));

        var response = await client.PostAsync(PaymentsUrl, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Une_cle_refusee_est_comptee()
    {
        using var collector = TestMetrics.Collect(factory.Services, "atoo.billing.service_key.rejected");

        await PostWithKeys("une-autre-cle-inventee-0123456789-012345");

        Assert.Equal(1, collector.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task Un_navigateur_ne_peut_pas_envoyer_de_cle_de_service()
    {
        using var client = factory.CreateClient();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, PaymentsUrl);
        preflight.Headers.Add("Origin", BillingApiFactory.AllowedOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", ReservationServiceOptions.ServiceKeyHeader);

        var response = await client.SendAsync(preflight);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Headers")
            && response.Headers.GetValues("Access-Control-Allow-Headers")
                .Any(h => h.Contains(ReservationServiceOptions.ServiceKeyHeader, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Un_navigateur_autorise_peut_envoyer_la_cle_d_idempotence()
    {
        using var client = factory.CreateClient();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/billing/hotel/stays/ATOO-42/payments");
        preflight.Headers.Add("Origin", BillingApiFactory.AllowedOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,idempotency-key");

        var response = await client.SendAsync(preflight);

        Assert.Contains("idempotency-key", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")),
            StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Une configuration de clés ou de Réservation incohérente empêche le
/// démarrage : mieux vaut un service arrêté qu'une porte entrouverte.
/// </summary>
public sealed class ServiceKeyConfigurationTests
{
    private static readonly string GoodHash = ServiceKeyHandler.Fingerprint(TestServiceKeys.Payment);

    private static void ValidateStartup(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Atoo:Jwt:Secret"] = TestTokens.Secret,
                ["Atoo:Jwt:Issuer"] = TestTokens.Issuer,
                ["ReservationService:BaseUrl"] = "https://reservation.atoo.test",
                ["ReservationService:ServiceKey"] = TestServiceKeys.Outgoing,
            }.Concat(settings).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton<BillingMetrics>();
        services.AddAtooAuthentication(configuration);
        services.AddBilling(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    private static Dictionary<string, string?> Caller(int index, string name, string hash, string scope) => new()
    {
        [$"Atoo:InternalCallers:Callers:{index}:Name"] = name,
        [$"Atoo:InternalCallers:Callers:{index}:KeySha256"] = hash,
        [$"Atoo:InternalCallers:Callers:{index}:Scopes:0"] = scope,
    };

    [Fact]
    public void Une_configuration_correcte_demarre()
    {
        ValidateStartup(Caller(0, "payment", GoodHash, ServiceScopes.Payments));
    }

    [Fact]
    public void Sans_aucun_appelant_le_service_demarre_routes_internes_fermees()
    {
        ValidateStartup([]);
    }

    [Theory]
    [InlineData("payment", "pas-une-empreinte", ServiceScopes.Payments)]
    [InlineData("payment", "abc", ServiceScopes.Payments)]
    [InlineData("", "HASH", ServiceScopes.Payments)]
    [InlineData("payment", "HASH", "admin")]
    public void Un_appelant_mal_decrit_empeche_le_demarrage(string name, string hash, string scope)
    {
        var settings = Caller(0, name, hash == "HASH" ? GoodHash : hash, scope);

        Assert.Throws<OptionsValidationException>(() => ValidateStartup(settings));
    }

    [Fact]
    public void Deux_appelants_avec_la_meme_cle_empechent_le_demarrage()
    {
        var settings = Caller(0, "payment", GoodHash, ServiceScopes.Payments)
            .Concat(Caller(1, "stay-services", GoodHash.ToUpperInvariant(), ServiceScopes.Charges))
            .ToDictionary();

        Assert.Throws<OptionsValidationException>(() => ValidateStartup(settings));
    }

    [Fact]
    public void Un_reglage_inconnu_dans_les_appelants_empeche_le_demarrage()
    {
        // Une faute de frappe (« Key » au lieu de « KeySha256 ») ne doit pas
        // laisser croire qu'un appelant est configuré.
        var settings = Caller(0, "payment", GoodHash, ServiceScopes.Payments);
        settings["Atoo:InternalCallers:Callers:0:Key"] = TestServiceKeys.Payment;

        Assert.ThrowsAny<Exception>(() => ValidateStartup(settings));
    }

    [Theory]
    [InlineData("")]
    [InlineData("trop-courte")]
    public void Une_cle_vers_Reservation_absente_ou_courte_empeche_le_demarrage(string key)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { ["ReservationService:ServiceKey"] = key }));

        Assert.Contains("ReservationService:ServiceKey", error.Message, StringComparison.Ordinal);
        if (key.Length > 0)
        {
            Assert.DoesNotContain(key, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Une_adresse_de_Reservation_invalide_empeche_le_demarrage()
    {
        Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { ["ReservationService:BaseUrl"] = "ftp://reservation" }));
    }
}
