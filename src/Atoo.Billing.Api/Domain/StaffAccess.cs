namespace Atoo.Billing.Api.Domain;

/// <summary>
/// Les droits d'une personne sur un hôtel, recopiés depuis le message
/// <c>staff.access.updated</c> (publié par hebergement-service).
/// </summary>
/// <remarks>
/// <para>
/// Le jeton Keycloak dit QUI est la personne, pas ce qu'elle peut faire dans
/// tel hôtel : cette copie locale le dit, sans appeler un autre service à
/// chaque requête.
/// </para>
/// <para>
/// <b>Un retrait n'efface pas la ligne.</b> Elle passe à <see cref="Revoked"/>
/// et garde sa révision : un ancien message arrivé en retard (révision plus
/// basse) ne peut donc pas rendre des droits retirés.
/// </para>
/// </remarks>
public sealed class StaffAccess
{
    private StaffAccess()
    {
    }

    public Guid EstablishmentId { get; private set; }

    /// <summary>Identifiant Keycloak (<c>sub</c>) de la personne.</summary>
    public Guid Subject { get; private set; }

    /// <summary>Le propriétaire a toutes les permissions sans qu'elles soient écrites.</summary>
    public bool IsOwner { get; private set; }

    public string[] Permissions { get; private set; } = [];

    /// <summary>Vrai : la personne n'a plus accès à cet hôtel.</summary>
    public bool Revoked { get; private set; }

    /// <summary>Numéro croissant par (hôtel, personne), fixé par l'émetteur.</summary>
    public long Revision { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La personne peut-elle faire ceci dans cet hôtel ?</summary>
    public bool Allows(string permission) => !Revoked && (IsOwner || Permissions.Contains(permission, StringComparer.Ordinal));
}
