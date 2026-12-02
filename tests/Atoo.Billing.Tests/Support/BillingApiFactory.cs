using System.Globalization;
using Atoo.Billing.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Démarre le vrai service en mémoire, avec sa vraie chaîne de sécurité,
/// et des secrets de test.
/// </summary>
public class BillingApiFactory : WebApplicationFactory<Program>
{
    public const string AllowedOrigin = "https://business.atoo.test";

    /// <summary>Secret injecté ; une sous-classe peut en fournir un mauvais.</summary>
    protected virtual string JwtSecret => TestTokens.Secret;

    protected virtual bool BackofficeMfaRequired => false;

    /// <summary>
    /// Limite générale de requêtes par compte. Très haute par défaut : les
    /// scénarios enchaînent des dizaines de requêtes en quelques millisecondes.
    /// Les tests de la limite elle-même la baissent.
    /// </summary>
    protected virtual int RequestsPerMinute => 100_000;

    /// <summary>Limite des routes internes ; par défaut la même que les autres.</summary>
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
        builder.UseSetting("Atoo:Jwt:Secret", JwtSecret);
        builder.UseSetting("Atoo:Jwt:Issuer", TestTokens.Issuer);
        builder.UseSetting("Atoo:Jwt:BackofficeMfaRequired", BackofficeMfaRequired.ToString());
        builder.UseSetting("Atoo:Cors:AllowedOrigins:0", AllowedOrigin);
        builder.UseSetting("ConnectionStrings:Billing", ConnectionString);
        builder.UseSetting("ReservationService:BaseUrl", "https://reservation.atoo.test");
        builder.UseSetting("ReservationService:ServiceKey", TestServiceKeys.Outgoing);
        Caller(builder, 0, "payment", TestServiceKeys.Payment, ServiceScopes.Payments);
        Caller(builder, 1, "stay-services", TestServiceKeys.StayServices, ServiceScopes.Charges);
        Caller(builder, 2, "reservation", TestServiceKeys.Reservation, ServiceScopes.Read);
        var limit = RequestsPerMinute.ToString(CultureInfo.InvariantCulture);
        builder.UseSetting("Atoo:RateLimit:PermitsPerMinute", limit);
        builder.UseSetting("Atoo:RateLimit:Burst", limit);
        builder.UseSetting("Atoo:RateLimit:AnonymousPermitsPerMinute", limit);
        builder.UseSetting("Atoo:RateLimit:InternalPermitsPerMinute", InternalRequestsPerMinute.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Déclare un service appelant par l'EMPREINTE de sa clé, comme en production.</summary>
    private static void Caller(IWebHostBuilder builder, int index, string name, string key, string scope)
    {
        var prefix = $"{InternalCallerOptions.SectionName}:Callers:{index}";
        builder.UseSetting($"{prefix}:Name", name);
        builder.UseSetting($"{prefix}:KeySha256", ServiceKeyHandler.Fingerprint(key));
        builder.UseSetting($"{prefix}:Scopes:0", scope);
    }
}
