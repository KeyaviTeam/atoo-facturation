using Atoo.Billing.Api.Domain;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Domain;

/// <summary>Les règles d'argent du compte, sans base ni HTTP.</summary>
public sealed class FolioTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid Employee = Guid.NewGuid();

    private static readonly ConfirmedStay Stay = TestStays.Stay();

    private static Folio OpenFolio(long price = 100_000) => Folio.Open(Stay with { TotalAmount = price }, Now);

    private static FolioEntry Online(Folio folio, long amount) => folio.RecordPayment(TestStays.Online(Stay, amount), Now);

    private static FolioEntry AtCounter(Folio folio, long amount) => folio.RecordPayment(TestStays.AtCounter(Stay, amount), Now);

    private static FolioEntry Refund(Folio folio, long amount) => folio.RecordRefund(TestStays.Refund(Stay, amount), Now);

    private static CancelledStay Cancellation(long paid, long refund) => new(Stay.ReservationId, paid, refund, Now);

    private static RuleCode Refused(Action action) => Assert.Throws<RuleException>(action).Code;

    [Fact]
    public void A_l_ouverture_le_sejour_est_du_en_entier()
    {
        var folio = OpenFolio();

        var stay = Assert.Single(folio.Entries);
        Assert.Equal(EntryKind.Stay, stay.Kind);
        Assert.Equal(100_000, stay.Amount);
        Assert.Equal("Séjour du 03/12/2026 au 05/12/2026", stay.Description);
        Assert.Equal((100_000, 0, 100_000), (folio.TotalCharges, folio.TotalPaid, folio.BalanceDue));
        Assert.Equal(FolioStatus.Open, folio.Status);
    }

    [Fact]
    public void Un_sejour_gratuit_n_ajoute_aucune_ligne()
    {
        Assert.Empty(OpenFolio(price: 0).Entries);
    }

    [Fact]
    public void A_l_ouverture_le_compte_porte_l_identite_de_la_reservation()
    {
        var folio = OpenFolio();

        Assert.Equal((Stay.ReservationId, Stay.Reference, Stay.EstablishmentId, Stay.GuestId),
            (folio.ReservationId, folio.ReservationReference, folio.EstablishmentId, folio.GuestId));
        Assert.Equal(StayStatus.Confirmed, folio.StayStatus);
        Assert.False(folio.HasDeparted);
    }

    [Fact]
    public void Arrivee_puis_depart_ouvrent_la_facture_au_voyageur()
    {
        var folio = OpenFolio();

        folio.CheckIn(Now);
        Assert.Equal(StayStatus.CheckedIn, folio.StayStatus);
        Assert.False(folio.HasDeparted);

        folio.CheckOut(Now.AddDays(2));
        Assert.True(folio.HasDeparted);
        Assert.Equal(Now.AddDays(2), folio.CheckedOutAt);
    }

    [Fact]
    public void Annuler_ramene_le_prix_aux_frais_retenus_sans_reecrire_l_origine()
    {
        var folio = OpenFolio();
        Online(folio, 30_000);

        // 30 000 payés, 20 000 rendus : l'hôtel garde 10 000.
        Assert.True(folio.Cancel(Cancellation(paid: 30_000, refund: 20_000), Now));

        Assert.Equal([100_000, -30_000, -90_000], folio.Entries.Select(e => e.Amount));
        Assert.Equal("Annulation : frais retenus (10 000 FCFA)", folio.Entries[^1].Description);
        Assert.Equal(StayStatus.Cancelled, folio.StayStatus);
        Assert.Equal(10_000, folio.TotalCharges);
        // Le remboursement n'est pas encore arrivé : 20 000 en trop pour l'instant.
        Assert.Equal(-20_000, folio.BalanceDue);

        Refund(folio, 20_000);
        Assert.Equal(0, folio.BalanceDue);
    }

    [Fact]
    public void Une_annulation_sans_frais_ne_laisse_rien_a_facturer()
    {
        var folio = OpenFolio();

        folio.Cancel(Cancellation(paid: 0, refund: 0), Now);

        Assert.Equal("Annulation sans frais", folio.Entries[^1].Description);
        Assert.Equal((0, 0), (folio.TotalCharges, folio.BalanceDue));
        Assert.Equal(RuleCode.NothingToInvoice, Refused(folio.Close));
    }

    [Fact]
    public void Une_annulation_recue_deux_fois_ne_compte_qu_une_fois()
    {
        var folio = OpenFolio();
        folio.Cancel(Cancellation(0, 0), Now);

        Assert.False(folio.Cancel(Cancellation(0, 0), Now));
        Assert.Equal(2, folio.Entries.Count);
    }

    [Fact]
    public void Un_sejour_annule_ne_recoit_plus_de_services()
    {
        var folio = OpenFolio();
        folio.Cancel(Cancellation(0, 0), Now);

        Assert.Equal(RuleCode.StayCancelled, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), "Bar", 1_000, Now)));
    }

    // --- Prolongation ---------------------------------------------------

    private static ExtendedStay Extension(int addedNights, long total) =>
        new(Stay.ReservationId, Stay.Reference, Stay.EstablishmentId, Stay.StayTo.AddDays(addedNights), total);

    [Fact]
    public void Une_prolongation_ajoute_une_ligne_d_ecart_et_avance_le_depart()
    {
        var folio = OpenFolio();

        Assert.True(folio.Extend(Extension(addedNights: 1, total: 150_000), Now));

        Assert.Equal([100_000L, 50_000L], folio.Entries.Select(e => e.Amount));
        Assert.Equal(Folio.ExtensionSource(Stay.ReservationId, 150_000), folio.Entries[^1].SourceKey);
        Assert.Equal((150_000L, 150_000L, new DateOnly(2026, 12, 6)), (folio.StayPrice, folio.BalanceDue, folio.StayTo));
    }

    [Theory]
    [InlineData(0, 100_000)] // départ tardif : même jour, même prix
    [InlineData(0, 90_000)]  // total plus bas : message ancien
    [InlineData(-1, 100_000)] // départ plus tôt : message ancien
    public void Ce_qui_ne_monte_ni_le_prix_ni_le_depart_ne_change_rien(int addedNights, long total)
    {
        var folio = OpenFolio();
        var revision = folio.Revision;

        Assert.False(folio.Extend(Extension(addedNights, total), Now));

        Assert.Single(folio.Entries);
        Assert.Equal((revision, 100_000L, new DateOnly(2026, 12, 5)), (folio.Revision, folio.StayPrice, folio.StayTo));
    }

    [Fact]
    public void Une_prolongation_ne_touche_pas_un_compte_facture_ni_un_sejour_annule()
    {
        var invoiced = OpenFolio();
        AtCounter(invoiced, 100_000);
        invoiced.Close();
        var cancelled = OpenFolio();
        cancelled.Cancel(Cancellation(0, 0), Now);

        Assert.Equal(RuleCode.FolioClosed, Refused(() => invoiced.Extend(Extension(1, 150_000), Now)));
        Assert.Equal(RuleCode.StayCancelled, Refused(() => cancelled.Extend(Extension(1, 150_000), Now)));
        Assert.Equal((100_000L, 0L), (invoiced.TotalCharges, invoiced.BalanceDue));
        Assert.Equal(0, cancelled.TotalCharges);
        // Un renvoi déjà sans effet reste sans effet, même sur un compte facturé.
        Assert.False(invoiced.Extend(Extension(0, 100_000), Now));
    }

    [Fact]
    public void Paiements_et_services_suivent_la_regle_des_signes()
    {
        var folio = OpenFolio();

        folio.AddServiceCharge(Guid.NewGuid(), "Dîner en chambre", 12_000, Now);
        Online(folio, 30_000);
        AtCounter(folio, 2_000);
        Refund(folio, 5_000);

        Assert.Equal([100_000, 12_000, -30_000, -2_000, 5_000], folio.Entries.Select(e => e.Amount));
        Assert.Equal(112_000, folio.TotalCharges);
        // Payé : 30 000 + 2 000, moins 5 000 rendus.
        Assert.Equal(27_000, folio.TotalPaid);
        Assert.Equal(85_000, folio.BalanceDue);
    }

    [Fact]
    public void Un_paiement_en_ligne_garde_son_prestataire_et_sa_reference()
    {
        var entry = Online(OpenFolio(), 1_000);

        Assert.Equal("WAVE", entry.Method);
        Assert.Equal("TX-TEST", entry.ExternalReference);
        Assert.Equal(PaymentChannel.Online, entry.Channel);
        Assert.Equal("Paiement en ligne (WAVE)", entry.Description);
        Assert.Null(entry.RecordedBy);
    }

    [Fact]
    public void Un_encaissement_au_comptoir_garde_le_moyen_et_le_recu()
    {
        // Rapporté par Paiement : il ne dit pas quel employé a encaissé.
        var entry = OpenFolio().RecordPayment(TestStays.AtCounter(Stay, 40_000, CounterMethod.MobileMoney, "TX-889"), Now);

        Assert.Equal(-40_000, entry.Amount);
        Assert.Equal(PaymentChannel.Counter, entry.Channel);
        Assert.Equal("MOBILE_MONEY", entry.Method);
        Assert.Equal("TX-889", entry.ExternalReference);
        Assert.Null(entry.RecordedBy);
        Assert.Equal("Encaissement à la réception (Mobile money)", entry.Description);
    }

    [Fact]
    public void Un_paiement_en_ligne_au_dela_du_du_est_accepte_car_l_argent_est_arrive()
    {
        var folio = OpenFolio();

        Online(folio, 120_000);

        Assert.Equal(-20_000, folio.BalanceDue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-5L)]
    [InlineData(1_000_000_001L)]
    public void Un_montant_hors_limites_est_refuse(long? amount)
    {
        var folio = OpenFolio();
        Assert.Equal(RuleCode.InvalidAmount, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), "Bar", amount, Now)));
        Assert.Single(folio.Entries);
    }

    [Fact]
    public void Un_libelle_de_service_est_obligatoire_et_borne()
    {
        var folio = OpenFolio();
        Assert.Equal(RuleCode.InvalidRequest, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), "  ", 1_000, Now)));
        Assert.Equal(RuleCode.TextTooLong, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), new string('x', 121), 1_000, Now)));
    }

    [Fact]
    public void Facturer_exige_que_tout_soit_regle()
    {
        var folio = OpenFolio();
        Assert.Equal(RuleCode.BalanceNotSettled, Refused(folio.Close));

        Online(folio, 120_000);
        // Trop-perçu : à rembourser d'abord.
        Assert.Equal(RuleCode.BalanceNotSettled, Refused(folio.Close));

        Refund(folio, 20_000);
        folio.Close();
        Assert.Equal(FolioStatus.Invoiced, folio.Status);
    }

    [Fact]
    public void Rien_a_facturer_sur_un_sejour_sans_charge()
    {
        Assert.Equal(RuleCode.NothingToInvoice, Refused(OpenFolio(price: 0).Close));
    }

    [Fact]
    public void Un_compte_facture_refuse_charges_et_corrections_mais_pas_l_argent_recu()
    {
        var folio = OpenFolio();
        AtCounter(folio, 100_000);
        folio.Close();

        Assert.Equal(RuleCode.FolioClosed, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), "Bar", 1_000, Now)));
        Assert.Equal(RuleCode.FolioClosed, Refused(() => AdjustmentRequest.Create(folio, -1_000, "Geste", Employee, Now)));
        Assert.Equal(RuleCode.FolioClosed, Refused(folio.Close));

        // Un paiement Wave arrivé en retard est un fait : il est inscrit.
        Online(folio, 1_000);
        Assert.Equal(-1_000, folio.BalanceDue);
    }

    [Fact]
    public void Chaque_ajout_change_la_revision_pour_serialiser_les_ecritures()
    {
        var folio = OpenFolio();
        var before = folio.Revision;

        folio.AddServiceCharge(Guid.NewGuid(), "Bar", 1_000, Now);

        Assert.Equal(before + 1, folio.Revision);
    }

    [Fact]
    public void Les_origines_ne_se_confondent_pas_d_une_nature_a_l_autre()
    {
        var id = Guid.NewGuid();
        string[] sources = [
            Folio.StaySource(id), Folio.CancellationSource(id), Folio.PaymentSource(id), Folio.RefundSource(id),
            Folio.ServiceSource(id), Folio.AdjustmentSource(id),
        ];
        Assert.Equal(sources.Length, sources.Distinct().Count());
    }

    [Theory]
    [InlineData(0, "0 FCFA")]
    [InlineData(25_000, "25 000 FCFA")]
    [InlineData(1_000_000, "1 000 000 FCFA")]
    public void Les_montants_s_ecrivent_comme_dans_les_applications(long amount, string expected)
    {
        Assert.Equal(expected, Folio.Fcfa(amount));
    }
}
