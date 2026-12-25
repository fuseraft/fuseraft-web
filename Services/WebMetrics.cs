using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Daemons;

namespace fuseraft.Web.Services;

/// <summary>
/// The server's metrics, sent over OTLP when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> (or Fuseraft:Telemetry:OtlpEndpoint) is
/// set: ASP.NET Core's request and connection metrics, the .NET runtime's, and the <c>fuseraft.web</c> meter, which
/// counts what an operator watches: approvals waiting, daemons connected, sessions running, and audit events by outcome
/// (failed sign-ins among them).
/// </summary>
public static class WebMetrics
{
    public const string MeterName = "fuseraft.web";

    private static readonly Meter Meter = new(MeterName, InfoCommand.Version);
    private static readonly Counter<long> AuditEvents =
        Meter.CreateCounter<long>("fuseraft.web.audit.events", description: "Audit events recorded, by category, event and outcome.");

    /// <summary>Counts an event <see cref="ServerAudit"/> recorded.</summary>
    public static void Audited(string category, string evt, string outcome) =>
        AuditEvents.Add(1, new TagList { { "category", category }, { "event", evt }, { "outcome", outcome } });

    /// <summary>The OTLP endpoint to send to, or null to send nothing.</summary>
    public static string? Endpoint(IConfiguration config) =>
        config["Fuseraft:Telemetry:OtlpEndpoint"] is { Length: > 0 } own ? own
        : config["OTEL_EXPORTER_OTLP_ENDPOINT"] is { Length: > 0 } standard ? standard : null;

    public static IServiceCollection AddFuseraftMetrics(this IServiceCollection services, IConfiguration config)
    {
        if (Endpoint(config) is null) return services;
        var own = config["Fuseraft:Telemetry:OtlpEndpoint"];
        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(config["OTEL_SERVICE_NAME"] ?? "fuseraft-web", serviceVersion: InfoCommand.Version))
            .WithMetrics(m => m
                .AddMeter(MeterName, "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel",
                          "Microsoft.AspNetCore.Http.Connections", "Microsoft.AspNetCore.Components", "System.Runtime")
                // The standard OTEL_EXPORTER_OTLP_* variables (protocol, headers, endpoint) are the exporter's to read:
                // it adds /v1/metrics to an HTTP endpoint from them, which it doesn't to one set here.
                .AddOtlpExporter(o => { if (!string.IsNullOrEmpty(own)) o.Endpoint = new Uri(own); }));
        return services;
    }

    /// <summary>Starts the gauges read from the running services; each reads a count, never a person's data.</summary>
    public static void Observe(IServiceProvider services)
    {
        var hitl     = services.GetRequiredService<HitlBroker>();
        var daemons  = services.GetRequiredService<DaemonService>();
        var sessions = services.GetRequiredService<SessionHostService>();
        var audit    = services.GetRequiredService<ServerAudit>();
        Meter.CreateObservableGauge("fuseraft.web.approvals.pending", () => hitl.GetPending().Count,
            description: "Approvals waiting on a person.");
        Meter.CreateObservableGauge("fuseraft.web.daemons.connected", () => daemons.Connections.Count(c => c.State == DaemonState.Connected),
            description: "Daemons this server is connected to.");
        Meter.CreateObservableGauge("fuseraft.web.daemons.configured", () => daemons.Connections.Count,
            description: "Daemons this server is set up to reach.");
        Meter.CreateObservableGauge("fuseraft.web.sessions.running", () => sessions.RunningCount,
            description: "Team sessions starting or running.");
        Meter.CreateObservableGauge("fuseraft.web.audit.lost", () => audit.FailedWrites,
            description: "Audit entries that couldn't be written since the server started. Anything above 0 needs looking at.");
    }
}
