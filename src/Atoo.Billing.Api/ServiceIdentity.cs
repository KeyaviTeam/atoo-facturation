global using Atoo.Kernel;
global using Atoo.Billing.Api.Common;
global using Atoo.Billing.Api.Messaging;
global using Atoo.Billing.Api.Security;
// Le code commun (dossier Kernel) est le même dans les trois services : il
// nomme « ServiceDbContext » et « ServiceMetrics » la base et les mesures de
// celui où il tourne.
global using ServiceDbContext = Atoo.Billing.Api.Persistence.BillingDbContext;
global using ServiceMetrics = Atoo.Billing.Api.Operations.BillingMetrics;
using System.Security.Claims;

namespace Atoo.Kernel;

/// <summary>
/// Tout ce que le code commun (dossier <c>Kernel</c>) doit savoir de ce
/// service. C'est le seul endroit à adapter : les fichiers du dossier, eux,
/// ne se modifient pas ici (voir atoo-contracts, <c>csharp/README.md</c>).
/// </summary>
internal static class ServiceIdentity
{
    /// <summary>Compte RabbitMQ du service, et début du nom de ses files.</summary>
    public const string RabbitMqName = "billing";

    /// <summary>Nom des connexions dans la console de RabbitMQ.</summary>
    public const string RabbitMqClient = "billing-service";

    /// <summary>Nom du service dans les mesures (Prometheus, Grafana).</summary>
    public const string TelemetryName = "atoo-billing";

    /// <summary>Catégorie de journal des réponses d'erreur.</summary>
    public const string ErrorLogCategory = "Atoo.Billing.Api.Errors";

    /// <summary>Réponse quand d'autres écrivent sans cesse au même endroit.</summary>
    public const string ConflictMessage = "Ce compte vient d'être modifié par quelqu'un d'autre. Rien n'a été enregistré : réessayez.";

    /// <summary>Files lues, créées par atoo-infra.</summary>
    public static string[] Queues() => ["billing.reservation-events", "billing.payment-events", "billing.catalogue-events"];

    /// <summary>
    /// Le service d'Atoo qui appelle, lu dans son jeton vérifié ; <c>null</c> pour une personne.
    /// </summary>
    public static string? CallingService(ClaimsPrincipal user) => CallerIdentity.ServiceName(user);
}
