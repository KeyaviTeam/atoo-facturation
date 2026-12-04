using System.Diagnostics.Metrics;
using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Api.Operations;

/// <summary>
/// Les chiffres métier du service : lignes portées aux comptes, factures et
/// avoirs émis, pannes du service Réservation, jetons refusés.
/// </summary>
/// <remarks>
/// Des compteurs seulement, sans montant, sans identifiant de personne,
/// d'hôtel ou de réservation : une métrique sert à voir une tendance, pas à
/// tenir une comptabilité parallèle ni à suivre quelqu'un.
/// </remarks>
public sealed class BillingMetrics
{
    public const string MeterName = "Atoo.Billing";

    private readonly Counter<long> _entries;
    private readonly Counter<long> _invoices;
    private readonly Counter<long> _creditNotes;
    private readonly Counter<long> _messages;
    private readonly Counter<long> _tokensRejected;
    private readonly Counter<long> _published;

    public BillingMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _entries = meter.CreateCounter<long>("atoo.billing.entries.recorded", "{entry}", "Lignes portées aux comptes, par nature.");
        _invoices = meter.CreateCounter<long>("atoo.billing.invoices.issued", "{invoice}", "Factures émises.");
        _creditNotes = meter.CreateCounter<long>("atoo.billing.credit_notes.issued", "{credit_note}", "Avoirs émis.");
        _messages = meter.CreateCounter<long>(
            "atoo.billing.messages", "{message}", "Messages RabbitMQ reçus, par type et par issue (processed, duplicate, ignored, rejected, retried).");
        _published = meter.CreateCounter<long>(
            "atoo.billing.messages.published", "{message}", "Messages envoyés depuis l'outbox, par type et par issue (published, failed).");
        _tokensRejected = meter.CreateCounter<long>(
            "atoo.billing.tokens.rejected", "{token}", "Jetons refusés (signature, émetteur, dates, application ou rôle non admis).");
    }

    public void EntryRecorded(EntryKind kind) =>
        _entries.Add(1, new KeyValuePair<string, object?>("kind", kind.ToString()));

    public void InvoiceIssued() => _invoices.Add(1);

    public void CreditNoteIssued() => _creditNotes.Add(1);

    /// <param name="type">Type du message (jamais son contenu).</param>
    public void MessageHandled(string type, string outcome) =>
        _messages.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("outcome", outcome));

    public void TokenRejected() => _tokensRejected.Add(1);

    public void MessagePublished(string type, string outcome) =>
        _published.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("outcome", outcome));
}
