using System.Diagnostics.Metrics;
using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Api.Operations;

/// <summary>
/// Les chiffres métier du service : lignes portées aux comptes, factures et
/// avoirs émis, pannes du service Réservation, appels internes refusés.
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
    private readonly Counter<long> _reservationServiceFailures;
    private readonly Counter<long> _serviceKeyRejected;

    public BillingMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _entries = meter.CreateCounter<long>("atoo.billing.entries.recorded", "{entry}", "Lignes portées aux comptes, par nature.");
        _invoices = meter.CreateCounter<long>("atoo.billing.invoices.issued", "{invoice}", "Factures émises.");
        _creditNotes = meter.CreateCounter<long>("atoo.billing.credit_notes.issued", "{credit_note}", "Avoirs émis.");
        _reservationServiceFailures = meter.CreateCounter<long>(
            "atoo.reservation_service.failures", "{failure}", "Réponses manquantes ou inexploitables du service Réservation.");
        _serviceKeyRejected = meter.CreateCounter<long>(
            "atoo.billing.service_key.rejected", "{call}", "Appels internes refusés (clé de service absente ou inconnue).");
    }

    public void EntryRecorded(EntryKind kind) =>
        _entries.Add(1, new KeyValuePair<string, object?>("kind", kind.ToString()));

    public void InvoiceIssued() => _invoices.Add(1);

    public void CreditNoteIssued() => _creditNotes.Add(1);

    public void ReservationServiceFailed() => _reservationServiceFailures.Add(1);

    public void ServiceKeyRejected() => _serviceKeyRejected.Add(1);
}
