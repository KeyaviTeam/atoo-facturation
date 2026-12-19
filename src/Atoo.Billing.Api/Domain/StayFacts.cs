namespace Atoo.Billing.Api.Domain;

// Ce que les autres services annoncent par message, réduit à ce dont la
// facturation a besoin. Les messages sont validés AVANT de devenir ces
// faits (voir Messaging) : le domaine peut s'y fier.

/// <summary>Réservation confirmée (Hébergement) : de quoi ouvrir le compte.</summary>
/// <param name="GuestId">Compte Keycloak du voyageur ; <c>null</c> pour une réservation prise sans compte.</param>
/// <param name="GuestName">Nom de la personne à contacter : payeur par défaut sur la facture.</param>
/// <param name="TotalAmount">Prix du séjour en FCFA, figé à la confirmation.</param>
/// <param name="GuestEmail">E-mail de la personne à contacter, s'il est connu et bien écrit.</param>
/// <param name="GuestPhone">Téléphone E.164 (+225…), s'il est connu et bien écrit.</param>
public sealed record ConfirmedStay(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? GuestId,
    string GuestName,
    string? EstablishmentName,
    long TotalAmount,
    DateOnly StayFrom,
    DateOnly StayTo,
    string? GuestEmail = null,
    string? GuestPhone = null);

/// <summary>Réservation annulée : ce que l'hôtel garde, et ce qui sera rendu.</summary>
/// <param name="PaidAmount">Total déjà payé.</param>
/// <param name="RefundAmount">Ce que la politique d'annulation fait rendre (au plus <paramref name="PaidAmount"/>).</param>
public sealed record CancelledStay(Guid ReservationId, long PaidAmount, long RefundAmount, DateTimeOffset CancelledAt)
{
    /// <summary>Frais d'annulation : ce que l'hôtel garde.</summary>
    public long Retained => PaidAmount - RefundAmount;
}

/// <summary>
/// Séjour en cours prolongé par l'hôtel (Hébergement) : nuits de plus dans les
/// mêmes chambres, ou départ tardif (même jour, sans nuit ni prix).
/// </summary>
/// <param name="StayTo">Nouveau jour de départ (inchangé pour un départ tardif).</param>
/// <param name="TotalAmount">
/// Nouveau total de la réservation en FCFA : c'est LUI qui fait foi (le montant
/// ajouté n'est qu'indicatif). Une prolongation manquée est ainsi rattrapée
/// par la suivante, et une ancienne arrivée en retard ne baisse rien.
/// </param>
/// <param name="StayFrom">Nouveau jour d'arrivée, quand le client est venu avant sa date ; sinon <c>null</c>.</param>
public sealed record ExtendedStay(
    Guid ReservationId, string Reference, Guid EstablishmentId, DateOnly StayTo, long TotalAmount, DateOnly? StayFrom = null);

/// <summary>Argent reçu, rapporté par le service Paiement (en ligne ou au comptoir).</summary>
/// <param name="Method">Moyen de paiement (MOBILE_MONEY, CARD, CASH, BANK_TRANSFER).</param>
/// <param name="Provider">Prestataire (WAVE…), <c>null</c> au comptoir.</param>
public sealed record ReceivedPayment(
    Guid PaymentId, Guid ReservationId, string Reference, PaymentChannel Channel, CounterMethod Method,
    string? Provider, string? ProviderReference, long Amount);

/// <summary>Argent rendu au voyageur, rapporté par le service Paiement.</summary>
public sealed record SentRefund(Guid RefundId, Guid ReservationId, string Reference, CounterMethod Method, long Amount);
