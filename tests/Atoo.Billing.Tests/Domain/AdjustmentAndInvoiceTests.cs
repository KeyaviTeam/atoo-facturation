using Atoo.Billing.Api.Domain;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Domain;

/// <summary>Corrections (quatre yeux) et factures (figées), sans base ni HTTP.</summary>
public sealed class AdjustmentAndInvoiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);
    private static readonly Guid Receptionist = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();

    private static RuleCode Refused(Action action) => Assert.Throws<RuleException>(action).Code;

    private static Folio PaidFolio()
    {
        var stay = TestStays.Stay(price: 100_000);
        var folio = Folio.Open(stay, Now);
        folio.RecordPayment(TestStays.Online(stay, 30_000), Now);
        folio.RecordPayment(TestStays.AtCounter(stay, 70_000), Now);
        return folio;
    }

    [Fact]
    public void Une_correction_attend_la_decision_d_un_autre()
    {
        var folio = Folio.Open(TestStays.Stay(), Now);
        var adjustment = AdjustmentRequest.Create(folio, -10_000, " Climatisation en panne ", Receptionist, Now);

        Assert.Equal(AdjustmentStatus.Pending, adjustment.Status);
        Assert.Equal("Climatisation en panne", adjustment.Reason);
        // Demander ne change pas le compte.
        Assert.Equal(100_000, folio.BalanceDue);

        Assert.Equal(RuleCode.SelfApprovalForbidden, Refused(() => adjustment.Approve(Receptionist, null, Now)));

        adjustment.Approve(Manager, "Accordé", Now);
        var entry = folio.ApplyAdjustment(adjustment, Now);

        Assert.Equal(AdjustmentStatus.Approved, adjustment.Status);
        Assert.Equal((EntryKind.Adjustment, -10_000L, Manager), (entry.Kind, entry.Amount, entry.RecordedBy!.Value));
        Assert.Equal("Correction : Climatisation en panne", entry.Description);
        Assert.Equal(90_000, folio.BalanceDue);
    }

    [Fact]
    public void Le_demandeur_peut_retirer_sa_propre_correction()
    {
        var adjustment = AdjustmentRequest.Create(Folio.Open(TestStays.Stay(), Now), 5_000, "Minibar", Receptionist, Now);

        adjustment.Reject(Receptionist, "Erreur de ma part", Now);

        Assert.Equal(AdjustmentStatus.Rejected, adjustment.Status);
    }

    [Fact]
    public void Une_correction_ne_se_decide_qu_une_fois()
    {
        var adjustment = AdjustmentRequest.Create(Folio.Open(TestStays.Stay(), Now), 5_000, "Minibar", Receptionist, Now);
        adjustment.Reject(Manager, null, Now);

        Assert.Equal(RuleCode.AdjustmentAlreadyDecided, Refused(() => adjustment.Approve(Manager, null, Now)));
        Assert.Equal(RuleCode.AdjustmentAlreadyDecided, Refused(() => adjustment.Reject(Manager, null, Now)));
    }

    [Theory]
    [InlineData(0L, "Motif", RuleCode.InvalidAmount)]
    [InlineData(null, "Motif", RuleCode.InvalidAmount)]
    [InlineData(-1_000_000_001L, "Motif", RuleCode.InvalidAmount)]
    [InlineData(1_000L, "  ", RuleCode.ReasonRequired)]
    [InlineData(1_000L, null, RuleCode.ReasonRequired)]
    public void Une_correction_exige_un_montant_non_nul_et_un_motif(long? amount, string? reason, RuleCode expected)
    {
        Assert.Equal(expected, Refused(() => AdjustmentRequest.Create(Folio.Open(TestStays.Stay(), Now), amount, reason, Receptionist, Now)));
    }

    [Fact]
    public void La_facture_copie_le_compte_et_le_fige()
    {
        var folio = PaidFolio();

        var invoice = Invoice.Issue(folio, 42, payerName: null, payerTaxId: null, Receptionist, Now);

        Assert.Equal("F-000042", invoice.Number);
        Assert.Equal(InvoiceStatus.Issued, invoice.Status);
        Assert.Equal("Awa Traoré", invoice.PayerName);
        Assert.Equal("Hôtel Ivoire Lagune", invoice.EstablishmentName);
        Assert.Equal((100_000L, 100_000L), (invoice.TotalCharges, invoice.TotalPaid));
        Assert.Equal([1, 2, 3], invoice.Lines.Select(l => l.Position));
        Assert.Equal([100_000, -30_000, -70_000], invoice.Lines.Select(l => l.Amount));
        Assert.Equal(FolioStatus.Invoiced, folio.Status);
    }

    [Fact]
    public void Une_reservation_sans_compte_voyageur_se_facture_aussi()
    {
        // Réservation prise par téléphone ou à la réception : pas de clientSubject.
        var stay = TestStays.Stay(withoutAccount: true);
        var folio = Folio.Open(stay, Now);
        folio.RecordPayment(TestStays.AtCounter(stay, 100_000), Now);

        var invoice = Invoice.Issue(folio, 7, payerName: null, payerTaxId: null, Receptionist, Now);

        Assert.Null(invoice.GuestId);
        Assert.Equal("Awa Traoré", invoice.PayerName);
    }

    [Fact]
    public void Une_societe_peut_etre_le_payeur()
    {
        var invoice = Invoice.Issue(PaidFolio(), 1, " Orange CI ", " CI-123456 ", Receptionist, Now);

        Assert.Equal(("Orange CI", "CI-123456"), (invoice.PayerName, invoice.PayerTaxId));
        Assert.Equal("Awa Traoré", invoice.GuestName);
    }

    [Fact]
    public void Un_payeur_trop_long_est_refuse_sans_fermer_le_compte()
    {
        var folio = PaidFolio();

        Assert.Equal(RuleCode.TextTooLong, Refused(() => Invoice.Issue(folio, 1, new string('x', 201), null, null, Now)));
        Assert.Equal(FolioStatus.Open, folio.Status);
    }

    [Fact]
    public void L_avoir_annule_la_facture_et_rouvre_le_compte()
    {
        var folio = PaidFolio();
        var invoice = Invoice.Issue(folio, 1, null, null, Receptionist, Now);

        Assert.Equal(RuleCode.ReasonRequired, Refused(() => invoice.CancelWithCreditNote(folio, 1, " ", Manager, Now)));

        invoice.CancelWithCreditNote(folio, 3, "Mauvais payeur", Manager, Now);

        Assert.Equal(InvoiceStatus.Cancelled, invoice.Status);
        Assert.Equal("AV-000003", invoice.CreditNoteNumber);
        Assert.Equal(FolioStatus.Open, folio.Status);
        Assert.Equal(RuleCode.InvoiceAlreadyCancelled, Refused(() => invoice.CancelWithCreditNote(folio, 4, "Encore", Manager, Now)));
    }

    [Fact]
    public void Un_avoir_ne_rouvre_jamais_le_compte_d_un_autre_sejour()
    {
        var invoice = Invoice.Issue(PaidFolio(), 1, null, null, Receptionist, Now);

        Assert.Throws<InvalidOperationException>(() => invoice.CancelWithCreditNote(PaidFolio(), 1, "Erreur", Manager, Now));
    }
}
