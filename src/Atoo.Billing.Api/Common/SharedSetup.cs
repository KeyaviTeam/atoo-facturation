using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Stays;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Common;

/// <summary>Branchement du service : réservations, traitements, erreurs, horloge.</summary>
public static class SharedSetup
{
    /// <summary>
    /// Énumérations écrites en majuscules (<c>PAYMENT</c>, <c>INVOICED</c>),
    /// en toutes lettres, jamais en chiffres : stable si on les réordonne.
    /// </summary>
    private static JsonStringEnumConverter EnumsAsText() => new(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false);

    public static IServiceCollection AddBilling(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour la base et le JWT : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier encaissement.
        services.AddOptions<ReservationServiceOptions>()
            .Bind(configuration.GetSection(ReservationServiceOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var url) && url.Scheme is "https" or "http",
                "ReservationService:BaseUrl doit être une adresse http(s) absolue.")
            .Validate(o => o.StayPath.Contains("{reference}", StringComparison.Ordinal),
                "ReservationService:StayPath doit contenir {reference}.")
            .Validate(o => o.ServiceKey.Length >= ReservationServiceOptions.MinimumServiceKeyLength,
                $"ReservationService:ServiceKey est absente ou fait moins de {ReservationServiceOptions.MinimumServiceKeyLength} caractères.")
            .Validate(o => o.DepartedStatuses.Length > 0, "ReservationService:DepartedStatuses est vide : aucun voyageur n'obtiendrait sa facture.")
            .Validate(o => o.TimeoutSeconds is >= 1 and <= 30, "ReservationService:TimeoutSeconds doit être entre 1 et 30.")
            .ValidateOnStart();

        services.AddHttpClient<IStayDirectory, HttpStayDirectory>((provider, http) =>
        {
            var options = provider.GetRequiredService<IOptions<ReservationServiceOptions>>().Value;
            http.BaseAddress = new Uri(options.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        services.AddScoped<FolioLoader>();
        services.AddScoped<FolioService>();
        services.AddScoped<AdjustmentService>();
        services.AddScoped<InvoiceService>();

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<RuleProblemHandler>();
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(EnumsAsText()));
        return services;
    }
}
