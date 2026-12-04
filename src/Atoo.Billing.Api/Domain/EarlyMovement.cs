namespace Atoo.Billing.Api.Domain;

/// <summary>
/// Un paiement (ou un remboursement) arrivé AVANT la confirmation de sa
/// réservation. Cas normal avec Wave : l'acompte est payé, puis la
/// réservation est confirmée, et les deux messages ne passent pas par la
/// même file.
/// </summary>
/// <remarks>
/// Il attend ici, invisible de l'hôtel et du voyageur (le message de
/// paiement ne dit pas de quel hôtel il s'agit). Dès que la confirmation
/// arrive, il est porté au compte puis supprimé : c'est une salle d'attente,
/// pas une écriture comptable.
/// </remarks>
public sealed class EarlyMovement
{
    private EarlyMovement()
    {
    }

    public Guid Id { get; private set; }
    public Guid ReservationId { get; private set; }

    /// <summary>Même origine que la future ligne du compte : un renvoi ne l'inscrit pas deux fois.</summary>
    public string SourceKey { get; private set; } = string.Empty;

    public EntryKind Kind { get; private set; }
    public PaymentChannel Channel { get; private set; }
    public CounterMethod Method { get; private set; }
    public string? Provider { get; private set; }
    public string? ProviderReference { get; private set; }

    /// <summary>Toujours positif ; le signe est donné en le portant au compte.</summary>
    public long Amount { get; private set; }

    public string Reference { get; private set; } = string.Empty;
    public DateTimeOffset ReceivedAt { get; private set; }

    public static EarlyMovement Of(ReceivedPayment payment, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        ReservationId = payment.ReservationId,
        SourceKey = Folio.PaymentSource(payment.PaymentId),
        Kind = EntryKind.Payment,
        Channel = payment.Channel,
        Method = payment.Method,
        Provider = payment.Provider,
        ProviderReference = payment.ProviderReference,
        Amount = payment.Amount,
        Reference = payment.Reference,
        ReceivedAt = now,
    };

    public static EarlyMovement Of(SentRefund refund, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        ReservationId = refund.ReservationId,
        SourceKey = Folio.RefundSource(refund.RefundId),
        Kind = EntryKind.Refund,
        Channel = PaymentChannel.Online,
        Method = refund.Method,
        Amount = refund.Amount,
        Reference = refund.Reference,
        ReceivedAt = now,
    };

    /// <summary>Porte le mouvement au compte, avec la même origine qu'à son arrivée.</summary>
    public FolioEntry ApplyTo(Folio folio, DateTimeOffset now)
    {
        var id = Guid.Parse(SourceKey[(SourceKey.IndexOf(':', StringComparison.Ordinal) + 1)..]);
        return Kind == EntryKind.Payment
            ? folio.RecordPayment(new ReceivedPayment(id, ReservationId, Reference, Channel, Method, Provider, ProviderReference, Amount), now)
            : folio.RecordRefund(new SentRefund(id, ReservationId, Reference, Method, Amount), now);
    }
}
