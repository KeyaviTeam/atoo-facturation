using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Documents;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Messaging;

/// <summary>Règles de l'outbox et du PDF, sans base ni RabbitMQ.</summary>
public sealed class OutboxTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);

    private static OutboxMessage NewMessage() =>
        OutboxMessage.Create(Guid.NewGuid(), "atoo.billing", "invoice.generated.v1", "invoice.generated", "trace-1", "{}", Now);

    [Fact]
    public void Un_message_qui_echoue_attend_de_plus_en_plus_longtemps_puis_5_minutes_au_plus()
    {
        var message = NewMessage();

        var waits = new List<TimeSpan>();
        for (var i = 0; i < 12; i++)
        {
            message.MarkFailed("aucune file ne l'attend", Now);
            waits.Add(message.NextAttemptAt!.Value - Now);
        }

        Assert.Equal([2, 4, 8, 16, 32, 64, 128, 256, 300, 300, 300, 300], waits.Select(w => (int)w.TotalSeconds));
        Assert.Equal(12, message.Attempts);
        Assert.Null(message.PublishedAt);
    }

    [Fact]
    public void Un_message_envoye_efface_son_dernier_echec()
    {
        var message = NewMessage();
        message.MarkFailed("refusé par RabbitMQ", Now);

        message.MarkPublished(Now.AddSeconds(3));

        Assert.Equal((Now.AddSeconds(3), 2, null, null), (message.PublishedAt, message.Attempts, message.NextAttemptAt, message.LastError));
    }

    [Fact]
    public void Le_motif_d_echec_garde_est_borne()
    {
        var message = NewMessage();

        message.MarkFailed(new string('x', 5_000), Now);

        Assert.Equal(OutboxMessage.ErrorMaxLength, message.LastError!.Length);
    }

    [Fact]
    public void Une_longue_facture_et_son_avoir_se_dessinent_sur_plusieurs_pages()
    {
        var stay = TestStays.Stay(price: 100_000);
        var folio = Folio.Open(stay, Now);
        for (var i = 0; i < 80; i++)
        {
            folio.AddServiceCharge(Guid.NewGuid(), $"Boisson au bar n° {i} — « spécial » & ç", 1_000, Now);
        }
        folio.RecordPayment(TestStays.AtCounter(stay, folio.BalanceDue), Now);
        var invoice = Invoice.Issue(folio, 1, "Société Ivoirienne d'Exemple", "CI-0000000", Guid.NewGuid(), Now);
        var invoicePdf = DocumentPdf.Render(new BillingDocument(invoice, IsCreditNote: false));

        invoice.CancelWithCreditNote(folio, 1, "Payeur erroné", Guid.NewGuid(), Now.AddHours(1));
        var creditNotePdf = DocumentPdf.Render(new BillingDocument(invoice, IsCreditNote: true));

        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(invoicePdf[..5]));
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(creditNotePdf[..5]));
        Assert.Equal("AV-000001.pdf", DocumentPdf.FileName(new BillingDocument(invoice, IsCreditNote: true)));
    }
}
