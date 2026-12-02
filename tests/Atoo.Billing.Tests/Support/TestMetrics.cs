using System.Diagnostics.Metrics;
using Atoo.Billing.Api.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Atoo.Billing.Tests.Support;

/// <summary>Des métriques isolées pour un test, et de quoi lire ce qu'elles ont compté.</summary>
public sealed class TestMetrics : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public TestMetrics() => Metrics = new BillingMetrics(Meters);

    public IMeterFactory Meters => _services.GetRequiredService<IMeterFactory>();

    public BillingMetrics Metrics { get; }

    /// <summary>Écoute un compteur de <see cref="BillingMetrics"/> (par exemple <c>atoo.billing.invoices.issued</c>).</summary>
    public static MetricCollector<long> Collect(IServiceProvider services, string instrument) =>
        new(services.GetRequiredService<IMeterFactory>(), BillingMetrics.MeterName, instrument);

    public MetricCollector<long> Collect(string instrument) => Collect(_services, instrument);

    public void Dispose() => _services.Dispose();
}
