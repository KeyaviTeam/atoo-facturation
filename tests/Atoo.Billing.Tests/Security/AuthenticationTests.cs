using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Atoo.Billing.Api.Diagnostics;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Qui peut entrer avec un jeton Keycloak, et surtout qui ne le peut pas.
/// Chaque test de refus correspond à une attaque ou à une erreur réelle.
/// </summary>
public sealed class AuthenticationTests(BillingApiFactory factory) : IClassFixture<BillingApiFactory>
{
    private const string SessionUrl = "/api/v1/billing/session";

    private async Task<HttpResponseMessage> GetSession(string? token)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, SessionUrl);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await client.SendAsync(request);
    }

    private async Task<HttpStatusCode> Status(Dictionary<string, object> claims) =>
        (await GetSession(TestTokens.Sign(claims))).StatusCode;

    // ------------------------------------------------------------ Accès permis

    [Fact]
    public async Task La_sonde_de_sante_repond_sans_jeton()
    {
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task Un_voyageur_de_l_appli_mobile_est_reconnu()
    {
        var response = await GetSession(TestTokens.Client());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();
        Assert.Equal("GUEST", session!.Kind);
        Assert.Equal(TestTokens.ClientSubject, session.Subject);
        Assert.Null(session.Service);
    }

    [Fact]
    public async Task Un_employe_d_Atoo_Business_est_reconnu()
    {
        var session = await (await GetSession(TestTokens.Employee().Token)).Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();

        Assert.Equal("STAFF", session!.Kind);
        Assert.Equal(TestTokens.EmployeeSubject, session.Subject);
    }

    [Fact]
    public async Task Un_service_connu_est_reconnu_par_son_compte_de_service()
    {
        var session = await (await GetSession(TestTokens.Service("sejour-service"))).Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();

        Assert.Equal("SERVICE", session!.Kind);
        Assert.Equal("sejour-service", session.Service);
    }

    [Fact]
    public async Task Un_jeton_expire_depuis_quelques_secondes_passe_encore()
    {
        // Tolérance d'horloge de 30 s entre Keycloak et ce service.
        Assert.Equal(HttpStatusCode.OK, await Status(TestTokens.GuestClaims(expires: DateTimeOffset.UtcNow.AddSeconds(-10))));
    }

    // ------------------------------------------------------------ Jeton falsifié ou inutilisable

    [Fact]
    public async Task Sans_jeton_l_acces_est_refuse()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token: null)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_expire_est_refuse()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(TestTokens.GuestClaims(expires: DateTimeOffset.UtcNow.AddMinutes(-2))));
    }

    [Fact]
    public async Task Un_jeton_signe_avec_une_autre_cle_est_refuse()
    {
        var token = TestTokens.Sign(TestTokens.GuestClaims(), TestTokens.UnknownKey);

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_sans_signature_alg_none_est_refuse()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.WithoutSignature(TestTokens.GuestClaims()))).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_signe_en_HMAC_avec_la_cle_publique_est_refuse()
    {
        // La clé publique du realm est... publique. Si le service acceptait
        // HS256, n'importe qui pourrait signer avec elle.
        var token = TestTokens.SignWithPublicKeyAsHmacSecret(TestTokens.StaffClaims());

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_modifie_apres_signature_est_refuse()
    {
        // Un voyageur réécrit son jeton pour se faire passer pour un service,
        // en gardant la signature d'origine.
        var original = TestTokens.Client().Split('.');
        var forged = TestTokens.Service("sejour-service").Split('.');
        var token = $"{original[0]}.{forged[1]}.{original[2]}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_d_un_autre_realm_ou_systeme_est_refuse()
    {
        var claims = TestTokens.GuestClaims();
        claims["iss"] = "https://keycloak.atoo.test/realms/master";

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Fact]
    public async Task Un_jeton_du_realm_voyageur_qui_se_dit_du_realm_personnel_est_refuse()
    {
        // Le contenu d'un voyageur avec l'émetteur du personnel : la
        // signature est bonne (même clé de test), mais l'appli et le rôle ne
        // sont pas ceux du personnel.
        var claims = TestTokens.GuestClaims();
        claims["iss"] = TestTokens.BusinessIssuer;

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Fact]
    public async Task Un_jeton_sans_date_d_expiration_est_refuse()
    {
        var claims = TestTokens.GuestClaims();
        claims.Remove("exp");

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Theory]
    [InlineData("ID")]
    [InlineData("Refresh")]
    [InlineData("")]
    public async Task Seul_un_jeton_d_acces_ouvre_l_API(string tokenType)
    {
        // Le jeton d'identité et celui de rafraîchissement sont aussi signés
        // par Keycloak ; celui de rafraîchissement dure bien plus longtemps.
        var claims = TestTokens.GuestClaims();
        claims["typ"] = tokenType;

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Fact]
    public async Task Un_jeton_sans_sujet_UUID_est_refuse()
    {
        var claims = TestTokens.GuestClaims();
        claims["sub"] = "client.test";

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    // ------------------------------------------------------------ Bien signé, mais pas sa place ici

    [Fact]
    public async Task Un_agent_ATOO_du_back_office_n_entre_pas()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.AtooAgent())).StatusCode);
    }

    [Theory]
    [InlineData("atoo-backoffice")]
    [InlineData("une-autre-appli")]
    [InlineData("")]
    public async Task Un_employe_venu_d_une_autre_appli_n_entre_pas(string application)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(TestTokens.StaffClaims(application: application)));
    }

    [Fact]
    public async Task Un_compte_du_personnel_sans_le_role_hotel_staff_n_entre_pas()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(TestTokens.StaffClaims(role: "offline_access")));
    }

    [Fact]
    public async Task Un_voyageur_sans_le_role_client_n_entre_pas()
    {
        var claims = TestTokens.GuestClaims();
        claims["realm_access"] = new Dictionary<string, object> { ["roles"] = new[] { "offline_access" } };

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Fact]
    public async Task Un_service_inconnu_n_entre_pas()
    {
        // notification-service existe dans Keycloak, mais n'a rien à faire ici.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Service("notification-service"))).StatusCode);
        // Paiement ne parle plus à la facturation que par messages.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Service("paiement-service"))).StatusCode);
    }

    [Fact]
    public async Task Une_personne_qui_utilise_le_client_d_un_service_n_est_pas_ce_service()
    {
        // Jeton obtenu par le client sejour-service, mais pour une personne
        // (pas le compte de service) : refusé.
        var claims = TestTokens.ServiceClaims("sejour-service");
        claims["preferred_username"] = "reception.test";

        Assert.Equal(HttpStatusCode.Unauthorized, await Status(claims));
    }

    [Fact]
    public async Task Un_jeton_qui_s_attribue_lui_meme_des_droits_n_obtient_rien_de_plus()
    {
        // Les claims que SEUL ce service pose sont retirés s'ils arrivent
        // dans le jeton : un employé ne devient pas un service.
        var claims = TestTokens.StaffClaims();
        claims["atoo:kind"] = "SERVICE";
        claims["atoo:service-scope"] = "charges";

        var session = await (await GetSession(TestTokens.Sign(claims))).Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();

        Assert.Equal("STAFF", session!.Kind);
    }

    // ------------------------------------------------------------ Discrétion

    [Fact]
    public async Task Un_jeton_passe_dans_l_URL_est_ignore()
    {
        // Une URL finit dans les journaux des proxys et l'historique du
        // navigateur : un jeton ne doit jamais y voyager.
        var response = await factory.CreateClient().GetAsync($"{SessionUrl}?access_token={TestTokens.Client()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Un_refus_n_explique_pas_pourquoi_le_jeton_est_invalide()
    {
        var response = await GetSession(TestTokens.Sign(TestTokens.GuestClaims(), TestTokens.UnknownKey));

        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Null(challenge.Parameter);
    }

    [Fact]
    public async Task Un_jeton_refuse_est_compte()
    {
        using var collector = TestMetrics.Collect(factory.Services, "atoo.billing.tokens.rejected");

        await GetSession(TestTokens.AtooAgent());

        Assert.Equal(1, collector.GetMeasurementSnapshot().Sum(m => m.Value));
    }
}
