using System.Security.Claims;

namespace Atoo.Billing.Api.Security;

/// <summary>
/// Lecture de l'identité de l'appelant, en un seul endroit.
/// </summary>
/// <remarks>
/// Les endpoints n'appellent ces méthodes qu'APRÈS la politique d'accès, qui
/// a déjà vérifié l'appelant : les versions « Require… » ne lèvent donc jamais
/// en temps normal. Si elles levaient, c'est qu'un endpoint a oublié sa
/// politique, et mieux vaut une erreur franche qu'un identifiant vide.
/// </remarks>
public static class CallerIdentity
{
    /// <summary>Clé de <see cref="HttpContext.Items"/> où la politique du personnel dépose l'hôtel vérifié.</summary>
    private const string VerifiedHotelKey = "atoo:verified-hotel";

    /// <summary>Identifiant Keycloak (<c>sub</c>), ou <c>null</c> s'il n'est pas un UUID.</summary>
    public static Guid? SubjectId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AtooClaims.Subject), out var id) ? id : null;

    public static Guid RequireSubjectId(ClaimsPrincipal user) =>
        SubjectId(user) ?? throw new InvalidOperationException("Jeton sans sujet UUID : la politique d'accès n'a pas été appliquée.");

    /// <summary>Nature de l'appelant, posée par ce service après vérification du jeton.</summary>
    public static string? Kind(ClaimsPrincipal user) => user.FindFirstValue(AtooClaims.Kind);

    /// <summary>
    /// Client Keycloak du service appelant (<c>paiement-service</c>), pour
    /// les journaux et la limite de débit. <c>null</c> pour une personne.
    /// </summary>
    public static string? ServiceName(ClaimsPrincipal user) =>
        Kind(user) == CallerKinds.Service ? user.FindFirstValue(AtooClaims.AuthorizedParty) : null;

    /// <summary>Appelée par la politique du personnel une fois l'hôtel et le droit vérifiés.</summary>
    internal static void SetVerifiedHotel(HttpContext http, Guid hotelId) => http.Items[VerifiedHotelKey] = hotelId;

    /// <summary>
    /// L'hôtel au nom duquel agit l'employé : celui de l'en-tête
    /// <c>X-Establishment-Id</c>, MAIS seulement après que la politique a
    /// vérifié ses droits sur cet hôtel. Lire l'en-tête directement
    /// sauterait cette vérification.
    /// </summary>
    public static Guid RequireHotelId(HttpContext http) =>
        http.Items.TryGetValue(VerifiedHotelKey, out var value) && value is Guid hotelId
            ? hotelId
            : throw new InvalidOperationException("Hôtel non vérifié : la politique du personnel n'a pas été appliquée.");
}
