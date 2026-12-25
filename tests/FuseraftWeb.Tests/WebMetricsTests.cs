using System.Diagnostics.Metrics;
using fuseraft.Web.Services;
using Microsoft.Extensions.Configuration;

namespace FuseraftWeb.Tests;

public sealed class WebMetricsTests
{
    [Fact]
    public void An_audited_event_is_counted_by_category_event_and_outcome()
    {
        var evt  = $"signIn-{Guid.NewGuid():N}";
        var seen = new List<(long Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (i, l) => { if (i.Meter.Name == WebMetrics.MeterName && i.Name == "fuseraft.web.audit.events") l.EnableMeasurementEvents(i); };
        listener.SetMeasurementEventCallback<long>((_, v, tags, _) =>
        {
            var d = new Dictionary<string, object?>();
            foreach (var t in tags) d[t.Key] = t.Value;
            if (Equals(d.GetValueOrDefault("event"), evt)) lock (seen) seen.Add((v, d));
        });
        listener.Start();

        WebMetrics.Audited("account", evt, "denied");

        var (value, tags) = Assert.Single(seen);
        Assert.Equal((1L, "account", "denied"), (value, tags["category"], tags["outcome"]));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("http://collector:4317", null, "http://collector:4317")]
    [InlineData(null, "http://own:4317", "http://own:4317")]
    [InlineData("http://collector:4317", "http://own:4317", "http://own:4317")]
    public void Metrics_are_sent_only_to_an_endpoint_someone_set(string? standard, string? own, string? expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = standard, ["Fuseraft:Telemetry:OtlpEndpoint"] = own,
        }).Build();

        Assert.Equal(expected, WebMetrics.Endpoint(config));
    }
}
