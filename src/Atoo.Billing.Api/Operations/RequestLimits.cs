using System.Globalization;
using System.Threading.RateLimiting;
using Atoo.Billing.Api.Security;
using Microsoft.AspNetCore.RateLimiting;

namespace Atoo.Billing.Api.Operations;

/// <summary>Section de configuration <c>Atoo:RateLimit</c>.</summary>
public sealed class RequestLimitOptions
{
    public const string SectionName = "Atoo:RateLimit";

    /// <summary>
    /// Requêtes par minute et par compte, en régime continu. Un écran de
    /// caisse en fait quelques-unes par encaissement : 120 laisse une large marge.
    /// </summary>
    public int PermitsPerMinute { get; set; } = 120;

    /// <summary>Rafale permise d'un coup (ouverture d'un écran qui charge plusieurs listes).</summary>
    public int Burst { get; set; } = 60;

    /// <summary>
    /// Requêtes sans jeton valide, par adresse IP. Elles n'obtiennent qu'un
    /// refus : la limite freine juste celui qui essaie des jetons en rafale.
    /// </summary>
    public int AnonymousPermitsPerMinute { get; set; } = 30;

    /// <summary>
    /// Appels des autres services (routes internes), par adresse IP. Bien
    /// plus haut : le service Paiement peut rapporter beaucoup de paiements
    /// d'un coup (fin de journée, rattrapage après une panne). La clé de
    /// service, longue et aléatoire, ne se devine pas en essayant.
    /// </summary>
    public int InternalPermitsPerMinute { get; set; } = 600;
}

/// <summary>
/// Limite générale de requêtes, par compte. Elle protège le service d'une
/// appli boguée qui tourne en boucle, ou d'un compte utilisé pour saturer.
/// </summary>
/// <remarks>
/// Le compte est lu dans le jeton DÉJÀ VÉRIFIÉ (l'authentification passe
/// avant) : changer le <c>sub</c> d'un jeton ne donne pas un nouveau quota,
/// puisque le jeton serait refusé. Les sondes de santé ne sont jamais limitées.
/// </remarks>
public static class RequestLimits
{
    public static IServiceCollection AddRequestLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RequestLimitOptions.SectionName).Get<RequestLimitOptions>() ?? new RequestLimitOptions();
        if (options.PermitsPerMinute < 1 || options.Burst < 1 || options.AnonymousPermitsPerMinute < 1 || options.InternalPermitsPerMinute < 1)
        {
            throw new InvalidOperationException($"{RequestLimitOptions.SectionName} : les limites doivent être positives.");
        }

        services.AddRateLimiter(limiter =>
        {
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => Partition(http, options));
            limiter.OnRejected = RejectAsync;
        });
        return services;
    }

    private const string InternalPath = "/api/v1/billing/internal";

    private static RateLimitPartition<string> Partition(HttpContext http, RequestLimitOptions options)
    {
        if (http.Request.Path.StartsWithSegments("/health"))
        {
            return RateLimitPartition.GetNoLimiter("health");
        }

        // Routes internes : pas de jeton d'utilisateur, un seau par machine appelante.
        if (http.Request.Path.StartsWithSegments(InternalPath))
        {
            var caller = http.Connection.RemoteIpAddress?.ToString() ?? "inconnue";
            return RateLimitPartition.GetTokenBucketLimiter($"internal:{caller}", _ =>
                Bucket(options.InternalPermitsPerMinute, options.InternalPermitsPerMinute));
        }

        // Seau de jetons : se remplit d'un permis à intervalle régulier,
        // jusqu'à la rafale permise. Pas de file d'attente : au-delà, refus net.
        if (CallerIdentity.SubjectId(http.User) is { } account)
        {
            return RateLimitPartition.GetTokenBucketLimiter($"account:{account}", _ =>
                Bucket(options.Burst, options.PermitsPerMinute));
        }

        var address = http.Connection.RemoteIpAddress?.ToString() ?? "inconnue";
        return RateLimitPartition.GetTokenBucketLimiter($"anonymous:{address}", _ =>
            Bucket(options.AnonymousPermitsPerMinute, options.AnonymousPermitsPerMinute));
    }

    private static TokenBucketRateLimiterOptions Bucket(int capacity, int perMinute) => new()
    {
        TokenLimit = capacity,
        TokensPerPeriod = perMinute,
        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    /// <summary>Même format que les autres refus : <c>problem+json</c> avec un code stable.</summary>
    private static async ValueTask RejectAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Trop de requêtes : patientez quelques secondes.",
                Extensions = { ["code"] = RuleProblemHandler.CodeOf(RuleCode.TooManyRequests) },
            },
        });
    }
}
