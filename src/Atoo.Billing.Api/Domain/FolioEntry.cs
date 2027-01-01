namespace Atoo.Billing.Api.Domain;

/// <summary>Nature d'une ligne du compte.</summary>
/// <remarks>
/// Le signe du montant suit une seule règle, « ce que le voyageur doit » :
/// positif, sa dette augmente ; négatif, elle diminue.
/// </remarks>
public enum EntryKind
{
    /// <summary>Les nuits, au prix de la réservation confirmée (ou l'écart d'une prolongation, ou des frais retenus après une annulation).</summary>
    Stay,

    /// <summary>Un service livré (commande en chambre…), toujours positif.</summary>
    Service,

    /// <summary>Un paiement reçu, toujours négatif.</summary>
    Payment,

    /// <summary>Un remboursement rendu au voyageur, toujours positif.</summary>
    Refund,

    /// <summary>Une correction approuvée par un responsable, d'un signe ou de l'autre.</summary>
    Adjustment,
}

/// <summary>Un service (ou une correction) du compte, et ce qui reste à payer dessus.</summary>
public sealed record ServiceLine(FolioEntry Entry, long Due);

/// <summary>Par où l'argent est passé.</summary>
public enum PaymentChannel
{
    /// <summary>Paiement en ligne (Wave, carte), rapporté par le service Paiement.</summary>
    Online,

    /// <summary>Encaissement à la réception, rapporté par le service Paiement.</summary>
    Counter,
}

/// <summary>
/// Une ligne du compte. Elle n'est JAMAIS modifiée ni supprimée : une erreur
/// se corrige par une nouvelle ligne (correction approuvée, ou avoir). Le
/// compte garde ainsi toute son histoire, ce qu'exige une comptabilité.
/// </summary>
public sealed class FolioEntry
{
    private FolioEntry()
    {
    }

    internal FolioEntry(
        Guid folioId, int position, EntryKind kind, long amount, string description, string? sourceKey,
        PaymentChannel? channel, string? method, string? externalReference, Guid? recordedBy, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        FolioId = folioId;
        Position = position;
        Kind = kind;
        Amount = amount;
        Description = description;
        SourceKey = sourceKey;
        Channel = channel;
        Method = method;
        ExternalReference = externalReference;
        RecordedBy = recordedBy;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid FolioId { get; private set; }

    /// <summary>
    /// Rang de la ligne dans son compte (1, 2, 3…). C'est lui qui fixe l'ordre
    /// d'affichage et de facture : deux lignes peuvent porter la même heure.
    /// </summary>
    public int Position { get; private set; }

    public EntryKind Kind { get; private set; }

    /// <summary>En FCFA, signé : positif = dû par le voyageur, négatif = payé.</summary>
    public long Amount { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>
    /// Origine unique de la ligne (<c>payment:…</c>, <c>service:…</c>,
    /// <c>counter:…</c>). Unique dans toute la base : le même paiement
    /// rapporté deux fois ne crée jamais deux lignes. Vide pour les nuits.
    /// </summary>
    public string? SourceKey { get; private set; }

    public PaymentChannel? Channel { get; private set; }

    /// <summary>Moyen (<c>CASH</c>…) ou prestataire (<c>WAVE</c>…) d'un mouvement d'argent.</summary>
    public string? Method { get; private set; }

    public string? ExternalReference { get; private set; }

    /// <summary>Employé qui a saisi ou approuvé la ligne ; vide quand elle vient d'un service.</summary>
    public Guid? RecordedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    internal const string PaymentPrefix = "payment:";
    internal const string RefundPrefix = "refund:";

    /// <summary>Argent rapporté par le service Paiement (reçu ou rendu) : Hébergement le connaît aussi.</summary>
    public bool ReportedByPayment => SourceKey is { } source
        && (source.StartsWith(PaymentPrefix, StringComparison.Ordinal) || source.StartsWith(RefundPrefix, StringComparison.Ordinal));

    /// <summary>Les charges : ce que coûte le séjour, corrections comprises.</summary>
    public bool IsCharge => Kind is EntryKind.Stay or EntryKind.Service or EntryKind.Adjustment;

    /// <summary>
    /// Une répétition de la même opération (même source, même compte, même
    /// nature, même montant) ? Si oui, on renvoie la ligne existante ; si la
    /// source est la même mais le reste diffère, c'est une erreur de l'appelant.
    /// </summary>
    public bool IsSameOperation(Guid folioId, EntryKind kind, long amount) =>
        FolioId == folioId && Kind == kind && Amount == amount;
}
