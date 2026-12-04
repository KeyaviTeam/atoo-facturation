using Atoo.Billing.Api.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Security;

/// <summary>Exigence : un employé avec cette permission sur l'hôtel de l'en-tête.</summary>
/// <param name="GuestsToo">
/// Vrai : un voyageur passe aussi. La route vérifie alors elle-même que le
/// document est le sien (cas du PDF, ouvert aux deux).
/// </param>
public sealed record StaffPermissionRequirement(string Permission, bool GuestsToo = false) : IAuthorizationRequirement;

/// <summary>L'en-tête qui désigne l'hôtel au nom duquel l'employé agit.</summary>
public static class StaffHeaders
{
    public const string Establishment = "X-Establishment-Id";
}

/// <summary>
/// Vérifie qu'un employé a la permission demandée sur l'hôtel au nom duquel
/// il agit, d'après la copie locale des droits (<c>staff_access</c>).
/// </summary>
/// <remarks>
/// <para>
/// L'hôtel vient de l'en-tête <c>X-Establishment-Id</c>, choisi par l'appli :
/// il n'est donc cru qu'APRÈS cette vérification. Un employé qui met l'hôtel
/// d'un concurrent dans l'en-tête n'a aucune ligne de droits pour lui, et
/// il est refusé.
/// </para>
/// <para>
/// <b>Fermé par défaut.</b> Pas de ligne (message de droits pas encore
/// reçu), ligne retirée, permission absente : refus.
/// </para>
/// </remarks>
public sealed class StaffPermissionHandler(BillingDbContext db, IHttpContextAccessor accessor)
    : AuthorizationHandler<StaffPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, StaffPermissionRequirement requirement)
    {
        if (requirement.GuestsToo && CallerIdentity.Kind(context.User) == CallerKinds.Guest)
        {
            context.Succeed(requirement);
            return;
        }

        var http = accessor.HttpContext;
        if (http is null || CallerIdentity.Kind(context.User) != CallerKinds.Staff || CallerIdentity.SubjectId(context.User) is not { } subject)
        {
            return;
        }

        var header = http.Request.Headers[StaffHeaders.Establishment];
        if (header.Count != 1 || !Guid.TryParse(header[0], out var hotelId) || hotelId == Guid.Empty)
        {
            Refuse(context, http, CommonCodes.EstablishmentRequired);
            return;
        }

        var access = await db.StaffAccess.AsNoTracking()
            .SingleOrDefaultAsync(a => a.EstablishmentId == hotelId && a.Subject == subject, http.RequestAborted);

        // Deux refus distincts pour l'appli : « pas cet hôtel » (aucun droit, ou
        // droits retirés) et « pas cette action ». L'employé n'apprend rien
        // qu'il ne sache déjà : ce sont ses propres droits.
        if (access is null || !access.Allows(requirement.Permission))
        {
            Refuse(context, http, access is null || access.Revoked
                ? CommonCodes.EstablishmentAccessDenied
                : CommonCodes.InsufficientPermission);
            return;
        }

        CallerIdentity.SetVerifiedHotel(http, hotelId);
        context.Succeed(requirement);
    }

    private void Refuse(AuthorizationHandlerContext context, HttpContext http, string code)
    {
        ApiErrors.SetRefusal(http, code);
        context.Fail(new AuthorizationFailureReason(this, code));
    }
}
