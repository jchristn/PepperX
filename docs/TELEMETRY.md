# PepperX Telemetry

Every protocol surface in PepperX (REST, S3, RESP, WebSockets, MCP, NFS, SMB), every application-layer
service, the extent storage layer, the metadata database, and every background workflow emit
metrics, traces, and logs through the .NET base class library
(`System.Diagnostics.Metrics.Meter`, `System.Diagnostics.ActivitySource`, and
`Microsoft.Extensions.Logging.ILogger`).

Emitting through the BCL is a cheap no-op until a host subscribes. PepperX hosts the pipeline with
the [Radiant](https://www.nuget.org/packages/Radiant) telemetry SDK, which turns the settings below
into a wired OpenTelemetry pipeline that pushes OTLP to a collector. Point it at the bundled
observability stack, at your own collector, or turn it off.

- [At a glance](#at-a-glance)
- [Enabling telemetry](#enabling-telemetry)
- [The bundled observability stack](#the-bundled-observability-stack)
- [The `pepperx.mode` attribute](#the-pepperxmode-attribute)
- [What is emitted](#what-is-emitted)
  - [Metrics](#metrics)
  - [NFS and SMB](#nfs-and-smb)
  - [Data types, Memory mode, snapshots, and backups](#data-types-memory-mode-snapshots-and-backups)
  - [Traces](#traces)
  - [Logs](#logs)
- [Connecting to your own stack](#connecting-to-your-own-observability-stack)
- [Built-in analytics and telemetry](#built-in-analytics-and-telemetry)
  - [Analytics recorder](#analytics-recorder)
- [Grafana dashboards](#grafana-dashboards)
- [Alerts](#alerts)
- [Notes for a DevOps / SRE team](#notes-for-a-devops--sre-team)
- [Troubleshooting](#troubleshooting)

---

## At a glance

```
   PepperX node(s)                     OpenTelemetry Collector                Backends            Grafana
 ┌────────────────┐                   ┌───────────────────────┐          ┌───────────────┐    ┌──────────┐
 │ Meter          │  metrics ─┐       │ receivers: otlp        │  metrics │ Prometheus    │◄───┤          │
 │ ActivitySource │  traces ──┼─OTLP─►│ processors: batch      │─────────►│ (scrape :8889)│    │  reads   │
 │ LoggingModule  │  logs ────┘ gRPC  │ exporters: prom/tempo/ │  traces  │ Tempo         │◄───┤  all 3   │
 │ (+ Npgsql,     │       :4317       │           loki         │─────────►│               │    │  sources │
 │  runtime)      │                   └───────────────────────┘   logs   │ Loki          │◄───┤          │
 └────────────────┘                                              ────────►└───────────────┘    └──────────┘
```

Three pillars, one egress (OTLP to the collector), fanned out to Prometheus (metrics), Tempo (traces),
and Loki (logs), all visualized in Grafana.

- **Service name** (`service.name`): `PepperX`
- **Service instance** (`service.instance.id`): the controller id (`Cluster.NodeId`, or the machine name)
- **Mode** (`pepperx.mode`): `Durable` or `Memory`, so one collector can tell the two kinds of controller
  apart (see [The `pepperx.mode` attribute](#the-pepperxmode-attribute))
- **Meter / ActivitySource name**: `PepperX` (plus `Npgsql` for database instrumentation, and
  `S3Server` and `Voltaic` for the protocol libraries; RESP reports under `PepperX`)

---

## Enabling telemetry

Telemetry is disabled by default. A bare process with no collector must not pay for a background
exporter repeatedly failing to reach a dead endpoint, nor stall on shutdown flushing to nowhere. Turn
it on wherever you have a collector to receive it.

### Settings (`pepperx.json` → `Telemetry`)

```jsonc
{
  "Telemetry": {
    "Enabled": false,                         // master switch
    "OtlpEndpoint": "http://127.0.0.1:4317",  // collector endpoint
    "OtlpProtocol": "grpc",                   // "grpc" (4317) or "http" (4318, OTLP/HTTP protobuf)
    "Metrics": true,                          // export the metrics pillar
    "Traces": true,                           // export the traces pillar
    "Logs": true,                             // export the logs pillar (with trace correlation)
    "SamplingRatio": 1.0,                     // head-based trace sampling, 0.0 to 1.0
    "IncludeRuntimeMetrics": true,            // .NET GC/heap/threads/JIT
    "IncludeProcessMetrics": true,            // working set, uptime, thread count
    "ExportIntervalMs": 15000,                // OTLP metric export cadence
    "PrometheusEnabled": false,               // also serve an in-process /metrics scrape endpoint
    "PrometheusPort": 9464
  }
}
```

### Environment variables (override the file at startup)

| Variable | Effect |
|---|---|
| `PEPPERX_TELEMETRY_ENABLED` | `true`/`1`/`yes`/`on` enables the pipeline |
| `PEPPERX_TELEMETRY_OTLP_ENDPOINT` | OTLP collector endpoint (e.g. `http://otel-collector:4317`) |
| `PEPPERX_TELEMETRY_OTLP_PROTOCOL` | `grpc` or `http` |

Environment variables win over the JSON file. This is how the docker stack enables telemetry without
editing the committed controller config; see `docker/compose.yaml`.

---

## The bundled observability stack

`docker/compose.yaml` ships a complete LGTM stack (Loki, Grafana, Tempo, Metrics) plus an
OpenTelemetry Collector, under the `telemetry` profile (on by default). Every PepperX controller and
Switchboard push OTLP to the collector.

```bash
cd docker
docker compose up -d
# open Grafana:
open http://127.0.0.1:3001      # login admin / admin
```

### Services and ports

| Service | Container | Reachable at | Default credentials | Purpose |
|---|---|---|---|---|
| **Grafana** | `pepperx-grafana` | http://127.0.0.1:3001, through Switchboard | `admin` / `admin` | Dashboards and exploration (the main UI) |
| **Prometheus** | `pepperx-prometheus` | `prometheus:9090` on the compose network | none | Metrics store and query |
| **Tempo** | `pepperx-tempo` | `tempo:3200` on the compose network | none | Trace store (query through Grafana) |
| **Loki** | `pepperx-loki` | `loki:3100` on the compose network | none | Log store (query through Grafana) |
| **OTel Collector** | `pepperx-otel-collector` | `otel-collector:4317` (gRPC), `:4318` (HTTP) on the compose network | none | OTLP ingest; fans out to the three backends |

In the highly available stack only Switchboard publishes ports, so Grafana is the one telemetry UI
reachable from outside; Prometheus, Tempo, and Loki are queried through it. Grafana is on `3001`,
not its default `3000`, because the PepperX dashboard owns `3000`. To reach Prometheus directly, run
`docker compose exec prometheus wget -qO- '127.0.0.1:9090/api/v1/query?query=up'`, or add a port
mapping in a `compose.override.yaml`. The same links, with their credentials, are listed on the
dashboard's **Observability** page.

The Memory-mode stack (`docker/compose.memory.yaml`) runs its own copy of these services under the
`telemetry` profile, provisioned from the same files, on shifted ports: Grafana `3011`, Prometheus
`9091`, Loki `3101`, Tempo `3201`, and the collector on `4327`/`4328`. The Memory stack publishes its
collector on the host, so to see both modes in one Grafana, do it the other way round: start the
highly available stack without the `telemetry` profile and point `PEPPERX_OTLP_ENDPOINT` (and
Switchboard's `Telemetry.Otlp.Endpoint`) at `http://host.docker.internal:4327`. See
[docker/README.md](../docker/README.md#memory-mode).

> **Security:** like the rest of the PepperX docker stack, this observability stack has no real
> authentication and is intended for local or trusted-network use. Change the Grafana credentials and
> put everything behind your own access control before exposing any of it.

---

## The `pepperx.mode` attribute

Every controller runs in one of two modes: Durable mode (PostgreSQL and storage nodes, any number of controllers)
or Memory mode (one controller, everything in process memory; see [MEMORY_MODE.md](MEMORY_MODE.md)). The
mode is a resource attribute, `pepperx.mode`, on every metric, span, and log record the controller exports.
Radiant has no setting for extra resource attributes, so the telemetry module appends
`pepperx.mode=<mode>` to `OTEL_RESOURCE_ATTRIBUTES` while the pipeline starts and then restores the
variable; anything you set there yourself is kept.

The bundled collector's Prometheus exporter has `resource_to_telemetry_conversion` enabled, so every
series carries a `pepperx_mode` label, and a query can be split or filtered by mode
(`sum by (pepperx_mode) (...)`). For dashboards that need the mode as a value, each controller also reports
`pepperx_server_mode`, a gauge that is always 1 and is tagged `pepperx_mode`.

The same mode is reported by `GET /v1.0/api/health`, `GET /v1.0/admin/stats`, RESP `INFO server`
(`pepperx_mode`), and the startup banner.

---

## What is emitted

### Metrics

Metrics are recorded on the `PepperX` meter as BCL instruments. Through the collector's Prometheus
exporter they are exposed with `add_metric_suffixes: false`, so the Prometheus name is the
OpenTelemetry instrument name with dots turned into underscores: counters do not get a `_total`
suffix, and histograms expose the usual `_bucket` / `_sum` / `_count` series. Instrument tags become
Prometheus labels (dots → underscores). The resource attributes `service_name` and
`service_instance_id` are attached to every series.

Latency histograms are in seconds, with explicit bucket boundaries from 0.5 ms to 5 minutes
(0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 30,
60, 300) advised on each instrument; a view in your own pipeline overrides them. Size
counters/histograms are in bytes.

#### HTTP / REST (`pepperx_http_*`)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_http_server_request_duration` | histogram (s) | `http_request_method`, `http_route`, `http_response_status_code` |
| `pepperx_http_server_requests` | counter | same |
| `pepperx_http_server_active_requests` | up/down gauge | none |
| `pepperx_http_server_request_body_size` | histogram (bytes) | same |
| `pepperx_http_server_response_body_size` | histogram (bytes) | same |

`http_route` is normalized to a template (`/v1.0/containers/{container}/object`) to keep label
cardinality bounded.

#### S3 (`pepperx_s3_*`), RESP (`pepperx_resp_*`), WebSockets (`pepperx_ws_*`), MCP (`pepperx_mcp_*`)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_s3_operation_duration` / `pepperx_s3_operations` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_resp_command_duration` / `pepperx_resp_commands` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_resp_connections` | up/down gauge | none |
| `pepperx_ws_operation_duration` / `pepperx_ws_operations` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_ws_messages` | counter | none |
| `pepperx_ws_connections` | up/down gauge | none |
| `pepperx_mcp_tool_duration` / `pepperx_mcp_tool_calls` | histogram / counter | `pepperx_operation`, `pepperx_transport`, `pepperx_status` |

`pepperx_status` is `ok` or `error`; `pepperx_transport` is `http` or `tcp` (MCP).

An S3 `GetObject` or `HeadObject` with `partNumber` is the operation `ObjectReadPart` or `ObjectExistsPart`, so part
reads can be told from whole-object reads (`ObjectRead`, `ObjectExists`, and `ObjectReadRange` for a `Range`).

#### S3 outcomes (`pepperx_s3_*`)

Recorded once per S3 request after its response is sent, so they count every request the S3 listener answers,
including refusals made before any operation runs (a refused header, a wrong `Content-MD5`), which
`pepperx_s3_operations` does not see. Every label value comes from a fixed list; no bucket, key, or client is a
label.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_s3_requests` | counter | `pepperx_operation`, `pepperx_status_class`, `pepperx_s3_auth` |
| `pepperx_s3_conditional_requests` | counter | `pepperx_operation`, `pepperx_outcome` |
| `pepperx_s3_checksums` | counter | `pepperx_operation`, `pepperx_s3_algorithm`, `pepperx_outcome` |
| `pepperx_s3_chunk_signatures` | counter | `pepperx_operation`, `pepperx_outcome` |
| `pepperx_s3_refused_headers` | counter | `pepperx_operation`, `pepperx_s3_header_family` |
| `pepperx_s3_bytes_sent` / `pepperx_s3_bytes_received` | counter (bytes) | `pepperx_operation` |

- `pepperx_status_class`: `success`, `not_modified` (a `304`: a successful conditional read, counted in its own
  class), `client_error` (`412 PreconditionFailed` and `409 ConditionalRequestConflict` included), `server_error`.
- `pepperx_s3_auth`: `signed` (an `Authorization` header), `presigned` (the signature in the query string),
  `post_policy` (a browser POST upload), `anonymous`.
- Conditional requests are those carrying `If-Match`, `If-None-Match`, `If-Modified-Since`, `If-Unmodified-Since`, or
  an `x-amz-copy-source-if-*` header. `pepperx_outcome`: `passed`, `not_modified`, `precondition_failed`, `conflict`
  (a conditional write that lost a race), or `error` (the request failed for another reason, such as `404`).
- `pepperx_s3_algorithm`: `crc32`, `crc32c`, `crc64nvme`, `sha1`, `sha256`, `md5` for `Content-MD5`, and `none` for
  an `invalid` checksum request that named no algorithm the controller recognizes. The checksum
  `pepperx_outcome` is `verified` (the value sent matched), `computed` (none was sent, so the controller computed one: the
  default CRC64NVME, or the algorithm a `CopyObject` or a multipart upload names), `mismatch` (`400 BadDigest`), or
  `invalid` (a malformed, missing, or conflicting value: `400 InvalidRequest`, `400 InvalidDigest`, or
  `400 MalformedTrailerError`). Operations: `ObjectWrite` (`PutObject`), `UploadPart`, `PostObject`, `ObjectCopy`,
  and, for `Content-MD5`, every operation with a body.
- `pepperx_s3_chunk_signatures` counts signed streaming uploads whose chunk and trailer signatures were checked
  (`S3.AllowAnonymous` false and `S3.VerifyChunkSignatures` true): `verified` or `failed`
  (`403 SignatureDoesNotMatch`). Through Warden the controller checks none; Warden counts the ones it verified as
  `warden_s3_chunk_signatures_total` (`operation`, `outcome`: `verified` or `failed`), with
  `dataPlane.s3Protocol.verifyChunkSignatures` true.
- `pepperx_s3_header_family`: `sse_c`, `sse_kms`, `encryption` (`x-amz-server-side-encryption`: `AES256` on a controller
  that does not attest to encryption at rest, `aws:kms`, or an unknown method), `storage_class`, `object_lock`,
  `website_redirect`, `expected_bucket_owner` (an owner that does not match), `acl` (`x-amz-acl`, `x-amz-grant-*`),
  `object_ownership` (`x-amz-object-ownership` on `CreateBucket`), and `other` for a header outside these. See
  "Headers PepperX refuses" in [S3_API.md](S3_API.md).
- `pepperx_s3_bytes_sent` for `ObjectRead`, `ObjectReadRange`, and `ObjectReadPart` is the object bytes streamed by
  `GetObject`.

A rising `precondition_failed` or `conflict` rate means clients are racing for the same keys or reading stale ETags;
a rising checksum `mismatch` means corrupted uploads (or a client computing the wrong checksum), and nothing refused
was stored; a refused header family tells you which client setting to change.

#### Application layer: objects, containers, multipart, search
| Metric | Type | Labels |
|---|---|---|
| `pepperx_object_operation_duration` / `pepperx_object_operations` | histogram / counter | `pepperx_operation` (`write`,`read`,`read_metadata`,`update_metadata`,`delete`,`exists`,`bulk_delete`), `pepperx_status` |
| `pepperx_object_bytes_written` / `pepperx_object_bytes_read` | counter (bytes) | none |
| `pepperx_object_cache_hits` / `pepperx_object_cache_misses` | counter | none |
| `pepperx_object_read_leases` | counter | `pepperx_outcome` (`taken`: the read streams from its file under a read lease; `skipped`: the read fit in `Cluster.LeaseFreeReadMaxBytes` and wrote nothing to PostgreSQL). Durable mode only |
| `pepperx_container_operation_duration` / `pepperx_container_operations` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_multipart_operation_duration` / `pepperx_multipart_operations` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_multipart_bytes` | counter (bytes) | none |
| `pepperx_search_duration` / `pepperx_search_operations` | histogram / counter | `pepperx_scope` (`container`/`all`), `pepperx_status` |

#### Storage (physical extent I/O)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_storage_operation_duration` / `pepperx_storage_operations` | histogram / counter | `pepperx_operation`, `pepperx_status` |
| `pepperx_storage_bytes_written` / `pepperx_storage_bytes_read` | counter (bytes) | none |
| `pepperx_storage_capacity_total_bytes` / `pepperx_storage_capacity_free_bytes` / `pepperx_storage_capacity_used_bytes` | gauge (bytes) | none; what clients can store, which is the raw space divided by the overhead of the default protection policy. Every controller reports the same number, so take `max`, not `sum` |

#### Distributed storage (controllers)

In Durable mode, controllers spread extents over storage nodes. These metrics are not emitted in Memory mode.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_storage_write_stage_duration` | histogram (s) | `pepperx_stage`: `plan` (choose volumes), `encode` (compute parity), `shards` (send them), `finish` (wait until a quorum is durable) |
| `pepperx_storage_writes` | counter | `pepperx_scheme`, `pepperx_outcome`: `full`, `degraded` (enough shards for the policy but not all; repair adds the rest), `refused` (too few, nothing stored) |
| `pepperx_storage_write_retries` | counter | none; shards sent to another storage node because the first one failed |
| `pepperx_storage_read_failovers` | counter | `pepperx_reason`: `corrupt`, `missing`, `unavailable` |
| `pepperx_storage_read_hedges` | counter | `pepperx_outcome`: `first` or `second`, the storage node that was faster. Only with `Storage.Distributed.HedgeAfterMs` above 0 |
| `pepperx_storage_read_decode_duration` | histogram (s) | none; time to rebuild one stripe of an erasure coded extent for a reader |
| `pepperx_storage_jobs` | counter | `pepperx_kind`, `pepperx_outcome`; jobs that ended |
| `pepperx_storage_job_extent_duration` | histogram (s) | `pepperx_kind`, `pepperx_outcome`; time spent on one extent |
| `pepperx_storage_job_bytes` | counter (bytes) | none; shards written by repair, reprotection, drains, and rebalancing |

The gauges below describe the whole cluster. Every controller computes them from the database at most every 30 seconds
and reports the same numbers, so take `max`, not `sum`.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_storage_extents` | gauge | `pepperx_state`: `protected`, `degraded`, `at_risk` (no redundancy left), `unavailable` |
| `pepperx_storage_extent_bytes` | gauge (bytes) | `pepperx_state`: `degraded`, `at_risk`, `unavailable` |
| `pepperx_storage_nodes` | gauge | `pepperx_state`: `healthy`, `suspect`, `down`, `draining` |
| `pepperx_storage_repair_extents` / `pepperx_storage_repair_bytes` | gauge | none; what waits for repair |
| `pepperx_storage_repair_paused` | gauge | none; 1 while repair is paused or blocked |
| `pepperx_storage_shards_corrupt` / `pepperx_storage_shards_deleting` | gauge | none; damaged shards not repaired yet, and shards whose files are still to be deleted |
| `pepperx_storage_orphan_files` / `pepperx_storage_orphan_bytes` | gauge | none; files on storage nodes that no database row names. They are reported, never deleted by themselves |
| `pepperx_storage_zone_total_bytes` / `pepperx_storage_zone_free_bytes` | gauge (bytes) | `pepperx_zone`; raw space, before copies or parity |

#### Storage nodes (`pepperx_storage_node_*`)

Emitted by `pepperx-storage`, and by a controller that runs its storage node in its own process. Requests are counted
only where they go over the network.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_storage_node_requests` | counter | `route`, `status` |
| `pepperx_storage_node_request_duration` | histogram (s) | `route` |
| `pepperx_storage_node_flush_duration` | histogram (s) | none; time the disk took to make a shard durable |
| `pepperx_storage_node_signatures_refused` | counter | none |
| `pepperx_storage_node_shards_written` / `pepperx_storage_node_shards_deleted` | counter | none |
| `pepperx_storage_node_bytes_written` / `pepperx_storage_node_bytes_read` / `pepperx_storage_node_bytes_scrubbed` | counter (bytes) | none |
| `pepperx_storage_node_findings` | counter | `kind`; damage that scrubbing or a read found |
| `pepperx_storage_node_volume_total_bytes` / `pepperx_storage_node_volume_free_bytes` | gauge (bytes) | `storage_node`, `volume`, `path` |
| `pepperx_storage_node_volume_shards` / `pepperx_storage_node_volume_errors` | gauge | `storage_node`, `volume`, `path` |
| `pepperx_storage_node_volume_healthy` | gauge | `storage_node`, `volume`, `path`; 1 while the volume takes writes |

#### Background workflows
| Metric | Type | Labels |
|---|---|---|
| `pepperx_janitor_run_duration` / `pepperx_janitor_runs` | histogram / counter | `pepperx_status`; each controller's own upkeep. The cleanup of the cluster is in the [job metrics](JOBS.md#metrics) |
| `pepperx_janitor_items` | counter | `pepperx_step` (`leases`, `temp_files`, `request_history`, `pending_extents`, `retained_extents`) |
| `pepperx_heartbeat_beats` | counter | `pepperx_status` |
| `pepperx_rehydration_duration` / `pepperx_rehydration_runs` | histogram / counter | `pepperx_operation` (mode), `pepperx_status` |
| `pepperx_request_history_captured` / `pepperx_request_history_dropped` | counter | none |

#### Background jobs (`pepperx_jobs_*`) and liveness loops
| Metric | Type | Labels |
|---|---|---|
| `pepperx_jobs_queued` | gauge | `pepperx_kind`; queued jobs in the cluster, as this controller last read them |
| `pepperx_jobs_running` | gauge | `pepperx_kind`; running jobs in the cluster |
| `pepperx_jobs_failed` | gauge | `pepperx_kind`; jobs that stopped after `Jobs.MaxAttempts` failed steps in a row and wait for a retry |
| `pepperx_jobs_pending` | gauge | `pepperx_kind`; open jobs (queued, running, and failed) |
| `pepperx_jobs_lag` | gauge (s) | `pepperx_kind`; age of the oldest open job (for `Rename`, how far stored keys lag behind names) |
| `pepperx_jobs_units_per_second` | gauge | `pepperx_kind`; units of progress this controller's workers made per second recently |
| `pepperx_jobs_units` | counter | `pepperx_kind`; units of progress this controller's workers made (`Rename`: names visited) |
| `pepperx_jobs_steps` | counter | `pepperx_kind`, `pepperx_status` (`more`, `done`, `wait`, `busy`, `lost`, `error`, `cancelled`) |
| `pepperx_jobs_schedule_runs` | counter | `pepperx_schedule`, `pepperx_status` (`enqueued`, `skipped`); firings of a schedule this controller won |
| `pepperx_liveness_seconds_since_tick` | gauge (s) | `pepperx_loop`; seconds since each of this controller's liveness loops last ticked |

The job gauges are cluster-wide: every controller reads the same summary every `Jobs.SummaryIntervalSeconds`, so sum the counters
across controllers but not the gauges. A `jobs_lag` that keeps growing while `jobs_steps{pepperx_status="more"}` is flat for the kind
means no controller runs its workers (for `Rename`, `Files.RenameWorkers` is 0 everywhere) or every step fails; `jobs_failed` above
zero needs a `POST /v1.0/admin/jobs/{id}/retry` after the cause is fixed. A liveness loop whose `seconds_since_tick` exceeds three of
its intervals is stalled. See [JOBS.md](JOBS.md).

#### Object expiry
| Metric | Type | Labels |
|---|---|---|
| `pepperx_expiry_expired_on_read` | counter | none; reads, heads, and existence checks that found an expired object not yet swept |
| `pepperx_expiry_swept` | counter | none; expired objects reclaimed by the sweep (the `expiry-sweep` schedule's `ExpirySweep` jobs) |
| `pepperx_expiry_sweep_duration` / `pepperx_expiry_sweep_runs` | histogram / counter | `pepperx_status` |
| `pepperx_expiry_changes` | counter | `pepperx_outcome` (`applied`, `not_applied`, `not_found`) |

A steadily rising `expired_on_read` with a flat `swept` means the `expiry-sweep` schedule is disabled or falling
behind (`Expiry.SweepIntervalSeconds`, `Expiry.SweepBatchSize`, `GET /v1.0/admin/jobs/schedules/expiry-sweep`).

#### Object versioning (`pepperx_versioning_*`)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_versioning_versions_created` | counter | `pepperx_versioning`; versions kept as noncurrent when a write or delete superseded them |
| `pepperx_versioning_delete_markers_created` | counter | `pepperx_versioning`; delete markers left by deletes without a version ID |
| `pepperx_versioning_versions_deleted_permanently` | counter | `pepperx_versioning`; versions and delete markers removed by a delete that named their version ID |
| `pepperx_versioning_versions_removed_by_retention` | counter | `pepperx_versioning`; noncurrent versions and expired delete markers removed by the retention sweep |

Versions and delete markers are counted once each whatever made them: any protocol, a RESP command, or expiry.

`pepperx_versioning` is the container's versioning state when the event happened: `enabled`, `suspended`, or
`unversioned`. The counters carry no container name; the per-container numbers (noncurrent versions, their bytes,
and delete markers) are analytics gauges (`ContainerNoncurrentVersions`, `ContainerNoncurrentBytes`,
`ContainerDeleteMarkers`, see [ANALYTICS.md](ANALYTICS.md#gauges)) and fields of `GET /v1.0/admin/stats`.

The counters are recorded by the object write and delete services and by the retention sweep, so they see
object writes and deletes from REST, S3, WebSockets, and MCP. They do not see versions and delete markers made
inside the data-type engine: RESP writes and deletes (`SET`, `DEL`, `RENAME`, `MOVE`, `FLUSHDB`, and the rest)
and expiry. Those still show up in the gauges and in `GET /v1.0/admin/stats`, which count what the containers
hold rather than events. The versioning configuration
operations themselves (`GetBucketVersioning`, `ListObjectVersions`, the lifecycle operations, and their REST,
WebSocket, and MCP equivalents) are in the protocol metrics above under their operation names.

A `versions_created` rate well above `versions_removed_by_retention` for days means noncurrent versions are
accumulating: set a noncurrent retention (`PUT /v1.0/containers/{container}/retention` or an S3 lifecycle
configuration) on the containers that grow.

#### Change notifications (WebSockets)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_events_published` | counter | `pepperx_operation` (event type: `Written`, `Modified`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, `Expired`, `BackupCreated`, `BackupDeleted`, `BackupRestored`, `Renamed`, and the snapshot and clone events) |
| `pepperx_events_delivered` | counter | none; events handed to a subscriber on this controller |
| `pepperx_events_dropped` | counter | `pepperx_reason` (`publish_queue_full`, `publish_failed`, `subscriber_overflow`; `change_feed_full`, `folder_times_full`, `folder_times_failed` for the file protocols' use of events) |
| `pepperx_events_subscriptions` | up-down counter | none; active subscriptions on this controller |

#### NFS and SMB

`PepperX - Files` shows all of this. No label holds a path, a file name, an address, a user, or an export or share.

**Operations**

| Metric | Type | Labels |
|---|---|---|
| `pepperx_files_operation_duration` | histogram (s) | `pepperx_protocol` (`nfs`, `smb`), `pepperx_operation` (`READ`, `WRITE`, `LOOKUP`, `CREATE`, and so on), `pepperx_status` (`ok`, `client_error`, `server_error`); its `_count` is the number of operations |

The time is what PepperX spends, without the protocol library and the network. A `LOOKUP` that finds nothing is `ok`: the
answer is that there is no such name. A refusal or a conflict is `client_error`.

Opens and locks of clients that come through Warden are counted here too, because the controllers hold them: `OPEN`, `CLOSE`,
`LOCK`, `LOCKT`, and `LOCKU` for NFS, and `LOCK` for SMB. They are also in the conflicts, reclaims, grace periods, and gauges
below. What else those clients do reaches a controller over REST and counts there as REST.

**Data path**

| Metric | Type | Labels |
|---|---|---|
| `pepperx_files_client_bytes` | counter (bytes) | none; bytes file clients wrote |
| `pepperx_files_extent_bytes` | counter (bytes) | `pepperx_source`: `file` (data of file clients), `compaction` (data rewritten to merge pieces), `object` (pieces written by other protocols) |
| `pepperx_files_pieces` | histogram | none; pieces of an object after a commit or a compaction |
| `pepperx_files_compactions` | counter | `pepperx_status` (`ok`, `conflict`, `not_needed`, `gone`, `disabled`, `error`) |
| `pepperx_files_compaction_bytes` | counter (bytes) | none; bytes the compactor rewrote |
| `pepperx_files_manifest_records` | counter | none; object manifest records written to storage |
| `pepperx_files_writeback_bytes` / `pepperx_files_writeback_limit` | gauge (bytes) | none; dirty bytes in this controller's write-back buffer, and `Files.WriteBackMaxBytes` |
| `pepperx_files_writeback_age` | gauge (ms) | none; age of the oldest dirty byte |
| `pepperx_files_flushes` | counter | `pepperx_trigger` (`commit`, `pressure`, `age`, `close`, `read`) |
| `pepperx_files_flushed_bytes` | counter (bytes) | none; bytes of the buffer that were committed |
| `pepperx_files_writes_refused` | counter | none; writes refused because the buffer was full and could not be flushed |
| `pepperx_files_deferred_deletes`, `pepperx_files_deferred_freed`, `pepperx_files_deferred_freed_bytes`, `pepperx_files_deferred_pending` | counters, gauge | `pepperx_reason` on `deferred_freed`; files removed while a client held them open |

**Write amplification** is the bytes written to storage for each byte clients wrote:

```promql
sum(rate(pepperx_files_extent_bytes{pepperx_source=~"file|compaction"}[5m])) / sum(rate(pepperx_files_client_bytes[5m]))
```

Near 1 is ideal. When it is high, the `pepperx_source` label says why: if `compaction` is most of it, rewrites dominate, usually
because clients commit many small writes. `pepperx_files_pieces` and a high rate of `commit` flushes with few bytes each show the
same cause.

**Opens, locks, and recovery**

| Metric | Type | Labels |
|---|---|---|
| `pepperx_files_opens`, `pepperx_files_locks`, `pepperx_files_caching_grants` | gauge | `pepperx_protocol`; opens, byte-range locks, and delegations, oplocks, and leases |
| `pepperx_files_clients` | gauge | `pepperx_protocol` (`nfs`); NFS 4 clients. NFS 3 keeps no client records |
| `pepperx_files_conflicts` | counter | `pepperx_protocol` (`nfs`, or `rest` for the filesystem API), `pepperx_kind` (`lock`, `share`, `delegation`); requests refused because another client holds the file |
| `pepperx_files_recalls` | counter | `pepperx_protocol` (`nfs`, `smb`), `pepperx_kind` (`delegation`, `oplock`, `lease`); NFS delegations recalled, and SMB oplocks and leases broken for a change over another protocol |
| `pepperx_files_grace_active`, `pepperx_files_reclaims_pending` | gauge | `pepperx_protocol`; 1 during an NFS grace period, and opens and locks still to be taken back (in Memory mode, locks only) |
| `pepperx_files_grace_periods` | counter | `pepperx_protocol`; grace periods this controller began or extended |
| `pepperx_files_reclaims` | counter | `pepperx_protocol`, `pepperx_status` (`ok`, `refused`); opens and locks NFS 4 clients asked to take back. NFS 3 reclaims are not counted: the lock manager grants them without asking the state store |
| `pepperx_files_releases` | counter | `pepperx_protocol`, `pepperx_kind` (`open`, `lock`), `pepperx_status` (`released`, `pending`, `failed`); opens and locks an administrator [released](REST_API.md#open-files-and-locks), on the controller that was asked |

The gauges are read every 15 seconds. In Durable mode the state is shared, so every controller reports the cluster's numbers:
take the highest over controllers, not the sum.

**Changes passed between protocols**

| Metric | Type | Labels |
|---|---|---|
| `pepperx_files_folder_times` | counter | none; folders whose times moved because S3, REST, RESP, WebSockets, or MCP added or removed a name in them |
| `pepperx_files_smb_notifications` | counter | none; changes made outside SMB, through another share, or on another controller that were reported to SMB clients |

**Protocol libraries.** The meters `OpenNFS.Server` and `OpenCIFS.Server` are exported too. They time whole requests, with the
protocol state PepperX's own metric leaves out:

- `opennfs_server_compound_operation_duration` (`nfs_operation`, `opennfs_status`): NFS 4 operations.
- `opennfs_server_rpc_duration` (`rpc_service`, `rpc_method`): NFS 3, MOUNT, and lock manager calls.
- `opencifs_server_command_duration` (`smb_command`, `smb_status`): SMB commands. SMB conflicts are here, as `SHARING_VIOLATION`,
  `LOCK_NOT_GRANTED`, and `FILE_LOCK_CONFLICT`. `CHANGE_NOTIFY` with `PENDING` is a client waiting, not a slow request.
- `opencifs_server_shared_state_breaks`: SMB oplock and lease breaks.
- `opennfs_server_connections_active`, `opencifs_server_connections_active`, `opencifs_server_sessions_active`.

The libraries' histograms have buckets meant for milliseconds but record seconds, so percentiles of them mean nothing below
5 seconds. Use the mean (`_sum` over `_count`).

**Request history** has no entries for NFS and SMB on a controller. Through Warden, each connection has one
(see [WARDEN_NFS.md](WARDEN_NFS.md#audit-history-and-telemetry) and
[WARDEN_SMB.md](WARDEN_SMB.md#audit-history-and-telemetry)).

#### RESP pub/sub and blocking commands
| Metric | Type | Labels |
|---|---|---|
| `pepperx_pubsub_delivered` | counter | none; pub/sub messages handed to subscribers on this controller |
| `pepperx_pubsub_dropped` | counter | `pepperx_reason` (`output_buffer`, `publish_queue_full`, `publish_failed`) |
| `pepperx_blocking_completed` | counter | `pepperx_blocking_outcome` (`served`, `timeout`, `unblocked`, `cancelled`) |

Published messages, subscriptions, transactions, and blocked clients are the data-type instruments
`pepperx_resp_pubsub_messages`, `pepperx_resp_pubsub_subscribers`, `pepperx_resp_transactions`, and
`pepperx_resp_blocked_clients`. In Durable mode a publish reaches every controller, but each count is the
controller's own.

#### Data types, Memory mode, snapshots, and backups

These instruments arrived with native data types, Memory mode, and backups in 0.2.0.

**Data-type commands** (both modes). Every data-type command is counted, whichever protocol sent it:
RESP, REST `/command` and `/transaction`, WebSockets `Command` and `Transaction`, and MCP
`pepperx_command` and `pepperx_transaction`. Query Engine commands (`FT.*`) are in the `search` family
and also have their own instruments, below.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_datatype_operations` | counter | `pepperx_datatype_family`, `pepperx_command` (lower-case Redis command, for example `hset`), `pepperx_status` (`ok`, `error`) |
| `pepperx_datatype_operation_duration` | histogram (s) | same |
| `pepperx_keyspace_keys` | gauge | `pepperx_value_type`; keys by value type. Memory controllers report it live; Durable controllers refresh it from PostgreSQL every 60 seconds |
| `pepperx_server_mode` | gauge, always 1 | `pepperx_mode` (`Durable`, `Memory`) |
| `pepperx_resp_transactions` | counter | `pepperx_outcome` (`executed`, `watch_aborted`, `exec_aborted`, `discarded`, `error`); RESP `MULTI`/`EXEC` and the `/transaction` interface |
| `pepperx_resp_pubsub_messages` | counter | `pepperx_pubsub_kind` (`channel`, `pattern`, `shard`); messages published |
| `pepperx_resp_pubsub_subscribers` | up-down counter | `pepperx_pubsub_kind`; subscriptions on this controller |
| `pepperx_resp_blocked_clients` | up-down counter | none; clients waiting in `BLPOP`, `BZPOPMIN`, `XREAD BLOCK`, and the other blocking commands |

**Lua scripts** (`EVAL` and the like, both modes). No metric or span holds the text of a script, keys, or arguments. Each script has one
`script.execute` span with its SHA-1, outcome, commands, and attempts. In Memory mode the span also has `pepperx.script.shared`,
and, for a script that runs alone in its container, `pepperx.script.exclusive_reason`. That reason can contain the name of a command,
function, or variable of the script. The commands in a script are also in
`pepperx_datatype_operations`.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_script_runs` | counter | `pepperx_outcome` (`completed`, `error`, `time_limit`, `memory_limit`, `command_limit`, `killed`, `disconnected`, `busy`, `failed`) |
| `pepperx_script_duration` | histogram (s) | same; from the call to the reply |
| `pepperx_script_wait_duration` | histogram (s) | none; the part of it before the script started |
| `pepperx_script_commands` | counter | none; commands that scripts called |
| `pepperx_script_retries` | counter | none; runs repeated after a conflict (Durable) |
| `pepperx_script_cache_lookups` | counter | `pepperx_outcome` (`hit`, `stored`, `miss`) |
| `pepperx_script_compile_duration` | histogram (s) | none |

`pepperx_datatype_family` is one of `string`, `bit`, `hyperloglog`, `key`, `hash`, `list`, `set`,
`sortedset`, `geo`, `stream`, `bloom`, `cuckoo`, `countmin`, `topk`, `tdigest`, `vectorset`,
`timeseries`, `json`, and `search`. The command label is bounded by the command table, so the series
count stays bounded too.

**Memory mode** (`pepperx_memory_*`). Reported only by a Memory-mode controller. The gauges and observable
counters read the store's own counters when the exporter collects, so they cost nothing on the command
path. The names in parentheses are the matching fields of RESP `INFO`.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_memory_used_bytes` | gauge (bytes) | none; accounted bytes (`used_memory`) |
| `pepperx_memory_limit_bytes` | gauge (bytes) | none; the memory limit (`maxmemory`) |
| `pepperx_memory_rss_bytes` | gauge (bytes) | none; the process working set (`used_memory_rss`) |
| `pepperx_memory_keys` | gauge | `pepperx_container`, `pepperx_value_type` |
| `pepperx_memory_evictions` | counter | `pepperx_eviction_policy` (Redis's names, for example `allkeys-lru`) |
| `pepperx_memory_evicted_bytes` | counter (bytes) | `pepperx_eviction_policy` |
| `pepperx_memory_oom_rejections` | counter | none; writes refused because they did not fit under the limit |
| `pepperx_memory_keyspace_hits` / `pepperx_memory_keyspace_misses` | counter | none (`keyspace_hits`, `keyspace_misses`) |
| `pepperx_memory_expired_keys` | counter | none; keys removed because their expiry passed, lazily or actively (`expired_keys`) |
| `pepperx_memory_expired_fields` | counter | none; hash fields and set members removed because their expiry passed (`expired_subkeys`) |

`pepperx_memory_keys` has one series per container and type. A controller with thousands of containers
produces thousands of series; aggregate it in queries, or drop the label in the collector if that is
too many.

**Snapshots** (Durable mode; structured-value snapshots, not container snapshots, which are below). After a structured value changes, the snapshot writer records a typed
snapshot extent within `Storage.StructuredSnapshotDelaySeconds`, so rehydration can restore it. Lag
here is how far a rebuild from the storage nodes would be behind the database.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_snapshot_writes` | counter | `pepperx_outcome` (`written`, `skipped`, `superseded`, `failed`) |
| `pepperx_snapshot_lag_seconds` | gauge (s) | none; age of the oldest structured value still waiting for its snapshot |
| `pepperx_snapshot_dirty` | gauge | none; structured values changed since their last snapshot |

**Backups and extent references** (Durable mode; see [BACKUPS.md](BACKUPS.md)). The gauges show the
values that each controller last refreshed.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_backup_duration` | histogram (s) | `pepperx_operation` (`create`, `restore`, `delete`), `pepperx_status` |
| `pepperx_backup_operations` | counter | same |
| `pepperx_backup_bytes` | counter (bytes) | `pepperx_operation`; object bytes captured by a backup or restored from one |
| `pepperx_backup_count` | gauge | none; backups |
| `pepperx_storage_retained_extents` / `pepperx_storage_retained_bytes` | gauge | none; extents kept only because a backup or a restored object still references them |
| `pepperx_storage_unreferenced_files` / `pepperx_storage_unreferenced_bytes` | gauge | none; extents that have shards in the database but belong to no object, backup, or upload. They are reported, never deleted. Files that the database does not know at all are in `GET /v1.0/admin/storage/orphans` |

**Container snapshots and clones** (both modes; see [SNAPSHOTS.md](SNAPSHOTS.md)). These are not the structured-value
snapshots above (`pepperx_snapshot_*`). Labels never carry a container or snapshot name. The clone gauges count the
copies running on the controller that reports them.

| Metric | Type | Labels |
|---|---|---|
| `pepperx_container_snapshot_operations` | counter | `pepperx_operation` (`capture`, `rollback`, `restore`, `clone`, `schedule_run`, `delete`), `pepperx_status` (`ok`, `error`), and `pepperx_kind` (`manual`, `scheduled`, `implicit`, `safety`) on captures |
| `pepperx_container_snapshot_capture_duration` | histogram (s) | `pepperx_kind`, `pepperx_status` |
| `pepperx_container_snapshot_capture_stall` | histogram (s) | `pepperx_kind`; how long the capture fence held writers of the container back |
| `pepperx_container_snapshot_capture_stall_limit` | gauge (s) | none; `Snapshots.MaxCaptureStallMs` |
| `pepperx_container_snapshot_fence_timeouts` | counter | none; capture attempts whose fence was not taken within `Snapshots.MaxCaptureStallMs`. Each is retried, up to `Snapshots.CaptureAttempts` |
| `pepperx_container_snapshot_operation_duration` | histogram (s) | `pepperx_operation` (`rollback`, `restore`, `clone`), `pepperx_status`. A rollback or restore with failed keys counts as `error` |
| `pepperx_container_snapshot_count` | gauge | none; snapshots |
| `pepperx_container_snapshot_exclusive_bytes` | gauge (bytes) | none; bytes only snapshots hold (what deleting every snapshot would free) |
| `pepperx_clone_copying` | gauge | none; clone copies running |
| `pepperx_clone_oldest_copying_age` | gauge (s) | none; how long the oldest running copy has run (0 with none) |
| `pepperx_clone_copying_objects` / `pepperx_clone_copying_bytes` | gauge | none; what the running copies have copied so far |
| `pepperx_clone_copied_objects` / `pepperx_clone_copied_bytes` | counter | none; totals of finished copies |

#### Query Engine (`pepperx_search_query*`, `pepperx_search_indexing`, `pepperx_search_indexes`)
| Metric | Type | Labels |
|---|---|---|
| `pepperx_search_queries` | counter (`{query}`) | `pepperx_command` (`ft.search`, `ft.aggregate`, `ft.cursor`, `ft.profile`, `ft.hybrid`), `pepperx_status` |
| `pepperx_search_query_duration` | histogram (s) | same |
| `pepperx_search_indexing` | counter (`{document}`) | `pepperx_status` (`ok`, or `error` for a document the index refused, which `FT.INFO` counts in `hash_indexing_failures`) |
| `pepperx_search_indexes` | gauge (`{index}`) | none |

These cover `FT.*` queries on every protocol (RESP, REST `/command`, WebSockets, MCP) in both modes. Command
names are lower case, as in `pepperx_datatype_operations`. `FT.PROFILE` counts once, as `ft.profile`; the
query it profiles is not counted again. A query that fails (an unknown index, a syntax error) counts with
`pepperx_status="error"`.

`pepperx_search_indexing` counts every document added to or updated in an index: by the write path, by the
background scan after `FT.CREATE` or `FT.ALTER`, and, in Durable mode, by each controller applying the changes other
controllers committed. Each controller counts the indexing work it did, so in a Durable cluster one write is counted on
every controller that holds the index. Removals are not counted.

`pepperx_search_indexes` is the number of indexes in the controller's Memory-mode containers, or in Durable mode
the cluster-wide count from `search_indexes`, refreshed with the keyspace counts (by the telemetry monitor
and by `GET /v1.0/admin/stats`). Every Durable controller reports the same number, so use `max`, not `sum`, across
controllers.

`pepperx_search_duration` and `pepperx_search_operations` above are object search and enumeration
(`POST /v1.0/objects/enumerate` and the per-container listing), not the Query Engine. The `PepperX - Data Types` dashboard has a **Search** row with query
rate by command and status, p95 query latency by command, documents indexed by status, and the index count.

#### Runtime & database (subscribed instrumentation)
- **.NET runtime** (`OpenTelemetry.Instrumentation.Runtime`): GC collections/heap/allocations, thread
  pool, lock contention, exceptions (`process_runtime_dotnet_*`).
- **Process** (Radiant): `process_memory_usage`, `process_uptime`, `process_thread_count`.
- **PostgreSQL** (Npgsql's built-in OTel instrumentation, meter `Npgsql`): connection pool and command
  metrics (`db_client_*`), plus per-command spans in Tempo.
- **Protocol libraries** (built-in BCL instrumentation, subscribed by name): S3Server (meter and source
  `S3Server`: requests, pipeline stages, signature validation, callbacks) and
  Voltaic (`Voltaic`: MCP request duration, tool calls per stage, schema validation, sessions). Their
  spans nest under PepperX's protocol server spans, so a trace shows where time went inside the library.

### Traces

A server span is opened at the edge of every protocol surface, tagged with `pepperx.protocol`,
`pepperx.operation`, and (MCP) `pepperx.transport`; exceptions set the span status to error and record
`exception.*`. Nested under it are internal spans for each service call (`object.write`,
`container.create`, `search.container`, `janitor.run`, …), storage operations (`storage.write`,
`storage.read`, …), and, through Npgsql, the actual SQL commands. The result is an end-to-end trace from
the protocol request through the service layer, storage, and database.

Span names: `rest <METHOD>`, `s3 <Operation>`, `resp <COMMAND>`, `ws <Operation>`, `mcp <tool>`, `nfs <OPERATION>`,
`smb <OPERATION>`, and
dot-cased internal names (`object.read`, `multipart.complete`, `rehydration.run`, …). W3C trace context
is propagated; sampling is head-based via `SamplingRatio`.

An `s3 <Operation>` span also carries, when they apply: `pepperx.s3.condition` (the conditional outcome, with the
values of `pepperx_outcome` above), `pepperx.s3.checksum.algorithm` and `pepperx.s3.checksum.outcome`,
`pepperx.s3.part_number`, and `pepperx.s3.error_code` (the S3 error code the operation ended with). A `304` leaves the
span status unset; a `412` sets it to error.

An `nfs <OPERATION>` or `smb <OPERATION>` span sits inside the protocol library's span for the request. It holds a span for each
step: `namespace.create`, `namespace.link`, `namespace.remove`, `namespace.remove_directory`, `namespace.rename`,
`namespace.set_attributes`, and `namespace.read_directory` (the namespace transaction), `files.commit` and `files.read` (the data),
and `storage.write` and `storage.read` (chunk I/O). `files.compact` is a compaction. None of them names a file, a user, or a
password, and a failure records only the type of the error. The libraries' own spans carry the client's address.

Data types add these internal spans:

| Span | When | Attributes |
|---|---|---|
| `datatype.transaction` | One Durable data-type command's PostgreSQL transaction | `db.system`, `pepperx.locks` (advisory locks taken) |
| `datatype.exec` | One Durable `MULTI`/`EXEC` or `/transaction` | same |
| `snapshot.pass` | A snapshot pass that wrote at least one snapshot (Durable) | `pepperx.snapshots_written`, `pepperx.snapshots_pending` |
| `pepperx.container_snapshot.capture` | A container snapshot capture, from start to ready | `pepperx.operation`, `pepperx.kind`, `pepperx.snapshot.objects` |
| `pepperx.container_snapshot.rollback` / `.restore` | A rollback or a restore | `pepperx.operation` |
| `pepperx.container_snapshot.clone` | A clone's copy, from start to Ready or Failed | `pepperx.operation`, `pepperx.clone.objects` |
| `memory.eviction` | An eviction pass (Memory) | `pepperx.eviction_policy`, `pepperx.growth_bytes` |
| `memory.active_expiry` | An active expiry pass that removed something (Memory) | `pepperx.expired_keys`, `pepperx.expired_fields`, `pepperx.expired_members`, `pepperx.sampled`, `pepperx.budget_exhausted` |

A Memory-mode command gets no span of its own: the protocol span (`resp <COMMAND>`, `rest POST`, and so
on) covers it, so tracing adds no work on that path.

### Logs

Every line PepperX writes through its logger (the same lines you see on the console and in the log
file) is also exported over OTLP, and from the collector to Loki. PepperX logs through SyslogLogging's
`LoggingModule`, not `Microsoft.Extensions.Logging`; when `Telemetry.Logs` is on, the telemetry
module forwards each line the logger emits into the OpenTelemetry logs pipeline. Query logs in Grafana
with `{service_name="PepperX"}`.

- **Level.** `Logging.MinimumSeverity` (default `Info`) governs every destination, including OTLP. A
  line below it is not written anywhere and is not exported.
- **Severity.** `Debug` → DEBUG (5), `Info` → INFO (9), `Warn` → WARN (13), `Error` → ERROR (17),
  `Alert` / `Critical` / `Emergency` → FATAL (21). The original name is kept in the
  `pepperx.log.severity` attribute, because those three share one OTLP level.
- **Trace correlation.** A line written while a span is active carries that span's `trace_id` and
  `span_id`, so in Grafana you can pivot from a trace to its logs and back.
- **Attributes.** `pepperx.log.component` holds the `[Component]` prefix of the line (for example
  `TelemetryModule`). Resource attributes match the other pillars: `service.name=PepperX` and
  `service.instance.id=<node id>`.
- **Rate-limited warnings.** Some conditions can repeat many times a second, so they are logged at
  most once per interval with totals since the last line: eviction pressure and writes refused for
  memory (Memory mode, at most once a minute each), and snapshot lag above 60 seconds (Durable mode, at
  most once a minute). A change of the memory limit or eviction policy is logged at Info with the old
  and new values. These lines never name keys or values; keys appear only in `Debug` lines, and values
  never appear in any log line. Shard files with no database row are logged at Warn by the `unreferenced-files` schedule's
  unreferenced-file pass, which runs hourly.
- **Delivery.** Records are batched and sent about once a second, and flushed on shutdown. Lines written
  before the telemetry module starts (the startup banner and settings load) are not exported. The
  pipeline's own diagnostics (`[Radiant] ...`) are written locally but not exported, so a failing exporter
  cannot feed records back into itself.

---

## Connecting to your own observability stack

You do not need the bundled stack. The controller speaks OTLP; point it anywhere.

### Push to an existing OpenTelemetry Collector

```bash
PEPPERX_TELEMETRY_ENABLED=true \
PEPPERX_TELEMETRY_OTLP_ENDPOINT=http://your-collector.internal:4317 \
PEPPERX_TELEMETRY_OTLP_PROTOCOL=grpc
```

or OTLP/HTTP:

```bash
PEPPERX_TELEMETRY_OTLP_ENDPOINT=http://your-collector.internal:4318
PEPPERX_TELEMETRY_OTLP_PROTOCOL=http
```

> **Known issue (0.1.4 to 0.3.0): use gRPC.** In `http` mode the exporter posts every signal to the endpoint URL
> exactly as given, without appending `/v1/metrics`, `/v1/traces`, or `/v1/logs`. A collector answers
> `404` on `/`, so nothing arrives. The endpoint is shared by all three signals, so no single URL works
> for all of them. Use `grpc` (port 4317) until this is fixed in the Radiant telemetry SDK.

Most vendors (Grafana Cloud, Honeycomb, Datadog, New Relic, Dynatrace, Jaeger, …) accept OTLP directly
or via the collector. Route the collector's exporters to your backends of choice; the PepperX side does
not change.

### Let Prometheus scrape the controller directly (no collector)

Set `Telemetry.PrometheusEnabled: true` (and a free `PrometheusPort`, default `9464`). The controller then
serves an in-process `/metrics` endpoint; add a scrape job:

```yaml
scrape_configs:
  - job_name: pepperx
    static_configs:
      - targets: ["node1:9464", "node2:9464"]
```

Traces and logs still require an OTLP endpoint (or disable those pillars). One controller per host may bind a
given scrape port.

### Customize the bundled collector

`docker/otel-collector/config.yaml` is the fan-out point. Add exporters (e.g. `otlphttp` to a vendor,
`prometheusremotewrite` to remote Prometheus) and wire them into the `metrics` / `traces` / `logs`
pipelines. The other config files: `docker/prometheus/prometheus.yaml`, `docker/tempo/tempo.yaml`,
`docker/loki/loki.yaml`, and Grafana provisioning under `docker/grafana/provisioning/`.

### Controllers and storage nodes

Every signal carries two resource attributes that say which process sent it:

| Attribute | Values |
|---|---|
| `pepperx.node.role` | `Controller` (`pepperx-server`) or `StorageNode` (`pepperx-storage`) |
| `pepperx.node.id` | The ID of the controller or storage node (`GET /v1.0/admin/cluster` lists them) |

They are the labels `pepperx_node_role` and `pepperx_node_id` in Prometheus, and the bundled Loki indexes
`pepperx_node_role`, so `{pepperx_node_role="StorageNode"}` shows the logs of every storage node. `service.name` is
`PepperX` for controllers and `PepperX.StorageNode` for storage nodes.

A controller sends the W3C `traceparent` header with every request to a storage node. One trace therefore covers a write
from the client's request through `storage.write` to the request span on each storage node: open a slow write in Tempo to
see which storage node it waited for.

### Additional resource attributes

Radiant stamps `service.name` and `service.instance.id`. To add `deployment.environment`, `service.
version`, region, etc., set the standard OpenTelemetry env var, which the collector and backends honor:

```bash
OTEL_RESOURCE_ATTRIBUTES=deployment.environment=prod,service.version=0.3.0,cloud.region=us-east-1
```

---

## Built-in analytics and telemetry

PepperX 0.2.0 also keeps its own analytics: per-minute rollups of every request on every protocol,
stored in four tiers and shown on the dashboard's Analytics page (see [ANALYTICS.md](ANALYTICS.md)).
Analytics and this telemetry pipeline do different jobs.

- **Telemetry** (this document) is fleet tooling: cumulative instruments scraped every few seconds,
  retention under Prometheus's control, alerting, and correlation with traces and logs.
- **Analytics** needs no collector, Prometheus, or Grafana, splits latency into time to first byte and
  total, and has per-container and per-key views. Those views stay in analytics: Prometheus gains no
  per-container or per-key labels, and no Grafana dashboard reads analytics data.

**Counts agree.** Analytics counts the requests that `pepperx_http_server_requests`,
`pepperx_s3_requests`, `pepperx_resp_commands`, `pepperx_ws_operations`, and
`pepperx_mcp_tool_calls` count, with the same success and error split, except for requests to paths
in `Analytics.ExcludePaths` (by default the analytics routes themselves) and `OPTIONS` requests. For S3 the match
is `pepperx_s3_requests`, not `pepperx_s3_operations`: both analytics and `pepperx_s3_requests` include requests
refused before an operation ran, which `pepperx_s3_operations` never sees. Analytics counts a `304` as a success,
where `pepperx_s3_requests` gives it the class `not_modified`.

**Durations differ by definition.** The duration histograms here measure processing time; analytics
measures from the start of the request to the first byte and to the end:

| Protocol | Telemetry duration | Analytics time to first byte | Analytics total |
|---|---|---|---|
| REST | `pepperx_http_server_request_duration`: routing to the end of the handler | Until the status line and headers are on the socket | Until the send returned |
| S3 | `pepperx_s3_operation_duration`: the operation callback; a GET's body send is not timed | Until headers are on the socket | Including the body send |
| RESP | `pepperx_resp_command_duration`: command execution | Including queue wait, until the reply is buffered | Until the flush that carried the reply |
| WebSockets | `pepperx_ws_operation_duration`: dispatch | Including serialization | Including the send |
| MCP | `pepperx_mcp_tool_duration`: the tool handler | Handler completion | Until the response was sent, when it can be matched |

A telemetry duration is at most the analytics time to first byte for the same request. A large gap
between the two points at queueing, serialization, or a slow send.

**REST response sizes are now recorded.** `pepperx_http_server_response_body_size` was empty before
0.2.0 because the response length was not available to the instrument; it is now recorded from the
length of the response sent.

### Analytics recorder

Instruments about the analytics recorder itself, on the `PepperX` meter. Recording adds no
per-request instrument, so the request path does not pay twice.

| Metric | Type | Notes |
|---|---|---|
| `pepperx_analytics_series` | gauge | Active series in the recorder |
| `pepperx_analytics_recorder_bytes` | gauge (bytes) | Memory held by the recorder's accumulators |
| `pepperx_analytics_stored_bytes` | gauge (bytes) | Bytes of stored rollups (in Memory mode, against `Analytics.MemoryMaxBytes`) |
| `pepperx_analytics_flushes` | counter | Flushes, by outcome |
| `pepperx_analytics_flush_duration` | histogram (s) | Flush time, with the standard latency bucket advice |
| `pepperx_analytics_overflow` | counter | Records sent to `(other)` because `Analytics.MaxSeries` or `Analytics.MaxContainers` was reached, by kind (`series`, `container`) |

`PepperX - Overview` has an **Analytics recorder** row for these. A rising overflow count means the
series limits are too low for the workload; see [ANALYTICS.md](ANALYTICS.md#troubleshooting).

---

## Grafana dashboards

Dashboards are provisioned automatically. PepperX's own are in the `PepperX` folder (no subfolders;
dashboards are separated by domain through their titles). Switchboard's are in four folders,
`Switchboard` (start with its overview), `Switchboard HTTP`, `Switchboard TCP`, and
`Switchboard Shared`, copied from the Switchboard repository for the version in `compose.yaml`:

| Dashboard | Covers |
|---|---|
| `PepperX - Overview` | Cross-protocol request/error/latency, connections, storage, throughput |
| `PepperX - HTTP` | REST: rate by method/route, 4xx/5xx, p50/p95/p99, body sizes |
| `PepperX - S3` | S3 operations, errors, latency; a Versioning row (versioning and lifecycle operation rates, errors, and latency, and the versioning counters); an Integrity and Conditional Requests row (conditional failure rate and outcomes, checksum algorithms in use, integrity failures, bytes streamed by `GetObject`, refused headers by family, requests by status class and by authentication) |
| `PepperX - RESP` | Redis commands, connections, latency |
| `PepperX - WebSockets` | Operations, messages, connections |
| `PepperX - MCP` | Tool calls by tool & transport, latency |
| `PepperX - Cluster` | Is the data safe: storage nodes by state, extents without redundancy or unavailable, repair backlog and speed, jobs, capacity by zone, files that no row names |
| `PepperX - Storage` | Capacity, extent I/O rate & latency, throughput; a Distributed writes and reads row (where a write spends its time, degraded and refused writes, failovers, decoding) |
| `PepperX - Storage Nodes` | Which storage node is slow: flush and request p99, errors, throughput, scrubbing, and the fill, shards, and errors of each volume |
| `PepperX - Files` | NFS and SMB: which operations are slow, whether compaction rewrites dominate, the write-back buffer, locks, opens, and recovery |
| `PepperX - Services` | Object/container/multipart/search ops, cache hit ratio |
| `PepperX - Workflows` | Janitor, heartbeat, rehydration, request-history, expiry sweeper, change notifications |
| `PepperX - Data Types` | Both modes: operations by family and command, error ratio, latency by command, keys by value type, transactions, pub/sub, blocked clients, snapshot lag and writes, backups |
| `PepperX - Memory` | Memory mode: used memory against the limit, RSS, keys by type and container, evictions, OOM rejections, keyspace hit ratio, expirations |
| `PepperX - Database` | Npgsql connection/command metrics + DB spans (Tempo) |
| `PepperX - Runtime` | GC, heap, threads, allocations, exceptions, uptime |
| `PepperX - Logs` | Live log stream and volume (Loki) |

Two existing dashboards gained a row in 0.2.0:

- **`PepperX - Overview`, Mode row:** controllers by mode, memory used as a percentage of the limit on
  Memory controllers, the largest snapshot lag on Durable controllers, and links to the two dashboards above.
- **`PepperX - Storage`, Backups row:** backup count, retained bytes, unreferenced bytes, and the
  backup operation rate.

Container snapshots added a **Snapshots and clones** row to `PepperX - Storage` in 0.6.0: snapshot count and exclusive
bytes, capture p95 and fence stall p95 against the limit, operations by kind and outcome, and clone copies running
with their progress and the age of the oldest.

Object versioning added a **Versioning** row to `PepperX - Overview` (the rate of each `pepperx_versioning_*`
counter) and to `PepperX - S3`.

`PepperX - Data Types` has four rows: **Operations**, **Transactions, Pub/Sub, and Blocking**,
**Snapshots (Durable)** (the structured-value snapshot writer), and **Backups**. Its snapshot and backup panels stay empty on a Memory controller,
and `PepperX - Memory` stays empty on a Durable controller; that is expected. Eviction and active-expiry
passes appear as spans in Tempo rather than as panels.

A dashboard variable `instance` filters by `service_instance_id` (controller). To add your own, drop JSON into
`docker/grafana/dashboards/pepperx/`; it is picked up within 30s.

The PepperX.Warden stack (`docker/compose.warden.yaml`, `telemetry` profile) adds a `PepperX Warden` folder with
six dashboards (Overview, Authentication, Authorization, Protocols, Backend, and High availability), from
`docker/grafana/dashboards/warden/`. Warden publishes its metrics and spans under `PepperX.Warden`; see
[WARDEN.md](WARDEN.md). `PepperX.Warden - Protocols` has an **S3 outcomes** row for the `warden_s3_*` counters
(conditional outcomes, checksums, refused headers, status classes and authentication, and the chunk signatures
Warden verified, failures in red), and an **NFS and SMB** row: the slowest and most frequent operations, the time of each
stage, and failed operations.

The Switchboard TCP dashboards take listeners, endpoints, and origins from the metrics, so NFS and SMB listeners appear there
once Switchboard has them.

---

## Alerts

Grafana provisions these rules from `pepperx-storage.yaml`, `pepperx-snapshots.yaml`, and `pepperx-files.yaml` in
`docker/grafana/provisioning/alerting/`. They appear in Grafana
under **Alerting**. To be notified, add a contact point and a notification policy there; every rule has the labels
`service=pepperx` and `severity`.

| Alert | Fires when | Severity | What to do |
|---|---|---|---|
| Storage node down | A storage node has not answered for 1 minute | critical | Bring it back. After `Storage.Distributed.RepairDelaySeconds` its shards are rebuilt elsewhere |
| Data without redundancy | Extents that cannot lose another shard, for 2 minutes | critical | Nothing else may fail now: postpone restarts until repair is done |
| Data unavailable | Extents that cannot be read, for 1 minute | critical | Bring storage nodes back |
| Repair falls behind | The backlog is larger than 30 minutes ago, for 30 minutes | warning | Raise `Storage.Distributed.RepairBytesPerSecond`, or add storage nodes |
| Repair cannot go on | Repair is paused or blocked for 10 minutes | warning | `GET /v1.0/admin/storage/health` says why |
| Volume nearly full | A volume is over 85% full for 5 minutes | warning | Add storage nodes or volumes, then plan a rebalance |
| Volume takes no writes | A volume is read-only or failed for 1 minute | critical | Replace the disk, and retire the volume |
| Slow disk | Flush p99 over 100 ms for 10 minutes | warning | `PepperX - Storage Nodes` shows which |
| Damage not repaired | Damaged shards remain for 1 hour | warning | `GET /v1.0/admin/storage/health` |
| Scheduled snapshot failed | A scheduled capture or schedule run failed in the last hour | warning | `GET /v1.0/containers/{c}/snapshot-schedules/{name}` shows `LastError`; the node log has the reason |
| Snapshot fence stall over the limit | A capture's fence was not taken within `Snapshots.MaxCaptureStallMs` in the last 15 minutes | warning | Captures retry up to `Snapshots.CaptureAttempts` times; a container under heavy writes may need a higher limit or a quieter time for its schedule |
| Clone stuck | A clone copy has run for more than 1 hour | warning | `GET /v1.0/containers/{c}/clone` shows its progress; a copy whose node stopped is marked `Failed` after `Snapshots.StaleJobSeconds` |
| Clone, rollback, or restore failed | One failed, in whole or for some keys, in the last 15 minutes | warning | The result's `Warnings` name the keys; for a clone, `GET .../clone` shows `Error` |
| Lock table keeps growing | More than 10,000 opens, locks, and caching grants, up by more than a fifth within 30 minutes, for 5 minutes | warning | Clients may leave locks behind. `PepperX - Files` shows the protocol; restart clients that are gone |
| Write-back buffer nearly full | A controller's buffer is over 80% full for 2 minutes | warning | Storage does not keep up. Look at `PepperX - Storage` first; raise `Files.WriteBackMaxBytes` only if it has room to spare |
| NFS grace periods follow one another | NFS was in a grace period for more than 8 of the last 30 minutes | warning | Controllers restart too often. New opens and locks wait during each grace period; look at the controllers' logs |

A storage node whose protocol version a controller cannot speak counts as down, and
`GET /v1.0/admin/storage/nodes/{storageNodeId}` names both versions.

---

## Notes for a DevOps / SRE team

- **Cardinality.** Labels are deliberately low-cardinality: `pepperx_operation` is a bounded operation
  name, `http_route` is templated (container names and keys are not in labels; they appear on spans
  instead). Safe to keep at full resolution in Prometheus.
- **Sampling.** Metrics and logs are unsampled. Traces are head-sampled by `SamplingRatio` (default
  `1.0`). For high-traffic production, lower it (e.g. `0.05`) or add tail sampling in the collector.
- **Cost of "off".** When `Enabled=false` the instruments are inert no-ops; there is no measurable
  overhead and nothing is exported.
- **Graceful degradation.** If the collector is unreachable, the OTLP exporter retries in the background
  and drops on timeout; the data plane is never blocked. Telemetry is observability, not a hard
  dependency: a failure to start the pipeline is logged and swallowed.
- **Shutdown.** On stop the controller flushes exporters (bounded timeout) so the last window of data is not
  lost.
- **Scaling.** Every series carries `service_instance_id`, so multi-node clusters aggregate cleanly
  (`sum by (pepperx_operation)`) or split per controller (`... by (service_instance_id)`). The bundled stack
  scales to a handful of controllers on one collector; for larger fleets run the collector as an agent per
  host or a gateway tier and push to durable backends.
- **Retention.** Bundled defaults: Prometheus 15d, Tempo 48h, Loki 168h, all on local docker volumes.
  Raise them and move to real object storage for anything beyond evaluation.
- **Metric naming stability.** `add_metric_suffixes: false` is what keeps the names in this document
  stable (no `_total`/unit suffixes). If you re-enable suffixes in the collector, counters become
  `..._total` and dashboards/alerts must be updated to match.
- **Alerting.** Good SLO signals: HTTP 5xx ratio, p99 of `pepperx_http_server_request_duration`,
  `pepperx_storage_capacity_free_bytes`, `pepperx_janitor_runs{pepperx_status="error"}`,
  `pepperx_heartbeat_beats{pepperx_status="error"}`, and `rate(pepperx_request_history_dropped)`.
  For Memory controllers: `pepperx_memory_used_bytes / pepperx_memory_limit_bytes` above about 0.9, and any
  rise in `pepperx_memory_oom_rejections`; under an eviction policy, a sustained
  `rate(pepperx_memory_evictions)` means the working set does not fit. For Durable controllers:
  `pepperx_snapshot_lag_seconds` well above `Storage.StructuredSnapshotDelaySeconds`,
  `pepperx_snapshot_writes{pepperx_outcome="failed"}`, and any non-zero
  `pepperx_storage_unreferenced_files`.

---

## Troubleshooting

| Symptom | Check |
|---|---|
| No data in Grafana | Is `Telemetry.Enabled` (or `PEPPERX_TELEMETRY_ENABLED`) true? Does `OtlpEndpoint` resolve from *inside* the controller's network (`otel-collector:4317`, not `localhost`)? |
| Metrics but no traces/logs | `Traces` / `Logs` enabled? Collector `traces`/`logs` pipelines wired? For logs, query `{service_name="PepperX"}` in Loki. Before 0.1.4, PepperX exported no log records at all; upgrade. The collector's `otelcol_receiver_accepted_log_records` (on its `:8888/metrics`) shows whether records arrive. |
| Expected log lines missing | `Logging.MinimumSeverity` filters OTLP export as well as the console and file. Set it to `Debug` to export everything. |
| Some dashboard panels empty | Runtime/Npgsql metric names vary by library version; those panels populate once the underlying instrumentation emits. The `PepperX - *` panels use the exact names above. |
| Slow shutdown when telemetry on | Expected if the collector is unreachable: the flush waits a bounded time. Point at a live collector or disable telemetry. |
| `PepperX - Memory` or the snapshot panels are empty | Each applies to one mode. Check `pepperx_server_mode` (or the `pepperx_mode` label) to see which mode each controller runs. |
| No `pepperx_mode` label on series | The collector's Prometheus exporter needs `resource_to_telemetry_conversion` enabled (the bundled config has it). Without it, the attribute is only on `target_info`; use `pepperx_server_mode` instead. |
| Memory used reaches the limit, then writes fail with `OOM` | The policy is `noeviction` (the default), so nothing is evicted. Raise `Storage.Memory.MaxMemoryBytes`, delete or expire keys, or choose an eviction policy. `pepperx_memory_oom_rejections` counts the refused writes, and the log carries a rate-limited warning. |
| Low keyspace hit ratio with steady evictions | The working set is larger than the limit. Raise the limit, or use `allkeys-lfu` if a small set of keys gets most reads. |
| `pepperx_snapshot_lag_seconds` keeps growing | The snapshot writer cannot keep up, or a controller holding dirty values stopped (any controller picks them up). Check `pepperx_snapshot_writes{pepperx_outcome="failed"}` and the snapshot lag warnings in the log. Until lag recovers, a rebuild from the storage nodes would restore older structured values. Commands are not affected. |
| `pepperx_storage_unreferenced_files` above zero | Extents have shards in the database but belong to no object, backup, or upload. They are never deleted. `rehydrate --mode Verify` lists them, and a rehydrate adopts them. |
| `pepperx_storage_retained_bytes` keeps growing | Backups are keeping the extents of deleted or replaced objects. Delete backups you no longer need, or set `Backups.RetentionDays` or `Backups.MaxBackups`. |
| Port already in use | The stack avoids the data-plane ports; if you changed controller ports, re-check against the [ports table](#services-and-ports). Grafana is `3001`, not `3000`. |

See also: `docker/README.md` for both stacks (the Memory stack's Grafana is on `3011`),
[MEMORY_MODE.md](MEMORY_MODE.md), [BACKUPS.md](BACKUPS.md), and `pepperx.json` for the full settings
surface.
