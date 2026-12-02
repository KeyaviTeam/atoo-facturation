using System.Globalization;
using Atoo.Billing.Api.Stays;

namespace Atoo.Billing.Api.Domain;

/// <summary>
/// <c>Open</c> : on peut y ajouter des lignes. <c>Invoiced</c> : une facture
/// a été émise, le compte est figé jusqu'à un éventuel avoir.
/// </summary>
public enum FolioStatus
{
    Open,
    Invoiced,
}

/// <summary>
/// Le compte d'un séjour (le « folio » des hôteliers) : une suite de lignes,
/// et le reste dû qui s'en déduit.
/// </summary>
/// <remarks>
/// <para>
/// <b>Le solde n'est jamais stocké.</b> Il est recalculé à partir des lignes
/// à chaque lecture. Il ne peut donc pas diverger d'elles.
/// </para>
/// <para>
/// <b>Une seule écriture à la fois.</b> Chaque ajout de ligne augmente
/// <see cref="Revision"/>, donc modifie la ligne du compte en base. Deux
/// caissiers qui encaissent au même instant : la base refuse le second, qui
/// est rejoué sur le reste dû à jour (voir <c>ConflictRetry</c>).
/// </para>
/// </remarks>
public sealed class Folio
{
    private readonly List<FolioEntry> _entries = [];

    private Folio()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Référence de la réservation, en majuscules (une seule par compte).</summary>
    public string ReservationReference { get; private set; } = string.Empty;

    public Guid EstablishmentId { get; private set; }
    public Guid GuestId { get; private set; }
    public string GuestName { get; private set; } = string.Empty;
    public string? EstablishmentName { get; private set; }
    public DateOnly StayFrom { get; private set; }
    public DateOnly StayTo { get; private set; }
    public FolioStatus Status { get; private set; }

    /// <summary>Prix du séjour déjà porté au compte : sert à n'ajouter que l'écart quand il change.</summary>
    public long StayPrice { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Augmente à chaque écriture : c'est ce qui sérialise les écritures concurrentes.</summary>
    public int Revision { get; private set; }

    /// <summary>Version de la ligne en base (colonne système <c>xmin</c>).</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<FolioEntry> Entries => _entries;

    /// <summary>Ce que coûte le séjour : nuits, services, corrections.</summary>
    public long TotalCharges => _entries.Where(e => e.IsCharge).Sum(e => e.Amount);

    /// <summary>Ce qui a été payé, remboursements déduits.</summary>
    public long TotalPaid => -_entries.Where(e => !e.IsCharge).Sum(e => e.Amount);

    /// <summary>Reste dû. Négatif : l'hôtel doit de l'argent au voyageur.</summary>
    public long BalanceDue => _entries.Sum(e => e.Amount);

    /// <summary>Ouvre le compte d'un séjour, avec ses nuits au prix de Réservation.</summary>
    public static Folio Open(StaySnapshot stay, DateTimeOffset now)
    {
        var folio = new Folio
        {
            Id = Guid.CreateVersion7(now),
            ReservationReference = StayReference.Key(stay.Reference),
            EstablishmentId = stay.EstablishmentId,
            GuestId = stay.GuestId,
            Status = FolioStatus.Open,
            CreatedAt = now,
        };
        folio.SyncWith(stay, now);
        return folio;
    }

    /// <summary>
    /// Remet le compte à jour d'après Réservation : nom, dates, et prix. Un
    /// prix qui change (prolongation, remise) ajoute une ligne d'ÉCART ; on
    /// ne réécrit jamais la ligne d'origine. Compte facturé : le prix n'est
    /// plus suivi (la facture est faite), il le sera de nouveau après un avoir.
    /// </summary>
    public void SyncWith(StaySnapshot stay, DateTimeOffset now)
    {
        GuestName = stay.GuestName;
        EstablishmentName = stay.EstablishmentName;
        StayFrom = stay.StayFrom;
        StayTo = stay.StayTo;

        var difference = stay.TotalAmount - StayPrice;
        if (Status != FolioStatus.Open || difference == 0)
        {
            return;
        }

        var period = $"Séjour du {Day(stay.StayFrom)} au {Day(stay.StayTo)}";
        Add(EntryKind.Stay, difference, StayPrice == 0 ? period : $"{period} : changement de prix",
            sourceKey: null, channel: null, method: null, externalReference: null, recordedBy: null, now);
        StayPrice = stay.TotalAmount;
    }

    /// <summary>Un service livré pendant le séjour, rapporté par le service Services du séjour.</summary>
    public FolioEntry AddServiceCharge(Guid sourceId, string? description, long? amount, DateTimeOffset now)
    {
        EnsureOpen();
        return Add(EntryKind.Service, BillingRules.PositiveAmount(amount),
            BillingRules.Required(description, BillingRules.DescriptionMaxLength, RuleCode.InvalidRequest, "Libellé"),
            ServiceSource(sourceId), channel: null, method: null, externalReference: null, recordedBy: null, now);
    }

    /// <summary>
    /// Un paiement en ligne reçu, rapporté par le service Paiement. Accepté
    /// MÊME sur un compte facturé ou au-delà du reste dû : l'argent est déjà
    /// arrivé, le compte doit dire la vérité. Le trop-perçu apparaît en reste
    /// dû négatif, que l'hôtel voit et règle.
    /// </summary>
    public FolioEntry RecordOnlinePayment(Guid paymentId, string? provider, long? amount, DateTimeOffset now)
    {
        var name = BillingRules.ParseProvider(provider);
        return Add(EntryKind.Payment, -BillingRules.PositiveAmount(amount), $"Paiement en ligne ({name})",
            PaymentSource(paymentId), PaymentChannel.Online, name, externalReference: null, recordedBy: null, now);
    }

    /// <summary>Un remboursement effectué par le service Paiement. Comme un paiement, il dit un fait.</summary>
    public FolioEntry RecordRefund(Guid refundId, string? provider, long? amount, DateTimeOffset now)
    {
        var name = BillingRules.ParseProvider(provider);
        return Add(EntryKind.Refund, BillingRules.PositiveAmount(amount), $"Remboursement ({name})",
            RefundSource(refundId), PaymentChannel.Online, name, externalReference: null, recordedBy: null, now);
    }

    /// <summary>
    /// Un encaissement à la réception. Jamais au-delà du reste dû : un zéro de
    /// trop tapé à la caisse est refusé, pas transformé en dette de l'hôtel.
    /// </summary>
    public FolioEntry RecordCounterPayment(
        Guid idempotencyKey, string? method, long? amount, string? externalReference, Guid employeeId, DateTimeOffset now)
    {
        var parsedMethod = BillingRules.ParseCounterMethod(method);
        var value = BillingRules.PositiveAmount(amount);
        var reference = BillingRules.Optional(externalReference, BillingRules.ExternalReferenceMaxLength, "Référence");
        EnsureOpen();
        if (value > BalanceDue)
        {
            throw new RuleException(RuleCode.AmountExceedsBalance,
                $"Le reste dû est de {Fcfa(Math.Max(BalanceDue, 0))} : impossible d'encaisser {Fcfa(value)}.");
        }

        return Add(EntryKind.Payment, -value, $"Encaissement à la réception ({BillingRules.LabelOf(parsedMethod)})",
            CounterSource(idempotencyKey), PaymentChannel.Counter, BillingRules.CodeOf(parsedMethod), reference, employeeId, now);
    }

    /// <summary>Porte au compte une correction que le responsable vient d'approuver.</summary>
    public FolioEntry ApplyAdjustment(AdjustmentRequest adjustment, DateTimeOffset now)
    {
        EnsureOpen();
        return Add(EntryKind.Adjustment, adjustment.Amount, Truncate($"Correction : {adjustment.Reason}", BillingRules.DescriptionMaxLength),
            AdjustmentSource(adjustment.Id), channel: null, method: null, externalReference: null, adjustment.ReviewedBy, now);
    }

    /// <summary>
    /// Fige le compte pour émettre sa facture. Il faut qu'il y ait quelque
    /// chose à facturer, et que tout soit réglé : ni dette, ni trop-perçu.
    /// </summary>
    public void Close()
    {
        EnsureOpen();
        if (TotalCharges <= 0)
        {
            throw new RuleException(RuleCode.NothingToInvoice, "Rien à facturer sur ce séjour.");
        }
        if (BalanceDue != 0)
        {
            throw new RuleException(RuleCode.BalanceNotSettled, BalanceDue > 0
                ? $"Il reste {Fcfa(BalanceDue)} à payer avant de facturer."
                : $"Le voyageur a payé {Fcfa(-BalanceDue)} de trop : à rembourser avant de facturer.");
        }

        Status = FolioStatus.Invoiced;
        Revision++;
    }

    /// <summary>Après un avoir, le compte se rouvre pour être corrigé, puis refacturé.</summary>
    public void Reopen()
    {
        Status = FolioStatus.Open;
        Revision++;
    }

    // Origines des lignes, en un seul endroit : le format fait l'unicité en base.
    public static string ServiceSource(Guid id) => $"service:{id}";
    public static string PaymentSource(Guid id) => $"payment:{id}";
    public static string RefundSource(Guid id) => $"refund:{id}";
    public static string CounterSource(Guid key) => $"counter:{key}";
    public static string AdjustmentSource(Guid id) => $"adjustment:{id}";

    /// <summary>« 25 000 FCFA » : comme l'affichent les applications.</summary>
    public static string Fcfa(long amount) => amount.ToString("#,0", Format) + " FCFA";

    private static readonly NumberFormatInfo Format = new() { NumberGroupSeparator = " " };

    private void EnsureOpen()
    {
        if (Status != FolioStatus.Open)
        {
            throw new RuleException(RuleCode.FolioClosed, "Ce séjour est déjà facturé : un avoir doit d'abord annuler la facture.");
        }
    }

    private FolioEntry Add(
        EntryKind kind, long amount, string description, string? sourceKey,
        PaymentChannel? channel, string? method, string? externalReference, Guid? recordedBy, DateTimeOffset now)
    {
        var entry = new FolioEntry(Id, _entries.Count + 1, kind, amount, description, sourceKey, channel, method, externalReference, recordedBy, now);
        _entries.Add(entry);
        Revision++;
        return entry;
    }

    private static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Truncate(string text, int maxLength) => text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
