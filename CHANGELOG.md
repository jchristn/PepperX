# Changelog

All notable changes to PepperX are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- **.NET 10 only.** The server, the test projects, the C# SDK, and the server image target `net10.0`
  alone; .NET 8 is no longer supported. The image is built on `mcr.microsoft.com/dotnet/sdk:10.0-alpine`
  and runs on `mcr.microsoft.com/dotnet/runtime:10.0-alpine`.
- **Npgsql 11.0.0** (from 10.0.4), now possible because .NET 8 is no longer targeted.

### Fixed

- **S3 `UploadPartCopy`.** Since the S3Server 8 upgrade it answered 501 `NotImplemented`, because the
  library routes copies to its own `UploadPartCopy` callback, which PepperX had not set. It is wired
  again and now also honors the `x-amz-copy-source-if-*` conditions (412 `PreconditionFailed`), rejects
  a range outside the source with 416 `InvalidRange`, and accepts only the `null` source version id.

## [0.1.4] - 2026-12-05

### Fixed

- **OTLP log export.** With `Telemetry.Logs` on, PepperX exported no log records at all, so
  `{service_name="PepperX"}` in Loki and the `PepperX - Logs` dashboard stayed empty while metrics and
  traces worked. Radiant's logs pipeline only exports records written to its own `ILoggerFactory`, and
  PepperX logs only through SyslogLogging's `LoggingModule`, which nothing connected to it. The telemetry
  module now forwards every line the logger emits into the OTLP pipeline, with `service.name`, the
  active `trace_id` / `span_id`, and mapped severity (`Debug`→DEBUG, `Info`→INFO, `Warn`→WARN,
  `Error`→ERROR, `Alert`/`Critical`/`Emergency`→FATAL, with the original name kept in
  `pepperx.log.severity`). The new `OtlpLogExport` suite checks this against an in-process OTLP/HTTP
  receiver.
- **`Logging.MinimumSeverity` is applied.** The setting was read but never given to the logger, which
  therefore wrote `Debug` lines regardless. It now filters the console, the log file, syslog, and OTLP
  export. An unrecognized value falls back to `Info` with a warning. With the default (`Info`), `Debug`
  lines no longer appear.
- **`PepperX - Logs` dashboard.** "Log Volume by Level" failed with a Loki `JSONParserErr` because it ran
  `| json` over plain-text log lines, and the `Level` variable was not used by either panel. Both panels
  now filter on the record's `severity_text` by the selected levels, and volume is grouped by
  `detected_level`.

### Changed

- Dependencies: Caching 5.1.5, Npgsql 10.0.4 (11.x drops .NET 8), PrettyId 2.0.3, SyslogLogging 2.4.2,
  Radiant 0.1.4, RedisRespServer 0.2.2, S3Server 8.1.2, Voltaic 2.4.1, Watson 8.0.0.
- Tests: Touchstone 1.1 (the xUnit runner moves to `Touchstone.Xunit2Adapter`), AWSSDK.S3 4.1.4,
  StackExchange.Redis 3.5.0, Microsoft.NET.Test.Sdk 18.12.0, NUnit3TestAdapter 6.4.0,
  xunit.runner.visualstudio 4.0.2, coverlet.collector 10.1.1. The console runner now takes Touchstone's
  standard options (`--suite`, `--test`, `--tag`, `--results`, `--html`, `--help`, ...).

### Known issues

- With `OtlpProtocol` set to `http`, the OTLP exporter posts to the endpoint URL as given, without the
  `/v1/{signal}` path, and the collector answers `404`. Use `grpc`. See [TELEMETRY.md](TELEMETRY.md).

## [0.1.3] - 2026-12-05

### Added

- **Object expiry (TTL).** Any object may carry an absolute UTC expiry, set on write and changed or
  cleared afterwards on every protocol:
  - REST: `x-pepperx-ttl-seconds`, `x-pepperx-expires-utc`, or `x-pepperx-no-expiry` on a raw write (and
    on multipart initiate), `TtlSeconds` / `ExpiresUtc` / `NoExpiry` in the JSON envelope, and the new
    `PUT /v1.0/containers/{container}/object/expiry` with `Always`, `IfNoExpiry`, `IfHasExpiry`,
    `IfGreater`, and `IfLess` conditions. `GET` and `HEAD` return `x-pepperx-expires-utc`, and
    metadata, write, enumeration, and search results carry `ExpiresUtc`.
  - RESP: Redis semantics for `SET` (`EX`, `PX`, `EXAT`, `PXAT`, `KEEPTTL`, `NX`, `XX`, `GET`), `SETEX`,
    `PSETEX`, `GETEX`, `EXPIRE`, `PEXPIRE`, `EXPIREAT`, `PEXPIREAT` (with `NX`/`XX`/`GT`/`LT`), `TTL`,
    `PTTL`, `EXPIRETIME`, `PEXPIRETIME`, and `PERSIST`. `INCR`-family commands keep the TTL; `GETSET`
    and `MSET` clear it, as in Redis. Verified against a real Redis 7.4 by a differential test suite.
  - S3: the `x-amz-meta-pepperx-ttl-seconds`, `x-amz-meta-pepperx-expires-utc`, and
    `x-amz-meta-pepperx-no-expiry` user metadata on `PutObject` and `CreateMultipartUpload`; `GetObject`
    and `HeadObject` return `x-amz-meta-pepperx-expires-utc`. No lifecycle rules are emulated.
  - WebSockets: expiry fields on `ObjectWrite` and the new `ObjectUpdateExpiry` operation.
  - MCP: `ttlSeconds` / `expiresUtc` / `noExpiry` on `pepperx_object_write`, and the new
    `pepperx_object_set_expiry` tool.

  Expired objects are invisible to every operation immediately, before cleanup. A background sweeper
  (`Expiry` settings) deletes them in batches; it claims rows with `FOR UPDATE SKIP LOCKED`, so any
  number of nodes can sweep at once. Rehydration never restores an expired object.
- **Per-container default TTL.** `DefaultTtlSeconds` on container create and on the new
  `PUT /v1.0/containers/{container}/default-ttl` (MCP: `pepperx_container_set_default_ttl`). It applies to
  later writes that give no expiry of their own.
- **WebSocket change notifications.** The new `Subscribe` and `Unsubscribe` operations push `Written`,
  `MetadataUpdated`, `Deleted`, `ExpiryChanged`, and `Expired` events for objects, filtered by container,
  key prefix, and event type. Events fan out across the cluster through PostgreSQL `LISTEN`/`NOTIFY`.
  Delivery is at most once; each subscription has a bounded queue, and a slow consumer receives an
  `Overflow` message with the number of events it missed (`Notifications` settings).
- **Telemetry:** `pepperx_expiry_*` (expired-on-read, swept, sweep duration and runs, changes) and
  `pepperx_events_*` (published, delivered, dropped, subscriptions) metrics, with panels on the
  `PepperX - Workflows` Grafana dashboard.
- **Dashboard:** an Expires column in object lists and search, an expiry editor on the object detail,
  an expiry choice on upload, and the default TTL on container create and edit.
- **SDKs (C#, Python, JavaScript):** expiry options on writes, `UpdateExpiry` and
  `SetContainerDefaultTtl` calls, `ExpiresUtc` on object models, and WebSocket subscribe/unsubscribe
  with notification and overflow callbacks.
- **Deployment shapes.** `docker/compose.yaml` reads every published port, the image version, the
  project name, and the OTLP endpoint from `docker/.env`, and splits the stack into profiles: the second
  node is in `cluster` and the observability services in `telemetry`. With both profiles (the default in
  `.env`) the stack is unchanged; with neither, it is a single node plus PostgreSQL and the dashboard,
  which can send telemetry to an existing collector and run beside another stack without port clashes.
  See `docker/README.md`.
- **Tests:** suites for expiry on every protocol, expired-but-unswept objects, the sweeper on two nodes,
  migration of existing data, rehydration, RESP parity against real Redis, and notifications (254 cases,
  run by the console, xUnit, and NUnit runners). The console runner accepts `--suite <id>`.

### Changed

- **Schema migration 6** (applied automatically on startup) adds a nullable `expires_utc` column and a
  partial index to `extents`, `default_ttl_seconds` to `containers`, and object-expiry columns to
  `multipart_uploads`. Existing objects get no expiry. Earlier versions do not understand an object's
  expiry, so do not run 0.1.2 or earlier nodes against a database after a 0.1.3 node has migrated it.
- **Extent header.** Extents written with an expiry record it in a new, optional header field, and an
  expiry changed later is recorded in a `{extentId}.expiry` file beside the extent, so rehydration
  restores it. Readers that predate 0.1.3 ignore both; extents written earlier read unchanged.
- WebSocket response envelopes now include `"Type": "Response"`, so clients can tell replies from
  pushed notifications. The field is additive.
- CORS responses allow the expiry request headers and expose the `x-pepperx-*` response headers to
  browser code.
- RESP `COMMAND COUNT` reports 46.

### Fixed

- A container whose objects have all expired can be deleted without `force`.

## [0.1.1] - 2026-10-03

### Added

- **Protocol-library telemetry.** The OpenTelemetry pipeline now also subscribes to the meters and
  activity sources that S3Server 8.1, RedisRespServer 0.2, and Voltaic 2.2 ship (`S3Server`,
  `RedisRespServer`, `Voltaic`). Their metrics (S3 pipeline stages and signature validation, RESP
  dispatch, MCP tool-call stages and schema validation) reach Prometheus, and their spans nest under
  PepperX's protocol spans in Tempo. A new `LibraryTelemetry` test suite fails if a library renames them.
- **`build-all.sh`, `build-server.sh`, `build-dashboard.sh`**, the macOS/Linux counterparts of the
  `.bat` image build scripts.
- **S3 multipart upload.** The S3 surface now implements `CreateMultipartUpload`, `UploadPart`,
  `UploadPartCopy`, `CompleteMultipartUpload`, `AbortMultipartUpload`, `ListParts`, and
  `ListMultipartUploads`. Parts stage on shared storage and are assembled into a single immutable object
  on completion, so a multipart-assembled object is indistinguishable from one written in a single
  `PutObject`. The AWS CLI and SDKs use multipart automatically for large objects. Parts and their
  metadata are shared cluster-wide, so an upload may be started on one node and completed on another.
  Non-final parts must be at least 5 MiB; uncompleted uploads expire after the container's
  `MultipartUploadExpiryDays` when set, otherwise the system-wide `S3.MultipartUploadExpiryDays`
  (default 7), and are reclaimed by the janitor. `ListParts` and `ListMultipartUploads` are paginated.
- **Content MD5 on every object.** Objects now record an MD5 alongside the existing SHA-256, computed in
  the same streamed write pass. Exposed over REST as the `Md5` field on object write/metadata responses
  and the `x-pepperx-md5` response header.
- **Full multipart upload over the REST API.** The complete lifecycle is now available natively over
  REST, not just S3: `POST /v1.0/containers/{container}/multipart-uploads?key=` (initiate),
  `PUT …/multipart-uploads/{uploadId}/parts/{partNumber}` (upload a part, or copy one from an existing
  object via `x-pepperx-copy-source`), `GET …/multipart-uploads/{uploadId}/parts` (list parts, paginated),
  `POST …/multipart-uploads/{uploadId}/complete` (assemble), plus `GET …/multipart-uploads` (list
  in-progress) and `DELETE …/multipart-uploads/{uploadId}` (abort). Individual parts can be inspected and
  managed: `GET …/parts/{partNumber}` returns a part's metadata (size, MD5/ETag, SHA-256, timestamp) and
  `DELETE …/parts/{partNumber}` discards a single staged part; the parts list now includes each part's
  SHA-256 alongside its MD5. In-progress uploads — and, per upload, their parts — are surfaced and
  manageable in the dashboard (a dedicated Uploads page and an upload-detail parts modal).
- **Per-container multipart-upload expiry.** A container may override the system-wide
  `S3.MultipartUploadExpiryDays` with its own `MultipartUploadExpiryDays` (`1`–`365`, `null` inherits the
  default). The value can be set on create (alongside `Cache` and `RespDatabaseIndex`) or changed later
  via the new `PUT /v1.0/containers/{container}/multipart-expiry` endpoint (body `{"Days": <int|null>}`,
  `null` clears the override); it is returned as `MultipartUploadExpiryDays` on every `ContainerResponse`.
  At initiate time the server stamps each upload's `ExpiresUtc` from the container's value when set,
  and the janitor still purges by that stamped `ExpiresUtc`.
- **S3 ranged / large-object downloads.** `GetObject` now honors `Range` requests, returning `206 Partial
  Content` with a `Content-Range: bytes start-end/total` header (via S3Server 7.3.1's `S3Object.TotalSize`).
  Ranged/multipart downloads over `aws s3 cp`, the AWS SDKs, and `mc cp` now round-trip large objects
  byte-for-byte in both directions.

### Changed

- **Dependencies updated (October 2026):** S3Server 7.3.2 -> 8.1.0, Voltaic 2.0.0 -> 2.2.1,
  RedisRespServer 0.1.1 -> 0.2.0, Caching 5.0.1 -> 5.1.2, SyslogLogging 2.2.2 -> 2.3.1, Watson
  7.2.0 -> 7.2.2; tests: AWSSDK.S3 4.0.104.1, NUnit 5.0.0, coverlet.collector 10.1.0, and Touchstone
  0.2.0. Voltaic 2.1+ follows the MCP specification more strictly: stateless `2026-07-28` requests
  must carry the revision and `clientCapabilities` in `params._meta`, a stateless `ping` is
  method-not-found (the revision removed it), and stateless results carry `serverInfo` in `_meta`.
- **Dependencies updated to the latest stable releases**, including Voltaic 2.0.0 (from 0.6.0), Watson
  7.2.0, SerializationHelper 2.1.0, SyslogLogging 2.2.2, AWSSDK.S3, StackExchange.Redis 3.3.1, and the
  test SDK and adapters. Voltaic makes MCP work for clients on the stateless `2026-07-28` revision,
  such as Claude Code 2.1.x. Results under that revision carry `resultType` and cache hints, and
  `initialize` never negotiates a stateless revision.
- **MCP `tools/list` carries only the 16 PepperX tools.** Voltaic's `ping`, `echo`, `getTime`, and
  `getSessions`/`getClients` demo tools are gone. `getSessions` returned every client's
  `Mcp-Session-Id`, enough to read or end another client's session.
- **MCP `ping` returns `{}`** as the specification requires, instead of the demo tool's `"pong"`.
- **MCP tools are reachable only through `tools/call`.** Sending a tool name as a bare JSON-RPC method
  returns `-32601`; it used to run the tool and skip argument validation.
- **MCP tool arguments the schema does not declare are rejected** before the tool runs, with a tool
  error (`isError: true`) naming the argument (`... has unexpected property '<name>'`), so the model
  can correct the call. Misspelled or unsupported arguments used to be dropped
  silently. Tag values must be strings.
- **`pepperx_container_list` and `pepperx_container_enumerate` publish their own schema** (`prefix`,
  `maxResults`, `continuationToken`). They used to advertise `container`, `labelsFilter`, and
  `tagsFilter` and then ignore them. An agent looking for labelled objects passed those filters and
  received an unfiltered container list.
- **MCP servers report the PepperX version** in `serverInfo` instead of Voltaic's default `1.0.0`.

- **S3 ETag is now MD5-based and consistent across operations.** `GetObject`, `HeadObject`, and
  `ListObjects` all report the same ETag for a given object: a plain MD5 hex for a single-`PutObject`
  object, and the standard `hex(MD5(concat of part MD5s))-N` multipart form for a completed multipart
  object. Previously `GetObject` returned an MD5 while `HeadObject`/`ListObjects` returned the SHA-256 —
  a client reading the SHA-256 out of the S3 ETag field will now see MD5.

### Fixed

- **`RecordsRemaining` on continuation-token pages.** Paged container and object enumeration computed
  the remaining count as the total minus the current page, ignoring pages already consumed. Five records
  paged by two reported 3, 3, 4 instead of 3, 1, 0. When the last page was exactly full, `EndOfResults`
  was false and a token was issued for an empty extra page. This affected REST, WebSockets, and MCP.
- **MCP enumeration can page.** The enumerate, list, and search tools accept `continuationToken`.
  Previously an MCP client could only ever see the first page.

- **Force-deleting a container with in-progress multipart uploads.** Container deletion now purges any
  in-progress multipart uploads (rows and staged parts) before removing the container. Previously the
  `multipart_uploads` → `containers` foreign key caused the delete to fail with a 500.

## [0.1.0] - 2026-07-23

First alpha. Everything below works and is tested, but interfaces and the on-disk extent
format may still change before 1.0.

### Storage

- Containers holding immutable **extents**. An object is a key, a binary payload, and metadata in
  three forms: labels (flat list), tags (key-value), and a freeform JSON object.
- **PXE1 self-describing extent format.** Each file carries its own key, labels, tags, metadata
  object, and SHA-256 checksum in a header ahead of the payload, so raw storage is sufficient to
  reconstruct the metadata database.
- **Atomic replace.** Writing an existing key creates a new extent and repoints the key; last writer
  wins and in-flight readers finish safely against the old extent.
- **Dual persistence** — PostgreSQL indexes metadata for search; extent files are the system of
  record. `POST /v1.0/admin/rehydrate` verifies, repairs, or fully rebuilds the database from storage.
- **Per-container caching.** An optional in-memory read/write-through cache per container (FIFO or
  LRU, bounded by object count and memory, with a per-object admission ceiling), enabled by default
  on new containers. Reads are served from memory on a hit and validated against the active extent so
  the cache stays coherent across nodes; writes are write-through and deletes evict first. Configured
  per container via `PUT /v1.0/containers/{container}/cache`, the dashboard, or the create request;
  settings persist in the metadata database via a startup migration.

### Protocols

- **REST** (8000) — the complete surface, with a generated OpenAPI document and Swagger UI.
- **S3** (8001) — buckets, objects, and tags. Compatible with the AWS CLI and SDKs, including the
  AWS streaming-signature upload format.
- **WebSockets** (8002) — REST-equivalent operations over one connection, correlated by `RequestId`.
- **MCP** (8003 HTTP / 8004 TCP) — 16 tools for LLM agents, each publishing a full JSON Schema.
- **RESP** (6379) — Redis string commands over durable storage. Any Redis client works. A database
  index maps to the container `resp{n}` by default; a container may also claim a specific RESP database
  index (`PUT /v1.0/containers/{container}/resp-index`, unique across containers) so a numeric `SELECT`
  reaches an arbitrarily named container.

All five share one namespace: an object written over any protocol is readable over the others.

### Clustering

- Stateless nodes coordinating only through PostgreSQL and shared extent storage.
- Node heartbeats with liveness tracking and janitor-based reaping.
- **Cluster-wide delete coordination.** Deletes tombstone the extent, drain in-flight read leases
  across every node, and only then destroy the payload — so a read that has begun always completes.

### Operations

- React admin dashboard: containers and objects, cross-container metadata search, capacity and
  cluster health, request history with a traffic chart, and an API explorer driven by the node's own
  OpenAPI document. Available in English, Spanish, French, German, Chinese, and Japanese.
- Request history capture with time-bucketed summaries, body truncation limits, and path exclusions.
- `GET /v1.0/admin/settings` — non-secret configuration view, deliberately omitting the database
  password and S3 static keys.
- Docker images for the server and dashboard, a two-node compose stack, and factory reset scripts for
  Windows and POSIX.

### Clients

- SDKs for C#, Python (sync and async), and JavaScript/TypeScript, covering REST and WebSockets.
- Postman collection and environment.
- Cross-SDK verification: each SDK writes a canonical object and the other two read it back
  byte-for-byte.

### Testing

- Runner-agnostic [Touchstone](https://www.nuget.org/packages/Touchstone) suites executing
  identically under a console runner, xUnit, and NUnit.
- `Test.Performance` harness with eight workloads reporting throughput and latency percentiles.
- Dashboard component tests plus two Playwright sweeps: every route at three widths in both themes,
  and four locales checked for overflow and text direction.

### Notes

PepperX is **unauthenticated by design**. It is backend infrastructure meant to sit behind a service
that performs its own access control. See [Security](README.md#security) before deploying.

[Unreleased]: https://github.com/jchristn/PepperX/compare/v0.1.4...HEAD
[0.1.4]: https://github.com/jchristn/PepperX/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/jchristn/PepperX/compare/v0.1.1...v0.1.3
[0.1.1]: https://github.com/jchristn/PepperX/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/jchristn/PepperX/releases/tag/v0.1.0
