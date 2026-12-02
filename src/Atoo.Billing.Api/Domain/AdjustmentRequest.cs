namespace Atoo.Billing.Api.Domain;

public enum AdjustmentStatus
{
    Pending,
    Approved,
    Rejected,
}

/// <summary>
/// Une correction du compte, demandée par la réception et décidée par un
/// responsable : geste commercial, erreur de saisie, minibar oublié…
/// </summary>
/// <remarks>
/// <b>Quatre yeux.</b> Celui qui demande ne peut pas approuver : un seul
/// employé ne peut pas, seul, faire baisser ce que doit un voyageur. Il peut
/// en revanche retirer (refuser) sa propre demande.
/// </remarks>
public sealed class AdjustmentRequest
{
    private AdjustmentRequest()
    {
    }

    public Guid Id { get; private set; }
    public Guid FolioId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;

    /// <summary>Positif : ajoute au dû. Négatif : retire du dû.</summary>
    public long Amount { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public Guid RequestedBy { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public AdjustmentStatus Status { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public uint Version { get; private set; }

    public static AdjustmentRequest Create(Folio folio, long? amount, string? reason, Guid requestedBy, DateTimeOffset now)
    {
        var value = BillingRules.SignedAmount(amount);
        var text = BillingRules.Required(reason, BillingRules.ReasonMaxLength, RuleCode.ReasonRequired, "Motif de la correction");
        if (folio.Status != FolioStatus.Open)
        {
            throw new RuleException(RuleCode.FolioClosed, "Ce séjour est déjà facturé : un avoir doit d'abord annuler la facture.");
        }

        return new AdjustmentRequest
        {
            Id = Guid.CreateVersion7(now),
            FolioId = folio.Id,
            EstablishmentId = folio.EstablishmentId,
            ReservationReference = folio.ReservationReference,
            Amount = value,
            Reason = text,
            RequestedBy = requestedBy,
            RequestedAt = now,
            Status = AdjustmentStatus.Pending,
        };
    }

    public void Approve(Guid reviewer, string? note, DateTimeOffset now)
    {
        if (reviewer == RequestedBy)
        {
            throw new RuleException(RuleCode.SelfApprovalForbidden,
                "Vous avez demandé cette correction : un autre responsable doit l'approuver.");
        }
        Decide(AdjustmentStatus.Approved, reviewer, note, now);
    }

    public void Reject(Guid reviewer, string? note, DateTimeOffset now) => Decide(AdjustmentStatus.Rejected, reviewer, note, now);

    private void Decide(AdjustmentStatus outcome, Guid reviewer, string? note, DateTimeOffset now)
    {
        if (Status != AdjustmentStatus.Pending)
        {
            throw new RuleException(RuleCode.AdjustmentAlreadyDecided, "Cette correction a déjà été traitée.");
        }

        DecisionNote = BillingRules.Optional(note, BillingRules.ReasonMaxLength, "Note");
        Status = outcome;
        ReviewedBy = reviewer;
        ReviewedAt = now;
    }
}
