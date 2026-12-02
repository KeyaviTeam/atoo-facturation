using Atoo.Billing.Api.Domain;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Domain;

/// <summary>Les règles d'argent du compte, sans base ni HTTP.</summary>
public sealed class FolioTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid Employee = Guid.NewGuid();

    private static Folio OpenFolio(long price = 100_000) => Folio.Open(TestStays.Stay(price: price), Now);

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
    public void Un_prix_qui_change_ajoute_l_ecart_sans_reecrire_l_origine()
    {
        var folio = OpenFolio();

        // Prolongation d'une nuit, puis remise.
        folio.SyncWith(TestStays.Stay(price: 150_000), Now);
        folio.SyncWith(TestStays.Stay(price: 140_000), Now);

        Assert.Equal([100_000, 50_000, -10_000], folio.Entries.Select(e => e.Amount));
        Assert.All(folio.Entries.Skip(1), e => Assert.EndsWith("changement de prix", e.Description, StringComparison.Ordinal));
        Assert.Equal(140_000, folio.BalanceDue);
    }

    [Fact]
    public void Le_meme_prix_relu_n_ajoute_rien()
    {
        var folio = OpenFolio();
        var revision = folio.Revision;

        folio.SyncWith(TestStays.Stay(price: 100_000, guestName: "Awa Traoré-Koné"), Now);

        Assert.Single(folio.Entries);
        Assert.Equal(revision, folio.Revision);
        // Le nom suit Réservation, lui.
        Assert.Equal("Awa Traoré-Koné", folio.GuestName);
    }

    [Fact]
    public void Paiements_et_services_suivent_la_regle_des_signes()
    {
        var folio = OpenFolio();

        folio.AddServiceCharge(Guid.NewGuid(), "Dîner en chambre", 12_000, Now);
        folio.RecordOnlinePayment(Guid.NewGuid(), "wave", 30_000, Now);
        folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 2_000, null, Employee, Now);
        folio.RecordRefund(Guid.NewGuid(), "WAVE", 5_000, Now);

        Assert.Equal([100_000, 12_000, -30_000, -2_000, 5_000], folio.Entries.Select(e => e.Amount));
        Assert.Equal(112_000, folio.TotalCharges);
        // Payé : 30 000 + 2 000, moins 5 000 rendus.
        Assert.Equal(27_000, folio.TotalPaid);
        Assert.Equal(85_000, folio.BalanceDue);
    }

    [Fact]
    public void Un_paiement_en_ligne_garde_son_prestataire_en_majuscules()
    {
        var entry = OpenFolio().RecordOnlinePayment(Guid.NewGuid(), " wave ", 1_000, Now);

        Assert.Equal("WAVE", entry.Method);
        Assert.Equal(PaymentChannel.Online, entry.Channel);
        Assert.Equal("Paiement en ligne (WAVE)", entry.Description);
        Assert.Null(entry.RecordedBy);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("W")]
    [InlineData("WAVE<script>")]
    [InlineData("ORANGE MONEY")]
    public void Un_prestataire_mal_ecrit_est_refuse(string? provider)
    {
        Assert.Equal(RuleCode.InvalidMethod, Refused(() => OpenFolio().RecordOnlinePayment(Guid.NewGuid(), provider, 1_000, Now)));
    }

    [Fact]
    public void Un_encaissement_au_comptoir_garde_l_employe_le_moyen_et_la_reference()
    {
        var entry = OpenFolio().RecordCounterPayment(Guid.NewGuid(), "mobile_money", 40_000, " TX-889 ", Employee, Now);

        Assert.Equal(-40_000, entry.Amount);
        Assert.Equal(PaymentChannel.Counter, entry.Channel);
        Assert.Equal("MOBILE_MONEY", entry.Method);
        Assert.Equal("TX-889", entry.ExternalReference);
        Assert.Equal(Employee, entry.RecordedBy);
        Assert.Equal("Encaissement à la réception (Mobile money)", entry.Description);
    }

    [Fact]
    public void On_n_encaisse_jamais_plus_que_le_reste_du()
    {
        var folio = OpenFolio();

        Assert.Equal(RuleCode.AmountExceedsBalance,
            Refused(() => folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 100_001, null, Employee, Now)));

        // Le reste dû exact passe.
        folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 100_000, null, Employee, Now);
        Assert.Equal(0, folio.BalanceDue);
    }

    [Fact]
    public void Un_paiement_en_ligne_au_dela_du_du_est_accepte_car_l_argent_est_arrive()
    {
        var folio = OpenFolio();

        folio.RecordOnlinePayment(Guid.NewGuid(), "WAVE", 120_000, Now);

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
        Assert.Equal(RuleCode.InvalidAmount, Refused(() => folio.RecordOnlinePayment(Guid.NewGuid(), "WAVE", amount, Now)));
        Assert.Equal(RuleCode.InvalidAmount, Refused(() => folio.RecordCounterPayment(Guid.NewGuid(), "CASH", amount, null, Employee, Now)));
        Assert.Single(folio.Entries);
    }

    [Fact]
    public void Un_moyen_de_paiement_inconnu_est_refuse()
    {
        Assert.Equal(RuleCode.InvalidMethod, Refused(() => OpenFolio().RecordCounterPayment(Guid.NewGuid(), "CHEQUE", 1_000, null, Employee, Now)));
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

        folio.RecordOnlinePayment(Guid.NewGuid(), "WAVE", 120_000, Now);
        // Trop-perçu : à rembourser d'abord.
        Assert.Equal(RuleCode.BalanceNotSettled, Refused(folio.Close));

        folio.RecordRefund(Guid.NewGuid(), "WAVE", 20_000, Now);
        folio.Close();
        Assert.Equal(FolioStatus.Invoiced, folio.Status);
    }

    [Fact]
    public void Rien_a_facturer_sur_un_sejour_sans_charge()
    {
        Assert.Equal(RuleCode.NothingToInvoice, Refused(OpenFolio(price: 0).Close));
    }

    [Fact]
    public void Un_compte_facture_refuse_charges_encaissements_et_corrections_mais_pas_l_argent_en_ligne()
    {
        var folio = OpenFolio();
        folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 100_000, null, Employee, Now);
        folio.Close();

        Assert.Equal(RuleCode.FolioClosed, Refused(() => folio.AddServiceCharge(Guid.NewGuid(), "Bar", 1_000, Now)));
        Assert.Equal(RuleCode.FolioClosed, Refused(() => folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 1, null, Employee, Now)));
        Assert.Equal(RuleCode.FolioClosed, Refused(() => AdjustmentRequest.Create(folio, -1_000, "Geste", Employee, Now)));
        Assert.Equal(RuleCode.FolioClosed, Refused(folio.Close));

        // Un paiement Wave arrivé en retard est un fait : il est inscrit.
        folio.RecordOnlinePayment(Guid.NewGuid(), "WAVE", 1_000, Now);
        Assert.Equal(-1_000, folio.BalanceDue);
    }

    [Fact]
    public void Un_compte_facture_ne_suit_plus_le_prix_jusqu_a_sa_reouverture()
    {
        var folio = OpenFolio();
        folio.RecordCounterPayment(Guid.NewGuid(), "CASH", 100_000, null, Employee, Now);
        folio.Close();

        folio.SyncWith(TestStays.Stay(price: 150_000), Now);
        Assert.Equal(2, folio.Entries.Count);

        folio.Reopen();
        folio.SyncWith(TestStays.Stay(price: 150_000), Now);
        Assert.Equal(50_000, folio.BalanceDue);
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
        string[] sources = [Folio.PaymentSource(id), Folio.RefundSource(id), Folio.ServiceSource(id), Folio.CounterSource(id), Folio.AdjustmentSource(id)];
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
