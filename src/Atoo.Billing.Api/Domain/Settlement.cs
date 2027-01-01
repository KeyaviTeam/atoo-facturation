namespace Atoo.Billing.Api.Domain;

/// <summary>Comment le voyageur règle le reste de sa note depuis l'application.</summary>
public enum SettlementMethod
{
    /// <summary>
    /// Paiement en ligne. SIMULÉ tant qu'aucun agrégateur n'est branché :
    /// accepté seulement si <c>Billing:SimulatedOnlinePayments</c> est vrai
    /// (serveur de dev), et inscrit au compte comme « Paiement en ligne (MOCK) ».
    /// </summary>
    Wave,

    /// <summary>Espèces remises à la réception : l'hôtel confirme les avoir reçues.</summary>
    Cash,
}

public enum SettlementStatus
{
    /// <summary>Espèces annoncées par le voyageur, pas encore confirmées par l'hôtel.</summary>
    Pending,

    /// <summary>Argent reçu : la ligne de paiement est au compte.</summary>
    Received,

    /// <summary>L'hôtel dit ne pas avoir reçu l'argent : rien n'est inscrit.</summary>
    NotReceived,

    /// <summary>Annonce devenue sans objet (payé autrement, ou séjour annulé sans rien à payer).</summary>
    Withdrawn,
}

/// <summary>
/// Un règlement du reste de la note, demandé par le voyageur.
/// </summary>
/// <remarks>
/// <para>
/// <b>Des espèces annoncées ne sont pas de l'argent reçu.</b> Tant que la
/// réception n'a pas confirmé, le compte ne bouge pas : seul l'hôtel peut dire
/// qu'il a l'argent en main. Le voyageur ne peut donc pas faire baisser sa
/// dette en appuyant sur un bouton.
/// </para>
/// <para>
/// <b>Une seule annonce en attente par séjour</b> (index unique en base) :
/// annoncer deux fois renvoie la même annonce.
/// </para>
/// </remarks>
public sealed class Settlement
{
    private Settlement()
    {
    }

    public Guid Id { get; private set; }
    public Guid FolioId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;
    public Guid GuestId { get; private set; }

    /// <summary>Copié du compte : la réception reconnaît le voyageur sans autre appel.</summary>
    public string GuestName { get; private set; } = string.Empty;

    public SettlementMethod Method { get; private set; }

    /// <summary>
    /// Le reste dû au moment de la demande, en FCFA (toujours positif). Baisse
    /// avec lui tant que l'annonce attend (<see cref="FollowBalance"/>).
    /// </summary>
    public long Amount { get; private set; }

    public SettlementStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>
    /// Le voyageur règle tout ce qui reste dû. Refusé si le compte est figé
    /// (facturé), si le séjour est annulé, ou s'il n'y a rien à payer.
    /// </summary>
    public static Settlement Request(Folio folio, Guid guestId, SettlementMethod method, DateTimeOffset now)
    {
        if (folio.Status != FolioStatus.Open)
        {
            throw new RuleException(RuleCode.FolioClosed, "Ce séjour est déjà facturé.");
        }
        if (folio.StayStatus == StayStatus.Cancelled)
        {
            throw new RuleException(RuleCode.StayCancelled, "Ce séjour est annulé.");
        }
        if (folio.BalanceDue <= 0)
        {
            throw new RuleException(RuleCode.NothingDue, "Il n'y a rien à régler sur ce séjour.");
        }

        return new Settlement
        {
            Id = Guid.CreateVersion7(now),
            FolioId = folio.Id,
            EstablishmentId = folio.EstablishmentId,
            ReservationReference = folio.ReservationReference,
            GuestId = guestId,
            GuestName = folio.GuestName,
            Method = method,
            Amount = folio.BalanceDue,
            // Le paiement en ligne (simulé) est réglé tout de suite ; les espèces attendent l'hôtel.
            Status = method == SettlementMethod.Cash ? SettlementStatus.Pending : SettlementStatus.Received,
            CreatedAt = now,
            DecidedAt = method == SettlementMethod.Cash ? null : now,
        };
    }

    /// <summary>La réception a l'argent en main.</summary>
    public void MarkReceived(Guid employeeId, DateTimeOffset now) => Decide(SettlementStatus.Received, employeeId, now);

    /// <summary>La réception n'a pas reçu l'argent : l'annonce tombe, le voyageur peut régler à nouveau.</summary>
    public void MarkNotReceived(Guid employeeId, DateTimeOffset now) => Decide(SettlementStatus.NotReceived, employeeId, now);

    /// <summary>Le voyageur a réglé autrement pendant que ses espèces étaient annoncées.</summary>
    public void Withdraw(DateTimeOffset now)
    {
        EnsurePending();
        Status = SettlementStatus.Withdrawn;
        DecidedAt = now;
    }

    /// <summary>
    /// Le compte a baissé autrement (Wave, encaissement, annulation) : l'annonce
    /// ne dépasse jamais ce qui reste dû, et tombe quand il ne reste rien. Sinon
    /// « Reçu » inscrirait une seconde fois une somme déjà payée.
    /// </summary>
    public void FollowBalance(long balanceDue, DateTimeOffset now)
    {
        EnsurePending();
        if (balanceDue <= 0)
        {
            Withdraw(now);
        }
        else
        {
            Amount = Math.Min(Amount, balanceDue);
        }
    }

    private void Decide(SettlementStatus outcome, Guid employeeId, DateTimeOffset now)
    {
        EnsurePending();
        Status = outcome;
        DecidedBy = employeeId;
        DecidedAt = now;
    }

    private void EnsurePending()
    {
        if (Status != SettlementStatus.Pending)
        {
            throw new RuleException(RuleCode.SettlementAlreadyDecided, "Ce règlement a déjà été traité.");
        }
    }
}
