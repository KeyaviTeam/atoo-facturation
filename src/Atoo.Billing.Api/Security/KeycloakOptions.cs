namespace Atoo.Billing.Api.Security;

/// <summary>
/// Réglages de vérification des jetons Keycloak. Section de configuration
/// <c>Atoo:Keycloak</c> (variables d'environnement
/// <c>Atoo__Keycloak__BusinessIssuer</c>, etc.).
/// </summary>
/// <remarks>
/// Aucun secret ici : les jetons sont signés par Keycloak avec sa clé privée,
/// et ce service ne lit que les clés PUBLIQUES, publiées par Keycloak à
/// l'adresse du realm. Un vol de cette configuration ne permet de fabriquer
/// aucun jeton.
/// </remarks>
public sealed class KeycloakOptions
{
    public const string SectionName = "Atoo:Keycloak";

    /// <summary>
    /// Adresse du realm du personnel des hôtels et des services
    /// (<c>http://localhost:8180/realms/business</c> en local). C'est aussi
    /// l'émetteur (<c>iss</c>) exact des jetons de ce realm.
    /// </summary>
    public string BusinessIssuer { get; set; } = string.Empty;

    /// <summary>Adresse du realm des voyageurs (<c>…/realms/client</c>).</summary>
    public string ClientIssuer { get; set; } = string.Empty;

    /// <summary>
    /// Exiger HTTPS pour lire les clés publiques de Keycloak. Vrai partout
    /// sauf en local, où Keycloak tourne en HTTP dans Docker.
    /// </summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>
    /// Applications (<c>azp</c>) dont un jeton du personnel est accepté. Le
    /// back-office n'y est pas : ATOO n'a pas à lire l'argent des hôtels.
    /// </summary>
    public string[] StaffApplications { get; set; } = ["atoo-business"];

    /// <summary>Applications dont un jeton de voyageur est accepté.</summary>
    public string[] GuestApplications { get; set; } = ["atoo-mobile"];

    /// <summary>
    /// Services autorisés à appeler les routes internes, et ce que chacun a
    /// le droit d'y faire (voir <see cref="ServiceScopes"/>). Clé : le client
    /// Keycloak du service (<c>paiement-service</c>). Un service absent de la
    /// liste n'ouvre aucune route, même avec un jeton parfaitement valide.
    /// </summary>
    public Dictionary<string, string[]> Services { get; set; } = new(StringComparer.Ordinal);

    internal bool IsValid() =>
        IsRealmUrl(BusinessIssuer)
        && IsRealmUrl(ClientIssuer)
        && !string.Equals(BusinessIssuer, ClientIssuer, StringComparison.Ordinal)
        && StaffApplications.Length > 0
        && GuestApplications.Length > 0
        && StaffApplications.Concat(GuestApplications).Concat(Services.Keys).All(name => !string.IsNullOrWhiteSpace(name))
        // Un même client ne peut pas être à la fois une appli et un service :
        // sinon un jeton du personnel pourrait ouvrir une route interne.
        && !Services.Keys.Intersect(StaffApplications.Concat(GuestApplications), StringComparer.Ordinal).Any()
        && Services.Values.All(scopes => scopes.Length > 0 && scopes.All(ServiceScopes.All.Contains));

    // En HTTP, les clés du realm pourraient être remplacées en chemin : seul
    // le développement local (RequireHttpsMetadata = false) l'accepte. Vérifié
    // ici pour que le service refuse de DÉMARRER, plutôt que d'échouer en 500
    // à la première requête.
    private bool IsRealmUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == "https" || (url.Scheme == "http" && !RequireHttpsMetadata))
        && url.AbsolutePath.Contains("/realms/", StringComparison.Ordinal)
        && !value.EndsWith('/');
}

/// <summary>Droits d'un service appelant, un par famille de routes internes.</summary>
public static class ServiceScopes
{
    /// <summary>Rapporter des services livrés (sejour-service).</summary>
    public const string Charges = "charges";

    /// <summary>Lire le reste dû d'un séjour (hebergement-service).</summary>
    public const string Read = "read";

    public static readonly string[] All = [Charges, Read];
}
