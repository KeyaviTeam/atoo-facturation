using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Stays;
using Atoo.Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Billing.Tests.Persistence;

/// <summary>
/// Les règles d'argent tiennent AUSSI en base : ni un bogue futur du code ni
/// une écriture à la main ne peuvent les contourner.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class DatabaseTests(PostgresFixture database)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<Folio> SavedFolioAsync()
    {
        await using var db = database.NewContext();
        var folio = Folio.Open(TestStays.Stay(), Now);
        db.Folios.Add(folio);
        await db.SaveChangesAsync();
        return folio;
    }

    private static async Task<string> RefusedAsync(Func<Task> write) =>
        Assert.IsType<PostgresException>((await Assert.ThrowsAnyAsync<Exception>(write)).GetBaseException()).ConstraintName!;

    [Theory]
    [InlineData("Payment", 1000, "ck_folio_entry_sign")]
    [InlineData("Service", -1000, "ck_folio_entry_sign")]
    [InlineData("Refund", 0, "ck_folio_entry_sign")]
    [InlineData("Adjustment", 0, "ck_folio_entry_sign")]
    [InlineData("Stay", 1000000001, "ck_folio_entry_bound")]
    public async Task Un_montant_au_mauvais_signe_est_refuse_par_la_base(string kind, long amount, string constraint)
    {
        var folio = await SavedFolioAsync();
        await using var db = database.NewContext();

        var refused = await RefusedAsync(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO folio_entry (id, folio_id, position, kind, amount, description, created_at)
            VALUES ({Guid.NewGuid()}, {folio.Id}, 99, {kind}, {amount}, 'à la main', now())
            """));

        Assert.Equal(constraint, refused);
    }

    [Fact]
    public async Task Une_meme_origine_ne_s_inscrit_qu_une_fois()
    {
        var folio = await SavedFolioAsync();
        var paymentId = Guid.NewGuid();

        // Deux contextes : deux requêtes qui rapportent le même paiement au même instant.
        await using var first = database.NewContext();
        await using var second = database.NewContext();
        var a = await first.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == folio.Id);
        var b = await second.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == folio.Id);
        a.RecordOnlinePayment(paymentId, "WAVE", 1_000, Now);
        b.RecordOnlinePayment(paymentId, "WAVE", 1_000, Now);
        await first.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Un_seul_compte_par_reservation()
    {
        var stay = TestStays.Stay();
        await using var first = database.NewContext();
        await using var second = database.NewContext();
        first.Folios.Add(Folio.Open(stay, Now));
        second.Folios.Add(Folio.Open(stay with { Reference = stay.Reference.ToLowerInvariant() }, Now));
        await first.SaveChangesAsync();

        Assert.Equal("ix_folio_reservation_reference", await RefusedAsync(() => second.SaveChangesAsync()));
    }

    [Fact]
    public async Task Une_seule_facture_valable_par_sejour()
    {
        var folio = await SavedFolioAsync();
        await using var db = database.NewContext();
        var tracked = await db.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == folio.Id);
        tracked.RecordOnlinePayment(Guid.NewGuid(), "WAVE", 100_000, Now);
        db.Invoices.Add(Invoice.Issue(tracked, 900_001, null, null, null, Now));
        await db.SaveChangesAsync();

        // Une deuxième facture « émise » écrite à la main pour le même séjour.
        var refused = await RefusedAsync(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO invoice (id, folio_id, establishment_id, guest_id, reservation_reference, number, status, payer_name,
                guest_name, stay_from, stay_to, currency, total_charges, total_paid, issued_at)
            VALUES ({Guid.NewGuid()}, {folio.Id}, {folio.EstablishmentId}, {folio.GuestId}, {folio.ReservationReference}, 'F-999999',
                'Issued', 'X', 'X', '2026-12-03', '2026-12-05', 'XOF', 1, 1, now())
            """));

        Assert.Equal("ix_invoice_folio_id", refused);
    }

    [Fact]
    public async Task Deux_ecritures_sur_un_compte_perime_sont_departagees()
    {
        var folio = await SavedFolioAsync();
        await using var first = database.NewContext();
        await using var second = database.NewContext();
        var a = await first.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == folio.Id);
        var b = await second.Folios.Include(f => f.Entries).SingleAsync(f => f.Id == folio.Id);
        a.RecordCounterPayment(Guid.NewGuid(), "CASH", 60_000, null, Guid.NewGuid(), Now);
        b.RecordCounterPayment(Guid.NewGuid(), "CASH", 60_000, null, Guid.NewGuid(), Now);
        await first.SaveChangesAsync();

        // Le second a lu un reste dû périmé : la base refuse (rang déjà pris,
        // ou version du compte changée), et le service rejouera sur l'état à jour.
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());
        await using var check = database.NewContext();
        Assert.Equal(2, await check.FolioEntries.CountAsync(e => e.FolioId == folio.Id));
    }

    [Fact]
    public async Task Les_natures_sont_ecrites_en_toutes_lettres()
    {
        var folio = await SavedFolioAsync();
        await using var db = database.NewContext();

        var kind = await db.Database.SqlQuery<string>($"SELECT kind AS \"Value\" FROM folio_entry WHERE folio_id = {folio.Id}").SingleAsync();

        Assert.Equal("Stay", kind);
        Assert.Equal(StayReference.Key(folio.ReservationReference), folio.ReservationReference);
    }
}
