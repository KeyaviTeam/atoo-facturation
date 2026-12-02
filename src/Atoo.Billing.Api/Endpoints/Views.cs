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
/// <c>UpToDate</c> faux : Réservation n'a pas répondu, le prix du séjour
/// est celui du dernier passage.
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
    bool UpToDate,
    IReadOnlyList<EntryView> Entries)
{
    public static FolioView Of(LoadedFolio loaded, bool forHotel)
    {
        var folio = loaded.Folio;
        return new FolioView(
            folio.ReservationReference, folio.Status, BillingRules.Currency,
            folio.TotalCharges, folio.TotalPaid, folio.BalanceDue,
            folio.GuestName, folio.StayFrom, folio.StayTo, loaded.IsUpToDate,
            [.. folio.Entries.OrderBy(e => e.Position).Select(e => EntryView.Of(e, forHotel))]);
    }
}

/// <summary>Réponse aux services internes : la ligne inscrite et le compte qui en résulte.</summary>
public sealed record InternalEntryView(Guid EntryId, string Reference, FolioStatus Status, long TotalCharges, long TotalPaid, long BalanceDue)
{
    public static InternalEntryView Of(FolioEntry entry, Folio folio) =>
        new(entry.Id, folio.ReservationReference, folio.Status, folio.TotalCharges, folio.TotalPaid, folio.BalanceDue);
}

/// <summary>Le reste dû, pour un autre service (Réservation affiche « payée » ou « acompte versé »).</summary>
public sealed record BalanceView(string Reference, FolioStatus Status, long TotalCharges, long TotalPaid, long BalanceDue, bool UpToDate)
{
    public static BalanceView Of(LoadedFolio loaded) => new(
        loaded.Folio.ReservationReference, loaded.Folio.Status,
        loaded.Folio.TotalCharges, loaded.Folio.TotalPaid, loaded.Folio.BalanceDue, loaded.IsUpToDate);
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
public sealed record CreditNoteView(string Number, DateTimeOffset IssuedAt, string Reason);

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
    CreditNoteView? CreditNote,
    IReadOnlyList<InvoiceLineView> Lines)
{
    public static InvoiceView Of(Invoice i, bool forHotel) => new(
        i.Id, i.Number, i.Status, i.ReservationReference, i.PayerName, i.PayerTaxId, i.GuestName, i.EstablishmentName,
        i.StayFrom, i.StayTo, i.Currency, i.TotalCharges, i.TotalPaid, i.IssuedAt,
        forHotel ? i.IssuedBy : null,
        i.CreditNoteNumber is null ? null : new CreditNoteView(i.CreditNoteNumber, i.CancelledAt!.Value, i.CancelReason!),
        [.. i.Lines.OrderBy(l => l.Position).Select(l => new InvoiceLineView(l.Position, l.Kind, l.Description, l.Amount, l.Date))]);
}

/// <summary>Une ligne de la liste des factures de l'hôtel.</summary>
public sealed record InvoiceSummaryView(
    Guid Id, string Number, InvoiceStatus Status, string Reference, string PayerName, long TotalCharges,
    DateTimeOffset IssuedAt, string? CreditNoteNumber);

// --- Corps de requête. Champs facultatifs à la lecture : c'est le domaine
// --- qui dit ce qui manque, avec un code clair, plutôt qu'une erreur JSON.

public sealed record CounterPaymentBody(string? Method, long? Amount, string? Reference);

public sealed record AdjustmentBody(long? Amount, string? Reason);

public sealed record DecisionBody(bool? Approved, string? Note);

public sealed record InvoiceBody(string? PayerName, string? PayerTaxId);

public sealed record CreditNoteBody(string? Reason);

public sealed record OnlinePaymentBody(Guid? PaymentId, string? Provider, long? Amount);

public sealed record RefundBody(Guid? RefundId, string? Provider, long? Amount);

public sealed record ChargeBody(Guid? SourceId, string? Description, long? Amount);
