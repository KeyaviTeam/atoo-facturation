namespace Atoo.Billing.Api.Security;

/// <summary>
/// Origines web autorisées à appeler le service depuis un navigateur
/// (Atoo Business). L'application mobile n'est pas concernée :
/// le CORS est une règle des navigateurs uniquement.
/// </summary>
public static class AtooCors
{
    public const string SectionName = "Atoo:Cors:AllowedOrigins";

    public static IServiceCollection AddAtooCors(this IServiceCollection services, IConfiguration configuration)
    {
        // Liste explicite, jamais « * » : une origine absente de la
        // configuration est refusée. Liste vide = aucun navigateur autorisé.
        var origins = configuration.GetSection(SectionName).Get<string[]>() ?? [];

        services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
            .WithOrigins(origins)
            // L'authentification passe par l'en-tête Authorization, pas par
            // des cookies : inutile (et risqué) d'autoriser les credentials.
            // Idempotency-Key : envoyé par Business à chaque encaissement.
            // La clé de service, elle, n'est JAMAIS autorisée depuis un
            // navigateur : les routes internes ne servent qu'aux services.
            .WithHeaders("Authorization", "Content-Type", "Idempotency-Key")
            .WithMethods("GET", "POST")));

        return services;
    }
}
