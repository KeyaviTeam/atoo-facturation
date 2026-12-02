namespace Atoo.Billing.Api.Stays;

/// <summary>
/// Ce que le service Réservation dit d'un séjour, réduit à ce dont la
/// facturation a besoin. Réservation reste propriétaire de ces données : le
/// compte en garde une copie pour pouvoir répondre quand Réservation est en
/// panne, et la remet à jour à chaque lecture réussie.
/// </summary>
/// <param name="Reference">Référence publique de la réservation.</param>
/// <param name="EstablishmentId">Identifiant public de l'hôtel.</param>
/// <param name="GuestId">Identifiant public du compte du voyageur (le <c>sub</c> de son jeton).</param>
/// <param name="GuestName">Nom du voyageur, payeur par défaut sur la facture.</param>
/// <param name="EstablishmentName">Nom de l'hôtel pour l'en-tête de facture, s'il est fourni.</param>
/// <param name="TotalAmount">Prix du séjour en FCFA, fixé par Réservation.</param>
/// <param name="StayFrom">Date d'arrivée prévue.</param>
/// <param name="StayTo">Date de départ prévue.</param>
/// <param name="HasDeparted">Départ enregistré par la réception.</param>
public sealed record StaySnapshot(
    string Reference,
    Guid EstablishmentId,
    Guid GuestId,
    string GuestName,
    string? EstablishmentName,
    long TotalAmount,
    DateOnly StayFrom,
    DateOnly StayTo,
    bool HasDeparted);
