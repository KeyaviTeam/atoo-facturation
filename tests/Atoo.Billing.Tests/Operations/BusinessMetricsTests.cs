using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Tests.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Operations;

/// <summary>Les compteurs métier suivent ce qui se passe vraiment, et une répétition ne compte pas.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class BusinessMetricsTests(PostgresFixture database)
{
    [Fact]
    public async Task Lignes_factures_et_avoirs_sont_comptes()
    {
        using var s = new BillingScenario(database);
        using var entries = TestMetrics.Collect(s.Api.Services, "atoo.billing.entries.recorded");
        using var invoices = TestMetrics.Collect(s.Api.Services, "atoo.billing.invoices.issued");
        using var creditNotes = TestMetrics.Collect(s.Api.Services, "atoo.billing.credit_notes.issued");
        var paymentId = Guid.NewGuid();

        (await s.OnlinePay(100_000, paymentId)).EnsureSuccessStatusCode();
        (await s.OnlinePay(100_000, paymentId)).EnsureSuccessStatusCode(); // répétition : non comptée
        var invoice = await (await s.HotelIssueInvoice()).ReadAsync<InvoiceView>();
        (await s.CreditNote(invoice.Id)).EnsureSuccessStatusCode();

        var recorded = entries.GetMeasurementSnapshot();
        Assert.Equal(1, recorded.Sum(m => m.Value));
        Assert.Equal("Payment", recorded.Single().Tags["kind"]);
        Assert.Equal(1, invoices.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(1, creditNotes.GetMeasurementSnapshot().Sum(m => m.Value));
    }
}
