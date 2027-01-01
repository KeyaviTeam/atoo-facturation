using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Api.Endpoints;

// Formes des réponses et des corps de requête (docs/contrat-facturation.md).
// Les montants sont des entiers en FCFA ; les énumérations s'écrivent en
// majuscules (PAYMENT, INVOICED).

/// <summary>Une ligne du compte. Ce qui ne regarde que l'hôtel est vide pour le voyageur.</summary>
public sealed record EntryView(
    Guid Id,
    EntryKind Kind,
    long Amount,
    string Description,
    PaymentChannel? Channel,
    string? Method,
    string? ExternalReference,
    Guid? RecordedBy,
    DateTimeOffset CreatedAt)
{
    public static EntryView Of(FolioEntry entry, bool forHotel) => new(
        entry.Id, entry.Kind, entry.Amount, entry.Description, entry.Channel, entry.Method,
        forHotel ? entry.ExternalReference : null,
        forHotel ? entry.RecordedBy : null,
        entry.CreatedAt);
}

/// <summary>
/// Le compte d'un séjour : ce qu'il coûte, ce qui est payé, ce qui reste.
/// <c>StayStatus</c> dit où en est le séjour (confirmé, arrivé, parti, annulé).
/// </summary>
public sealed record FolioView(
    string Reference,
    FolioStatus Status,
    string Currency,
    long TotalCharges,
    long TotalPaid,
    long BalanceDue,
    string GuestName,
    DateOnly StayFrom,
    DateOnly StayTo,
    StayStatus StayStatus,
    IReadOnlyList<EntryView> Entries,
    PendingCashView? PendingCash,
    long StayDue,
    long ServicesDue,
    bool ServicesOnline)
{
    /// <param name="servicesOnline">Les services peuvent se payer en ligne depuis l'appli.</param>
    /// <param name="pendingCash">Espèces annoncées par le voyageur, pas encore confirmées par l'hôtel.</param>
    public static FolioView Of(Folio folio, bool forHotel, bool servicesOnline, PendingCashView? pendingCash = null) => new(
        folio.ReservationReference, folio.Status, BillingRules.Currency,
        folio.TotalCharges, folio.TotalPaid, folio.BalanceDue,
        folio.GuestName, folio.StayFrom, folio.StayTo, folio.StayStatus,
        [.. folio.Entries.OrderBy(e => e.Position).Select(e => EntryView.Of(e, forHotel))],
        pendingCash, folio.StayShareDue, folio.ServicesDue, servicesOnline);
}

/// <summary>Espèces annoncées dans l'appli : elles ne comptent pas tant que l'hôtel ne les a pas reçues.</summary>
public sealed record PendingCashView(Guid Id, long Amount, DateTimeOffset AnnouncedAt)
{
    public static PendingCashView Of(Settlement settlement) => new(settlement.Id, settlement.Amount, settlement.CreatedAt);
}

/// <summary>
/// Un règlement vu par la réception : qui, combien, et où en est son compte
/// (ce qu'il a consommé et déjà payé), pour décider en connaissance de cause.
/// </summary>
public sealed record SettlementView(
    Guid Id,
    string Reference,
    string GuestName,
    SettlementMethod Method,
    long Amount,
    SettlementStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    long TotalCharges,
    long TotalPaid,
    long BalanceDue)
{
    public static SettlementView Of(Settlement settlement, Folio folio) => new(
        settlement.Id, settlement.ReservationReference, settlement.GuestName, settlement.Method, settlement.Amount,
        settlement.Status, settlement.CreatedAt, settlement.DecidedAt, folio.TotalCharges, folio.TotalPaid, folio.BalanceDue);
}

/// <summary>
/// Les services d'un séjour vus par la réception : chaque ligne avec son
/// reste, ce qui a déjà été reçu pour eux, et le total à encaisser.
/// Le prix du séjour n'y figure pas : Business le connaît par Hébergement.
/// </summary>
public sealed record StayServicesView(
    string Reference,
    string GuestName,
    long Due,
    IReadOnlyList<ServiceLineView> Lines,
    IReadOnlyList<ServicePaymentView> Payments)
{
    public static StayServicesView Of(Folio folio) => new(
        folio.ReservationReference, folio.GuestName, folio.ServicesDue,
        [.. folio.ServiceLines().Select(l => new ServiceLineView(l.Entry.Id, l.Entry.Kind, l.Entry.Description, l.Entry.Amount, l.Due, l.Entry.CreatedAt))],
        [.. folio.ServicePayments().Select(ServicePaymentView.Of)]);
}

public sealed record ServiceLineView(Guid Id, EntryKind Kind, string Description, long Amount, long Due, DateTimeOffset CreatedAt);

/// <param name="Amount">Positif : la somme reçue.</param>
public sealed record ServicePaymentView(Guid Id, long Amount, string? Method, string? ExternalReference, DateTimeOffset PaidAt)
{
    public static ServicePaymentView Of(FolioEntry entry) =>
        new(entry.Id, -entry.Amount, entry.Method, entry.ExternalReference, entry.CreatedAt);
}

/// <summary>Réponse aux services internes : la ligne inscrite et le compte qui en résulte.</summary>
public sealed record InternalEntryView(Guid EntryId, string Reference, FolioStatus Status, long TotalCharges, long TotalPaid, long BalanceDue)
{
    public static InternalEntryView Of(FolioEntry entry, Folio folio) =>
        new(entry.Id, folio.ReservationReference, folio.Status, folio.TotalCharges, folio.TotalPaid, folio.BalanceDue);
}

/// <summary>Le reste dû, pour un autre service (Réservation affiche « payée » ou « acompte versé »).</summary>
public sealed record BalanceView(string Reference, FolioStatus Status, long TotalCharges, long TotalPaid, long BalanceDue)
{
    public static BalanceView Of(Folio folio) => new(
        folio.ReservationReference, folio.Status, folio.TotalCharges, folio.TotalPaid, folio.BalanceDue);
}

public sealed record AdjustmentView(
    Guid Id,
    string Reference,
    long Amount,
    string Reason,
    AdjustmentStatus Status,
    Guid RequestedBy,
    DateTimeOffset RequestedAt,
    Guid? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    string? DecisionNote)
{
    public static AdjustmentView Of(AdjustmentRequest a) => new(
        a.Id, a.ReservationReference, a.Amount, a.Reason, a.Status, a.RequestedBy, a.RequestedAt, a.ReviewedBy, a.ReviewedAt, a.DecisionNote);
}

public sealed record InvoiceLineView(int Position, EntryKind Kind, string Description, long Amount, DateTimeOffset Date);

/// <summary>L'avoir qui annule une facture.</summary>
/// <param name="PdfPath">Chemin du PDF de l'avoir (même jeton que pour cette route).</param>
public sealed record CreditNoteView(string Number, DateTimeOffset IssuedAt, string Reason, string PdfPath);

/// <summary>Une facture complète, de quoi fabriquer le PDF sans rien demander d'autre.</summary>
public sealed record InvoiceView(
    Guid Id,
    string Number,
    InvoiceStatus Status,
    string Reference,
    string PayerName,
    string? PayerTaxId,
    string GuestName,
    string? EstablishmentName,
    DateOnly StayFrom,
    DateOnly StayTo,
    string Currency,
    long TotalCharges,
    long TotalPaid,
    DateTimeOffset IssuedAt,
    Guid? IssuedBy,
    string PdfPath,
    CreditNoteView? CreditNote,
    IReadOnlyList<InvoiceLineView> Lines)
{
    public static InvoiceView Of(Invoice i, bool forHotel) => new(
        i.Id, i.Number, i.Status, i.ReservationReference, i.PayerName, i.PayerTaxId, i.GuestName, i.EstablishmentName,
        i.StayFrom, i.StayTo, i.Currency, i.TotalCharges, i.TotalPaid, i.IssuedAt,
        forHotel ? i.IssuedBy : null,
        BillingEndpoints.DocumentPdfPath(i.Id),
        i.CreditNoteNumber is null
            ? null
            : new CreditNoteView(i.CreditNoteNumber, i.CancelledAt!.Value, i.CancelReason!, BillingEndpoints.DocumentPdfPath(i.CreditNoteId!.Value)),
        [.. i.Lines.OrderBy(l => l.Position).Select(l => new InvoiceLineView(l.Position, l.Kind, l.Description, l.Amount, l.Date))]);
}

/// <summary>Une ligne de la liste des factures de l'hôtel.</summary>
public sealed record InvoiceSummaryView(
    Guid Id, string Number, InvoiceStatus Status, string Reference, string PayerName, long TotalCharges,
    DateTimeOffset IssuedAt, string? CreditNoteNumber);

// --- Corps de requête. Champs facultatifs à la lecture : c'est le domaine
// --- qui dit ce qui manque, avec un code clair, plutôt qu'une erreur JSON.

public sealed record AdjustmentBody(long? Amount, string? Reason);

public sealed record DecisionBody(bool? Approved, string? Note);

/// <summary><c>method</c> : <c>WAVE</c> (simulé pour l'instant) ou <c>CASH</c>.</summary>
public sealed record SettlementBody(string? Method);

/// <param name="CounterAmount">
/// Part des espèces que la réception encaisse par le service Paiement (le
/// séjour lui-même) : elle arrivera par <c>payment.succeeded</c> et n'est donc
/// pas inscrite ici. Absente : tout est inscrit ici.
/// </param>
public sealed record SettlementDecisionBody(bool? Received, long? CounterAmount = null);

/// <param name="PaymentId">Choisi par l'appli : le même encaissement envoyé deux fois ne compte qu'une fois.</param>
public sealed record ServicePaymentBody(Guid? PaymentId, long? Amount, string? Method, string? ExternalReference);

public sealed record InvoiceBody(string? PayerName, string? PayerTaxId);

public sealed record CreditNoteBody(string? Reason);

public sealed record ChargeBody(Guid? SourceId, string? Description, long? Amount);
