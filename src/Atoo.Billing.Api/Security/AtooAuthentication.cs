using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Billing.Api.Security;

/// <summary>
/// Branche la vérification des jetons du backend Spring, celle des clés de
/// service (appels internes) et les politiques d'accès du service.
/// </summary>
/// <remarks>
/// <para>
/// Ce service n'émet aucun jeton : il vérifie ceux que Spring délivre à la
/// connexion. Les règles reproduisent exactement celles de
/// <c>JwtService.parseAny</c> côté Spring (algorithme, émetteur, tolérance
/// d'horloge, type de jeton) pour qu'un jeton accepté ici le soit là-bas, et
/// inversement.
/// </para>
/// <para>
/// <b>Fermé par défaut.</b> Tout endpoint exige un jeton valide, sauf ceux qui
/// déclarent explicitement <c>AllowAnonymous</c> (les sondes de santé). Un
/// endpoint ajouté sans y penser est donc protégé, pas exposé.
/// </para>
/// </remarks>
public static class AtooAuthentication
{
    /// <summary>Tolérance d'horloge entre serveurs, identique à Spring (30 s).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddAtooAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // Un secret absent ou trop court empêche le démarrage : mieux vaut un
        // service qui refuse de démarrer qu'un service qui accepte des jetons
        // signés avec une clé devinable.
        services.AddOptions<AtooJwtOptions>()
            .Bind(configuration.GetSection(AtooJwtOptions.SectionName))
            .Validate(o => o.HasStrongSecret(),
                $"{AtooJwtOptions.SectionName}:Secret est absent ou fait moins de {AtooJwtOptions.MinimumSecretBytes} octets.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Issuer), $"{AtooJwtOptions.SectionName}:Issuer est vide.")
            .ValidateOnStart();

        // Appels entre services : clés connues par leur seule empreinte.
        // Liste vide = aucune route interne ouverte, ce qui reste un état sûr.
        services.AddOptions<InternalCallerOptions>()
            .Bind(configuration.GetSection(InternalCallerOptions.SectionName), binder => binder.ErrorOnUnknownConfiguration = true)
            .Validate(ServiceKeyHandler.IsValid,
                $"{InternalCallerOptions.SectionName} : chaque appelant a un nom unique, une empreinte SHA-256 unique "
                + $"(64 caractères hexadécimaux) et des droits parmi {string.Join(", ", ServiceScopes.All)}.")
            .ValidateOnStart();

        // Le schéma JWT reste celui par défaut : la clé de service n'est lue
        // que sur les routes internes, qui la demandent explicitement.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer()
            .AddScheme<AuthenticationSchemeOptions, ServiceKeyHandler>(ServiceKeyHandler.SchemeName, configureOptions: null);

        // Les réglages sont lus au démarrage, une fois toute la configuration
        // chargée (fichiers, variables d'environnement, secrets), et pas au
        // moment où ce code s'exécute.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AtooJwtOptions>>((bearer, atooOptions) => ConfigureBearer(bearer, atooOptions.Value));

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build())
            .AddPolicy(AtooPolicies.Client, p => p.RequireClaim(AtooClaims.PrincipalType, PrincipalTypes.Client))
            // Un employé sans hôtel (compte tout juste inscrit) n'a aucun
            // compte à voir : il est refusé, comme celui sans la permission.
            .AddPolicy(AtooPolicies.BillingCollect, p => p.RequireAssertion(c => IsHotelEmployeeWith(c.User, AtooPermissions.BillingCollect)))
            .AddPolicy(AtooPolicies.BillingAdjust, p => p.RequireAssertion(c => IsHotelEmployeeWith(c.User, AtooPermissions.BillingAdjust)))
            .AddPolicy(AtooPolicies.InternalPayments, p => ServiceWith(p, ServiceScopes.Payments))
            .AddPolicy(AtooPolicies.InternalCharges, p => ServiceWith(p, ServiceScopes.Charges))
            .AddPolicy(AtooPolicies.InternalRead, p => ServiceWith(p, ServiceScopes.Read));

        return services;
    }

    private static bool IsHotelEmployeeWith(ClaimsPrincipal user, string permission) =>
        CallerIdentity.IsHotelEmployee(user) && CallerIdentity.HasPermission(user, permission);

    /// <summary>
    /// Route interne : SEULE la clé de service est examinée (pas le jeton
    /// JWT), et il faut le droit précis. La clé de Services du séjour ne
    /// permet pas de rapporter un paiement.
    /// </summary>
    private static void ServiceWith(AuthorizationPolicyBuilder policy, string scope) =>
        policy.AddAuthenticationSchemes(ServiceKeyHandler.SchemeName)
            .RequireAuthenticatedUser()
            .RequireClaim(ServiceKeyHandler.ScopeClaim, scope);

    private static void ConfigureBearer(JwtBearerOptions bearer, AtooJwtOptions atoo)
    {
        // Garder les noms de claims tels que Spring les écrit (« sub »,
        // « principalType »…). Sans ça, ASP.NET les renomme en URI longues
        // et le contrat entre services devient illisible.
        bearer.MapInboundClaims = false;

        // Ne jamais dire à l'appelant POURQUOI son jeton est refusé
        // (signature, expiration…) : c'est une aide pour un attaquant. Le
        // détail reste dans les journaux du serveur.
        bearer.IncludeErrorDetails = false;

        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(atoo.SigningKeyBytes()),
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,

            // Liste blanche d'algorithmes : un jeton « alg: none », ou signé
            // avec un autre algorithme que celui de Spring, est rejeté.
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],

            ValidateIssuer = true,
            ValidIssuer = atoo.Issuer,

            // Spring n'écrit pas encore d'audience dans ses jetons : on ne
            // peut donc pas l'exiger. À activer dès que Spring en émettra une
            // (voir README, « Évolutions de sécurité »).
            ValidateAudience = false,

            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = ClockSkew,

            NameClaimType = AtooClaims.Subject,
        };

        // Aucun jeton n'est gardé ni transmis : la facturation lit Réservation
        // avec SA clé de service, et vérifie elle-même à qui est le séjour.
        // Pas de jeton dans l'URL non plus : ce service n'a pas de temps réel.
        bearer.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var failure = FindContractViolation(context.Principal, atoo);
                if (failure is not null)
                {
                    context.Fail(failure);
                }
                return Task.CompletedTask;
            },
        };
    }

    /// <summary>
    /// Règles que la signature seule ne garantit pas : un jeton parfaitement
    /// signé par Spring peut quand même ne pas avoir sa place ici.
    /// </summary>
    /// <returns>La raison du refus, ou <c>null</c> si le jeton est acceptable.</returns>
    internal static string? FindContractViolation(ClaimsPrincipal? principal, AtooJwtOptions options)
    {
        if (principal is null)
        {
            return "Jeton sans identité.";
        }

        if (principal.FindFirstValue(AtooClaims.TokenType) != AtooClaims.AccessTokenType)
        {
            return "Seuls les jetons d'accès sont acceptés.";
        }

        var principalType = principal.FindFirstValue(AtooClaims.PrincipalType);
        if (!PrincipalTypes.IsKnown(principalType))
        {
            return "Type de porteur inconnu.";
        }

        // Spring met dans « sub » l'identifiant public du compte, un UUID.
        // Autre chose (un numéro de téléphone, un identifiant interne) serait
        // un jeton émis par erreur : on ne le devine pas, on le refuse.
        if (CallerIdentity.SubjectId(principal) is null)
        {
            return "Jeton sans sujet UUID.";
        }

        var mfaDone = string.Equals(principal.FindFirstValue(AtooClaims.Mfa), "true", StringComparison.OrdinalIgnoreCase);
        if (options.BackofficeMfaRequired && principalType == PrincipalTypes.Backoffice && !mfaDone)
        {
            return "Une connexion avec second facteur est requise.";
        }

        return null;
    }
}
