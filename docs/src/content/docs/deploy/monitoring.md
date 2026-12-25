---
title: Health checks and metrics
description: /healthz and /readyz for load balancers and orchestrators, and OpenTelemetry metrics for dashboards and alerts.
---

Added in v0.23.1.

## Health checks

Two endpoints answer without signing in, and say only `Healthy` or `Unhealthy`. When a check fails,
the server's log says why; the caller is never told.

| Path | Answers 200 when |
|---|---|
| `/healthz` | The server is up and answering. Use it for liveness: restart the server when it fails. |
| `/readyz` | The server can do its work: its data directory takes a write, and the `fuseraft` CLI (`Fuseraft:Binary`) is installed. Use it for readiness: send no one to a server that fails it. |

Both are exempt from the sign-in rate limit, so frequent probes are fine.

`fuseraft-web healthcheck` probes the server on the same machine and exits 0 when `/readyz` answers
200, or 1 when it doesn't. It reads the port from `ASPNETCORE_HTTP_PORTS` (5000 without it), or
takes a URL:

```bash
fuseraft-web healthcheck
fuseraft-web healthcheck http://127.0.0.1:8080/readyz
```

The [container image](/fuseraft-web/deploy/container/) runs it as its `HEALTHCHECK` every 30
seconds, so `docker ps` shows the container as `healthy` or `unhealthy`, and Compose's
`depends_on: condition: service_healthy` waits for it. (The image has no curl; the probe is the
server binary itself.) Podman doesn't read a health check from an OCI image, which the published
image is, so give it one when you run it:

```bash
podman run -d --name fuseraft-web --health-cmd 'fuseraft-web healthcheck' --health-interval 30s \
  -p 127.0.0.1:5000:5000 -v fuseraft-data:/data ghcr.io/fuseraft/fuseraft-web:0.23.1
```

In Kubernetes:

```yaml
livenessProbe:
  httpGet: { path: /healthz, port: 5000 }
  periodSeconds: 30
readinessProbe:
  httpGet: { path: /readyz, port: 5000 }
  periodSeconds: 10
```

Behind a [reverse proxy](/fuseraft-web/deploy/reverse-proxy/), check `/readyz` directly on the
server's port, not through the proxy: a proxy health check that sends traffic elsewhere on a
failure keeps working even when a person's browser can't reach the server.

## Metrics

Set the standard OpenTelemetry variable, and the server sends its metrics over OTLP to any
collector: the OpenTelemetry Collector, Grafana Alloy, Datadog, Honeycomb, New Relic, or anything
else that takes OTLP.

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://collector:4317            # gRPC, the default
# or, over HTTP:
OTEL_EXPORTER_OTLP_ENDPOINT=http://collector:4318
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
```

`OTEL_EXPORTER_OTLP_HEADERS` (an API key for a hosted backend), `OTEL_SERVICE_NAME` (default
`fuseraft-web`) and `OTEL_METRIC_EXPORT_INTERVAL` (milliseconds, default 60000) work as they do
everywhere else. `Fuseraft:Telemetry:OtlpEndpoint` sets the endpoint in `appsettings.json` instead.
With neither set, nothing is sent and nothing is collected.

What's sent:

| Meter | What it measures |
|---|---|
| `fuseraft.web` | What fuseraft-web does; see below |
| `Microsoft.AspNetCore.Hosting` | Requests: `http.server.request.duration` by route and status code, and requests in flight |
| `Microsoft.AspNetCore.Server.Kestrel` | Connections, TLS handshakes and rejected connections |
| `Microsoft.AspNetCore.Components` | Interactive pages: circuits open and their events |
| `System.Runtime` | Memory, garbage collection, the thread pool and exceptions |

The `fuseraft.web` meter:

| Instrument | Type | |
|---|---|---|
| `fuseraft.web.approvals.pending` | gauge | Approvals waiting on a person, across every chat, session, crew and daemon |
| `fuseraft.web.sessions.running` | gauge | Team sessions starting or running |
| `fuseraft.web.daemons.connected` | gauge | [Daemons](/fuseraft-web/guides/daemons/) this server is connected to |
| `fuseraft.web.daemons.configured` | gauge | Daemons it's set up to reach |
| `fuseraft.web.audit.events` | counter | [Audit](/fuseraft-web/guides/audit/) events, tagged `category`, `event` and `outcome` (`ok`, `denied`, `failed`). Failed sign-ins are `event="signInFailed"` |
| `fuseraft.web.audit.lost` | gauge | Audit entries that couldn't be written since the server started |

Gauges carry counts only, never a person's name or what they're working on.

Bots report their own metrics from the CLI: set `fuseraft settings set telemetry.otlpEndpoint <url>`
in each fuseraft home that runs bots, and every wake that ends is counted as `fuseraft.bot.wakes`
by bot, trigger and outcome, with `fuseraft.bot.wake.duration_seconds` and `fuseraft.bot.tokens`.
See [telemetry](https://fuseraft.ai/fuseraft-cli/configuration/#telemetry) in the CLI's docs.

## What to alert on

| Alert | When | Why |
|---|---|---|
| Not ready | `/readyz` fails for 2 minutes | No one can start a chat or session |
| Audit entries lost | `fuseraft.web.audit.lost` > 0 | The audit log can't be written (a full disk, say); entries waiting in memory are lost if the server stops |
| Daemon down | `fuseraft.web.daemons.connected` < `fuseraft.web.daemons.configured` for 10 minutes | Its queued tasks and approvals wait |
| Approvals piling up | `fuseraft.web.approvals.pending` above your usual for an hour | Agents are waiting on people |
| Sign-in attack | `fuseraft.web.audit.events{event="signInFailed"}` rate well above normal | Someone is guessing passwords; the sign-in rate limit slows them, and the [audit log](/fuseraft-web/guides/audit/) has their addresses |
| Bot failures | `fuseraft.bot.wakes` with `outcome` `failed`, `timedOut`, `overBudget` or `judgeFailed` rising | A crew's work is stuck; its [runs](/fuseraft-web/guides/bots/) say why |
| Server errors | `http.server.request.duration{http.response.status_code=~"5.."}` rate | Something's broken; the server's log has the exception |
