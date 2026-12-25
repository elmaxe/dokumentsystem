# Telemetry

Dokumentsystem can send traces, metrics and logs over OpenTelemetry (OTLP), and can offer a Prometheus `/metrics` endpoint. Both are **off** until you turn them on, and nothing is ever sent anywhere by default.

No file or folder names, paths, contents, search words, email addresses, names, IP addresses or tokens are recorded. People and files appear only as ids, and only on traces.

## OpenTelemetry

Set the standard OpenTelemetry variables in `.env`:

```sh
OTEL_EXPORTER_OTLP_ENDPOINT=http://collector:4317
# Optional, e.g. an API key for a hosted backend:
OTEL_EXPORTER_OTLP_HEADERS=x-api-key=...
```

Any OTLP backend works: an OpenTelemetry Collector, Grafana Alloy or LGTM, SigNoz, Jaeger, Uptrace, or the standalone Aspire dashboard. The other standard variables (`OTEL_EXPORTER_OTLP_PROTOCOL`, the per-signal endpoints, `OTEL_RESOURCE_ATTRIBUTES`, `OTEL_TRACES_SAMPLER`) work as the OpenTelemetry spec says; add them to `x-app-env` in `docker-compose.yml` to pass them on. The server reports as `dokumentsystem-server` and the worker as `dokumentsystem-worker`.

### Example: a Collector next to Dokumentsystem

Add a service to `docker-compose.yml`:

```yaml
  otel-collector:
    image: otel/opentelemetry-collector-contrib:latest
    restart: unless-stopped
    volumes:
      - ./otel-collector.yaml:/etc/otelcol-contrib/config.yaml:ro
```

and `otel-collector.yaml` beside it, here sending everything on to another OTLP backend:

```yaml
receivers:
  otlp:
    protocols:
      grpc:
        endpoint: 0.0.0.0:4317

processors:
  batch:

exporters:
  otlphttp:
    endpoint: https://otlp.example.com

service:
  pipelines:
    traces: { receivers: [otlp], processors: [batch], exporters: [otlphttp] }
    metrics: { receivers: [otlp], processors: [batch], exporters: [otlphttp] }
    logs: { receivers: [otlp], processors: [batch], exporters: [otlphttp] }
```

Then set `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317` and run `docker compose up -d`.

## Prometheus

To let Prometheus scrape the metrics directly, add `METRICS_PORT` to the server's and worker's `environment:` in `docker-compose.yml`, e.g. `METRICS_PORT: 9464`. Each then serves `/metrics` on that port, apart from the app's own port, so it never goes through the reverse proxy. Don't publish it to the internet.

## What there is

- **Traces:** web requests, database queries inside them, uploads, background jobs (linked to the request that queued them), thumbnails, and calls to Gotenberg and the machine-learning service.
- **Metrics:** the usual ASP.NET Core, HTTP client, database and .NET runtime metrics, plus our own `dokument.*`: jobs waiting, running, failed and how long they take, uploads and downloads, live connections, thumbnails made, storage used, search time and OCR pages.
- **Logs:** the same log lines as the container output, with trace ids.

The full list is in [design §22.1](../design.md#221-opentelemetry).
