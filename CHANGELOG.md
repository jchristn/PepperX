# Changelog

All notable changes to PepperX are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Documentation: Redis differences.** `docs/MEMORY_MODE.md` compares PepperX's memory accounting with
  Redis's (why PepperX holds more keys under the same limit, and how to match key counts) and states that
  Memory mode is volatile by design; `docs/RESP_API.md` explains why `WAIT` and replication do not apply and
  lists the standalone client to use in each library instead of a cluster client.
- **PepperX.Warden (in progress, `WARDEN_PLAN.md`).** New projects `src/PepperX.Warden.Core` and
  `src/PepperX.Warden.Server` (executable `PepperX.Warden`), built on `SwitchboardApplicationProxy` 7.1.0. This
  first step (W1) loads `warden.json` (path from `PEPPERX_WARDEN_SETTINGS_FILE`) with `PEPPERX_WARDEN_*`
  environment overrides, refuses missing or all-zero token and secret keys, serves anonymous
  `GET /v1.0/api/health` and `GET /v1.0/api/ready` on the management port (9000), and drains on SIGINT or
  SIGTERM. Later steps, listed below, add the data planes and the management API. PepperX without Warden is
  unchanged.
- **PepperX.Warden database layer (W2).** Warden stores its records in SQLite (default), MySQL 8.4,
  PostgreSQL, or SQL Server 2022, with handwritten SQL per provider, versioned migrations that several replicas can
  run at once, and a `database` health check. `docker/compose.test.yaml` adds MySQL and SQL Server for the
  provider tests (`Test.Automated --provider <name>`).
- **PepperX.Warden identity (W3).** Accounts, tenants, administrators, users, credentials, sessions, roles,
  permissions, and role assignments, with tenant isolation on every method, cascading deletes, PBKDF2-SHA256
  passwords, and credential secrets encrypted with AES-256-GCM and shown once. Managed through the management API (W15).
- **PepperX.Warden authentication (W4).** Session tokens (AES-256-GCM, key rotation through
  `Auth.PreviousTokenEncryptionKeys`) issued by `POST /v1.0/token` for users, administrators, and credentials, with
  refresh, validation, details, logout, and `GET /v1.0/whoami` on the management port. Direct access keys, signed
  requests (HMAC-SHA256 with replay protection shared by every replica), and administrator API keys. One scheme per
  request, tenant hints that must agree, failed-attempt rate limits with `Retry-After`, and passwords and secret keys
  refused without TLS unless `Security.AllowSecretsWithoutTls`.
- **PepperX.Warden data plane host (W14.1).** Warden embeds Switchboard and listens on the REST (8000), S3 (8001),
  WebSocket (8002), MCP over HTTP (8003), MCP over TCP (8004), and RESP (6379) ports, with node origins expanded
  from DNS and health-checked through the node's REST port. The token routes answer on the REST port; each
  surface forwards traffic through its handler (W8 to W13). Each listener can be turned off with
  `DataPlane.<Surface>.Enabled`.
- **PepperX.Warden shared state (W14.3, W14.4).** Replicas share failed-login limits through the reserved
  `wx-system-state` container on the nodes (`SharedState.Enabled`, `SharedState.Container`), falling back to
  per-replica limits with a degraded readiness check when it is unreachable. Singleton jobs such as pruning run on
  one replica at a time through database leases.
- **PepperX.Warden authorization (W5).** Eight built-in roles (TenantAdmin, SecurityAdmin, Auditor,
  ContainerAdmin, Editor, Viewer, TenantMember, Custom) seeded with stable IDs on every start, safely from several
  replicas; built-in roles can be cloned into editable tenant roles. An evaluator applies the administrator,
  IsAdmin, and IsTenantAdmin bypasses, then tenant and resource-scoped RBAC with explicit deny winning and an owner
  ceiling on credentials. An operation scope map classifies every PepperX REST route, S3 operation, WebSocket
  operation, MCP tool, and RESP command; unknown commands are denied. Effective permissions are cached and
  invalidated through per-tenant version counters polled every second. Applied to every management and
  data-plane request.
- **PepperX.Warden accounting (W6).** An audit store and `AuditService` with an event kind for every
  authentication, session, identity, RBAC, authorization, settings, and container event, recorded with request,
  correlation, and trace IDs. Request history on all four databases, with redacted headers, URLs, and JSON bodies,
  a bounded write queue that drops (and counts) instead of blocking, hourly pruning, and data-plane bodies off by
  default (`RequestHistory.CaptureDataPlaneBodies`). The management port serves `/v1.0/api/request-history`
  (list, enumerate, summary, read, delete, bulk delete) and records its own requests. Metrics and stage spans are
  published under `PepperX.Warden` and exported over OTLP when `Telemetry` is configured.
- **PepperX.Warden container namespace (W7).** Each tenant names its own containers; Warden maps each frontend
  name to a `wx-` backend container on the nodes, so two tenants can use the same name. Records move through
  Provisioning, Active, and Deleting on all four databases, with one retry on a backend 409 and an existence check
  for an unanswered call. Each replica caches the mapping (`Namespace.CacheSeconds`, `Namespace.FallbackCacheMs`)
  and drops entries on invalidations over the shared `wx.containers` channel. A reconciler, run by one replica
  through a lease, finishes or rolls back records older than `Namespace.PendingGraceSeconds` and reports orphaned
  `wx-` containers and mappings whose backend is gone, without deleting backend data. A tenant's `SELECT n` maps to
  its own `resp<n>`, created on first use, or to the container set with `PUT /v1.0/containers/{c}/resp-index`.
  `wx-system-*` and `Namespace.ReservedNames` cannot be created or adopted; administrators can adopt an existing
  backend container and release a mapping without deleting data. Every outcome is audited.
- **PepperX.Warden REST data plane (W8).** The REST port forwards PepperX's REST API for authenticated, authorized
  callers. Every request is classified by the operation scope map (commands and transactions from their bodies),
  and an unmapped route is refused with 403. Container names are rewritten to backend names in the path, query,
  body, and copy source, and back to frontend names in replies, error text included; rows from other tenants are
  dropped. Warden answers container create, delete, list, and `resp-index` itself, and narrows search, analytics,
  and backups to the caller's permitted containers. `DataPlane.RestProtocol` sets the body and buffer limits and the
  list page cap.
- **PepperX.Warden S3 data plane (W9).** AWS Signature Version 4 in the `Authorization` header or presigned, with
  the tenant found from the access key, the credential's regions and service (`us-west-1` and `s3` by default),
  15 minutes of clock skew, and presigned lifetimes up to 7 days. Streaming uploads have their seed signature
  checked. Path-style requests only; anonymous and virtual-host requests and unsupported subresources are refused
  with S3 XML errors. Buckets are the tenant's frontend containers: `ListBuckets` is answered from the namespace,
  `CreateBucket` and `DeleteBucket` go through it, and bucket names are rewritten in paths, `x-amz-copy-source`,
  list, multipart, and error bodies, and `Location`.
- **PepperX.Warden WebSocket data plane (W11).** The upgrade is authenticated with the usual headers or an
  `access_token` query parameter (redacted) for browsers. Every message is classified and authorized, container
  names are rewritten both ways, and pushed events are confined to the containers the subscription may read. A
  connection is closed with 4401 when its credentials stop authenticating and with 4403 after
  `DataPlane.WebsocketProtocol.CloseAfterDenials` denials. Messages are capped at 64 MiB (close 1009 above it).
- **PepperX.Warden MCP over HTTP data plane (W10).** Every request is authenticated, and `MCP-Session-Id` is bound
  to its principal and tenant (404 for anyone else). Every JSON-RPC message of a body or batch is classified;
  unknown methods and tools get JSON-RPC errors. Tool calls are authorized with their container arguments
  rewritten; container create, delete, and list go through the namespace; search, analytics, and backups are
  narrowed to the caller's containers; replies and server-sent events are rewritten back. `tools/list` shows only
  the tools the caller may call, and a batch joins Warden's refusals with the node's replies.
  `DataPlane.McpProtocol` sets the body and reply limits and the session binding lifetime.
- **PepperX.Warden RESP data plane (W12).** `AUTH <token>`, `AUTH <accessKey> <secretKey>`, and `HELLO 3 AUTH` with
  the same forms; before that only `AUTH`, `HELLO`, `PING`, `QUIT`, and `RESET` are answered. Each authenticated
  client gets its own node connection. Every command is authorized (`-NOPERM` and an audit record on denial),
  `SELECT n` and `PEPPERX.SELECT` resolve through the namespace, pub/sub channels carry a per-tenant prefix both
  ways, a denial inside `MULTI` aborts with `EXECABORT`, and Warden answers server-wide commands itself for tenants
  (D16). `MOVE` and `COPY ... DB` are refused for tenants, `SWAPDB` is unmapped, and `FLUSHALL` is for system
  administrators only. A change that revokes the credentials closes the connection.
- **PepperX.Warden MCP over TCP data plane (W13).** Accepts both PepperX framings (`Content-Length` and
  newline-delimited JSON) and replies in the client's. The first request must be `warden/authenticate` with a token
  or an access and secret key pair and an optional `tenantGuid`; until then every request is `-32040`, and a
  connection that does not authenticate within 30 seconds is closed. Re-authentication and the admin API key are
  refused. Warden then dials one node connection with PROXY protocol v2 and applies the MCP over HTTP
  classification and rewriting to every message, node pings and notifications included.
- **PepperX.Warden proxy routes and rolling restarts (W14.5, W14.6).** For system administrators only,
  `GET /v1.0/proxy/nodes` and `GET /v1.0/proxy/instances` (paged, with counts from the replica that answered) and
  `POST /v1.0/proxy/nodes/{nodeId}/drain` and `/undrain`. A drain is recorded as a lease so every replica applies
  it, closes WebSockets with 1001 after `Shutdown.DrainTimeoutMs`, and is audited (`NodeDrained`,
  `NodeUndrained`). Each replica renews a heartbeat lease every 10 seconds to be listed. A `proxy` readiness check
  reports degraded while no node is in rotation. `docker/warden/rolling-restart.sh` drains, restarts, and undrains
  every node, then every Warden replica, one at a time; it refuses to drain the last one in rotation without
  `--force`, and takes `--dry-run` and `WAIT_TCP=1`. There is no `.bat` twin.
- **PepperX.Warden management API (W15).** The management port serves accounts, administrators, tenants, users,
  credentials (secret shown once, rotation), sessions, roles (built-in, clone), permissions, assignments, credential
  scopes, audit, request history, the container registry and reconcile findings, settings, and restart, with
  OpenAPI at `/openapi.json` and CORS preflights from `Management.CorsOrigins`. Every route is authorized through
  the evaluator and the scope map, and every identity and RBAC write invalidates cached permissions. At first run
  Warden creates a protected default account, tenant, and administrator, writing a generated password to
  `bootstrap.passwordFile` and never to the log. Deleting a tenant that still has containers is
  `409 TenantHasContainers`. `DELETE /v1.0/tenants/{tenantGuid}/nuke` (system administrators; `confirm` must equal
  the tenant ID) deletes the tenant, its backend containers, and everything it owns, leaving one `tenantNuked`
  system audit record. When a backend container cannot be deleted it answers `503 TenantNukeIncomplete` and can be
  run again: it is resumable, not idempotent, so a repeat after success is 404.
  `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/nuke` does the same for one user. Only a system administrator
  may set `IsAdmin` or change a user that has it; a tenant administrator may set `IsTenantAdmin` in its own tenant;
  nobody may delete or nuke themselves.
- **PepperX.Warden dashboard (W16).** `dashboard/warden`, a React app started from a copy of `dashboard/`. Sign-in
  with email and password or an access key; a sidebar that hides what the role cannot open; a tenant switcher; Home,
  request history, an API Explorer driven by `/openapi.json`, Server, Settings, every administration page (with the
  tenant and user nuke dialogs and the admin flag rules), Proxy (node drain and resume, replicas), and PepperX's
  container, object, upload, search, and query views through Warden's REST data plane. A setup wizard and a
  replayable tour. Strings in six locales, two pseudo-locales, and `npm run i18n:check`. Image
  `pepperx-warden-dashboard` (nginx, `/health`, `config.json` written from `WARDEN_MANAGEMENT_URL` and
  `WARDEN_DATA_URL`). Backups, Analytics, Capacity, Clients, and node settings are not wired yet.
- **PepperX.Warden Docker stack and observability (W17).** `docker/compose.warden.yaml`: an edge Switchboard (the
  only published service), `WARDEN_REPLICAS` Warden replicas, `WARDEN_NODES` PepperX nodes, PostgreSQL with the
  `pepperx`, `warden`, and `edge` databases, the edge dashboard, the Warden dashboard, and the telemetry profile,
  with healthchecks on every HTTP service. `reset.sh` and `reset.bat --warden` (with `--empty`), `update.sh` and
  `update.bat --warden`, and `build-warden` and `build-warden-dashboard` scripts. Six Grafana dashboards in the
  PepperX.Warden folder: Overview, Authentication, Authorization, Protocols, Backend, and High availability. Seed
  data (W17.6) and `smoke.py --warden` (W17.8) are not built yet.
- **SDK support for PepperX.Warden (W18).** The C#, JavaScript, and Python SDKs take an optional authentication
  setting: a fixed bearer or `x-token`, a managed session (email and password or credential exchange, refreshed
  before expiry), direct access keys, or signed requests matching Warden's signer (shared vectors in
  `sdk/fixtures/auth/signing-vectors.json`). The WebSocket clients send the same headers or `access_token`. Each SDK
  adds a `WardenManagementClient` (Python also `AsyncWardenManagementClient`) over every management route, with
  list, enumerate, and all-pages helpers, `WardenException` or `WardenError` carrying the server's code and request
  ID, a new `Forbidden` error type, and a live suite against a self-started node and Warden.
- **PepperX.Warden documentation and Postman (W20).** `docs/WARDEN.md` and `docs/WARDEN_REST_API.md` (every
  management route, with captured examples); "Through Warden" sections in `REST_API.md`, `S3_API.md`,
  `WEBSOCKETS_API.md`, `MCP_API.md`, and `RESP_API.md`; Warden in `HIGH_AVAILABILITY.md`, `OPERATIONS.md`,
  `README.md`, `DOCKERHUB_README.md`, and the Docker READMEs. `postman/PepperX.Warden.postman_collection.json`
  (143 requests in 20 folders, passing in Newman 6) and its environment.
- **PepperX.Warden tests and CI (W21).** `WardenCoverage` fails when a PepperX REST route, WebSocket operation, MCP
  tool, or RESP command has no row in the operation scope map, or a row names something PepperX does not expose.
  `WardenHarness` runs in-process nodes behind Warden on the selected database and opens the real clients for every
  protocol, with replicas and failover. `WardenBreach` has tenant A try tenant B's containers, sessions, channels,
  and backups, the administrator routes, and role escalations over every protocol, and requires each attempt to be
  refused, leak nothing, and be audited. CI builds Warden, runs every suite on PostgreSQL, MySQL, and SQL Server,
  and adds dashboard and SDK jobs. `McpClientTest` and `WebsocketClientTest` take Warden credentials.
- **Trusted forwarded client addresses on HTTP.** `Rest.TrustedProxies`, `S3.TrustedProxies`,
  `Websocket.TrustedProxies`, and `Mcp.HttpTrustedProxies` (addresses or CIDR ranges, IPv4 and IPv6; environment
  `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`,
  `PEPPERX_MCP_HTTP_TRUSTED_PROXIES`). From a trusted peer, `X-Forwarded-For` sets the client address in request
  history and on analytics slow requests. The lists are empty by default, and a node without them ignores the
  header as before. See `docs/HIGH_AVAILABILITY.md`, "Forwarded client addresses on HTTP".
- **`PEPPERX.SELECT <container>` (RESP).** Selects a container by name for the connection, the way
  `SELECT n` selects `resp<n>`, with no limit on the number of containers (`Resp.DatabaseCount` applies
  only to `SELECT`). The container is created the first time a command uses it, and the name must follow
  the container naming rules. `CLIENT INFO` and `CLIENT LIST` add `container=<name>` while a name is
  selected. `MULTI`, `WATCH`, blocking commands, and keyspace notifications work as they do after
  `SELECT`. Listed by `COMMAND` as `pepperx.select`. Connections that never send it are unchanged. See
  `docs/RESP_API.md`.
- **Container enumeration by name list (P2).** `POST /v1.0/containers/enumerate` takes `Names`, up to
  1000 exact container names, and returns only those containers, with paging, ordering, and the other
  filters working as usual. Names that match no container are skipped. `GET /v1.0/containers` takes the
  same list as `names=a,b,c`, the WebSocket `ContainerList` and `ContainerEnumerate` operations take
  `Names` in the body, and the MCP `pepperx_container_list` and `pepperx_container_enumerate` tools take
  `names`. More than 1000 names is a `400`. The filter runs in SQL in Durable mode and by name lookup in
  Memory mode. Without `Names`, enumeration is unchanged.
- **Container filters on analytics and backups (P5).** Every `/v1.0/admin/analytics/*` view takes
  `containers`, up to 1000 container names (comma-separated on REST, an array or comma-joined string
  over the WebSocket `Analytics` operation and the MCP `pepperx_analytics` tool), and answers for those
  containers only: series, breakdown, histogram, slow requests, and top keys from the per-container
  rows, gauges for the per-container gauges, the live view's multipart upload list, and the catalog's
  container list. `GET /v1.0/backups` takes `containers=a,b,c`, the new `POST /v1.0/backups/enumerate`
  takes the same query as a JSON body (`MaxResults`, `ContinuationToken`, `Container`, `Containers`),
  and the WebSocket `BackupList` operation and MCP `pepperx_backup_list` tool take `Containers` and
  `containers`. More than 1000 names is a `400`, and names that match no container match nothing. In
  Durable mode the filters run in the SQL that reads analytics rows and backups. Without the filter,
  every route answers as before.
- **Command catalog in PepperX.Core.** `PepperX.Core.DataTypes.DataTypeCommandCatalog` lists every command PepperX
  accepts over RESP, data-type commands and connection and server commands alike, with arity, flags, ACL
  categories, key specs, and subcommands, so a library can classify a command (read-only or write,
  container-wide, blocking, key positions) without PepperX.Server. `TryGet` and `TryResolve` ignore case and do
  not allocate. To make it complete, the RESP command table (`RespCommandTable`, `RespCommandSpec`,
  `RespKeySpec`), the list of server commands (`RespServerCommandNames`), and the embedded Redis `COMMAND INFO`
  and `COMMAND DOCS` captures moved from PepperX.Server to `PepperX.Core.Resp`; the handlers stay in
  PepperX.Server. `RespCommandSpec` gains `CommandFlags` and `IsReadOnly`. No behavior change for PepperX.
- **Dashboards: multi-delete on tables.** In both dashboards, tables of deletable records have a checkbox column with
  a select-all for the page, a bar with the count, "Delete selected", and "Clear selection", a confirmation that names
  the count, and a list of the rows that could not be deleted and why (they stay selected). Protected rows (the system
  tenant, protected administrators, built-in roles, the caller itself, the caller's own session) cannot be selected,
  and a caller who may not delete gets no checkboxes.
- **Dashboard time ranges past a month.** The Analytics range picker offers "Last 90 days" (the node keeps 6-hour
  buckets for 90 days; the window is sent as `fromUtc`, `toUtc`, and `bucketMinutes=360`, since the node's `range`
  stops at `month`), in both dashboards. The Warden dashboard's Home and Request history offer "Last 60 days" in
  6-hour buckets, matching the Docker stack's 60-day request history. The PepperX dashboard's Home and request
  history keep the four presets: a node keeps 30 days of request history by default.
- **Warden first-run example data.** On the first start Warden puts an example container, `example`, in the default
  tenant, holding `hello.txt` (`text/plain`), which explains what it is and how to fetch it over REST and S3. It is
  seeded once, by one replica, after the data plane is ready and a node is healthy (retrying with backoff, never
  blocking startup), audited as a system `ContainerProvisioned` event, and never created again once deleted. An
  upgraded database gets it only if its default tenant has no containers. Turn it off with `bootstrap.exampleData`
  (`PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA=false`).

### Changed

- **Warden default credentials and tenant ID.** The bootstrap administrator now defaults to `admin@pepperx`
  with password `password` (was `admin@pepperx.warden` with a generated password), and the protected system
  tenant's ID is `default` (was `ten_default`). These are public development defaults: Warden logs a warning
  when it creates the administrator with the default password, and it must be changed before the server is
  reachable by others. Set `bootstrap.administratorPassword` (or `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD`) to an
  empty string to keep the old behaviour of generating a password into `bootstrap.passwordFile`. A database
  that already has the `ten_default` tenant keeps it, and no second system tenant is created beside it; its
  existing administrator is unchanged. The Docker Warden stack drops `WARDEN_BOOTSTRAP_PASSWORD` and signs in
  with the built-in defaults; the Postman environment, SDK examples, and docs use them too.
- **The RESP request parser and reply reader live in PepperX.Core** (`PepperX.Core.Resp`: `RespRequestParser`,
  `RespParseStatusEnum`, `RespReplyReader`), so a library such as Warden can parse pipelined client commands and
  RESP2 and RESP3 replies without referencing PepperX.Server. The request parser moved unchanged (only its
  namespace changed). The reply reader gained `TryMeasure` (finds a reply's length without allocating) and
  `TryRead` (incremental, returns `Incomplete` until a whole reply has arrived), reads RESP3 bulk errors, and
  drops RESP3 attributes. No behavior change for PepperX.
- **PepperX.Warden: every 401 carries `NotAuthorized`**, replacing `AuthorizationDenied` for a data-plane request
  without credentials and the undocumented `AuthenticationFailed` on REST and WebSocket.
- **PepperX.Warden: every JSON enum is camelCase**, including effective-permission summaries (`whoami`,
  `token/details`, `.../permissions`), `principalType` and `scheme` on token answers, and audit `resourceType`.
  Metric labels are unchanged.
- **SDKs read Warden's camelCase enums as typed values.** In the C# SDK, `TokenDetails.PrincipalType` and `Scheme`,
  `TokenResponse.PrincipalType`, `TokenPermission.Type`, `Scope`, `ResourceTypes`, and `OperationTypes`,
  `WardenEffectivePermissions.PrincipalType`, `WardenPermissionSummary.Type` and `Scope`, and
  `WardenAuditRecord.ResourceType` are the `PepperX.Sdk.Warden` enums instead of strings, read in any case (an
  unknown value reads as null). In the Python SDK, `TokenResult`, `TokenDetails`, and `TokenPermission`, and the
  audit record's and session's `auth_scheme`, `authentication_result`, `authorization_result`, and `resource_type`,
  parse to the `Warden*` enums in any case (an unknown value stays the raw string); `WardenAuthScheme`,
  `WardenAuthenticationResult`, and `WardenAuthorizationResult` are new. Compare with the enum members, for example
  `WardenPrincipalTypeEnum.Administrator` or `WardenPrincipalType.ADMINISTRATOR`, not with `"Administrator"`.
- **PepperX.Warden: permissions read `resourceType:operationType`** (for example `tenant:admin`) in denial details,
  audit `requiredPermission` (previously the operation alone), RESP `NOPERM` text, and the REST OpenAPI extension.
- **PepperX.Warden: deactivating a tenant closes its open data-plane sessions** on RESP, MCP over TCP, and
  WebSocket, as the tenant nuke already did.
- **PepperX.Warden: 404 refusals are audited.** A 404 that hides another tenant's container, bucket, or backup is
  recorded as `AuthorizationDenied` with result `NotFound` and status 404 on every protocol.
- **SDK error mapping.** The C#, JavaScript, and Python SDKs keep PepperX's error codes, map Warden's through one
  table (`AuthorizationDenied` and `AuthorizationFailed` are `NotAuthorized` at 401 and `Forbidden` otherwise), and
  fall back to the HTTP status for a missing or unknown code, where a Warden refusal used to read as
  `InternalError`. REST, WebSocket, and management errors share the classifier.
- **PepperX server performance (PF3, PF5 to PF8).** Measured with Docker on a development machine (4 cores per
  server, against Redis 8.12.1; not the reference environment):
  - Large values (PF3): the RESP reader receives each bulk string straight into its final array, and Memory mode
    stores a string as the array it arrived in. Objects below 1.0625 MiB (1,114,112 bytes; the .NET default is
    85,000) stay off the large-object heap (`PepperX.Server.csproj`, override with `DOTNET_GCLOHThreshold`).
    `value-size-1m` went from 0.56x of Redis (p99 38 ms) to 1.92x (p99 14 ms), for about 0.8 GB more working set
    under that load.
  - Shared read locks (PF5): Memory-mode lock stripes are reader-writer locks, and read-only commands hold them
    shared, so reads of one hot key use every core (`get-hot-key` 1.32x). Keys that need lazy expiry are still read
    exclusively.
  - Full-text search (PF6): postings are sorted arrays, a one-term query is scored from its postings, and without
    `SORTBY` only the top `LIMIT` hits are kept. `ft-search-text` went from 0.24x to 1.46x (2.31x at 1M documents).
  - Aggregation (PF7): `FT.AGGREGATE` loads only the fields its pipeline references and allocates less per row.
    `ft-aggregate` went from 0.68x (p99 138 ms) to 2.12x (p99 15 ms).
  - Hybrid search (PF8): the pre-filter is tested inside the KNN scan, and numeric ranges are counted from a sorted
    snapshot. `ft-search-hybrid` went from 0.55x to 2.33x. Results are unchanged.
  - Search memory: compact per-document index entries, hash values indexed without copies, and no empty labels,
    tags, or field-expiry maps per key. The 1M-document search dataset, which ran out of memory under a 6 GiB
    limit, now peaks at 3.84 GB RSS (6.96 GB before).

### Fixed

- **PepperX.Warden readiness** reports ready only when the embedded Switchboard sees a healthy node on every
  enabled surface, so the first forwarded requests no longer fail with "no origin servers available".
- **PepperX.Warden readiness during startup.** The management API starts before the data plane, and
  `/v1.0/api/ready` used to answer `200` in between (the `proxy` check passed with "data plane not running" and the
  `dataplane` check was not registered yet), then `503` until Switchboard saw the node. The `proxy` check now fails
  with "data plane not started yet" while a configured data plane is not running, and the `dataplane` check is
  registered before Switchboard starts, so readiness goes from `503` to `200` once and stays there. The Python
  SDK's test harness waits for that answer, with a ready `dataplane` check, instead of a probe that passed early.
- **PepperX.Warden CORS.** Answers Warden builds on the REST, MCP over HTTP, and S3 ports, and their preflights,
  follow `Management.CorsOrigins`; a node's own `Access-Control-*` headers are replaced on forwarded responses;
  `/openapi.json` carries one `Access-Control-Allow-Origin`.
- **PepperX.Warden object write replies** show Warden's container ID, not the node's `ctr_` ID.
- **PepperX.Warden `token/details`** reports `fullAccess`, roles, and permissions as `whoami` does.
- **PepperX.Warden backup lists** that select no container ask the node, so a Memory-mode node's
  `NotSupportedInMode` reaches the caller instead of an empty page.
- **PepperX.Warden S3 `CreateBucket` and `DeleteBucket`** write the same container audit events as the REST
  routes.
- **PepperX.Warden error bodies.** Adopt, release, and RESP index denials use the standard `AuthorizationDenied`
  body with details, the request-history 403 carries `requestId`, messages no longer end with .NET's
  `(Parameter 'name')`, and MCP argument errors use the node's wording.
- **PepperX.Warden OpenAPI** lists the user, role, permission, and credential filters, the creation-time filters,
  and the name orderings, and gives the right shapes for `GET roles/builtin` and credential create.
- **PepperX.Warden startup.** `Backend.HealthCheckIntervalMs` has a minimum of 1000, as Switchboard requires; a
  busy management port logs and exits 1 instead of aborting; console logging works in containers without a
  terminal.
- **PepperX.Warden dashboard.** The tenant switcher lists every tenant, the summary cards count only the active
  tenant's data, and object downloads send the session token.
- **PepperX.Warden request history and health probes.** `RequestHistory.CaptureHealthChecks` applied only to the
  management port, but the edge probes `GET /v1.0/api/ready` on the REST data port, about 60 times a minute, and
  those probes went through the data-plane recorder, which had no probe filter; they filled request history and the
  Home activity chart. Both ports now skip `/v1.0/api/health` and `/v1.0/api/ready` (any case, query string, or
  trailing slash) unless the setting is true.
- **PepperX.Warden analytics for a tenant with no containers.** The per-container analytics views (`series`,
  `breakdown`, `histogram`, `slow-requests`, `top-keys`, over REST, WebSockets, and MCP) answered `403` "the caller
  can read analytics for none of the named containers" when the tenant had no containers, although none were named;
  the dashboard's Analytics page, refreshing every 30 seconds for a system administrator with the empty `default`
  tenant selected, filled Home's "Recent denials" with them. A caller with tenant-level `Analytics` read now gets the
  node's empty answer to a container filter that matches nothing (never an unscoped query); `403` is left for a
  caller without that permission and for naming only containers the caller cannot read.
- **Analytics container filters.** A `containers` list that matches no existing container answers empty for every
  grouping, measure, and filter instead of `400`; the single `container` filter with `groupBy` `statusCode`,
  `client`, or `errorKind` is a `400` instead of an answer counted across the whole node.
- **Dashboard analytics charts** show "Not available for your role" (an empty state, no retry) when the server
  answers `403`, instead of the error banner "The request is not permitted." Both dashboards.
- **Analytics charts the node cannot narrow to containers** no longer answer `400`. With a tenant selected in the
  Warden dashboard (Warden sends the node the tenant's containers on every query), or with the container filter in
  the PepperX dashboard, the RESP command families, the "by API" tables (throughput, latency, errors), the request
  and response size histograms, a first-byte latency histogram, the status code, error kind, and client tables, and
  the "hide 404" toggle asked for figures the node keeps for the whole node only, and the node refused them
  ("Container rollups are kept per protocol..."). Those charts now say "Not kept per container" without asking the
  node, and every other chart on the tab loads. Both dashboards.

## [0.2.0] - 2026-12-07

PepperX 0.2.0 adds native Redis data types and a second deployment mode. The release is alpha.

### Upgrade notes

- **Schema migration 7 ("Native data types") runs at startup**, in one transaction, on the first
  0.2.0 node to start; the others find it applied. It adds columns to `extents` (`value_type`,
  `version`, `member_count`, `member_bytes`, `snapshot_utc`, `encoding_hint`, and the extent-reference
  columns), member tables for every data type, the Query Engine tables, and the `backups` and
  `backup_extents` tables. Existing objects, RESP strings, TTLs, and container settings are unchanged
  and read as strings.
- **Upgrade all Durable nodes together.** Stop every node, then start every node on 0.2.0. Do not run
  0.1.x and 0.2.0 nodes against the same database: a 0.1.x node does not know the member tables, and it
  skips the version 2 snapshot files that 0.2.0 writes for structured values, so it would serve those
  keys incorrectly and a rehydration it ran would leave them out.
- **There is no downgrade.** Copy the PostgreSQL and extent volumes before upgrading; once migration 7
  has run, the way back to 0.1.x is to restore that copy. See `docker/README.md`, "Upgrading a Durable
  stack to 0.2.0".
- **Keys become bytes, and migration 7 rewrites `extents`.** `extents.object_key`,
  `search_changes.object_key`, and `ts_rules.destination_key` change from `varchar(1024)` to `bytea`,
  converted with each key's exact UTF-8 bytes, so every existing key keeps its name. The conversion
  rewrites the `extents` table under an exclusive lock, so the first start on a large database takes
  longer; plan the upgrade window for it. Durable listings ordered by key change from the database's
  locale order to byte order (uppercase before lowercase). REST `?key=%XX` is now read as octets: valid
  UTF-8 percent-encoding means what it did, but an invalid sequence such as `%FF` now addresses that
  byte instead of U+FFFD. All nodes must run 0.2.0 together: an older node would misread the
  `KeyBase64` fields in events and extent headers.
- **Settings files need no changes.** Every new setting has a default. `Resp.CasRetryCount` is still
  accepted and ignored.
- **.NET 10 is required** to build the server or use the C# SDK; .NET 8 is no longer targeted.
- **Behavior changes to check** before upgrading: an in-place change to a structured value publishes
  a `Modified` event, not `Written`; a `GET` over RESP on a key that holds a structured value replies
  `WRONGTYPE`; and the janitor no longer deletes extent files that have no database row (it reports
  them). Details are under Changed.

### Added

- **Native data types, in both modes.** Strings (with bitmaps, bitfields, and HyperLogLog in Redis's
  exact representation), hashes with per-field expiry, lists, sets with per-member expiry, sorted sets,
  geospatial indexes, and streams with consumer groups. Each is stored in a structure built for it:
  PostgreSQL member tables in Durable mode, in-memory structures in Memory mode. A change touches only
  the members it changes.
- **Redis 8 types**: JSON documents (JSONPath and legacy paths, RedisJSON formatting), Bloom and Cuckoo
  filters (with `SCANDUMP`/`LOADCHUNK` in Redis's chunk format), Count-min sketches, Top-K, t-digest,
  time series (retention, duplicate policies, labels, compaction rules with every aggregator,
  `TS.MRANGE` with `GROUPBY`/`REDUCE`), and vector sets (HNSW, `Q8`/`BIN`/`NOQUANT`, `REDUCE`, `FILTER`
  expressions). `TYPE` replies with Redis's module type names.
- **Query Engine**: `FT.CREATE`, `FT.ALTER`, `FT.DROPINDEX`, `FT.INFO`, `FT._LIST`, `FT.SEARCH`,
  `FT.AGGREGATE`, `FT.CURSOR`, `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE`, aliases, dictionaries,
  synonyms, `FT.TAGVALS`, `FT.SPELLCHECK`, and `FT.CONFIG`, over hashes and JSON documents, with text,
  tag, numeric, geo, geoshape, and vector fields, query dialects 1 to 4, and Redis's scorers. The
  index is updated in the same atomic step as the write that changes a key, on every protocol.
- **RESP commands** for every type above, matching Redis 8.12.1 reply for reply, including error text,
  in RESP2 and RESP3. Also the Redis 8.12 additions `DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ`
  and related options, `LMOVEM`, `ZMOVE`, and `XNACK`; `SORT` and `SORT_RO`; `FLUSHALL`; the set-member
  expiry commands (`SADDEX`, the `SEXPIRE` family, `STTL`, `SPERSIST`); `COPY`, `RENAME`, `OBJECT`,
  `MEMORY USAGE`, `SCAN ... TYPE`; and `DUMP`/`RESTORE` in Redis's serialization format for every type,
  so a value dumped from Redis restores into PepperX and the reverse.
- **Transactions** (`MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH`), **pub/sub** (`SUBSCRIBE`,
  `PSUBSCRIBE`, `PUBLISH`, `PUBSUB`), **keyspace notifications** (`Resp.NotifyKeyspaceEvents` or
  `CONFIG SET notify-keyspace-events`, fired by writes on every protocol, expiry, and eviction), and
  **blocking commands** (`BLPOP`, `BRPOP`, `BLMOVE`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`,
  `XREAD BLOCK`, `XREADGROUP BLOCK`). In Durable mode all four work across nodes.
- **Server commands with real values**: `INFO` (every section), `COMMAND`, `COMMAND INFO`, `COMMAND DOCS`,
  `COMMAND COUNT`, and `COMMAND LIST` generated from Redis 8.12.1's command table, `CONFIG GET`/`SET`/
  `RESETSTAT`, `CLIENT`, `HELLO`, `RESET`, `TIME`, and `LASTSAVE`.
- **Structured values on every protocol.** REST `GET`/`HEAD /object`, S3 `GetObject`/`HeadObject`,
  WebSocket `ObjectRead`, and MCP `pepperx_object_read` return a structured value as a JSON envelope
  (`Content-Type: application/vnd.pepperx.value+json`); writing the same envelope with that content type
  creates or replaces a structured value. Paging with `?offset=&count=`, truncation at
  `Storage.MaxRenderMembers`, and the headers `x-pepperx-value-type`, `x-pepperx-member-count`,
  `x-pepperx-version`, and `x-amz-meta-pepperx-value-type`. See `DATA_TYPES.md`.
- **Command interface**: `POST /v1.0/containers/{container}/command` and
  `POST /v1.0/containers/{container}/transaction` (with `Watch` on key versions), the WebSocket `Command`
  and `Transaction` operations, and the MCP tools `pepperx_command` and `pepperx_transaction`. Arguments
  may be sent as base64 (`ArgumentEncoding`).
- **Search indexes over REST**: `GET /v1.0/containers/{container}/indexes` and
  `GET /v1.0/containers/{container}/indexes/{name}` (the `FT.INFO` fields as JSON).
- **Memory mode.** A single-node deployment that keeps everything in process memory and needs no
  PostgreSQL or extent volume. It is selected by `Storage.Driver` and `Database.Type` both set to
  `Memory`, or by `PEPPERX_MODE=Memory`; a mixed pair stops the node at startup. The `Storage.Memory`
  block sets the memory limit (`MaxMemoryBytes`; `0` is 75% of available memory), Redis's eight
  eviction policies, the eviction sample size, a per-object ceiling, active expiry, and lock stripes;
  `PEPPERX_MEMORY_MAX_BYTES` and `PEPPERX_MEMORY_EVICTION_POLICY` override them. The limit and policy
  change live through `PUT /v1.0/admin/settings`, `PUT /v1.0/admin/memory`, or `CONFIG SET`. Request
  history is a ring buffer (`RequestHistory.MemoryMaxEntries`) that is not counted against the limit.
  See `MEMORY_MODE.md`.
- **Memory administration**: `GET`/`PUT /v1.0/admin/memory` and `GET /v1.0/admin/memory/top-keys`, the
  WebSocket `Memory`, `MemoryTopKeys`, and `MemoryUpdate` operations, and the MCP tools
  `pepperx_memory_stats`, `pepperx_memory_top_keys`, and `pepperx_memory_update`. A Durable node
  answers `Applicable: false`.
- **Backups** (Durable mode). A backup of a container or of the node is a database record that
  references the extents of every object, copies no payloads, and keeps every extent it references
  from being destroyed. `POST`/`GET /v1.0/backups`, `GET`/`DELETE /v1.0/backups/{id}`, and
  `POST /v1.0/backups/{id}/restore` (into the same or a new container); the WebSocket `BackupCreate`,
  `BackupList`, `BackupRead`, `BackupDelete`, and `BackupRestore` operations; the MCP tools
  `pepperx_backup_create`, `_list`, `_read`, `_delete`, and `_restore`; `rehydrate --from-backup <id>
  [--clear]`; retention by `Backups.RetentionDays` and `Backups.MaxBackups`; and the `BackupCreated`,
  `BackupDeleted`, and `BackupRestored` events. See `BACKUPS.md`.
- **Settings**: `Storage.StructuredSnapshotDelaySeconds`, `Storage.MaxStructuredWriteBytes`,
  `Storage.MaxRenderMembers`, `Storage.MaxJsonDocumentBytes` (`PEPPERX_MAX_JSON_DOCUMENT_BYTES`),
  `Storage.VectorExactScanThreshold` (`PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`),
  `Storage.PendingExtentTimeoutSeconds`, `Resp.NotifyKeyspaceEvents`, `Resp.MaxTransactionCommands`,
  `Resp.MaxSubscriptionsPerConnection`, `Resp.PubSubOutputBufferBytes`, `Resp.StreamNodeMaxEntries`,
  `Resp.StreamNodeMaxBytes`, and `RequestHistory.MemoryMaxEntries`. `GET /v1.0/admin/settings` gains
  the `Memory`, `StructuredValues`, and `RespDataTypes` blocks, and `PUT` reports `AppliedLive` and
  `RestartRequired`.
- **Mode reporting**: `Mode` (`Durable` or `Memory`) in `GET /v1.0/api/health`, the WebSocket `Health`
  reply, `GET /v1.0/admin/stats`, RESP `INFO server`, and the startup banner. The statistics gain
  `KeysByType` and the `Memory`, `Snapshots`, and `Backups` sections.
- **Errors**: `InsufficientStorage` (507), `NotSupportedInMode`, `DataLossConfirmationRequired`,
  `InvalidValueEnvelope` (naming the JSON path), `CommandError` (with the Redis message), and
  `CommandNotAllowed`. S3 answers `503 SlowDown` when a Memory node is out of memory.
- **Events**: the `Modified` event type for in-place changes to structured values; `ValueType`,
  `Command`, `Version`, and `Reason` on events; and a `ValueTypes` filter on WebSocket subscriptions.
- **Telemetry**: the `pepperx.mode` resource attribute and instruments for data-type operations by
  family and command, keys by type, transactions, pub/sub, blocked clients, Memory mode (used, limit,
  RSS, keys, evictions, OOM rejections, keyspace hits and misses, expirations), snapshots, backups,
  retained extents, and unreferenced files; spans for Durable data-type transactions, snapshot passes,
  eviction passes, and active expiry passes; rate-limited log lines for eviction pressure, OOM refusals,
  and snapshot lag. Grafana dashboards `PepperX - Memory` and `PepperX - Data Types`, a Mode row on
  `PepperX - Overview`, and a Backups row on `PepperX - Storage`. See `TELEMETRY.md`.
- **Dashboard**: a persistent Memory-mode banner; keys by type on Home, with a memory gauge, hit rate,
  and evictions in Memory mode and snapshot lag in Durable mode; mode-aware Capacity; a `ValueType`
  column and filter and a viewer for every type in Objects; an envelope editor and a command console;
  a Query view for the Query Engine; a Backups page; a Connect page with client snippets; Memory,
  snapshot, and keyspace notification settings with live-versus-restart labels; and typed
  confirmations for a mode change and for restarting a Memory node.
- **SDKs (C#, Python, JavaScript)**: models for every envelope type, typed reads with paging and typed
  writes, `ExecuteCommand` and `ExecuteTransaction` with `Watch`, per-type convenience wrappers,
  search wrappers, backups, memory statistics and top keys (filtered by value type, over REST and
  WebSockets), live memory changes, settings reads and partial updates with the `Memory`,
  `StructuredValues`, and `RespDataTypes` blocks and the `AppliedLive` and `RestartRequired` lists,
  keys by type and snapshot counters in statistics, mode on health, restart with confirmation,
  typed errors for the new error codes, and a data-types walkthrough console app in each language.
- **Postman**: a `memoryBaseUrl` variable and the folders Data types, Redis 8 types and search, Memory
  mode, Backups, and Binary and empty keys, with saved responses and `pm.test` assertions on every request.
- **Docker**: `docker/compose.memory.yaml` (one Memory node and its dashboard, optional telemetry, no
  PostgreSQL, `mem_limit` from `PEPPERX_MEMORY_LIMIT`), `docker/config/memory.json`,
  `pepperx.memory.json`, the `PEPPERX_MEMORY_*` variables in `docker/.env`, and `--memory` for the
  factory reset scripts.
- **Tests**: suites per data type and per mode, Redis parity scripts that compare replies with Redis
  8.12.1 in RESP2 and RESP3, multi-connection scripts for transactions, pub/sub, notifications, and
  blocking, two-node cases for every cross-node behavior, a differential fuzz suite, and the
  `tests/redis-py/interop.py`, `tests/ioredis/interop.mjs`, `tests/RedisBenchmark.sh`, and
  `tests/newman.sh` scripts (with `.bat` versions where applicable). 5,384 cases on the console runner.
- **Analytics** (D41). Every request on every protocol (REST, S3, RESP per command, WebSockets, MCP
  over HTTP and TCP) is recorded into per-minute rollups: counts, errors by status class, bytes in and
  out, and latency split into time to first byte and total time (p50, p95, p99, p99.9 within 3.2%,
  exact average and maximum), plus request and response size distributions. Rollups are kept in four
  tiers (1, 15, 60, and 360 minutes, retained 26 hours, 8, 35, and 90 days by default), with sampled
  gauges for connections, multipart uploads, capacity, container and object counts, and keyspace and
  cache counters, plus slow requests, top keys, and client names. Durable mode stores them in
  PostgreSQL per node and merges every node at query time; Memory mode keeps them in memory under
  `Analytics.MemoryMaxBytes` (64 MiB), not counted against `MaxMemoryBytes` and lost on restart.
  Routes under `/v1.0/admin/analytics` (`series`, `breakdown`, `histogram`, `gauges`, `live`,
  `slow-requests`, `top-keys`, `catalog`, and `DELETE ?confirm=true`), the WebSocket `Analytics`
  operation, and the MCP tool `pepperx_analytics` (29 tools). Settings block `Analytics` (on by
  default; keys captured by default with `CaptureKeys`), `PEPPERX_ANALYTICS_ENABLED`, and
  `pepperx.analytics.*` instruments for the recorder. The dashboard gains an Analytics page.
  The SDKs gain the analytics reads over REST and WebSockets with typed models, the reset over REST,
  and the `Analytics` settings block; Postman gains an Analytics folder. See `ANALYTICS.md`.
- **Binary keys and the empty key.** A key is a byte string, as in Redis, in both modes: keys that
  are not valid UTF-8 round-trip exactly, `"\xff"`, `"\x80"`, and `"\xef\xbf\xbd"` are three keys,
  Durable keys may contain NUL, and `""` is a valid key over RESP and the command interface. `SCAN`
  and `KEYS` patterns match bytes, and keyspace notifications, blocking wake-ups, extent headers,
  backups, and events keep the exact bytes. JSON carries a key that is not valid UTF-8 as `Key` null
  plus `KeyBase64` (also `SourceKeyBase64`, `DestinationKeyBase64`, and `PrefixesBase64`); REST object
  routes take `?keyBase64=`, the command interface `KeyBase64` (and `Watch[i].KeyBase64`), WebSocket
  envelopes `KeyBase64`, and MCP tools `keyBase64`. The REST, S3, WebSocket, and MCP object operations
  refuse the empty key with `400` "The empty key is reachable only over RESP and the command
  interface."; listings show it as `"Key": ""`. S3 listings omit keys that are not valid UTF-8 or that
  XML 1.0 cannot carry, and S3 refuses a key containing NUL. The dashboard shows such keys in quoted
  form with a badge, and the SDKs accept byte keys and expose `KeyBytes`, `key_bytes`, and `keyBytes`.
  See `RESP_API.md` and `REST_API.md`.
- New documents: `DATA_TYPES.md`, `SEARCH.md`, `MEMORY_MODE.md`, `BACKUPS.md`, and `ANALYTICS.md`.
- **Request history `outcome` filter.** `GET` and `DELETE /v1.0/api/request-history` and
  `/request-history/summary` accept `outcome=failure` (status 400 or above) or `outcome=success`, the
  same split `TotalSuccess` and `TotalFailure` use.

### Changed

- **Atomic commands in Durable mode.** Every command runs in one PostgreSQL transaction under a per-key
  advisory lock, taken in ascending order for multi-key commands. `INCR`, `SETNX`, `GETSET`, `APPEND`,
  `SETBIT`, and the other read-modify-write string commands are now atomic across nodes without the
  compare-and-swap retry loop. `Resp.CasRetryCount` is obsolete and ignored.
- **`Modified` events.** An in-place change to a structured value (`HSET`, `LPUSH`, `JSON.SET`, and so
  on, on any protocol) publishes `Modified` with the value type and the command, where a subscriber to
  0.1.x would only have seen `Written`. Strings still publish `Written`. Clients that switch on the
  event type should handle `Modified` and the backup event types.
- **`ValueType` and `Version` in responses.** Object metadata, write responses, enumeration and search
  results, and events carry `ValueType`; metadata also carries `Version`, `MemberCount`, `MemberBytes`,
  and `EncodingHint` (`geo`, `hyperloglog`). `SizeBytes` of a structured value is its member byte total.
- **RESP replies follow Redis 8.12.1.** `GET` on a structured key replies `WRONGTYPE`; `INFO` and
  `COMMAND` report real values instead of fixed ones; unknown and unsupported commands reply with
  Redis's exact `unknown command` text.
- **Extent format.** Structured values are snapshotted to typed extent files in PXE1 format version 2,
  within `Storage.StructuredSnapshotDelaySeconds` of a change, and rehydration restores them from those
  snapshots. Strings are still written in format version 1, so their files are unchanged.
- **Unreferenced extent files are reported, not deleted** (D37). Every extent file write is preceded by
  a `Pending` intent row, and the janitor reclaims only intents that never committed (after
  `Storage.PendingExtentTimeoutSeconds`). A file that no database row names is logged at Warn, counted
  in `pepperx.storage.unreferenced_files` and `_bytes`, and listed by `rehydrate --mode Verify`; it is
  never deleted, because the database may be an older copy that does not know it. An extent that a
  backup references is kept in the new `Retained` state after its object is deleted or replaced.
- **Rehydration report.** It gains `StaleSnapshots` and `StructuredRestored`, and `ExpiredRemoved` now
  counts expired objects that were not restored (their files are kept). A rebuild from storage alone
  does not bring back `Retained` objects; restore those with `rehydrate --from-backup <id>`.
- **Caching** applies to strings only in Durable mode; structured values bypass it. A Memory node has
  no cache, and `GET /v1.0/containers/{container}/cache` answers `Applicable: false`.
- A Memory-mode node refuses rehydration and backups with `409 NotSupportedInMode`, and
  `POST /v1.0/admin/restart` requires `?confirmDataLoss=true`.
- A WebSocket request with an unknown operation now gets a `400` reply carrying its `RequestId`.
- **.NET 10 only.** The server, the test projects, the C# SDK, and the server image target `net10.0`
  alone. The image is built on `mcr.microsoft.com/dotnet/sdk:10.0-alpine` and runs on
  `mcr.microsoft.com/dotnet/runtime:10.0-alpine`.
- **Npgsql 11.0.0** (from 10.0.4), possible now that .NET 8 is no longer targeted. The full regression
  and two-node suites pass unchanged; no PepperX setting changes.
- The reference Redis in `docker/compose.test.yaml` is `redis:8.12.1` (from `redis:7.4`), pinned to
  `linux/amd64` so geospatial results match x86-64 Redis to the last digit.
- Every protocol's write path, expiry, and eviction now bump a key's `Version`, which `WATCH` and the
  transaction endpoint's `Watch` compare.
- **Listings ordered by key use unsigned byte order** in both modes (Durable used the database's
  locale order, Memory UTF-16 order), so the two modes list in the same order for the first time.
- **REST `?key=` is percent-decoded to octets**, so `?key=%FF` addresses byte 0xFF instead of U+FFFD.
- **SDK models: `Key` is nullable** (a breaking type change made during 0.2.0 development). Every
  response model that carries a key (C# `string?`, Python `Optional[str]`, JavaScript `string | null`)
  has `Key` null for a key that is not valid UTF-8; read `KeyBytes`, `key_bytes`, or `keyBytes` for the
  exact bytes. The C# typed helpers (`HashSetAsync` and the rest) gain `byte[]` key overloads.
- **Durable key length.** `Storage.MaxKeyBytes` is clamped to 1..2048 (default 1024, unchanged),
  counted in bytes, and enforced on every Durable path that creates or renames a key, with
  `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode`. A long key on the Durable string
  path no longer reports `StringTooLong`, and structured values no longer fail inside PostgreSQL. Memory
  mode has no key limit over RESP, as in Redis. `GET /v1.0/admin/settings` reports it as `MaxKeyBytes`.
- **Request History moved into Analytics.** In the dashboard, Request History is the first view of the
  Analytics page and leaves the sidebar; the old `/requests` address redirects to
  `/analytics/requests` with its query string. Its routes, storage, and REST-only capture are
  unchanged.
- **REST response sizes are recorded.** `pepperx.http.server.response.body.size` was always empty; it
  is now recorded from the length of each response sent.
- **Home's "failed requests" link opens Analytics, Request history filtered to failures**, for the
  same window as Home (`/analytics/requests?range=<range>&outcome=failure`). Request history has a new
  Outcome filter, and it is reflected in the URL.
- **Dropdowns are as wide as their options**, not their container, so a container picker on a
  full-width card no longer opens a page-wide list. In filter grids they still fill their column.
- **Search is now "Find objects" and Query is now "Query engine"**, with subtitles that point to each
  other: Find objects matches object metadata (key prefix, label, tag); Query engine queries inside
  hashes and JSON documents through search indexes. The Query engine's search card is "Full-text query".
- **Analytics charts are twice as tall.**
- **Observability is the last section of the Analytics page** instead of its own sidebar entry.
  `/observability` redirects to it.

### Removed

- The `net8.0` target framework, everywhere.
- The compare-and-swap retry loop for `INCR` and the other read-modify-write string commands (see
  Changed).
- The janitor's deletion of extent files with no database row (see Changed).

### Fixed

- Keys with invalid UTF-8 bytes collided: every invalid sequence decoded to U+FFFD, so `SET "\xff" a`
  then `SET "\x80" b` made `GET "\xff"` return `b`. The empty key failed in Memory mode with the
  internal message `Value cannot be null. (Parameter 'Key')`.
- S3 `ListObjects` and `ListObjectsV2` ignored `delimiter` (no `CommonPrefixes`), sent `IsTruncated`
  without `NextContinuationToken`, ignored an incoming `continuation-token`, `start-after`, and
  `marker`, and reported `KeyCount` 0, so `aws s3 ls` of a prefix listed nested keys and clients could
  not page past `max-keys`. Listing now follows Amazon S3: common prefixes, v2 tokens and v1
  `NextMarker`, a correct `KeyCount`, and UTF-8 byte order in both modes (Durable listed keys in the
  database collation's order).
- S3 `GetBucketTagging` on a bucket without tags returned an empty `TagSet`; it now fails with
  `404 NoSuchTagSet`, as Amazon S3 does.
- The S3 error for a copy onto itself without `REPLACE` now carries Amazon S3's message.
- A Durable `EXEC` of 1,000 `SET`s took 7 to 12 s and could pass a client's 30 s timeout while another
  node read the same keys (T-TXN-24). The time was the transaction itself, not lock contention: each
  string file was flushed to disk (about 4 ms) one after another, and every queued command took its
  key's lock again. String files a command or transaction writes are now flushed together, in parallel,
  just before it commits, and locks the transaction already holds are not taken again: 3.1 to 4.8 s per
  `EXEC` run alone and 6.0 to 7.1 s inside a full suite run, with or without readers.
- Durable `FT.AGGREGATE` over many matches read their documents on one connection: 1,000 documents of
  a 1,000,000-document index took 15 ms on average (p99 46.5 ms for a `GROUPBY` on a non-sortable
  tag). Document loads of more than 100 keys now run in up to 8 parallel chunks: 4.5 ms on average, p99
  26.5 ms.
- Typed Memory engine calls stored the caller's byte arrays and returned the stored ones, so code calling
  the engine in process (and REST, WebSockets, and MCP) could change a stored value by changing an array
  it passed in or got back. Every typed call now copies both ways, as envelopes already did; the RESP
  handler sets the new `DataTypeContext.SharesBuffers` and skips the copies.
- Lazily expired set members notified `sexpired` (and `del`) on every command that read the set, in both
  modes, where Redis notifies only commands that name the member (`SISMEMBER`, `SMISMEMBER`, `SMOVE`) or
  work on the whole set (`SADD`, `SPOP`, `SRANDMEMBER`, the `STORE` forms of set algebra). Reads such as
  `SMEMBERS`, `SCARD`, `SSCAN`, `SINTER`, and `EXISTS` are now silent, and `SREM` counts expired members it
  names and notifies `srem`, as Redis 8.12.1 does.
- Lazily expired hash fields notified differently from Redis 8.12.1: Memory mode published `hexpired`
  on every command that read the hash, including `HGETALL`, `HKEYS`, `HLEN`, `HSCAN`, and `EXISTS`, and
  Durable mode published nothing when `HGET`, `HMGET`, `HEXISTS`, `HSTRLEN`, `HINCRBY`,
  `HINCRBYFLOAT`, or `HSETNX` met an expired field. Both modes now publish what Redis does: `hexpired`
  once for the named expired fields, or `del` when the field removed was the hash's last; `HGETDEL` and
  `HGETEX` publish `hexpired` for the fields they name only; reads that do not name the field are silent;
  and `HDEL` counts expired fields it names and publishes `hdel`.
- `HSET` over a hash field whose expiry had passed but that no command had removed yet replied 1 (a new
  field) in both modes; Redis 8.12.1 replies 0, because the field still exists until it is removed.
  `HSET` now counts such a field as existing (`HSETNX` still treats it as absent, as Redis does). The
  `HEXPIRE` family (`HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`) replied -2 for such a field;
  Redis treats it as present, so a future time revives it with its old value (reply 1, `hexpire`), a
  past time deletes it (reply 2, `hdel`, then `del` when the hash empties), and `NX` and `LT` reply 0
  because the field has an expiry earlier than the new one. Both modes now do the same. `HPERSIST` and
  the `HTTL` family already replied -2, as Redis does.
- `stream-node-max-bytes` was fixed at 4096 (`CONFIG SET` refused it). It is now `Resp.StreamNodeMaxBytes`,
  settable live through `CONFIG SET` (memory units, Redis's range and errors) and
  `PUT /v1.0/admin/settings` (`RespStreamNodeMaxBytes`), and both engines and `DUMP` lay out stream
  nodes with it.
- MCP `initialize` and `server/discover` advertised the prompts, resources, completions, and logging
  capabilities, which PepperX does not serve; they now advertise only tools, and the methods behind the
  others answer `-32601`. `MCP_API.md` no longer says a schema violation is a JSON-RPC error: it is a
  tool error (`isError: true`), as MCP 2025-11-25 and later specify.
- REST `HEAD` on a structured value sent no `Content-Length`; it now sends the length of the JSON
  envelope a `GET` returns, and its `ETag`.
- S3 `GetObject` with a suffix range (`Range: bytes=-N`, which `aws s3api get-object --range` and the SDKs
  send) failed with `InternalError`; it now returns the last N bytes with `206` and `Content-Range`.
- REST `HEAD` on a string object sent `Content-Length: 0`; it now sends the object's size, as a `GET`
  would.
- `GET /v1.0/containers/{container}/indexes/{name}` did not decode the index name, so a client that
  percent-encoded `idx:users` got `404`.
- A `Written` event for a string written over REST, S3, WebSockets, or MCP always carried
  `Created: false` and no `Version`; it now reports both.
- A read that missed the per-container cache cached the object's metadata without its labels and
  tags.
- `Local` delete coordination released its lock on another thread after an `await`; it now uses an
  async-safe lock, and a local delete tombstones the extent before draining reads.
- Extent ids minted in the same millisecond could sort out of order and break paging; ids are now
  strictly increasing per process.
- MCP error messages carried the wrong prefix, and MCP results showed enum values as numbers instead of
  names.
- A WebSocket request with an unknown operation got no reply, and an unknown enum value in a
  WebSocket body produced a `500`.
- The Postman request that writes an object through the JSON envelope sent `Data` instead of
  `DataBase64`.
- Every latency histogram (seconds) was exported with the SDK's default bucket boundaries, which are
  meant for milliseconds, so every p50, p95, and p99 in Grafana read a fixed 2.5, 4.75, or 4.95
  seconds. The histograms now advise second-scale buckets from 0.5 ms to 5 minutes.
- Grafana: the overview's total request rate and HTTP error rates, and the data-types error rate,
  showed no data until every summed series existed (for example before the first 5xx or the first
  WebSocket request); they now count a missing series as zero.
- Setting `Mode` back to the running mode through `PUT /v1.0/admin/settings` (after an earlier switch)
  returned a data-loss warning that described the wrong mode; the warning is now judged against the
  running mode and is absent when the file returns to it.
- **S3 `UploadPartCopy`.** Since the S3Server 8 upgrade it answered 501 `NotImplemented`, because the
  library routes copies to its own `UploadPartCopy` callback, which PepperX had not set. It is wired
  again and now also honors the `x-amz-copy-source-if-*` conditions (412 `PreconditionFailed`), rejects
  a range outside the source with 416 `InvalidRange`, and accepts only the `null` source version id.
- **S3 `PutObject` ETag.** `PutObject` replied without an `ETag` header, so SDKs with checksum
  validation, `rclone`, and `s3cmd` saw none. It now returns the quoted MD5 of the stored bytes (the
  value `HeadObject`, `GetObject`, and `ListObjects` report), in both modes; an envelope `PutObject`
  returns the MD5 of the envelope bytes the client sent.
- **S3 `CopyObject`.** It answered 501 `NotImplemented`, because S3Server routes a copy to its own
  `Copy` callback, which PepperX had not set. It now copies within and across buckets, honors
  `x-amz-metadata-directive` and `x-amz-tagging-directive` (`COPY` or `REPLACE`) and the
  `x-amz-copy-source-if-*` conditions, and replies with `CopyObjectResult` (`ETag`, `LastModified`). A
  structured value copies as a structured value, as RESP `COPY` does; the module types `COPY` refuses
  are refused with 501 `NotImplemented`.
- **S3 `HeadObject` content type.** `HeadObject` of a string reported `application/octet-stream`
  instead of the stored content type that `GetObject` returns.
- **Memory-mode `COPY` keeps labels and tags.** A Memory-mode `COPY` dropped the source's labels and
  tags, which a Durable-mode `COPY` keeps.
- **Postman and CLI scripts.** The S3 folder gains Copy object and Get copied object, Put object
  and Head object check the ETag, and Upload part (copy) no longer accepts a 501 as a known gap.
  `tests/AwsCliTest.bat` runs `copy-object` (with and without `REPLACE`) and
  `tests/MinioClientTest.bat` a server-side `mc cp`.

### Known issues

- Inline commands (plain text without RESP framing, as `telnet` and `redis-benchmark`'s `PING_INLINE`
  test send) are not supported; the node does not answer them.
- With `OtlpProtocol` set to `http`, the OTLP exporter still posts to the endpoint URL without the
  `/v1/{signal}` path. Use `grpc`.
- In Durable mode, `PUBSUB` counts and the reply of `PUBLISH` count only the receiving node's
  subscribers, though delivery reaches every node. Keyspace flags `o`, `c`, and `m` are accepted and
  produce no events. `INFO keyspace` reports `expires=0`.
- Search indexes belong to one container, so `FT.*` commands sent from another RESP database do not see
  the indexes of database 0. `FT.SUG*` is not supported, and Chinese word segmentation is not ported.
- A structured value restored from a backup loses its metadata object.
- The `lrm` eviction policies of Redis 8.x are not supported.
- `HSETEX` over a hash field whose expiry has passed but that no command has removed yet differs from
  Redis 8.12.1: with `FNX` or `FXX` PepperX publishes no `hexpired` (Redis does), and with `KEEPTTL` it
  sets the field with no expiry, where Redis keeps the past expiry so the field stays expired.
- With a specific `Websocket.Hostname` or `Mcp.Hostname` (not `*`), the WebSocket and MCP HTTP
  listeners answer `404` to a request whose `Host` header names anything else, because both are built on
  `HttpListener`, which matches `Host` against the bound name. The shipped `*` accepts any `Host`; REST
  and S3 accept any `Host` either way.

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
  `/v1/{signal}` path, and the collector answers `404`. Use `grpc`. See [TELEMETRY.md](docs/TELEMETRY.md).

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
  SHA-256 alongside its MD5. In-progress uploads (and, per upload, their parts) are surfaced and
  manageable in the dashboard (a dedicated Uploads page and an upload-detail parts modal).
- **Per-container multipart-upload expiry.** A container may override the system-wide
  `S3.MultipartUploadExpiryDays` with its own `MultipartUploadExpiryDays` (`1` to `365`, `null` inherits the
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
  can correct the call. Misspelled or unsupported arguments used to be dropped silently. Tag values
  must be strings.
- **`pepperx_container_list` and `pepperx_container_enumerate` publish their own schema** (`prefix`,
  `maxResults`, `continuationToken`). They used to advertise `container`, `labelsFilter`, and
  `tagsFilter` and then ignore them. An agent looking for labelled objects passed those filters and
  received an unfiltered container list.
- **MCP servers report the PepperX version** in `serverInfo` instead of Voltaic's default `1.0.0`.

- **S3 ETag is now MD5-based and consistent across operations.** `GetObject`, `HeadObject`, and
  `ListObjects` all report the same ETag for a given object: a plain MD5 hex for a single-`PutObject`
  object, and the standard `hex(MD5(concat of part MD5s))-N` multipart form for a completed multipart
  object. Previously `GetObject` returned an MD5 while `HeadObject`/`ListObjects` returned the SHA-256;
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

- Containers holding immutable extents. An object is a key, a binary payload, and metadata in
  three forms: labels (flat list), tags (key-value), and a freeform JSON object.
- **PXE1 self-describing extent format.** Each file carries its own key, labels, tags, metadata
  object, and SHA-256 checksum in a header ahead of the payload, so raw storage is sufficient to
  reconstruct the metadata database.
- **Atomic replace.** Writing an existing key creates a new extent and repoints the key; last writer
  wins and in-flight readers finish safely against the old extent.
- **Dual persistence.** PostgreSQL indexes metadata for search; extent files are the system of
  record. `POST /v1.0/admin/rehydrate` verifies, repairs, or fully rebuilds the database from storage.
- **Per-container caching.** An optional in-memory read/write-through cache per container (FIFO or
  LRU, bounded by object count and memory, with a per-object admission ceiling), enabled by default
  on new containers. Reads are served from memory on a hit and validated against the active extent so
  the cache stays coherent across nodes; writes are write-through and deletes evict first. Configured
  per container via `PUT /v1.0/containers/{container}/cache`, the dashboard, or the create request;
  settings persist in the metadata database via a startup migration.

### Protocols

- **REST** (8000): the complete surface, with a generated OpenAPI document and Swagger UI.
- **S3** (8001): buckets, objects, and tags. Compatible with the AWS CLI and SDKs, including the
  AWS streaming-signature upload format.
- **WebSockets** (8002): REST-equivalent operations over one connection, correlated by `RequestId`.
- **MCP** (8003 HTTP / 8004 TCP): 16 tools for LLM agents, each publishing a full JSON Schema.
- **RESP** (6379): Redis string commands over durable storage. Any Redis client works. A database
  index maps to the container `resp{n}` by default; a container may also claim a specific RESP database
  index (`PUT /v1.0/containers/{container}/resp-index`, unique across containers) so a numeric `SELECT`
  reaches an arbitrarily named container.

All five share one namespace: an object written over any protocol is readable over the others.

### Clustering

- Stateless nodes coordinating only through PostgreSQL and shared extent storage.
- Node heartbeats with liveness tracking and janitor-based reaping.
- **Cluster-wide delete coordination.** Deletes tombstone the extent, drain in-flight read leases
  across every node, and only then destroy the payload, so a read that has begun always completes.

### Operations

- React admin dashboard: containers and objects, cross-container metadata search, capacity and
  cluster health, request history with a traffic chart, and an API explorer driven by the node's own
  OpenAPI document. Available in English, Spanish, French, German, Chinese, and Japanese.
- Request history capture with time-bucketed summaries, body truncation limits, and path exclusions.
- `GET /v1.0/admin/settings`: non-secret configuration view, deliberately omitting the database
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

PepperX is unauthenticated by design. It is backend infrastructure meant to sit behind a service
that performs its own access control. See [Security](README.md#security) before deploying.

[0.2.0]: https://github.com/jchristn/PepperX/compare/v0.1.4...v0.2.0
[0.1.4]: https://github.com/jchristn/PepperX/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/jchristn/PepperX/compare/v0.1.1...v0.1.3
[0.1.1]: https://github.com/jchristn/PepperX/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/jchristn/PepperX/releases/tag/v0.1.0
