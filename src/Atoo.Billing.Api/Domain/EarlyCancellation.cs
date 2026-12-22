namespace Atoo.Billing.Api.Domain;

/// <summary>
/// Une réservation annulée alors que son compte n'est pas ouvert. Cas
/// normal : le voyageur renonce avant la réponse de l'hôtel ou avant de
/// payer. Il n'y a ni compte, ni argent, donc rien à facturer.
/// </summary>
/// <remarks>
/// On garde la trace de l'annulation : si la confirmation arrive quand même
/// après (messages dans le désordre), le compte s'ouvre déjà annulé, comme
/// si les deux étaient arrivés dans l'ordre.
/// </remarks>
public sealed class EarlyCancellation
{
    private EarlyCancellation()
    {
    }

    public Guid ReservationId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public DateTimeOffset CancelledAt { get; private set; }

    public static EarlyCancellation Of(Guid hotelId, CancelledStay cancellation) => new()
    {
        ReservationId = cancellation.ReservationId,
        EstablishmentId = hotelId,
        CancelledAt = cancellation.CancelledAt,
    };

    /// <summary>L'annulation à porter au compte : sans argent, par définition.</summary>
    public CancelledStay ToFact() => new(ReservationId, PaidAmount: 0, RefundAmount: 0, CancelledAt);
}
