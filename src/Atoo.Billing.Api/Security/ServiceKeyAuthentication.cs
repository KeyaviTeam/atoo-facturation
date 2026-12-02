using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Stays;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Security;

/// <summary>Un autre service autorisé à appeler les routes internes.</summary>
public sealed class InternalCaller
{
    /// <summary>Nom lisible dans les journaux : <c>payment</c>, <c>stay-services</c>…</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Empreinte SHA-256 (64 caractères hexadécimaux) de la clé que ce
    /// service envoie. On ne stocke PAS la clé : si la configuration de la
    /// facturation fuite, elle ne permet pas de se faire passer pour Paiement.
    /// </summary>
    public string KeySha256 { get; set; } = string.Empty;

    /// <summary>Ce que ce service a le droit de faire : voir <see cref="ServiceScopes"/>.</summary>
    public string[] Scopes { get; set; } = [];
}

/// <summary>Section de configuration <c>Atoo:InternalCallers</c>.</summary>
public sealed class InternalCallerOptions
{
    public const string SectionName = "Atoo:InternalCallers";

    public List<InternalCaller> Callers { get; set; } = [];
}

/// <summary>Droits d'un service appelant, un par famille de routes internes.</summary>
public static class ServiceScopes
{
    /// <summary>Rapporter paiements reçus et remboursements (service Paiement).</summary>
    public const string Payments = "payments";

    /// <summary>Rapporter des services livrés (service Services du séjour).</summary>
    public const string Charges = "charges";

    /// <summary>Lire le reste dû d'un séjour (service Réservation).</summary>
    public const string Read = "read";

    public static readonly string[] All = [Payments, Charges, Read];
}

/// <summary>
/// Authentification des appels de service à service, par une clé secrète
/// dans l'en-tête <c>X-Atoo-Service-Key</c>.
/// </summary>
/// <remarks>
/// <para>
/// Pourquoi une clé et pas un jeton du service Authentification ? Aucun
/// service de l'équipe n'émet encore de jeton « de service ». La clé est le
/// mécanisme le plus simple qui reste sûr : longue, aléatoire, propre à
/// chaque appelant, avec des droits limités. Le jour où Authentification
/// émettra des jetons de service, seule cette classe changera.
/// </para>
/// <para>
/// Ce schéma n'est JAMAIS le schéma par défaut : il ne s'applique qu'aux
/// routes internes, qui le demandent explicitement. Une clé de service ne
/// donne donc accès à aucune route voyageur ou hôtel, et un jeton de
/// voyageur n'ouvre aucune route interne.
/// </para>
/// </remarks>
public sealed class ServiceKeyHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> schemeOptions,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IOptions<InternalCallerOptions> callers,
    BillingMetrics metrics) : AuthenticationHandler<AuthenticationSchemeOptions>(schemeOptions, loggerFactory, encoder)
{
    public const string SchemeName = "AtooServiceKey";

    /// <summary>Claim posé par ce schéma : le nom du service appelant.</summary>
    public const string ServiceClaim = "atoo:service";

    /// <summary>Claim posé par ce schéma : un droit du service appelant.</summary>
    public const string ScopeClaim = "atoo:service-scope";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var values = Request.Headers[ReservationServiceOptions.ServiceKeyHeader];
        if (values.Count == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var key = values.Count == 1 ? values[0] : null;
        var caller = string.IsNullOrEmpty(key) ? null : Find(key);
        if (caller is null)
        {
            metrics.ServiceKeyRejected();
            // Aucun détail renvoyé : la raison ne reste que dans les journaux.
            return Task.FromResult(AuthenticateResult.Fail("Clé de service inconnue."));
        }

        var claims = new List<Claim> { new(ServiceClaim, caller.Name) };
        claims.AddRange(caller.Scopes.Select(scope => new Claim(ScopeClaim, scope)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName, ServiceClaim, roleType: null));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    /// <summary>
    /// Compare l'empreinte de la clé reçue à CHAQUE appelant connu, à temps
    /// constant et sans s'arrêter au premier : la durée de la réponse ne dit
    /// rien de la clé ni de la position de l'appelant dans la liste.
    /// </summary>
    private InternalCaller? Find(string key)
    {
        var received = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        InternalCaller? found = null;
        foreach (var caller in callers.Value.Callers)
        {
            if (CryptographicOperations.FixedTimeEquals(received, Convert.FromHexString(caller.KeySha256)))
            {
                found = caller;
            }
        }
        return found;
    }

    /// <summary>Empreinte à mettre en configuration pour une clé donnée.</summary>
    public static string Fingerprint(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>
    /// Configuration des appelants vérifiée au démarrage : une erreur ici
    /// empêche le service de démarrer plutôt que d'ouvrir une porte.
    /// </summary>
    internal static bool IsValid(InternalCallerOptions options) =>
        options.Callers.All(c =>
            !string.IsNullOrWhiteSpace(c.Name)
            && c.KeySha256.Length == 64
            && c.KeySha256.All(Uri.IsHexDigit)
            && c.Scopes.Length > 0
            && c.Scopes.All(ServiceScopes.All.Contains))
        && options.Callers.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == options.Callers.Count
        && options.Callers.Select(c => c.KeySha256.ToLowerInvariant()).Distinct().Count() == options.Callers.Count;
}
