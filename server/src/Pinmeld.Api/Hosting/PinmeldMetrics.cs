using System.Diagnostics;
using System.Diagnostics.Metrics;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Presence;

namespace Pinmeld.Api.Hosting;

/// <summary>
/// <c>Pinmeld:Metrics</c>: the server's own numbers for a Prometheus to scrape, off unless turned on. They're served on
/// their own port, never the public one: <c>Pinmeld__Metrics__Prometheus=true</c>, and <c>Pinmeld__Metrics__Host</c> and
/// <c>__Port</c> for where (by default only this machine; the compose files open it to their own network, which isn't
/// published).
/// </summary>
public sealed class MetricsOptions
{
    public const string SectionName = "Pinmeld:Metrics";

    public bool Prometheus { get; set; }

    /// <summary>The name /metrics answers to: <c>localhost</c> for this machine only, <c>*</c> for every interface.</summary>
    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 9464;
}

/// <summary>
/// Pinmeld's own meter, <c>Pinmeld</c>: live connections, data-source queries, and requests refused under load. Gauges read
/// the registries when scraped; nothing is counted when no exporter is listening.
/// </summary>
internal sealed class PinmeldMetrics
{
    public const string MeterName = "Pinmeld";

    private readonly Counter<long> _queries;
    private readonly Histogram<double> _queryTime;
    private readonly Counter<long> _refused;

    public PinmeldMetrics(IMeterFactory meters, DocsRegistry docs, PresenceRegistry presence)
    {
        var meter = meters.Create(MeterName);
        meter.CreateObservableGauge("pinmeld.docs.connections", () => docs.ConnectionCount, "{connection}", "Browser tabs with docs, boards or kanbans open live.");
        meter.CreateObservableGauge("pinmeld.presence.connections", () => presence.ConnectionCount, "{connection}", "Extension and viewer connections for live presence on pages.");
        _queries = meter.CreateCounter<long>("pinmeld.data_sources.queries", "{query}", "Chart queries, by kind of source and how they went: ok, cached or error.");
        _queryTime = meter.CreateHistogram("pinmeld.data_sources.query.duration", "s", "How long data sources took to answer (cached answers aren't included).",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 20] });
        _refused = meter.CreateCounter<long>("pinmeld.load_shedding.refused", "{request}", "Requests refused because the server was too busy.");
    }

    public void Query(string kind, string outcome, TimeSpan? took = null)
    {
        var tags = new TagList { { "kind", kind }, { "outcome", outcome } };
        _queries.Add(1, tags);
        if (took is { } t)
        {
            _queryTime.Record(t.TotalSeconds, new TagList { { "kind", kind } });
        }
    }

    public void Refused(string reason) => _refused.Add(1, new TagList { { "reason", reason } });
}
