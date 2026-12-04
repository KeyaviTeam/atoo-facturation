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
            // X-Establishment-Id : l'hôtel choisi dans Atoo Business, sans
            // lequel aucune route du personnel ne répond. X-Trace-Id :
            // facultatif, pour suivre une requête de bout en bout.
            .WithHeaders("Authorization", "Content-Type", "X-Establishment-Id", "X-Trace-Id")
            // Lisibles par l'application : le numéro à citer au support, et
            // l'attente demandée après une limite de requêtes, et le nom du PDF.
            .WithExposedHeaders("X-Trace-Id", "Retry-After", "Content-Disposition")
            .WithMethods("GET", "POST")));

        return services;
    }
}
