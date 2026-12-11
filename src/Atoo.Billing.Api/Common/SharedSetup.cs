using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Messaging;

namespace Atoo.Billing.Api.Common;

/// <summary>Branchement du service : messages, traitements, erreurs, horloge.</summary>
public static class SharedSetup
{
    /// <summary>
    /// Énumérations écrites en majuscules (<c>PAYMENT</c>, <c>INVOICED</c>),
    /// en toutes lettres, jamais en chiffres : stable si on les réordonne.
    /// </summary>
    private static JsonStringEnumConverter EnumsAsText() => new(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false);

    public static IServiceCollection AddBilling(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour la base et Keycloak : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier message.
        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .Validate(o => o.IsValid(),
                "RabbitMq : Host, VirtualHost, UserName et Password requis (mot de passe par l'environnement), "
                + "Prefetch entre 10 et 50, et seulement des files billing.*.")
            .ValidateOnStart();
        services.AddHostedService<RabbitMqConsumer>();
        services.AddScoped<MessageProcessor>();
        // Envoi des messages de l'outbox (factures et avoirs émis).
        services.AddHostedService<OutboxPublisher>();
        services.AddScoped<OutboxDispatcher>();
        services.AddScoped<StayEventsService>();

        services.AddScoped<FolioLoader>();
        services.AddScoped<FolioService>();
        services.AddScoped<AdjustmentService>();
        // « Régler » depuis l'appli. Paiement en ligne simulé seulement si Billing:SimulatedOnlinePayments (dev).
        services.AddScoped<SettlementService>();
        services.AddOptions<SettlementOptions>().Bind(configuration.GetSection(SettlementOptions.SectionName));
        services.AddScoped<InvoiceService>();
        services.AddScoped<StaffAccessService>();
        services.AddHttpContextAccessor();

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(EnumsAsText()));
        return services;
    }
}
