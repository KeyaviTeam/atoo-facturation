using Atoo.Billing.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.Billing.Api.Persistence;

/// <summary>
/// Base de données de la facturation. Elle n'appartient qu'à ce service :
/// aucun autre ne la lit ni ne l'écrit, et elle n'a aucune clé étrangère
/// vers une autre base. Hôtels, voyageurs, employés et réservations y sont
/// désignés par leurs identifiants publics.
/// </summary>
/// <remarks>
/// Les règles d'argent sont AUSSI posées en base (contraintes de signe,
/// unicités) : un bogue futur dans le code, ou une écriture à la main, ne
/// peut pas les contourner.
/// </remarks>
public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
{
    public DbSet<Folio> Folios => Set<Folio>();
    public DbSet<FolioEntry> FolioEntries => Set<FolioEntry>();
    public DbSet<AdjustmentRequest> AdjustmentRequests => Set<AdjustmentRequest>();
    public DbSet<Settlement> Settlements => Set<Settlement>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<StaffAccess> StaffAccess => Set<StaffAccess>();
    public DbSet<EarlyMovement> EarlyMovements => Set<EarlyMovement>();
    public DbSet<EarlyCancellation> EarlyCancellations => Set<EarlyCancellation>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Une classe de configuration par table, dans ce fichier.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // États et natures en toutes lettres (« Payment », « Invoiced ») et non
        // en nombres : la base reste lisible par un humain ou un comptable, et
        // réordonner une énumération ne corrompt rien.
        configurationBuilder.Properties<FolioStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<EntryKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<PaymentChannel>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AdjustmentStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<InvoiceStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<StayStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CounterMethod>().HaveConversion<string>().HaveMaxLength(20);
    }
}

/// <summary>
/// Dernier numéro attribué, par hôtel et par sorte de document (facture,
/// avoir). Réservé dans la transaction qui émet le document : si l'émission
/// échoue, le numéro n'est pas consommé, et la suite reste sans trou.
/// </summary>
public sealed class DocumentSequence
{
    public const string InvoiceKind = "INVOICE";
    public const string CreditNoteKind = "CREDIT_NOTE";

    public Guid EstablishmentId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public int LastNumber { get; private set; }
}

internal sealed class FolioConfiguration : IEntityTypeConfiguration<Folio>
{
    public void Configure(EntityTypeBuilder<Folio> folio)
    {
        folio.ToTable("folio", t => t.HasCheckConstraint("ck_folio_stay_price", "stay_price >= 0"));
        folio.HasKey(f => f.Id);
        folio.Property(f => f.Id).ValueGeneratedNever();
        folio.Property(f => f.ReservationReference).HasMaxLength(64);
        folio.Property(f => f.GuestName).HasMaxLength(BillingRules.PayerNameMaxLength);
        folio.Property(f => f.GuestEmail).HasMaxLength(BillingRules.EmailMaxLength);
        folio.Property(f => f.GuestPhone).HasMaxLength(BillingRules.PhoneMaxLength);
        folio.Property(f => f.EstablishmentName).HasMaxLength(BillingRules.PayerNameMaxLength);

        // Colonne système « xmin » de PostgreSQL : elle change à chaque
        // écriture. Un ajout sur une version périmée est refusé, puis
        // rejoué sur le compte à jour (voir ConflictRetry).
        folio.Property(f => f.Version).IsRowVersion();

        // Un seul compte par réservation, même si deux confirmations arrivent
        // au même instant : la base le GARANTIT. La référence lisible aussi
        // est unique : les routes la prennent pour désigner le compte.
        folio.HasIndex(f => f.ReservationId).IsUnique();
        folio.HasIndex(f => f.ReservationReference).IsUnique();

        folio.HasMany(f => f.Entries).WithOne().HasForeignKey(e => e.FolioId).OnDelete(DeleteBehavior.Restrict);
        folio.Navigation(f => f.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);

        folio.Ignore(f => f.TotalCharges);
        folio.Ignore(f => f.TotalPaid);
        folio.Ignore(f => f.BalanceDue);
    }
}

internal sealed class FolioEntryConfiguration : IEntityTypeConfiguration<FolioEntry>
{
    public void Configure(EntityTypeBuilder<FolioEntry> entry)
    {
        // Le signe suit la nature, quel que soit le chemin d'écriture : un
        // paiement ne peut pas, même par erreur, augmenter une dette.
        entry.ToTable("folio_entry", t =>
        {
            t.HasCheckConstraint("ck_folio_entry_sign",
                "(kind = 'Payment' AND amount < 0) OR (kind IN ('Service', 'Refund') AND amount > 0) "
                + "OR (kind IN ('Stay', 'Adjustment') AND amount <> 0)");
            t.HasCheckConstraint("ck_folio_entry_bound", $"amount BETWEEN {-BillingRules.MaxAmount} AND {BillingRules.MaxAmount}");
        });
        entry.HasKey(e => e.Id);

        // L'identifiant est fixé par le domaine (UUID v7, triable par date).
        // Sans cette ligne, EF prendrait une ligne AJOUTÉE au compte pour une
        // ligne existante (identifiant déjà rempli) et tenterait de la modifier.
        entry.Property(e => e.Id).ValueGeneratedNever();
        entry.Property(e => e.Description).HasMaxLength(BillingRules.DescriptionMaxLength);
        entry.Property(e => e.SourceKey).HasMaxLength(80);
        entry.Property(e => e.Method).HasMaxLength(30);
        entry.Property(e => e.ExternalReference).HasMaxLength(BillingRules.ExternalReferenceMaxLength);
        entry.Ignore(e => e.IsCharge);

        // Le même paiement, le même remboursement, le même service ou la même
        // annulation ne s'inscrit qu'UNE fois dans toute la base, même envoyé
        // deux fois au même instant.
        entry.HasIndex(e => e.SourceKey).IsUnique().HasFilter("source_key IS NOT NULL");
        // Un rang par ligne et par compte : deux écritures simultanées qui
        // voudraient le même rang sont départagées par la base.
        entry.HasIndex(e => new { e.FolioId, e.Position }).IsUnique();
    }
}

internal sealed class AdjustmentRequestConfiguration : IEntityTypeConfiguration<AdjustmentRequest>
{
    public void Configure(EntityTypeBuilder<AdjustmentRequest> adjustment)
    {
        adjustment.ToTable("adjustment_request", t => t.HasCheckConstraint("ck_adjustment_amount",
            $"amount <> 0 AND amount BETWEEN {-BillingRules.MaxAmount} AND {BillingRules.MaxAmount}"));
        adjustment.HasKey(a => a.Id);
        adjustment.Property(a => a.Id).ValueGeneratedNever();
        adjustment.Property(a => a.ReservationReference).HasMaxLength(64);
        adjustment.Property(a => a.Reason).HasMaxLength(BillingRules.ReasonMaxLength);
        adjustment.Property(a => a.DecisionNote).HasMaxLength(BillingRules.ReasonMaxLength);
        adjustment.Property(a => a.Version).IsRowVersion();
        adjustment.HasOne<Folio>().WithMany().HasForeignKey(a => a.FolioId).OnDelete(DeleteBehavior.Restrict);

        // Corrections en attente d'un hôtel (écran du responsable).
        adjustment.HasIndex(a => new { a.EstablishmentId, a.Status });
    }
}

internal sealed class SettlementConfiguration : IEntityTypeConfiguration<Settlement>
{
    public void Configure(EntityTypeBuilder<Settlement> settlement)
    {
        settlement.ToTable("settlement", t => t.HasCheckConstraint("ck_settlement_amount",
            $"amount > 0 AND amount <= {BillingRules.MaxAmount}"));
        settlement.HasKey(s => s.Id);
        settlement.Property(s => s.Id).ValueGeneratedNever();
        settlement.Property(s => s.ReservationReference).HasMaxLength(64);
        settlement.Property(s => s.GuestName).HasMaxLength(BillingRules.PayerNameMaxLength);
        settlement.Property(s => s.Method).HasConversion<string>().HasMaxLength(20);
        settlement.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
        settlement.Property(s => s.Version).IsRowVersion();
        settlement.HasOne<Folio>().WithMany().HasForeignKey(s => s.FolioId).OnDelete(DeleteBehavior.Restrict);

        // Une seule annonce d'espèces en attente par séjour : deux appuis rapides n'en créent pas deux.
        settlement.HasIndex(s => s.FolioId).IsUnique().HasFilter("status = 'Pending'")
            .HasDatabaseName("ux_settlement_pending_per_folio");
        // Les espèces en attente d'un hôtel (écran Encaissements de Business).
        settlement.HasIndex(s => new { s.EstablishmentId, s.Status });
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> invoice)
    {
        // Un avoir a toujours les deux : son numéro et son identifiant de document.
        invoice.ToTable("invoice", t => t.HasCheckConstraint(
            "ck_invoice_credit_note", "(credit_note_id IS NULL) = (credit_note_number IS NULL)"));
        invoice.HasKey(i => i.Id);
        invoice.Property(i => i.Id).ValueGeneratedNever();
        invoice.Property(i => i.ReservationReference).HasMaxLength(64);
        invoice.Property(i => i.Number).HasMaxLength(20);
        invoice.Property(i => i.CreditNoteNumber).HasMaxLength(20);
        invoice.Property(i => i.PayerName).HasMaxLength(BillingRules.PayerNameMaxLength);
        invoice.Property(i => i.PayerTaxId).HasMaxLength(BillingRules.PayerTaxIdMaxLength);
        invoice.Property(i => i.GuestName).HasMaxLength(BillingRules.PayerNameMaxLength);
        invoice.Property(i => i.EstablishmentName).HasMaxLength(BillingRules.PayerNameMaxLength);
        invoice.Property(i => i.Currency).HasMaxLength(3);
        invoice.Property(i => i.CancelReason).HasMaxLength(BillingRules.ReasonMaxLength);
        invoice.Property(i => i.Version).IsRowVersion();
        invoice.HasOne<Folio>().WithMany().HasForeignKey(i => i.FolioId).OnDelete(DeleteBehavior.Restrict);

        // Un numéro n'est attribué qu'une fois par hôtel, facture comme avoir.
        invoice.HasIndex(i => new { i.EstablishmentId, i.Number }).IsUnique();
        invoice.HasIndex(i => new { i.EstablishmentId, i.CreditNoteNumber }).IsUnique().HasFilter("credit_note_number IS NOT NULL");
        // Le PDF d'un avoir est retrouvé par cet identifiant.
        invoice.HasIndex(i => i.CreditNoteId).IsUnique().HasFilter("credit_note_id IS NOT NULL");

        // Une seule facture valable à la fois par séjour.
        invoice.HasIndex(i => i.FolioId).IsUnique().HasFilter("status = 'Issued'");

        // Liste de l'hôtel, les plus récentes d'abord.
        invoice.HasIndex(i => new { i.EstablishmentId, i.IssuedAt });

        invoice.OwnsMany(i => i.Lines, line =>
        {
            line.ToTable("invoice_line");
            line.WithOwner().HasForeignKey("InvoiceId");
            line.HasKey("InvoiceId", nameof(InvoiceLine.Position));
            line.Property(l => l.Description).HasMaxLength(BillingRules.DescriptionMaxLength);
        });
        invoice.Navigation(i => i.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> sequence)
    {
        sequence.ToTable("document_sequence", t => t.HasCheckConstraint("ck_document_sequence_positive", "last_number > 0"));
        sequence.HasKey(s => new { s.EstablishmentId, s.Kind });
        sequence.Property(s => s.Kind).HasMaxLength(20);
    }
}

internal sealed class StaffAccessConfiguration : IEntityTypeConfiguration<StaffAccess>
{
    public void Configure(EntityTypeBuilder<StaffAccess> access)
    {
        access.ToTable("staff_access", t => t.HasCheckConstraint("ck_staff_access_revision", "revision >= 0"));

        // Une seule ligne par (hôtel, personne) : la mise à jour se fait en
        // une instruction atomique (voir StaffAccessService).
        access.HasKey(a => new { a.EstablishmentId, a.Subject });
        access.Property(a => a.Permissions).HasColumnType("text[]");
    }
}

internal sealed class EarlyMovementConfiguration : IEntityTypeConfiguration<EarlyMovement>
{
    public void Configure(EntityTypeBuilder<EarlyMovement> movement)
    {
        movement.ToTable("early_movement", t =>
            t.HasCheckConstraint("ck_early_movement_amount", $"amount > 0 AND amount <= {BillingRules.MaxAmount}"));
        movement.HasKey(m => m.Id);
        movement.Property(m => m.Id).ValueGeneratedNever();
        movement.Property(m => m.SourceKey).HasMaxLength(80);
        movement.Property(m => m.Provider).HasMaxLength(30);
        movement.Property(m => m.ProviderReference).HasMaxLength(BillingRules.ExternalReferenceMaxLength);
        movement.Property(m => m.Reference).HasMaxLength(64);

        // Le même paiement n'attend qu'une fois.
        movement.HasIndex(m => m.SourceKey).IsUnique();
        // Retrouvés à la confirmation de leur réservation.
        movement.HasIndex(m => m.ReservationId);
    }
}

internal sealed class EarlyCancellationConfiguration : IEntityTypeConfiguration<EarlyCancellation>
{
    public void Configure(EntityTypeBuilder<EarlyCancellation> cancellation)
    {
        cancellation.ToTable("early_cancellation");
        // Une réservation ne s'annule qu'une fois.
        cancellation.HasKey(c => c.ReservationId);
        cancellation.Property(c => c.ReservationId).ValueGeneratedNever();
    }
}

/// <summary>
/// Les messages déjà traités (règle commune « ignorer les doublons »),
/// notés dans la même transaction que leur traitement.
/// </summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; private set; }

    /// <summary>Ce qui a traité le message : ici, son type.</summary>
    public string Handler { get; private set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; private set; }
}

internal sealed class ProcessedMessageConfiguration : IEntityTypeConfiguration<ProcessedMessage>
{
    public void Configure(EntityTypeBuilder<ProcessedMessage> message)
    {
        // Même table que celle du guide RabbitMQ d'atoo-infra.
        message.ToTable("processed_messages");
        message.HasKey(m => new { m.MessageId, m.Handler });
        message.Property(m => m.Handler).HasMaxLength(100);
        message.Property(m => m.ProcessedAt).HasDefaultValueSql("now()");
    }
}
