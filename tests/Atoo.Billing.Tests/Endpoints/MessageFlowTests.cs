using System.Net;
using System.Text;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Messaging;
using Atoo.Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Tests.Endpoints;

/// <summary>
/// Les messages des autres services, passés au vrai traitement sur un vrai
/// PostgreSQL : exactement une fois, dans le bon ordre même s'ils arrivent
/// dans le désordre, et jamais « arrangés » quand ils se contredisent.
/// </summary>
/// <remarks>
/// Ce que ces tests attendent du traitement se traduit ainsi dans RabbitMQ
/// (voir RabbitMqConsumer) : résultat normal → confirmé (ack) ;
/// <see cref="InvalidMessageException"/> → file d'erreur ;
/// <see cref="MessageNotReadyException"/> → remis en file, réessayé plus tard.
/// </remarks>
[Collection(PostgresTestGroup.Name)]
public sealed class MessageFlowTests(PostgresFixture database)
{
    // --- Exactement une fois -------------------------------------------

    [Fact]
    public async Task Le_meme_message_livre_deux_fois_n_est_traite_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var message = TestMessages.Envelope("payment.succeeded", TestMessages.Succeeded(TestStays.Online(s.Stay, 30_000)));

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync(message));
        Assert.Equal(MessageOutcome.Duplicate, await s.Api.PublishAsync(message));

        Assert.Equal(70_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Le_meme_paiement_dans_deux_messages_differents_ne_compte_qu_une_fois()
    {
        // Paiement republie l'événement (nouveau messageId) : l'identifiant
        // du paiement suffit à le reconnaître.
        using var s = new BillingScenario(database);
        var paymentId = Guid.NewGuid();

        Assert.Equal(MessageOutcome.Processed, await s.OnlinePay(30_000, paymentId));
        Assert.Equal(MessageOutcome.Processed, await s.OnlinePay(30_000, paymentId));

        var folio = await s.HotelFolioViewAsync();
        Assert.Single(folio.Entries, e => e.Kind == EntryKind.Payment);
        Assert.Equal(70_000, folio.BalanceDue);
    }

    [Fact]
    public async Task Le_meme_paiement_annonce_avec_un_autre_montant_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);
        var paymentId = Guid.NewGuid();
        await s.OnlinePay(30_000, paymentId);
        var contradiction = TestMessages.Envelope("payment.succeeded", TestMessages.Succeeded(TestStays.Online(s.Stay, 31_000, paymentId)));

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(contradiction));

        // Rien n'a été noté : ni la ligne, ni le message comme « traité »
        // (tout est annulé avec la transaction). Rejoué, il échoue pareil.
        Assert.Equal(70_000, (await s.HotelFolioViewAsync()).BalanceDue);
        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(contradiction));
    }

    // --- L'ordre d'arrivée ---------------------------------------------

    [Fact]
    public async Task L_argent_arrive_avant_la_confirmation_attend_puis_est_porte_au_compte()
    {
        // Cas normal avec Wave : l'acompte est payé avant que la réservation
        // soit confirmée, et les deux messages ne passent pas par la même file.
        using var s = new BillingScenario(database);
        var stay = TestStays.Stay(price: 80_000);

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(stay, 50_000))));
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("payment.refunded", TestMessages.Refunded(TestStays.Refund(stay, 5_000))));

        // En attente : ni l'hôtel ni le voyageur ne voient quoi que ce soit.
        Assert.Equal(HttpStatusCode.NotFound, (await s.HotelFolio(reference: stay.Reference)).StatusCode);
        Assert.Equal(2, await WaitingCountAsync(stay.ReservationId));

        await s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(stay));

        var folio = await (await s.HotelFolio(reference: stay.Reference)).ReadAsync<Atoo.Billing.Api.Endpoints.FolioView>();
        Assert.Equal([EntryKind.Stay, EntryKind.Payment, EntryKind.Refund], folio.Entries.Select(e => e.Kind));
        Assert.Equal(35_000, folio.BalanceDue);
        Assert.Equal(0, await WaitingCountAsync(stay.ReservationId));
    }

    [Fact]
    public async Task Un_paiement_en_attente_recu_deux_fois_n_attend_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var stay = TestStays.Stay();
        var payment = TestStays.Online(stay, 20_000);

        await s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(payment));
        await s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(payment));
        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(payment with { Amount = 21_000 })));

        Assert.Equal(1, await WaitingCountAsync(stay.ReservationId));
    }

    [Fact]
    public async Task Paiements_et_confirmation_traites_en_meme_temps_ne_perdent_rien()
    {
        // Deux files, donc deux traitements en parallèle : le verrou par
        // réservation garantit qu'aucun paiement ne reste coincé en attente.
        for (var round = 0; round < 5; round++)
        {
            using var s = new BillingScenario(database);
            var stay = TestStays.Stay(price: 100_000);

            await Task.WhenAll(
                s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(stay, 10_000))),
                s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(stay)),
                s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(stay, 20_000))),
                s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(stay, 30_000))));

            Assert.Equal(40_000, (await (await s.HotelFolio(reference: stay.Reference)).ReadAsync<Atoo.Billing.Api.Endpoints.FolioView>()).BalanceDue);
            Assert.Equal(0, await WaitingCountAsync(stay.ReservationId));
        }
    }

    [Theory]
    [InlineData("stay.checked_in")]
    [InlineData("stay.checked_out")]
    [InlineData("stay.extended")]
    public async Task Une_etape_du_sejour_avant_sa_confirmation_est_reessayee_plus_tard(string type)
    {
        using var s = new BillingScenario(database);
        var stay = TestStays.Stay();
        var data = type switch
        {
            "stay.checked_in" => TestMessages.CheckedIn(stay),
            "stay.extended" => TestMessages.Extended(stay, addedNights: 1, addedAmount: 50_000, total: 150_000),
            _ => TestMessages.CheckedOut(stay),
        };
        var message = TestMessages.Envelope(type, data);

        await Assert.ThrowsAsync<MessageNotReadyException>(() => s.Api.PublishAsync(message));

        // Rien n'a été noté comme traité : une fois la confirmation passée,
        // le même message réussit.
        await s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(stay));
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync(message));
    }

    // --- Annulation ----------------------------------------------------

    [Fact]
    public async Task Une_annulation_avant_toute_confirmation_est_traitee_sans_ouvrir_de_compte()
    {
        // Le voyageur renonce avant la réponse de l'hôtel : rien à facturer.
        using var s = new BillingScenario(database);
        var stay = TestStays.Stay();

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(stay, 0, 0)));
        // Le même fait republié (nouveau messageId) : rien de plus.
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(stay, 0, 0)));

        Assert.Equal(HttpStatusCode.NotFound, (await s.HotelFolio(reference: stay.Reference)).StatusCode);
    }

    [Fact]
    public async Task Une_confirmation_arrivee_apres_l_annulation_ouvre_un_compte_deja_annule()
    {
        using var s = new BillingScenario(database);
        var stay = TestStays.Stay();

        await s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(stay, 0, 0));
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(stay)));

        var folio = await (await s.HotelFolio(reference: stay.Reference)).ReadAsync<Atoo.Billing.Api.Endpoints.FolioView>();
        Assert.Equal((StayStatus.Cancelled, 0L, 0L), (folio.StayStatus, folio.TotalCharges, folio.BalanceDue));
    }

    [Fact]
    public async Task Une_annulation_avec_de_l_argent_attend_toujours_le_compte()
    {
        using var s = new BillingScenario(database);
        var announced = TestStays.Stay();
        var waiting = TestStays.Stay();
        await s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(TestStays.Online(waiting, 20_000)));

        // Montant dans l'annulation, ou paiement déjà reçu : jamais avalé en silence.
        await Assert.ThrowsAsync<MessageNotReadyException>(() =>
            s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(announced, 30_000, 20_000)));
        await Assert.ThrowsAsync<MessageNotReadyException>(() =>
            s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(waiting, 0, 0)));
    }

    [Fact]
    public async Task Annulation_et_confirmation_en_meme_temps_donnent_toujours_un_compte_annule()
    {
        for (var round = 0; round < 5; round++)
        {
            using var s = new BillingScenario(database);
            var stay = TestStays.Stay();

            await Task.WhenAll(
                s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(stay, 0, 0)),
                s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(stay)));

            var folio = await (await s.HotelFolio(reference: stay.Reference)).ReadAsync<Atoo.Billing.Api.Endpoints.FolioView>();
            Assert.Equal((StayStatus.Cancelled, 0L), (folio.StayStatus, folio.BalanceDue));
        }
    }

    [Fact]
    public async Task Une_annulation_garde_les_frais_et_arrete_les_services()
    {
        using var s = new BillingScenario(database);
        await s.OnlinePay(30_000);

        await s.Cancel(paid: 30_000, refund: 20_000);
        await s.Refund(20_000);

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(StayStatus.Cancelled, folio.StayStatus);
        Assert.Equal((10_000L, 10_000L, 0L), (folio.TotalCharges, folio.TotalPaid, folio.BalanceDue));
        Assert.Equal("STAY_CANCELLED", await (await s.Charge(5_000)).ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_annulation_annoncee_deux_fois_ne_retire_qu_une_fois()
    {
        using var s = new BillingScenario(database);

        await s.Cancel(paid: 0, refund: 0);
        await s.Cancel(paid: 0, refund: 0);

        Assert.Equal(0, (await s.HotelFolioViewAsync()).TotalCharges);
    }

    // --- Prolongation ---------------------------------------------------

    [Fact]
    public async Task Une_prolongation_ajoute_les_nuits_et_augmente_le_reste_du()
    {
        using var s = new BillingScenario(database);
        await s.CheckIn();
        await s.OnlinePay(30_000);

        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 1, addedAmount: 50_000, total: 150_000));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((150_000L, 30_000L, 120_000L), (folio.TotalCharges, folio.TotalPaid, folio.BalanceDue));
        Assert.Equal(new DateOnly(2026, 12, 6), folio.StayTo);
        Assert.Equal([EntryKind.Stay, EntryKind.Payment, EntryKind.Stay], folio.Entries.Select(e => e.Kind));
        Assert.Equal("Prolongation jusqu'au 06/12/2026 (1 nuit de plus)", folio.Entries[^1].Description);

        // « Ma facture » côté voyageur : même reste dû, même départ.
        var seenByGuest = await (await s.GuestFolio()).ReadAsync<Atoo.Billing.Api.Endpoints.FolioView>();
        Assert.Equal((120_000L, new DateOnly(2026, 12, 6)), (seenByGuest.BalanceDue, seenByGuest.StayTo));
    }

    [Fact]
    public async Task Une_arrivee_avancee_ajoute_la_nuit_et_change_le_jour_d_arrivee()
    {
        using var s = new BillingScenario(database);
        var earlier = s.Stay.StayFrom.AddDays(-1);
        var data = new Dictionary<string, object?>(Dict(TestMessages.Extended(s.Stay, addedNights: 0, addedAmount: 50_000, total: 150_000)))
        {
            ["checkIn"] = earlier,
            ["addedNights"] = 1,
        };

        // Avant l'arrivée du client, et publié deux fois : une seule nuit portée.
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("stay.extended", data));
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("stay.extended", data));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((150_000L, earlier, s.Stay.StayTo), (folio.TotalCharges, folio.StayFrom, folio.StayTo));
        Assert.Equal(2, folio.Entries.Count);
        Assert.Equal($"Arrivée avancée au {earlier:dd/MM/yyyy} (1 nuit de plus)", folio.Entries[^1].Description);
    }

    [Fact]
    public async Task Un_depart_tardif_ne_change_aucun_montant()
    {
        using var s = new BillingScenario(database);
        await s.CheckIn();

        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 0, addedAmount: 0, total: 100_000));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((100_000L, 100_000L), (folio.TotalCharges, folio.BalanceDue));
        Assert.Equal(new DateOnly(2026, 12, 5), folio.StayTo);
        Assert.Single(folio.Entries);
    }

    [Fact]
    public async Task Une_prolongation_renvoyee_ne_compte_qu_une_fois()
    {
        using var s = new BillingScenario(database);
        var data = TestMessages.Extended(s.Stay, addedNights: 1, addedAmount: 50_000, total: 150_000);
        var message = TestMessages.Envelope("stay.extended", data);

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync(message));
        Assert.Equal(MessageOutcome.Duplicate, await s.Api.PublishAsync(message));
        // Le même fait republié (nouveau messageId) : déjà porté, rien de plus.
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("stay.extended", data));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal(150_000, folio.TotalCharges);
        Assert.Equal(2, folio.Entries.Count(e => e.Kind == EntryKind.Stay));
    }

    [Fact]
    public async Task Une_ancienne_prolongation_arrivee_apres_la_suivante_ne_baisse_rien()
    {
        using var s = new BillingScenario(database);

        // La première prolongation (1 nuit, total 150 000) a été manquée ou
        // arrive en retard : la seconde (total 200 000) la rattrape seule.
        await s.Extend(addedNights: 2, addedAmount: 50_000, total: 200_000);
        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 1, addedAmount: 50_000, total: 150_000));
        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 0, addedAmount: 0, total: 100_000));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((200_000L, new DateOnly(2026, 12, 7)), (folio.TotalCharges, folio.StayTo));
        Assert.Equal(2, folio.Entries.Count);
        Assert.Equal("Prolongation jusqu'au 07/12/2026 (2 nuits de plus)", folio.Entries[^1].Description);
    }

    [Fact]
    public async Task Deux_prolongations_successives_s_additionnent()
    {
        using var s = new BillingScenario(database);

        await s.Extend(addedNights: 1, addedAmount: 50_000, total: 150_000);
        await s.Extend(addedNights: 2, addedAmount: 50_000, total: 200_000);

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((200_000L, 200_000L, new DateOnly(2026, 12, 7)), (folio.TotalCharges, folio.BalanceDue, folio.StayTo));
        Assert.Equal([100_000L, 50_000L, 50_000L], folio.Entries.Select(e => e.Amount));
    }

    [Fact]
    public async Task Une_prolongation_d_un_sejour_facture_part_en_file_d_erreur_sans_toucher_a_la_facture()
    {
        var hotel = Guid.NewGuid();
        using var s = new BillingScenario(database, hotel: hotel);
        s.MoveStaffTo(hotel);
        await s.SettleAsync();
        var invoice = await (await s.HotelIssueInvoice()).ReadAsync<Atoo.Billing.Api.Endpoints.InvoiceView>();
        var message = TestMessages.Envelope("stay.extended", TestMessages.Extended(s.Stay, addedNights: 1, addedAmount: 50_000, total: 150_000));

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(message));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((FolioStatus.Invoiced, 100_000L, 0L), (folio.Status, folio.TotalCharges, folio.BalanceDue));
        Assert.Equal(new DateOnly(2026, 12, 5), folio.StayTo);
        var issued = await (await s.Receptionist.GetAsync($"{BillingScenario.Prefix}/hotel/invoices/{invoice.Id}"))
            .ReadAsync<Atoo.Billing.Api.Endpoints.InvoiceView>();
        Assert.Equal((invoice.TotalCharges, invoice.StayTo), (issued.TotalCharges, issued.StayTo));

        // Rien n'a été noté comme traité : après l'avoir (compte rouvert), le
        // même message, renvoyé depuis la file d'erreur, passe.
        (await s.CreditNote(invoice.Id, "Séjour prolongé")).EnsureSuccessStatusCode();
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync(message));
        var reopened = await s.HotelFolioViewAsync();
        Assert.Equal((FolioStatus.Open, 150_000L, 50_000L), (reopened.Status, reopened.TotalCharges, reopened.BalanceDue));
    }

    [Fact]
    public async Task Un_depart_tardif_sur_un_sejour_facture_ne_change_rien()
    {
        var hotel = Guid.NewGuid();
        using var s = new BillingScenario(database, hotel: hotel);
        s.MoveStaffTo(hotel);
        await s.SettleAsync();
        (await s.HotelIssueInvoice()).EnsureSuccessStatusCode();

        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 0, addedAmount: 0, total: 100_000));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((FolioStatus.Invoiced, 100_000L, 0L), (folio.Status, folio.TotalCharges, folio.BalanceDue));
    }

    [Fact]
    public async Task Une_prolongation_d_un_sejour_annule_est_ignoree()
    {
        using var s = new BillingScenario(database);
        await s.Cancel(paid: 0, refund: 0);

        Assert.Equal(MessageOutcome.Processed, await s.Extend(addedNights: 1, addedAmount: 50_000, total: 150_000));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((StayStatus.Cancelled, 0L, new DateOnly(2026, 12, 5)), (folio.StayStatus, folio.TotalCharges, folio.StayTo));
    }

    [Fact]
    public async Task Une_prolongation_annoncee_par_un_autre_hotel_ou_sous_une_autre_reference_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync("stay.extended",
            TestMessages.Extended(s.Stay, addedNights: 1, addedAmount: 50_000, total: 150_000, hotel: Guid.NewGuid())));
        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync("stay.extended",
            TestMessages.Extended(s.Stay, addedNights: 1, addedAmount: 50_000, total: 150_000, reference: TestStays.NewReference())));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((100_000L, new DateOnly(2026, 12, 5)), (folio.TotalCharges, folio.StayTo));
    }

    [Fact]
    public async Task Le_compte_prolonge_reste_invisible_d_un_autre_hotel_et_d_un_autre_voyageur()
    {
        using var s = new BillingScenario(database);
        await s.Extend(addedNights: 1, addedAmount: 50_000, total: 150_000);
        using var stranger = s.Api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.NotFound, (await s.GuestFolio(stranger)).StatusCode);
        s.MoveStaffTo(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await s.HotelFolio()).StatusCode);
    }

    // --- Messages qui se contredisent ou mal formés ------------------------

    [Fact]
    public async Task Un_message_qui_change_l_hotel_du_sejour_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(s.Stay with { EstablishmentId = Guid.NewGuid() })));
        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            s.Api.PublishAsync("stay.checked_out", TestMessages.CheckedOut(s.Stay, hotel: Guid.NewGuid())));
        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            s.Api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(s.Stay, 0, 0, hotel: Guid.NewGuid())));

        var folio = await s.HotelFolioViewAsync();
        Assert.Equal((StayStatus.Confirmed, 100_000L), (folio.StayStatus, folio.BalanceDue));
    }

    [Fact]
    public async Task Une_confirmation_qui_change_le_voyageur_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            s.Api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(s.Stay with { GuestId = Guid.NewGuid() })));

        Assert.Equal(HttpStatusCode.OK, (await s.GuestFolio()).StatusCode);
    }

    [Fact]
    public async Task Un_paiement_dont_la_reference_ne_correspond_pas_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);
        var payment = TestStays.Online(s.Stay, 10_000) with { Reference = TestStays.NewReference() };

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync("payment.succeeded", TestMessages.Succeeded(payment)));

        Assert.Equal(100_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    [Fact]
    public async Task Un_type_inconnu_est_confirme_sans_rien_faire()
    {
        using var s = new BillingScenario(database);

        Assert.Equal(MessageOutcome.Ignored, await s.Api.PublishAsync("reservation.created", new { reservationId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task Une_version_inconnue_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);
        var message = TestMessages.Envelope("payment.succeeded", TestMessages.Succeeded(TestStays.Online(s.Stay, 1_000)), version: 2);

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(message));
    }

    [Fact]
    public async Task Un_champ_inconnu_est_ignore()
    {
        // Règle des contrats : un producteur peut ajouter un champ sans
        // prévenir, le consommateur ne doit pas casser.
        using var s = new BillingScenario(database);
        var payment = TestStays.Online(s.Stay, 10_000);
        var data = new
        {
            paymentId = payment.PaymentId, reservationId = payment.ReservationId, type = "DEPOSIT", channel = "ONLINE",
            method = "MOBILE_MONEY", provider = "WAVE", providerReference = "TX-1", amount = 10_000L, currency = "XOF",
            succeededAt = DateTimeOffset.UtcNow, reference = payment.Reference, clientSubject = TestStays.Guest,
            loyaltyPoints = 12,
        };

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("payment.succeeded", data));
        Assert.Equal(90_000, (await s.HotelFolioViewAsync()).BalanceDue);
    }

    public static TheoryData<string> BrokenEnvelopes => new()
    {
        "pas du json",
        "[]",
        """{"type":"payment.succeeded","version":1,"occurredAt":"2026-12-04T10:00:00Z","producer":"x","correlationId":"c","data":{}}""",
        """{"messageId":"00000000-0000-0000-0000-000000000000","type":"payment.succeeded","version":1,"occurredAt":"2026-12-04T10:00:00Z","producer":"x","correlationId":"c","data":{}}""",
        """{"messageId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","type":"payment.succeeded","version":"1","occurredAt":"2026-12-04T10:00:00Z","producer":"x","correlationId":"c","data":{}}""",
        """{"messageId":"6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b","type":"payment.succeeded","version":1,"occurredAt":"2026-12-04T10:00:00Z","producer":"x","correlationId":"c"}""",
    };

    [Theory]
    [MemberData(nameof(BrokenEnvelopes))]
    public async Task Une_enveloppe_illisible_part_en_file_d_erreur(string body)
    {
        using var s = new BillingScenario(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(Encoding.UTF8.GetBytes(body)));
    }

    [Fact]
    public async Task Un_message_demesure_est_refuse_avant_lecture()
    {
        using var s = new BillingScenario(database);
        var huge = TestMessages.Envelope("payment.succeeded", new { padding = new string('x', 70_000) });

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(huge));
    }

    [Fact]
    public async Task Un_identifiant_de_trace_douteux_est_remplace_sans_bloquer_le_message()
    {
        using var s = new BillingScenario(database);
        var body = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(
            TestMessages.Envelope("payment.succeeded", TestMessages.Succeeded(TestStays.Online(s.Stay, 1_000))))
            .Replace("\"correlationId\":\"test-", "\"correlationId\":\"<script>\\n", StringComparison.Ordinal));

        Assert.NotEqual("<script>\n", MessageEnvelope.Parse(body).CorrelationId[..9]);
        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync(body));
    }

    public static TheoryData<string, object> InvalidData()
    {
        var stay = TestStays.Stay();
        var payment = TestStays.Online(stay, 1_000);
        var ok = Dict(TestMessages.Succeeded(payment));
        var extended = Dict(TestMessages.Extended(stay, addedNights: 1, addedAmount: 50_000, total: 150_000));
        return new()
        {
            { "payment.succeeded", With(ok, "currency", "EUR") },
            { "payment.succeeded", With(ok, "amount", 0) },
            { "payment.succeeded", With(ok, "amount", -5) },
            { "payment.succeeded", With(ok, "amount", 1_000_000_001L) },
            { "payment.succeeded", With(ok, "amount", 10.5) },
            { "payment.succeeded", With(ok, "method", "CHEQUE") },
            { "payment.succeeded", With(ok, "channel", "AILLEURS") },
            { "payment.succeeded", With(ok, "provider", "wave pay<") },
            { "payment.succeeded", With(ok, "reference", "../../etc") },
            { "payment.succeeded", With(ok, "paymentId", Guid.Empty) },
            { "payment.succeeded", Without(ok, "amount") },
            { "payment.succeeded", With(ok, "reservationId", null) },
            { "reservation.cancelled", TestMessages.Cancelled(stay, paid: 10_000, refund: 20_000) },
            { "reservation.confirmed", TestMessages.Confirmed(stay, currency: "EUR") },
            { "reservation.confirmed", TestMessages.Confirmed(stay with { StayTo = stay.StayFrom }) },
            { "reservation.confirmed", TestMessages.Confirmed(stay with { GuestName = "  " }) },
            { "stay.extended", With(extended, "currency", "EUR") },
            { "stay.extended", With(extended, "totalAmount", -1) },
            { "stay.extended", With(extended, "totalAmount", 1_000_000_001L) },
            { "stay.extended", With(extended, "addedAmount", 200_000) },
            { "stay.extended", With(extended, "addedNights", -1) },
            { "stay.extended", With(extended, "reference", "../../etc") },
            { "stay.extended", With(extended, "reservationId", Guid.Empty) },
            { "stay.extended", Without(extended, "totalAmount") },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidData))]
    public async Task Un_contenu_invalide_part_en_file_d_erreur_sans_rien_inscrire(string type, object data)
    {
        using var s = new BillingScenario(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync(type, data));
    }

    // --- Droits du personnel -------------------------------------------

    [Fact]
    public async Task Les_droits_du_personnel_arrivent_aussi_par_message()
    {
        using var s = new BillingScenario(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        var grant = new { establishmentId = hotel, subject = person, owner = false, permissions = new[] { "billing.collect" }, revoked = false, revision = 1L };

        Assert.Equal(MessageOutcome.Processed, await s.Api.PublishAsync("staff.access.updated", grant));

        using var staff = s.Api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: person.ToString()));
        staff.DefaultRequestHeaders.Add("X-Establishment-Id", hotel.ToString());
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"{BillingScenario.Prefix}/hotel/invoices")).StatusCode);
    }

    [Fact]
    public async Task Un_message_de_droits_incoherent_part_en_file_d_erreur()
    {
        using var s = new BillingScenario(database);
        var grant = new { establishmentId = Guid.NewGuid(), subject = Guid.NewGuid(), owner = false, permissions = new[] { "billing.collect" }, revoked = false, revision = -1L };

        await Assert.ThrowsAsync<InvalidMessageException>(() => s.Api.PublishAsync("staff.access.updated", grant));
    }

    // --- Outils --------------------------------------------------------

    private async Task<int> WaitingCountAsync(Guid reservationId)
    {
        await using var db = database.NewContext();
        return await db.EarlyMovements.CountAsync(m => m.ReservationId == reservationId);
    }

    private static Dictionary<string, object?> Dict(object data) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(System.Text.Json.JsonSerializer.Serialize(data))!;

    private static Dictionary<string, object?> With(Dictionary<string, object?> source, string key, object? value) =>
        new(source) { [key] = value };

    private static Dictionary<string, object?> Without(Dictionary<string, object?> source, string key)
    {
        var copy = new Dictionary<string, object?>(source);
        copy.Remove(key);
        return copy;
    }
}
