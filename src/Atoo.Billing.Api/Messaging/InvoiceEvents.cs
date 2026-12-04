using System.Globalization;
using System.Text.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Persistence;

namespace Atoo.Billing.Api.Messaging;

/// <summary>
/// Le message <c>invoice.generated.v1</c> (atoo-contracts) : la facturation a
/// produit un document. Notification l'envoie au client, Hébergement
/// l'affiche sur la fiche de la réservation.
/// </summary>
/// <remarks>
/// Un message par document : la facture à son émission, puis l'avoir s'il
/// l'annule (<c>documentType</c> <c>CREDIT_NOTE</c>, avec son propre numéro
/// et son propre PDF). Le message est rangé dans l'outbox, jamais envoyé
/// directement.
/// </remarks>
public static class InvoiceEvents
{
    public const string Type = "invoice.generated";
    public const int Version = 1;
    public const string Exchange = "atoo.billing";
    public const string RoutingKey = "invoice.generated.v1";
    public const string Producer = "billing-service";

    public const string InvoiceDocument = "INVOICE";
    public const string CreditNoteDocument = "CREDIT_NOTE";

    /// <summary>La facture vient d'être émise.</summary>
    public static OutboxMessage InvoiceIssued(Invoice invoice, Folio folio, string correlationId, DateTimeOffset now) =>
        Generated(invoice.Id, InvoiceDocument, invoice.Number, invoice.IssuedAt, invoice, folio, correlationId, now);

    /// <summary>L'avoir qui annule la facture vient d'être émis.</summary>
    public static OutboxMessage CreditNoteIssued(Invoice invoice, Folio folio, string correlationId, DateTimeOffset now) =>
        Generated(
            invoice.CreditNoteId ?? throw new InvalidOperationException("Facture sans avoir."),
            CreditNoteDocument,
            invoice.CreditNoteNumber!,
            invoice.CancelledAt!.Value,
            invoice, folio, correlationId, now);

    private static OutboxMessage Generated(
        Guid documentId, string documentType, string number, DateTimeOffset issuedAt,
        Invoice invoice, Folio folio, string correlationId, DateTimeOffset now)
    {
        var messageId = Guid.CreateVersion7(now);
        var envelope = new
        {
            messageId,
            type = Type,
            version = Version,
            occurredAt = Instant(now),
            producer = Producer,
            correlationId,
            data = new
            {
                documentId,
                documentType,
                number,
                reservationId = folio.ReservationId,
                reference = invoice.ReservationReference,
                establishmentId = invoice.EstablishmentId,
                // Montant du document, toujours positif : pour un avoir,
                // c'est le montant de la facture qu'il annule.
                totalAmount = invoice.TotalCharges,
                currency = invoice.Currency,
                issuedAt = Instant(issuedAt),
                downloadPath = BillingEndpoints.DocumentPdfPath(documentId),
                // La personne du séjour, même si la facture est au nom d'une
                // société : c'est elle qui reçoit l'e-mail. email et phone
                // sont toujours présents, à null s'ils sont inconnus.
                contact = new { name = invoice.GuestName, email = folio.GuestEmail, phone = folio.GuestPhone },
            },
        };
        return OutboxMessage.Create(
            messageId, Exchange, RoutingKey, Type, correlationId, JsonSerializer.Serialize(envelope), now);
    }

    /// <summary>Instant UTC au format commun : <c>2026-12-02T10:15:00.000Z</c>.</summary>
    private static string Instant(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
