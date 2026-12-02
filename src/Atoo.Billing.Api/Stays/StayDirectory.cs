using System.Net;
using System.Text.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Operations;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Api.Stays;

/// <summary>
/// Accès aux séjours, propriété du service Réservation.
/// </summary>
public interface IStayDirectory
{
    /// <summary>
    /// Le séjour tel que Réservation le connaît, ou <c>null</c> s'il n'existe pas.
    /// C'est À CE SERVICE de vérifier ensuite qui a le droit de le voir.
    /// </summary>
    /// <exception cref="RuleException">
    /// <see cref="RuleCode.ReservationServiceUnavailable"/> si Réservation ne
    /// répond pas, ou répond quelque chose d'inexploitable.
    /// </exception>
    Task<StaySnapshot?> FindAsync(string reference, CancellationToken cancellationToken);
}

/// <summary>Section de configuration <c>ReservationService</c>.</summary>
public sealed class ReservationServiceOptions
{
    public const string SectionName = "ReservationService";

    /// <summary>En-tête qui porte la clé de service, dans un sens comme dans l'autre.</summary>
    public const string ServiceKeyHeader = "X-Atoo-Service-Key";

    /// <summary>Adresse du service Réservation (réseau interne).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Lecture d'une réservation par un autre service (pas par un voyageur) :
    /// point d'accès interne décrit dans docs/notes-equipes/reservation.md.
    /// Réglable tant que le contrat de Réservation n'est pas figé.
    /// </summary>
    public string StayPath { get; set; } = "/api/v1/internal/reservations/{reference}";

    /// <summary>
    /// Clé de ce service auprès de Réservation. SECRET : jamais dans un
    /// fichier du dépôt (variable d'environnement ou secrets locaux).
    /// </summary>
    public string ServiceKey { get; set; } = string.Empty;

    /// <summary>Statuts qui veulent dire « départ enregistré ».</summary>
    public string[] DepartedStatuses { get; set; } = ["CHECKED_OUT"];

    /// <summary>Au-delà, on répond « service indisponible » plutôt que de faire attendre.</summary>
    public int TimeoutSeconds { get; set; } = 5;

    /// <summary>Une clé de service devinable ne protège rien : 32 caractères au moins.</summary>
    public const int MinimumServiceKeyLength = 32;
}

/// <summary>
/// Lecture d'un séjour auprès de Réservation, avec la clé de ce service. On
/// ne lui fait pas confiance aveuglément pour autant : une réponse
/// incohérente (autre réservation, montant à virgule, autre monnaie) n'entre
/// jamais dans un compte.
/// </summary>
public sealed partial class HttpStayDirectory(
    HttpClient http,
    IOptions<ReservationServiceOptions> options,
    ILogger<HttpStayDirectory> logger,
    BillingMetrics metrics) : IStayDirectory
{
    /// <summary>Ce que Réservation renvoie (docs/notes-equipes/reservation.md).</summary>
    internal sealed record StayPayload(
        string? Reference,
        Guid EstablishmentPublicId,
        Guid GuestPublicId,
        string? GuestName,
        string? EstablishmentName,
        string? Status,
        decimal? TotalAmount,
        string? Currency,
        DateOnly? CheckIn,
        DateOnly? CheckOut);

    public async Task<StaySnapshot?> FindAsync(string reference, CancellationToken cancellationToken)
    {
        var settings = options.Value;

        // La référence est encodée avant d'entrer dans l'URL : « ../admin »
        // ne doit jamais changer le chemin appelé.
        var path = settings.StayPath.Replace("{reference}", Uri.EscapeDataString(reference), StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add(ReservationServiceOptions.ServiceKeyHeader, settings.ServiceKey);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException || (error is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnreachable(logger, error);
            throw Unavailable();
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            // 401 ou 403 : Réservation ne reconnaît pas notre clé. C'est une
            // panne de configuration à corriger, pas un séjour inexistant.
            if (!response.IsSuccessStatusCode)
            {
                LogUnexpectedStatus(logger, (int)response.StatusCode);
                throw Unavailable();
            }

            StayPayload? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<StayPayload>(cancellationToken);
            }
            catch (JsonException error)
            {
                LogUnreadable(logger, error);
                throw Unavailable();
            }

            return ToSnapshot(payload, reference, settings);
        }
    }

    private StaySnapshot ToSnapshot(StayPayload? payload, string requestedReference, ReservationServiceOptions settings)
    {
        if (payload is null
            || !string.Equals(payload.Reference, requestedReference, StringComparison.OrdinalIgnoreCase)
            || payload.EstablishmentPublicId == Guid.Empty
            || payload.GuestPublicId == Guid.Empty
            || string.IsNullOrWhiteSpace(payload.GuestName)
            || payload.CheckIn is not { } from
            || payload.CheckOut is not { } to
            || to < from
            || !string.Equals(payload.Currency, BillingRules.Currency, StringComparison.OrdinalIgnoreCase)
            || payload.TotalAmount is not { } total
            || total < 0
            || total > BillingRules.MaxAmount
            || decimal.Truncate(total) != total)
        {
            LogInconsistent(logger, requestedReference);
            throw Unavailable();
        }

        return new StaySnapshot(
            payload.Reference!,
            payload.EstablishmentPublicId,
            payload.GuestPublicId,
            Shorten(payload.GuestName.Trim(), BillingRules.PayerNameMaxLength),
            string.IsNullOrWhiteSpace(payload.EstablishmentName) ? null : Shorten(payload.EstablishmentName.Trim(), BillingRules.PayerNameMaxLength),
            (long)total,
            from,
            to,
            settings.DepartedStatuses.Contains(payload.Status, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Un nom trop long n'empêche pas de facturer : il est coupé à la taille de la colonne.</summary>
    private static string Shorten(string text, int maxLength) => text.Length <= maxLength ? text : text[..maxLength];

    /// <summary>Compte la panne (elle se voit dans les métriques) et la traduit pour l'appelant.</summary>
    private RuleException Unavailable()
    {
        metrics.ReservationServiceFailed();
        return new(RuleCode.ReservationServiceUnavailable, "Le service des réservations ne répond pas. Réessayez dans un instant.");
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation injoignable.")]
    private static partial void LogUnreachable(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : statut HTTP inattendu {StatusCode}.")]
    private static partial void LogUnexpectedStatus(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : réponse illisible.")]
    private static partial void LogUnreadable(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : réponse incohérente pour la réservation {Reference}.")]
    private static partial void LogInconsistent(ILogger logger, string reference);
}

/// <summary>Format des références de réservation acceptées en entrée.</summary>
public static partial class StayReference
{
    /// <summary>Lettres, chiffres, tirets et soulignés, 64 caractères au plus.</summary>
    public static bool IsValid(string? reference) => reference is not null && Pattern().IsMatch(reference);

    /// <summary>
    /// Forme enregistrée et comparée en base : en majuscules. « atoo-2026-1 »
    /// et « ATOO-2026-1 » désignent la même réservation, donc le même compte.
    /// </summary>
    public static string Key(string reference) => reference.ToUpperInvariant();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
