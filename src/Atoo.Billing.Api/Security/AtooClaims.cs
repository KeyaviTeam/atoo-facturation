namespace Atoo.Billing.Api.Security;

/// <summary>
/// Noms des claims lus dans les jetons Keycloak, et de ceux que CE service
/// ajoute après vérification.
/// </summary>
public static class AtooClaims
{
    /// <summary>Identifiant Keycloak de la personne ou du compte de service (UUID).</summary>
    public const string Subject = "sub";

    /// <summary>Catégorie du jeton chez Keycloak : seul <see cref="AccessTokenType"/> ouvre l'API.</summary>
    public const string TokenType = "typ";

    /// <summary>Application qui a obtenu le jeton (<c>atoo-business</c>, <c>paiement-service</c>…).</summary>
    public const string AuthorizedParty = "azp";

    /// <summary>Rôles du realm, sous la forme <c>{"roles":["hotel-staff"]}</c>.</summary>
    public const string RealmAccess = "realm_access";

    /// <summary>Nom du compte ; pour un service : <c>service-account-&lt;client&gt;</c>.</summary>
    public const string PreferredUsername = "preferred_username";

    /// <summary>
    /// Ajouté par ce service : la nature de l'appelant (<see cref="CallerKinds"/>).
    /// Un claim de même nom présent dans le jeton est retiré avant : seul le
    /// service décide de ce qu'il pose.
    /// </summary>
    public const string Kind = "atoo:kind";

    /// <summary>Ajouté par ce service : un droit d'un service appelant (<see cref="ServiceScopes"/>).</summary>
    public const string ServiceScope = "atoo:service-scope";

    /// <summary>Seule valeur de <see cref="TokenType"/> acceptée : un jeton d'accès.</summary>
    public const string AccessTokenType = "Bearer";

    /// <summary>Préfixe Keycloak du compte technique d'un client de service.</summary>
    public const string ServiceAccountPrefix = "service-account-";
}

/// <summary>
/// Les trois natures d'appelant. Ce sont trois périmètres disjoints : un
/// service n'agit pas comme un employé, un voyageur n'a aucun droit hôtelier.
/// </summary>
public static class CallerKinds
{
    /// <summary>Voyageur, application mobile (realm <c>client</c>, rôle <c>client</c>).</summary>
    public const string Guest = "GUEST";

    /// <summary>Personnel d'un hôtel, Atoo Business (realm <c>business</c>, rôle <c>hotel-staff</c>).</summary>
    public const string Staff = "STAFF";

    /// <summary>Autre service d'Atoo, compte de service Keycloak (realm <c>business</c>).</summary>
    public const string Service = "SERVICE";
}

/// <summary>Rôles Keycloak attendus (atoo-infra, <c>keycloak/realms</c>).</summary>
public static class KeycloakRoles
{
    public const string Guest = "client";
    public const string HotelStaff = "hotel-staff";
}

/// <summary>Noms des politiques d'autorisation, à poser sur chaque groupe de routes.</summary>
public static class AtooPolicies
{
    /// <summary>Voyageur (application mobile).</summary>
    public const string Client = "atoo-client";

    /// <summary>Employé qui consulte les comptes, demande une correction, émet une facture.</summary>
    public const string BillingCollect = "atoo-billing-collect";

    /// <summary>Responsable qui décide des corrections et émet les avoirs.</summary>
    public const string BillingAdjust = "atoo-billing-adjust";

    /// <summary>
    /// PDF d'une facture ou d'un avoir : le voyageur (les siens), ou un
    /// employé avec <c>billing.collect</c> (ceux de son hôtel).
    /// </summary>
    public const string DocumentReader = "atoo-document-reader";

    /// <summary>sejour-service : services livrés à facturer.</summary>
    public const string InternalCharges = "atoo-internal-charges";

    /// <summary>Lecture du reste dû par un autre service.</summary>
    public const string InternalRead = "atoo-internal-read";
}

/// <summary>
/// Permissions du personnel utilisées par ce service. Elles arrivent par le
/// message <c>staff.access.updated</c>, pas dans le jeton.
/// </summary>
public static class AtooPermissions
{
    /// <summary>Consulter les comptes, demander une correction, facturer (réception).</summary>
    public const string BillingCollect = "billing.collect";

    /// <summary>Approuver ou refuser les corrections, émettre un avoir (gérant, comptable).</summary>
    public const string BillingAdjust = "billing.adjust";
}
