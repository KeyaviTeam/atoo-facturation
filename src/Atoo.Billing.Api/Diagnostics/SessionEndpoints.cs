using System.Security.Claims;
using Atoo.Billing.Api.Security;

namespace Atoo.Billing.Api.Diagnostics;

/// <summary>
/// « Mon jeton est-il accepté par ce service, et pour qui me prend-il ? »
/// </summary>
/// <remarks>
/// Utile aux applications et aux autres services pour vérifier leur
/// intégration sans deviner. La réponse ne contient que ce que le jeton de
/// l'appelant dit déjà de lui-même : rien qu'il ne sache pas.
/// </remarks>
public static class SessionEndpoints
{
    /// <param name="Kind">GUEST, STAFF ou SERVICE.</param>
    /// <param name="Subject">Identifiant Keycloak de l'appelant.</param>
    /// <param name="Service">Client Keycloak, pour un service seulement.</param>
    public sealed record SessionResponse(string Kind, string Subject, string? Service);

    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder routes)
    {
        // Pas de politique précise : la politique par défaut (jeton valide et
        // admis ici, quel que soit l'appelant) s'applique.
        routes.MapGet("/api/v1/billing/session", (ClaimsPrincipal user) => new SessionResponse(
            CallerIdentity.Kind(user)!,
            user.FindFirstValue(AtooClaims.Subject)!,
            CallerIdentity.ServiceName(user)));

        return routes;
    }
}
