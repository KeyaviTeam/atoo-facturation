using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Messaging;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>Une facture émise, ou celle qui existait déjà.</summary>
/// <param name="Created">Faux : le séjour était déjà facturé, c'est la facture existante.</param>
public sealed record IssuedInvoice(Invoice Invoice, bool Created);

/// <summary>Un document à télécharger : la facture, ou l'avoir qui l'annule.</summary>
public sealed record BillingDocument(Invoice Invoice, bool IsCreditNote);

/// <summary>
/// Factures et avoirs. Les numéros se suivent sans trou, par hôtel : un
/// numéro est réservé dans la même transaction que le document, donc une
/// émission qui échoue ne consomme rien.
/// </summary>
/// <remarks>
/// Chaque document émis est annoncé par <c>invoice.generated</c>. Le message
/// est écrit dans l'outbox DANS la transaction du document : si l'une des
/// deux écritures échoue, aucune n'a lieu.
/// </remarks>
public sealed class InvoiceService(
    BillingDbContext db,
    FolioLoader folios,
    TimeProvider clock,
    BillingMetrics metrics)
{
    /// <summary>Garde-fou de taille de réponse ; les plus récentes passent d'abord.</summary>
    public const int HotelListLimit = 500;

    /// <summary>
    /// La facture valable du voyageur pour ce séjour, ou <c>null</c>.
    /// </summary>
    public async Task<InvoiceView?> GetForGuestAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var invoice = await db.Invoices.AsNoTracking()
            .SingleOrDefaultAsync(i => i.GuestId == guestId && i.ReservationReference == key && i.Status == InvoiceStatus.Issued, ct);
        return invoice is null ? null : InvoiceView.Of(invoice, forHotel: false);
    }

    /// <summary>
    /// Le voyageur obtient lui-même sa facture, une fois parti et tout réglé.
    /// Sans attendre la réception : le compte est juste, la facture aussi.
    /// </summary>
    /// <param name="correlationId">Identifiant de trace de la requête, recopié dans le message annonçant la facture.</param>
    public Task<IssuedInvoice> IssueForGuestAsync(Guid guestId, string reference, InvoiceBody body, string correlationId, CancellationToken ct) =>
        IssueAsync(reference, Requester.Guest(guestId), issuedBy: null, body, mustHaveDeparted: true, correlationId, ct);

    /// <summary>La réception émet la facture, au départ ou dès que tout est réglé.</summary>
    public Task<IssuedInvoice> IssueForHotelAsync(
        Guid hotelId, Guid employeeId, string reference, InvoiceBody body, string correlationId, CancellationToken ct) =>
        IssueAsync(reference, Requester.Hotel(hotelId), employeeId, body, mustHaveDeparted: false, correlationId, ct);

    public async Task<IReadOnlyList<InvoiceSummaryView>> ListForHotelAsync(Guid hotelId, CancellationToken ct) =>
        await db.Invoices.AsNoTracking()
            .Where(i => i.EstablishmentId == hotelId)
            .OrderByDescending(i => i.IssuedAt)
            .Take(HotelListLimit)
            .Select(i => new InvoiceSummaryView(i.Id, i.Number, i.Status, i.ReservationReference, i.PayerName, i.TotalCharges, i.IssuedAt, i.CreditNoteNumber))
            .ToListAsync(ct);

    public async Task<InvoiceView> GetForHotelAsync(Guid hotelId, Guid invoiceId, CancellationToken ct)
    {
        var invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId && i.EstablishmentId == hotelId, ct)
            ?? throw InvoiceNotFound();
        return InvoiceView.Of(invoice, forHotel: true);
    }

    /// <summary>
    /// L'avoir : il annule la facture (qui reste consultable), porte son
    /// propre numéro, et rouvre le compte pour qu'on le corrige.
    /// </summary>
    public Task<InvoiceView> IssueCreditNoteAsync(
        Guid hotelId, Guid employeeId, Guid invoiceId, CreditNoteBody body, string correlationId, CancellationToken ct)
    {
        BillingRules.Required(body.Reason, BillingRules.ReasonMaxLength, RuleCode.ReasonRequired, "Motif de l'avoir");

        return ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == invoiceId && i.EstablishmentId == hotelId, ct)
                ?? throw InvoiceNotFound();
            var folio = await db.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == invoice.FolioId, ct);

            if (invoice.Status != InvoiceStatus.Issued)
            {
                // Vérifié avant de réserver un numéro, pour ne pas en bloquer un pour rien.
                throw new RuleException(RuleCode.InvoiceAlreadyCancelled, "Cette facture est déjà annulée par un avoir.");
            }

            var number = await NextNumberAsync(hotelId, DocumentSequence.CreditNoteKind, ct);
            var now = clock.GetUtcNow();
            invoice.CancelWithCreditNote(folio, number, body.Reason, employeeId, now);
            db.Outbox.Add(InvoiceEvents.CreditNoteIssued(invoice, folio, correlationId, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            metrics.CreditNoteIssued();
            return InvoiceView.Of(invoice, forHotel: true);
        });
    }

    private Task<IssuedInvoice> IssueAsync(
        string reference, Requester requester, Guid? issuedBy, InvoiceBody body, bool mustHaveDeparted, string correlationId,
        CancellationToken ct)
    {
        BillingRules.Optional(body.PayerName, BillingRules.PayerNameMaxLength, "Nom du payeur");
        BillingRules.Optional(body.PayerTaxId, BillingRules.PayerTaxIdMaxLength, "Identifiant fiscal du payeur");

        return ConflictRetry.RunAsync(db, orDuplicate: true, attempt: async () =>
        {
            var folio = await folios.LoadAsync(reference, requester, ct);

            if (folio.Status == FolioStatus.Invoiced)
            {
                // Déjà facturé (par la réception, ou par un double appui) :
                // on rend la facture existante plutôt qu'une erreur.
                var current = await db.Invoices.SingleAsync(i => i.FolioId == folio.Id && i.Status == InvoiceStatus.Issued, ct);
                return new IssuedInvoice(current, Created: false);
            }

            if (mustHaveDeparted && !folio.HasDeparted)
            {
                throw new RuleException(RuleCode.StayNotDeparted,
                    "La facture sera disponible après votre départ. La réception peut vous la remettre avant.");
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var number = await NextNumberAsync(folio.EstablishmentId, DocumentSequence.InvoiceKind, ct);
            var now = clock.GetUtcNow();
            var invoice = Invoice.Issue(folio, number, body.PayerName, body.PayerTaxId, issuedBy, now);
            db.Invoices.Add(invoice);
            db.Outbox.Add(InvoiceEvents.InvoiceIssued(invoice, folio, correlationId, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            metrics.InvoiceIssued();
            return new IssuedInvoice(invoice, Created: true);
        });
    }

    /// <summary>
    /// Une facture ou un avoir, par l'identifiant donné dans
    /// <c>invoice.generated</c>. Le voyageur ne voit que les siens ; l'hôtel,
    /// que ceux de son établissement. Sinon : « introuvable ».
    /// </summary>
    public async Task<BillingDocument> GetDocumentAsync(Guid documentId, Requester requester, CancellationToken ct)
    {
        var invoice = await db.Invoices.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == documentId || i.CreditNoteId == documentId, ct);
        if (invoice is null
            || (requester.GuestId is { } guest && invoice.GuestId != guest)
            || (requester.HotelId is { } hotel && invoice.EstablishmentId != hotel))
        {
            throw InvoiceNotFound();
        }
        return new BillingDocument(invoice, IsCreditNote: invoice.CreditNoteId == documentId);
    }

    /// <summary>
    /// Réserve le numéro suivant de l'hôtel pour cette sorte de document.
    /// Une seule instruction, atomique : la première fois elle crée le
    /// compteur, ensuite elle l'augmente. La ligne reste verrouillée jusqu'à
    /// la fin de la transaction : deux factures du même hôtel au même instant
    /// reçoivent deux numéros qui se suivent.
    /// </summary>
    private async Task<int> NextNumberAsync(Guid hotelId, string kind, CancellationToken ct)
    {
        // ToListAsync sans autre opérateur : la requête part telle quelle
        // (une instruction INSERT ne peut pas être enveloppée dans un SELECT).
        var numbers = await db.Database.SqlQuery<int>($"""
            INSERT INTO document_sequence (establishment_id, kind, last_number) VALUES ({hotelId}, {kind}, 1)
            ON CONFLICT (establishment_id, kind) DO UPDATE SET last_number = document_sequence.last_number + 1
            RETURNING last_number AS "Value"
            """).ToListAsync(ct);
        return numbers.Single();
    }

    private static RuleException InvoiceNotFound() => new(RuleCode.InvoiceNotFound, "Facture introuvable.");
}
