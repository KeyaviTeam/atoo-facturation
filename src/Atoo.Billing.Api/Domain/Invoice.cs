namespace Atoo.Billing.Api.Domain;

public enum InvoiceStatus
{
    /// <summary>Émise, valable.</summary>
    Issued,

    /// <summary>Annulée par un avoir (elle reste consultable, avec son avoir).</summary>
    Cancelled,
}

/// <summary>Une ligne de facture : copie figée d'une ligne du compte au moment de l'émission.</summary>
public sealed class InvoiceLine
{
    private InvoiceLine()
    {
    }

    internal InvoiceLine(int position, FolioEntry entry)
    {
        Position = position;
        Kind = entry.Kind;
        Description = entry.Description;
        Amount = entry.Amount;
        Date = entry.CreatedAt;
    }

    public int Position { get; private set; }
    public EntryKind Kind { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public long Amount { get; private set; }
    public DateTimeOffset Date { get; private set; }
}

/// <summary>
/// Une facture : le document remis au voyageur, numéroté par hôtel.
/// </summary>
/// <remarks>
/// <para>
/// <b>Figée à l'émission.</b> Elle COPIE le nom du payeur, celui de l'hôtel,
/// les dates et chaque ligne. Si le voyageur change de nom de compte ou si
/// l'hôtel est renommé, une facture déjà émise ne bouge pas.
/// </para>
/// <para>
/// <b>Jamais modifiée.</b> Pour corriger, un avoir l'annule (avec son propre
/// numéro), le compte se rouvre, et une nouvelle facture est émise.
/// </para>
/// </remarks>
public sealed class Invoice
{
    private readonly List<InvoiceLine> _lines = [];

    private Invoice()
    {
    }

    public Guid Id { get; private set; }
    public Guid FolioId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public Guid? GuestId { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;

    /// <summary>Numéro de facture, sans trou, par hôtel : <c>F-000042</c>.</summary>
    public string Number { get; private set; } = string.Empty;

    public InvoiceStatus Status { get; private set; }
    public string PayerName { get; private set; } = string.Empty;
    public string? PayerTaxId { get; private set; }
    public string GuestName { get; private set; } = string.Empty;
    public string? EstablishmentName { get; private set; }
    public DateOnly StayFrom { get; private set; }
    public DateOnly StayTo { get; private set; }
    public string Currency { get; private set; } = BillingRules.Currency;
    public long TotalCharges { get; private set; }
    public long TotalPaid { get; private set; }
    public DateTimeOffset IssuedAt { get; private set; }

    /// <summary>Employé qui l'a émise ; vide quand le voyageur l'a obtenue lui-même après son départ.</summary>
    public Guid? IssuedBy { get; private set; }

    /// <summary>Identifiant de l'avoir qui l'annule : un document à part, avec son propre PDF.</summary>
    public Guid? CreditNoteId { get; private set; }

    /// <summary>Numéro de l'avoir qui l'annule : <c>AV-000003</c>.</summary>
    public string? CreditNoteNumber { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public string? CancelReason { get; private set; }
    public uint Version { get; private set; }

    public IReadOnlyList<InvoiceLine> Lines => _lines;

    public static string InvoiceNumber(int sequence) => $"F-{sequence:D6}";
    public static string CreditNoteNumberOf(int sequence) => $"AV-{sequence:D6}";

    /// <summary>
    /// Émet la facture d'un compte. C'est <see cref="Folio.Close"/> qui
    /// vérifie qu'elle est possible (quelque chose à facturer, tout réglé).
    /// </summary>
    /// <param name="sequence">Numéro suivant de l'hôtel, réservé dans la même transaction.</param>
    /// <param name="payerName">Autre payeur (une société, par exemple) ; par défaut, le voyageur.</param>
    public static Invoice Issue(Folio folio, int sequence, string? payerName, string? payerTaxId, Guid? issuedBy, DateTimeOffset now)
    {
        var payer = BillingRules.Optional(payerName, BillingRules.PayerNameMaxLength, "Nom du payeur");
        var taxId = BillingRules.Optional(payerTaxId, BillingRules.PayerTaxIdMaxLength, "Identifiant fiscal du payeur");
        folio.Close();

        var invoice = new Invoice
        {
            Id = Guid.CreateVersion7(now),
            FolioId = folio.Id,
            EstablishmentId = folio.EstablishmentId,
            GuestId = folio.GuestId,
            ReservationReference = folio.ReservationReference,
            Number = InvoiceNumber(sequence),
            Status = InvoiceStatus.Issued,
            PayerName = payer ?? folio.GuestName,
            PayerTaxId = taxId,
            GuestName = folio.GuestName,
            EstablishmentName = folio.EstablishmentName,
            StayFrom = folio.StayFrom,
            StayTo = folio.StayTo,
            TotalCharges = folio.TotalCharges,
            TotalPaid = folio.TotalPaid,
            IssuedAt = now,
            IssuedBy = issuedBy,
        };

        var position = 1;
        foreach (var entry in folio.Entries.OrderBy(e => e.Position))
        {
            invoice._lines.Add(new InvoiceLine(position++, entry));
        }
        return invoice;
    }

    /// <summary>
    /// Annule la facture par un avoir, et rouvre le compte pour la corriger.
    /// </summary>
    public void CancelWithCreditNote(Folio folio, int creditNoteSequence, string? reason, Guid cancelledBy, DateTimeOffset now)
    {
        var text = BillingRules.Required(reason, BillingRules.ReasonMaxLength, RuleCode.ReasonRequired, "Motif de l'avoir");
        if (Status != InvoiceStatus.Issued)
        {
            throw new RuleException(RuleCode.InvoiceAlreadyCancelled, "Cette facture est déjà annulée par un avoir.");
        }
        if (folio.Id != FolioId)
        {
            throw new InvalidOperationException("Avoir appliqué au compte d'un autre séjour.");
        }

        Status = InvoiceStatus.Cancelled;
        CreditNoteId = Guid.CreateVersion7(now);
        CreditNoteNumber = CreditNoteNumberOf(creditNoteSequence);
        CancelledAt = now;
        CancelledBy = cancelledBy;
        CancelReason = text;
        folio.Reopen();
    }
}
