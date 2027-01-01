using System.Globalization;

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

/// <summary>Où en est le séjour, d'après les messages d'Hébergement.</summary>
public enum StayStatus
{
    /// <summary>Réservation confirmée, voyageur pas encore arrivé.</summary>
    Confirmed,

    /// <summary>Arrivée enregistrée par la réception.</summary>
    CheckedIn,

    /// <summary>Départ enregistré : le voyageur peut obtenir sa facture.</summary>
    CheckedOut,

    /// <summary>Annulée : il ne reste que les frais retenus et l'argent à rendre.</summary>
    Cancelled,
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
/// écritures simultanées : la base refuse la seconde, qui est rejouée sur le
/// compte à jour (voir <c>ConflictRetry</c>, ou la remise en file d'un message).
/// </para>
/// </remarks>
public sealed class Folio
{
    private readonly List<FolioEntry> _entries = [];

    private Folio()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Identifiant de la réservation chez Hébergement : c'est lui qui relie les messages.</summary>
    public Guid ReservationId { get; private set; }

    /// <summary>Référence lisible de la réservation, en majuscules.</summary>
    public string ReservationReference { get; private set; } = string.Empty;

    public Guid EstablishmentId { get; private set; }

    /// <summary><c>null</c> : réservation prise sans compte voyageur ; seul l'hôtel voit ce compte.</summary>
    public Guid? GuestId { get; private set; }

    public string GuestName { get; private set; } = string.Empty;

    /// <summary>
    /// Coordonnées de la personne à contacter, reprises de la confirmation :
    /// elles accompagnent l'annonce d'une facture pour que Notification
    /// l'envoie. Jamais affichées par ce service.
    /// </summary>
    public string? GuestEmail { get; private set; }

    public string? GuestPhone { get; private set; }

    public string? EstablishmentName { get; private set; }
    public DateOnly StayFrom { get; private set; }
    public DateOnly StayTo { get; private set; }
    public FolioStatus Status { get; private set; }
    public StayStatus StayStatus { get; private set; }
    public DateTimeOffset? CheckedInAt { get; private set; }
    public DateTimeOffset? CheckedOutAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Prix du séjour porté au compte (frais retenus après une annulation).</summary>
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

    /// <summary>
    /// Ce qui reste à payer du séjour lui-même, tel que le voit Hébergement :
    /// son prix, moins ce que le service Paiement a rapporté. Hébergement
    /// réclame cette somme au départ ; elle s'encaisse donc par Paiement.
    /// </summary>
    private long StayDue => Math.Max(0, StayPrice + _entries.Where(e => e.ReportedByPayment).Sum(e => e.Amount));

    /// <summary>
    /// Ce qui reste à payer en plus du séjour (services livrés, corrections),
    /// que seul ce compte connaît. Jamais plus que le reste dû du compte.
    /// </summary>
    public long ServicesDue => Math.Max(0, BalanceDue - StayDue);

    /// <summary>La part du reste dû qui revient au séjour : avec <see cref="ServicesDue"/>, elle fait tout le reste dû.</summary>
    public long StayShareDue => Math.Max(0, BalanceDue) - ServicesDue;

    /// <summary>
    /// Ce qui a été compté en plus du séjour, dans l'ordre du compte, avec ce
    /// qui reste à payer sur chaque ligne. Une somme déjà versée solde les
    /// plus anciennes d'abord : la somme des restes vaut <see cref="ServicesDue"/>.
    /// </summary>
    public IReadOnlyList<ServiceLine> ServiceLines()
    {
        var lines = _entries.Where(e => e.Kind is EntryKind.Service or EntryKind.Adjustment).OrderBy(e => e.Position).ToList();
        var settled = Math.Max(0, lines.Where(e => e.Amount > 0).Sum(e => e.Amount) - ServicesDue);
        var result = new List<ServiceLine>(lines.Count);
        foreach (var line in lines)
        {
            var covered = Math.Min(settled, Math.Max(0, line.Amount));
            settled -= covered;
            result.Add(new ServiceLine(line, Math.Max(0, line.Amount - covered)));
        }
        return result;
    }

    /// <summary>L'argent reçu à la réception pour les services : par « Reçu » (espèces annoncées) ou par un encaissement.</summary>
    public IReadOnlyList<FolioEntry> ServicePayments() =>
        [.. _entries.Where(e => e.Kind == EntryKind.Payment && e.Channel == PaymentChannel.Counter && !e.ReportedByPayment).OrderBy(e => e.Position)];

    /// <summary>Départ enregistré : le voyageur peut obtenir sa facture lui-même.</summary>
    public bool HasDeparted => StayStatus == StayStatus.CheckedOut;

    /// <summary>Ouvre le compte d'une réservation confirmée, avec le prix du séjour.</summary>
    public static Folio Open(ConfirmedStay stay, DateTimeOffset now)
    {
        var folio = new Folio
        {
            Id = Guid.CreateVersion7(now),
            ReservationId = stay.ReservationId,
            ReservationReference = StayReference.Key(stay.Reference),
            EstablishmentId = stay.EstablishmentId,
            GuestId = stay.GuestId,
            GuestName = stay.GuestName,
            GuestEmail = BillingRules.ContactEmail(stay.GuestEmail),
            GuestPhone = BillingRules.ContactPhone(stay.GuestPhone),
            EstablishmentName = stay.EstablishmentName,
            StayFrom = stay.StayFrom,
            StayTo = stay.StayTo,
            Status = FolioStatus.Open,
            StayStatus = StayStatus.Confirmed,
            CreatedAt = now,
        };
        if (stay.TotalAmount > 0)
        {
            folio.Add(EntryKind.Stay, stay.TotalAmount, $"Séjour du {Day(stay.StayFrom)} au {Day(stay.StayTo)}",
                StaySource(stay.ReservationId), channel: null, method: null, externalReference: null, recordedBy: null, now);
        }
        folio.StayPrice = stay.TotalAmount;
        return folio;
    }

    /// <summary>Arrivée enregistrée. Sans effet sur un séjour annulé ou déjà parti.</summary>
    public void CheckIn(DateTimeOffset at)
    {
        if (StayStatus == StayStatus.Confirmed)
        {
            StayStatus = StayStatus.CheckedIn;
            CheckedInAt = at;
            Revision++;
        }
    }

    /// <summary>Départ enregistré : le voyageur peut désormais obtenir sa facture.</summary>
    public void CheckOut(DateTimeOffset at)
    {
        if (StayStatus is StayStatus.Confirmed or StayStatus.CheckedIn)
        {
            StayStatus = StayStatus.CheckedOut;
            CheckedOutAt = at;
            Revision++;
        }
    }

    /// <summary>
    /// Annulation : le prix du séjour devient ce que l'hôtel garde (frais
    /// d'annulation), par une ligne d'écart ; la ligne d'origine reste. Le
    /// remboursement, lui, arrivera par son propre message.
    /// </summary>
    /// <returns>Faux : déjà annulé, rien n'a changé.</returns>
    public bool Cancel(CancelledStay cancellation, DateTimeOffset now)
    {
        if (StayStatus == StayStatus.Cancelled)
        {
            return false;
        }
        EnsureOpen();

        var difference = cancellation.Retained - StayPrice;
        if (difference != 0)
        {
            var label = cancellation.Retained > 0
                ? $"Annulation : frais retenus ({Fcfa(cancellation.Retained)})"
                : "Annulation sans frais";
            Add(EntryKind.Stay, difference, label, CancellationSource(ReservationId),
                channel: null, method: null, externalReference: null, recordedBy: null, now);
        }
        StayPrice = cancellation.Retained;
        StayStatus = StayStatus.Cancelled;
        CancelledAt = cancellation.CancelledAt;
        Revision++;
        return true;
    }

    /// <summary>
    /// Ce qu'une prolongation ajoute au prix du séjour : l'écart entre le
    /// nouveau total de la réservation et le prix déjà porté. Jamais négatif :
    /// une prolongation ne fait pas baisser le compte.
    /// </summary>
    public long ExtensionCharge(ExtendedStay extension) => Math.Max(0, extension.TotalAmount - StayPrice);

    /// <summary>
    /// Séjour prolongé par l'hôtel : les nuits de plus s'ajoutent par une ligne
    /// d'écart (la ligne d'origine reste), et le jour de départ avance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Le prix et le départ ne font que MONTER : un message ancien qui arrive
    /// après un plus récent (total plus bas, départ plus tôt), un renvoi, ou un
    /// départ tardif (même jour, sans prix) ne changent rien.
    /// </para>
    /// <para>
    /// Refusé sur un compte facturé (<see cref="RuleCode.FolioClosed"/>) : une
    /// facture émise ne change pas en silence, il faut d'abord un avoir. Refusé
    /// aussi sur un séjour annulé (<see cref="RuleCode.StayCancelled"/>).
    /// </para>
    /// </remarks>
    /// <returns>Faux : rien à changer (déjà porté, message ancien ou départ tardif).</returns>
    public bool Extend(ExtendedStay extension, DateTimeOffset now)
    {
        var charge = ExtensionCharge(extension);
        var addedNights = extension.StayTo.DayNumber - StayTo.DayNumber;
        // Client arrivé avant sa date : l'arrivée ne fait que reculer, elle aussi.
        var earlierNights = extension.StayFrom is { } arrival ? Math.Max(0, StayFrom.DayNumber - arrival.DayNumber) : 0;
        if (charge == 0 && addedNights <= 0 && earlierNights == 0)
        {
            return false;
        }
        if (StayStatus == StayStatus.Cancelled)
        {
            throw new RuleException(RuleCode.StayCancelled, "Ce séjour est annulé : il ne peut pas être prolongé.");
        }
        EnsureOpen();

        if (charge > 0)
        {
            // Libellé tiré des dates du compte, pas du nombre de nuits du message :
            // si une prolongation a été manquée, la suivante la rattrape et le
            // libellé reste juste.
            var label = earlierNights > 0
                ? $"Arrivée avancée au {Day(extension.StayFrom!.Value)} ({earlierNights} nuit{(earlierNights > 1 ? "s" : string.Empty)} de plus)"
                : addedNights > 0
                ? $"Prolongation jusqu'au {Day(extension.StayTo)} ({addedNights} nuit{(addedNights > 1 ? "s" : string.Empty)} de plus)"
                : "Prolongation du séjour";
            // Une origine par palier de total : le même palier ne peut être porté
            // deux fois (index unique), même par deux messages différents.
            Add(EntryKind.Stay, charge, label, ExtensionSource(ReservationId, extension.TotalAmount),
                channel: null, method: null, externalReference: null, recordedBy: null, now);
            StayPrice += charge;
        }
        if (addedNights > 0)
        {
            StayTo = extension.StayTo;
        }
        if (earlierNights > 0)
        {
            StayFrom = extension.StayFrom!.Value;
        }
        Revision++;
        return true;
    }

    /// <summary>Un service livré pendant le séjour, rapporté par le service Services du séjour.</summary>
    public FolioEntry AddServiceCharge(Guid sourceId, string? description, long? amount, DateTimeOffset now)
    {
        EnsureOpen();
        if (StayStatus == StayStatus.Cancelled)
        {
            throw new RuleException(RuleCode.StayCancelled, "Ce séjour est annulé : aucun service ne peut y être ajouté.");
        }
        return Add(EntryKind.Service, BillingRules.PositiveAmount(amount),
            BillingRules.Required(description, BillingRules.DescriptionMaxLength, RuleCode.InvalidRequest, "Libellé"),
            ServiceSource(sourceId), channel: null, method: null, externalReference: null, recordedBy: null, now);
    }

    /// <summary>
    /// Un paiement reçu, rapporté par le service Paiement. Accepté MÊME sur
    /// un compte facturé ou annulé, ou au-delà du reste dû : l'argent est déjà
    /// arrivé, le compte doit dire la vérité. Le trop-perçu apparaît en reste
    /// dû négatif, que l'hôtel voit et règle.
    /// </summary>
    public FolioEntry RecordPayment(ReceivedPayment payment, DateTimeOffset now)
    {
        var label = payment.Channel == PaymentChannel.Online
            ? $"Paiement en ligne ({payment.Provider ?? BillingRules.LabelOf(payment.Method)})"
            : $"Encaissement à la réception ({BillingRules.LabelOf(payment.Method)})";
        return Add(EntryKind.Payment, -payment.Amount, label, PaymentSource(payment.PaymentId), payment.Channel,
            payment.Provider ?? BillingRules.CodeOf(payment.Method), payment.ProviderReference, recordedBy: null, now);
    }

    /// <summary>
    /// Un règlement demandé depuis l'application, une fois l'argent là :
    /// espèces confirmées par la réception, ou paiement en ligne SIMULÉ
    /// (serveur de dev, en attendant un agrégateur de paiement).
    /// </summary>
    /// <remarks>Comme un paiement rapporté, accepté même sur un compte figé : l'argent est arrivé.</remarks>
    /// <param name="atCounter">Part des espèces encaissée par le service Paiement, qui la rapportera lui-même.</param>
    public FolioEntry RecordSettlement(Settlement settlement, Guid? recordedBy, DateTimeOffset now, long atCounter = 0) =>
        settlement.Method == SettlementMethod.Cash
            ? Add(EntryKind.Payment, atCounter - settlement.Amount, $"Encaissement à la réception ({BillingRules.LabelOf(CounterMethod.Cash)})",
                SettlementSource(settlement.Id), PaymentChannel.Counter, BillingRules.CodeOf(CounterMethod.Cash),
                externalReference: null, recordedBy, now)
            : Add(EntryKind.Payment, -settlement.Amount, $"Paiement en ligne ({SimulatedProvider})",
                SettlementSource(settlement.Id), PaymentChannel.Online, SimulatedProvider,
                externalReference: null, recordedBy, now);

    /// <summary>Le « prestataire » des paiements simulés : il se voit sur la note, on ne le confond pas avec de l'argent réel.</summary>
    public const string SimulatedProvider = "MOCK";

    /// <summary>
    /// La réception a reçu de l'argent pour les services. Jamais plus que ce
    /// qui reste dû pour eux : le prix du séjour, lui, s'encaisse par le
    /// service Paiement, sinon Hébergement le réclamerait encore au départ.
    /// </summary>
    public FolioEntry RecordServicePayment(Guid paymentId, long amount, CounterMethod method, string? externalReference, Guid recordedBy, DateTimeOffset now)
    {
        if (ServicesDue == 0)
        {
            throw new RuleException(RuleCode.NothingDue, "Aucun service n'est à payer sur ce séjour.");
        }
        if (amount > ServicesDue)
        {
            throw new RuleException(RuleCode.InvalidAmount, $"Il reste {Fcfa(ServicesDue)} à payer pour les services.");
        }
        return Add(EntryKind.Payment, -amount, $"Encaissement à la réception ({BillingRules.LabelOf(method)})",
            CounterSource(paymentId), PaymentChannel.Counter, BillingRules.CodeOf(method), externalReference, recordedBy, now);
    }

    /// <summary>Un remboursement effectué par le service Paiement. Comme un paiement, il dit un fait.</summary>
    public FolioEntry RecordRefund(SentRefund refund, DateTimeOffset now) =>
        Add(EntryKind.Refund, refund.Amount, $"Remboursement ({BillingRules.LabelOf(refund.Method)})",
            RefundSource(refund.RefundId), PaymentChannel.Online, BillingRules.CodeOf(refund.Method),
            externalReference: null, recordedBy: null, now);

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
    public static string StaySource(Guid reservationId) => $"stay:{reservationId}";
    public static string CancellationSource(Guid reservationId) => $"cancellation:{reservationId}";
    public static string ExtensionSource(Guid reservationId, long totalAmount) => $"extension:{reservationId}:{totalAmount}";
    public static string ServiceSource(Guid id) => $"service:{id}";
    public static string PaymentSource(Guid id) => $"{FolioEntry.PaymentPrefix}{id}";
    public static string RefundSource(Guid id) => $"{FolioEntry.RefundPrefix}{id}";
    public static string CounterSource(Guid id) => $"counter:{id}";
    public static string AdjustmentSource(Guid id) => $"adjustment:{id}";
    public static string SettlementSource(Guid id) => $"settlement:{id}";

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
