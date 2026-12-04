using System.Globalization;
using Atoo.Billing.Api.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Démarre le vrai service en mémoire, avec sa vraie chaîne de sécurité. Une
/// seule différence avec la production : les clés publiques des realms sont
/// données directement, au lieu d'être lues chez Keycloak.
/// </summary>
public class BillingApiFactory : WebApplicationFactory<Program>
{
    public const string AllowedOrigin = "https://business.atoo.test";

    /// <summary>
    /// Limite générale de requêtes par compte. Très haute par défaut : les
    /// scénarios enchaînent des dizaines de requêtes en quelques millisecondes.
    /// Les tests de la limite elle-même la baissent.
    /// </summary>
    protected virtual int RequestsPerMinute => 100_000;

    /// <summary>Limite des services appelants ; par défaut la même que les autres.</summary>
    protected virtual int InternalRequestsPerMinute => RequestsPerMinute;

    /// <summary>
    /// Les tests de sécurité HTTP n'ouvrent aucune connexion : une adresse
    /// fictive suffit. Les tests de bout en bout fournissent un vrai
    /// PostgreSQL (voir <see cref="BillingApi"/>).
    /// </summary>
    protected virtual string ConnectionString => "Host=base-non-utilisee;Database=aucune";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // « Production » : on teste le comportement réel, pas celui de
        // développement (qui affiche par exemple les traces de pile).
        builder.UseEnvironment("Production");
        builder.UseSetting("Atoo:Keycloak:BusinessIssuer", TestTokens.BusinessIssuer);
        builder.UseSetting("Atoo:Keycloak:ClientIssuer", TestTokens.ClientIssuer);
        builder.UseSetting("Atoo:Cors:AllowedOrigins:0", AllowedOrigin);
        builder.UseSetting("ConnectionStrings:Billing", ConnectionString);
        // Aucune connexion à RabbitMQ : les tests passent les messages
        // directement au traitement (BillingApi.PublishAsync), et le câblage
        // RabbitMQ a ses propres tests.
        builder.UseSetting("RabbitMq:Enabled", "false");
        var limit = RequestsPerMinute.ToString(CultureInfo.InvariantCulture);
        builder.UseSetting("Atoo:RateLimit:PermitsPerMinute", limit);
        builder.UseSetting("Atoo:RateLimit:Burst", limit);
        builder.UseSetting("Atoo:RateLimit:AnonymousPermitsPerMinute", limit);
        builder.UseSetting("Atoo:RateLimit:InternalPermitsPerMinute", InternalRequestsPerMinute.ToString(CultureInfo.InvariantCulture));

        builder.ConfigureTestServices(services =>
        {
            TrustTestKey(services, KeycloakAuthentication.BusinessScheme, TestTokens.BusinessIssuer);
            TrustTestKey(services, KeycloakAuthentication.ClientScheme, TestTokens.ClientIssuer);
        });
    }

    /// <summary>
    /// Ce que Keycloak publierait à l'adresse du realm : son émetteur et sa
    /// clé publique. Le service ne fait alors aucun appel réseau.
    /// </summary>
    private static void TrustTestKey(IServiceCollection services, string scheme, string issuer) =>
        services.PostConfigure<JwtBearerOptions>(scheme, bearer =>
        {
            var published = new OpenIdConnectConfiguration { Issuer = issuer };
            published.SigningKeys.Add(TestTokens.PublishedKey());
            bearer.Configuration = published;
            // Le gestionnaire créé d'après l'adresse du realm irait la lire sur
            // le réseau : on le remplace par un gestionnaire figé.
            bearer.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(published);
        });
}
