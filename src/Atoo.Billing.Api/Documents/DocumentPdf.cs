using System.Globalization;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Domain;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Atoo.Billing.Api.Documents;

/// <summary>
/// Le PDF d'une facture ou d'un avoir (bibliothèque QuestPDF).
/// </summary>
/// <remarks>
/// <para>
/// <b>Fabriqué à chaque téléchargement</b>, à partir de la facture FIGÉE en
/// base (Invoice) : il ne peut pas diverger d'elle, et rien n'est stocké.
/// Le même document donne toujours le même contenu.
/// </para>
/// <para>
/// <b>Ce qu'il ne contient pas encore</b> : adresse et identifiants légaux
/// de l'hôtel (RCCM, compte contribuable), taxes. Ils viendront quand le
/// Catalogue les fournira ; rien n'est inventé en attendant.
/// </para>
/// <para>
/// <b>Licence.</b> QuestPDF « Community » : gratuite tant que l'entreprise
/// réalise moins d'1 M$ de chiffre d'affaires annuel. À revoir au-delà.
/// </para>
/// </remarks>
public static class DocumentPdf
{
    static DocumentPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static byte[] Render(BillingDocument document) =>
        Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(text => text.FontSize(10).FontColor(Colors.Grey.Darken4));
            page.Header().Element(header => Header(header, document));
            page.Content().PaddingVertical(20).Element(content =>
            {
                if (document.IsCreditNote)
                {
                    CreditNoteBody(content, document.Invoice);
                }
                else
                {
                    InvoiceBody(content, document.Invoice);
                }
            });
            page.Footer().Row(row =>
            {
                row.RelativeItem().Text("Montants en francs CFA (XOF).").FontSize(8).FontColor(Colors.Grey.Darken1);
                row.AutoItem().Text(text =>
                {
                    text.DefaultTextStyle(style => style.FontSize(8).FontColor(Colors.Grey.Darken1));
                    text.Span("Page ");
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        })).GeneratePdf();

    /// <summary>Nom du fichier proposé au téléchargement : <c>F-000042.pdf</c>.</summary>
    public static string FileName(BillingDocument document) =>
        $"{(document.IsCreditNote ? document.Invoice.CreditNoteNumber : document.Invoice.Number)}.pdf";

    private static void Header(IContainer container, BillingDocument document)
    {
        var invoice = document.Invoice;
        var (title, number, date) = document.IsCreditNote
            ? ("AVOIR", invoice.CreditNoteNumber!, invoice.CancelledAt!.Value)
            : ("FACTURE", invoice.Number, invoice.IssuedAt);

        container.Row(row =>
        {
            row.RelativeItem().Column(column =>
            {
                if (invoice.EstablishmentName is { } hotel)
                {
                    column.Item().Text(hotel).FontSize(14).SemiBold();
                }
            });
            row.AutoItem().AlignRight().Column(column =>
            {
                column.Item().AlignRight().Text(title).FontSize(18).Bold();
                column.Item().AlignRight().Text($"N° {number}");
                column.Item().AlignRight().Text($"Émis le {Moment(date)}");
            });
        });
    }

    private static void Parties(ColumnDescriptor column, Invoice invoice)
    {
        column.Item().PaddingBottom(15).Row(row =>
        {
            row.RelativeItem().Column(payer =>
            {
                payer.Item().Text("Facturé à").FontSize(8).FontColor(Colors.Grey.Darken1);
                payer.Item().Text(invoice.PayerName).SemiBold();
                if (invoice.PayerTaxId is { } taxId)
                {
                    payer.Item().Text($"N° contribuable : {taxId}");
                }
            });
            row.RelativeItem().Column(stay =>
            {
                stay.Item().Text("Séjour").FontSize(8).FontColor(Colors.Grey.Darken1);
                stay.Item().Text(invoice.GuestName).SemiBold();
                stay.Item().Text($"Du {Day(invoice.StayFrom)} au {Day(invoice.StayTo)}");
                stay.Item().Text($"Réservation {invoice.ReservationReference}");
            });
        });
    }

    private static void InvoiceBody(IContainer container, Invoice invoice) => container.Column(column =>
    {
        Parties(column, invoice);

        if (invoice.CreditNoteNumber is { } creditNote)
        {
            // La facture reste consultable après son annulation : on le dit en tête.
            column.Item().PaddingBottom(10).Background(Colors.Red.Lighten5).Padding(8)
                .Text($"Facture annulée par l'avoir {creditNote} du {Moment(invoice.CancelledAt!.Value)}.")
                .FontColor(Colors.Red.Darken2);
        }

        column.Item().Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.ConstantColumn(70);
                columns.RelativeColumn();
                columns.ConstantColumn(100);
            });
            table.Header(header =>
            {
                HeaderCell(header.Cell(), "Date");
                HeaderCell(header.Cell(), "Libellé");
                HeaderCell(header.Cell().AlignRight(), "Montant");
            });
            foreach (var line in invoice.Lines.OrderBy(l => l.Position))
            {
                BodyCell(table.Cell(), Day(DateOnly.FromDateTime(line.Date.UtcDateTime)));
                BodyCell(table.Cell(), line.Description);
                BodyCell(table.Cell().AlignRight(), Folio.Fcfa(line.Amount));
            }
        });

        column.Item().PaddingTop(10).AlignRight().Width(220).Column(totals =>
        {
            Total(totals, "Total", invoice.TotalCharges, strong: false);
            Total(totals, "Payé", invoice.TotalPaid, strong: false);
            Total(totals, "Reste dû", invoice.TotalCharges - invoice.TotalPaid, strong: true);
        });
    });

    private static void CreditNoteBody(IContainer container, Invoice invoice) => container.Column(column =>
    {
        Parties(column, invoice);
        column.Item().PaddingBottom(10)
            .Text($"Cet avoir annule la facture {invoice.Number} du {Moment(invoice.IssuedAt)}.");
        if (invoice.CancelReason is { } reason)
        {
            column.Item().PaddingBottom(10).Text($"Motif : {reason}");
        }
        column.Item().PaddingTop(10).AlignRight().Width(220).Column(totals =>
            Total(totals, "Montant de l'avoir", -invoice.TotalCharges, strong: true));
    });

    private static void HeaderCell(IContainer cell, string text) =>
        cell.BorderBottom(1).BorderColor(Colors.Grey.Medium).PaddingVertical(4).Text(text).SemiBold();

    private static void BodyCell(IContainer cell, string text) =>
        cell.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(4).Text(text);

    private static void Total(ColumnDescriptor totals, string label, long amount, bool strong) =>
        totals.Item().Row(row =>
        {
            var name = row.RelativeItem().Text(label);
            var value = row.AutoItem().Text(Folio.Fcfa(amount));
            if (strong)
            {
                name.Bold();
                value.Bold();
            }
        });

    private static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// Date et heure d'émission. Heure UTC, qui est aussi l'heure de
    /// Côte d'Ivoire (pas de décalage ni d'heure d'été).
    /// </summary>
    private static string Moment(DateTimeOffset at) =>
        at.UtcDateTime.ToString("dd/MM/yyyy 'à' HH:mm", CultureInfo.InvariantCulture);
}
