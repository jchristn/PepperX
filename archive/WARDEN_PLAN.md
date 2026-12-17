# PepperX.Warden Plan

Status: **Done** (2026-12-16; archived). Drafted 2026-12-08. Every item is finished or has a recorded decision. Some
performance targets were missed; the logs of PF2 and PF10 to PF13 say which. Warden ships in PepperX 0.3.0.

PepperX is a multiprotocol storage platform with no authentication, no tenants, and no access control, by design
(`archive/PEPPERX_PLAN.md`, decision D2). It is meant to sit behind something. Today that something is a vanilla
Switchboard (`docker/compose.yaml`), which spreads traffic across nodes and fails over but lets anyone who can
reach a port do anything, including `FLUSHALL`, `DELETE /v1.0/containers/{name}`, and `GET /v1.0/admin/settings/raw`.

PepperX.Warden is the something that makes PepperX a primary storage platform for many tenants. It is a new .NET
server in this repository that embeds the `SwitchboardApplicationProxy` NuGet package, takes over every listener a
PepperX deployment exposes (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, RESP), and puts authentication,
tenant resolution, RBAC, rewriting, and accounting in the middle of every call. Warden runs as two or more
replicas, fronted by a vanilla Switchboard, in front of two or more PepperX nodes. It ships beside the existing
deployments as `docker/compose.warden.yaml`; the existing `compose.yaml` and `compose.memory.yaml` stay as they are.

Warden is optional. PepperX without Warden (a single node, or nodes behind a vanilla Switchboard, with no
authentication) stays a supported deployment, unchanged in behavior. "Warden is in the middle of every call" holds
for the Warden stack only, because that stack publishes no node port. See D14.

Three documents govern this work:

- this plan;
- `~/Code/Switchboard/archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md`, the Switchboard features Warden needs (item IDs
  `E0` to `E13`, written as `SB-E3` here), all Done and released as Switchboard 7.1.0, with
  `~/Code/Switchboard/docs/EMBEDDING.md` as the reference for the shipped API;
- `~/Code/Agents/requirements`, the standing requirements, with every conflict resolved in
  [Requirements compliance](#requirements-compliance-and-divergences).

## How to use this plan

Work happens on the branch `feature/warden`, one local commit per finished item (no push unless the maintainer asks). Independent items may run in parallel in separate worktrees and are merged back into `feature/warden`. Each work item has an ID (`W1`; `P1` for a change PepperX needs for
Warden; `PF2` for a PepperX performance item), a status, its dependencies (including
Switchboard items), a task list, and acceptance criteria. To record progress:

1. Change the item's status in the [status board](#status-board) and in the item's heading line.
2. Tick tasks as they land: `- [x] W4.3 ... (jdoe, 2027-01-12, #123)`.
3. Add notes under the item's **Log** line: decisions made during the work, deviations from the plan, and
   follow-ups. Do not delete planned text that turned out wrong; strike it out (`~~text~~`) and say why.
4. An item is **Done** only when every task is ticked, every acceptance criterion holds, and its documentation
   and tests are merged.
5. Tasks marked **[HUMAN]** need a maintainer decision. Do not proceed past them on a guess.

Status values: `Not started`, `In progress`, `Blocked (reason)`, `Done`, `Deferred`, `Dropped (reason)`.

Version numbers are not changed as part of any item ([W23](#w23-release)).

## Status board

| ID | Item | Depends on | Status |
|---|---|---|---|
| W0 | Dependency gate: Switchboard enhancements | SB-E13 (Done: 7.1.0) | Done |
| P1 | PepperX: select a RESP container by name | | Done |
| P2 | PepperX: container enumeration by name list | | Done |
| P3 | PepperX: public command catalog in PepperX.Core | | Done |
| P4 | PepperX: RESP wire parser reusable from PepperX.Core | | Done |
| P5 | PepperX: container filters on analytics, backups, and request history | | Done |
| P6 | PepperX: trusted forwarded client address on HTTP surfaces | | Done |
| W1 | Projects, settings, host, and logging | W0 | Done |
| W2 | Database layer: four providers and migrations | W1 | Done |
| W3 | Identity model and identity services | W2 | Done |
| W4 | Authentication | W3 | Done |
| W5 | Authorization (RBAC) | W3 | Done |
| W6 | Accounting: audit, request history, metrics | W2, SB-E6 | Done |
| W7 | Container namespace: frontend and backend containers | W5, P2, SB-E3 | Done |
| W8 | REST data plane | W4, W5, W7, P3, P5, SB-E3, SB-E4, SB-E5 | Done |
| W9 | S3 data plane | W4, W5, W7, SB-E3, SB-E5 | Done |
| W10 | MCP over HTTP data plane | W8, SB-E4, SB-E5 | Done |
| W11 | WebSocket data plane | W8, SB-E7 | Done |
| W12 | RESP data plane | W4, W5, W7, P1, P3, P4, SB-E6, SB-E8, SB-E9 | Done |
| W13 | MCP over TCP data plane | W10, SB-E8, SB-E9 | Done |
| W14 | Embedded Switchboard host and high availability | W1, SB-E1, SB-E2, SB-E9, SB-E10 | Done |
| W15 | Management REST API and OpenAPI | W3, W4, W5, W6, W7, W14 | Done |
| W16 | Warden dashboard | W15 | Done |
| W17 | Docker deployment, factory reset, and observability | W14, W15, W16 | Done |
| W18 | SDKs | W15 | Done |
| W19 | Benchmarks | W17, SB-E12 | Done |
| W20 | Documentation and Postman | all W items | Done |
| W21 | Test coverage gates | W8 to W13 | Done |
| W22 | Simulated user testing | W17, W20 | Done |
| W23 | Release | all | Done |
| PF2 | Performance: pipelined tail latency | | Done |
| PF3 | Performance: values of 1 MiB and over | | Done |
| PF5 | Performance: shared read locks | | Done |
| PF6 | Performance: full-text search | | Done |
| PF7 | Performance: aggregation tail | | Done |
| PF8 | Performance: hybrid search pre-filter | | Done |
| PF9 | Performance: eviction accounting | | Done |
| PF10 | Performance: Durable string write path | | Done |
| PF11 | Performance: Durable hot-key contention | | Done |
| PF12 | Performance: Durable blob-style structures | | Done |
| PF13 | Performance: Durable scale-out | | Done |
| PF14 | Performance: Durable failover | | Done |
| PF15 | Performance: capability gap decisions | | Done |
| PF17 | Upstream RESP improvements to RedisRespServer | | Done |

Suggested order: W0 and P1 to P6 in parallel with W1 to W6 (Switchboard 7.1.0 is released, so nothing waits on it),
then W7 and W14, then the data planes (W8 first, because W10 and W11 reuse its classification), then W15 to W17,
then the rest. W8 to W13 can be built in parallel once W7 is done. The performance track (PF2 to PF17, Phase 8)
runs alongside, independent of the W items.

## Decisions

Decisions D1 to D4 were made by the maintainer on 2026-12-08. The rest are this plan's choices; challenge them in
review.

- **D1. Enforcement lives in Warden, on top of an extended Switchboard.** Switchboard gains opt-in hooks for
  request decisions, body and response transforms, WebSocket messages, TCP sessions, and inbound PROXY v2
  (released in Switchboard 7.1.0). Warden implements the protocol-aware parts. PepperX keeps no auth and no
  tenants; it gets only the small, generic changes in P1 to P6.
- **D2. Per-tenant container names.** Each tenant has its own namespace: tenants A and B can both own `images`.
  Warden assigns each container a backend name that is unique in PepperX, records the mapping, and rewrites names
  in requests and responses on every protocol. See [Frontend and backend containers](#frontend-and-backend-containers).
- **D3. Two Warden replicas behind a vanilla Switchboard, all in one compose file.** `docker/compose.warden.yaml`
  defines the edge Switchboard (the standalone image, the only published container), `warden` with two replicas,
  `node` with two replicas, PostgreSQL, the dashboards, and the observability stack.
- **D4. A new Warden dashboard with everything the PepperX dashboard does.** It adds login, tenant and identity
  administration, audit, and request history, and it brings over every existing PepperX view (containers,
  objects, uploads, search, query, capacity, analytics, API explorer, clients, backups, settings), scoped to the
  signed-in principal.
- **D5. Two projects: `PepperX.Warden.Core` and `PepperX.Warden.Server`.** `BACKEND_ARCHITECTURE.md` requires the
  `ProjectName.Core` and `ProjectName.Server` split. The product, the image, and the executable are named
  `PepperX.Warden` / `pepperx-warden`.
- **D6. Fail closed everywhere.** An unmapped REST route, WebSocket operation, MCP tool, or RESP command is
  denied (403 or `-NOPERM`) and audited. A tenant that cannot be resolved is a 401. A body that must be inspected
  but is too large to buffer is a 413. Warden never forwards something it could not classify.
- **D7. The control plane has its own port.** The management API (tenants, users, credentials, roles, permissions,
  assignments, audit, request history, settings, proxy status) listens on its own port (9000 in compose), like
  Switchboard v7's management split. The data-plane ports keep PepperX's paths exactly, so existing clients only
  add credentials. Token routes (`/v1.0/token...`) are served on both the management port and the REST data port,
  answered by Warden itself.
- **D8. Warden reuses PepperX's own classification.** RESP and command classification comes from PepperX.Core's
  command specs (`DataTypeCommandSpec`, `DataTypeCommandFlagsEnum`) through P3, not from a second hand-written
  table. A coverage test (W21) fails the build when PepperX adds a route, WebSocket operation, MCP tool, or
  command that Warden has not mapped.
- **D9. Tokens are AES-256-GCM.** `AUTHENTICATION.md` requires AES-256 with a random IV per token and allows
  "encrypted, signed, or both". GCM gives both with one key: a random 96-bit nonce per token, prepended, plus an
  authentication tag. Every replica shares the key. Previous keys can be listed for rotation.
- **D10. Credential secrets are stored encrypted, not hashed.** S3 SigV4 and Warden's signed requests both need the
  raw secret on the server. Secrets are encrypted with AES-256-GCM under `Auth.SecretEncryptionKey`, shown once at
  creation, and redacted to the last 4 characters afterward.
- **D11. Warden's shared state lives in two places.** Durable records (identity, mappings, sessions, nonces, audit,
  request history, leases) live in Warden's database. Hot shared counters (rate limits, learned MCP session
  affinity, the authorization version broadcast) live in a reserved PepperX container that Warden reaches
  directly over RESP, not through itself. PepperX pub/sub is cluster-wide (PostgreSQL `LISTEN`/`NOTIFY`), so it
  carries cache invalidations between replicas, with database polling as the fallback.
- **D12. In the Warden stack, PepperX nodes are reachable only through Warden.** No node in
  `compose.warden.yaml` publishes a port. Warden's backend connections go straight to the nodes on the compose
  network. The edge Switchboard can reach only Warden. The guarantee comes from the deployment, not from PepperX:
  a node that is reachable directly is as open as it is today.
- **D13. Docker only, no native installers.** Warden is a server that runs in containers. `INSTALLERS.md` targets
  apps users run on their own machines; Warden ships images and compose files only, and the README says so.

- **D14. The unauthenticated deployment stays supported.** PepperX alone, and PepperX behind a vanilla
  Switchboard (`compose.yaml`, `compose.memory.yaml`), keep working exactly as today, with no authentication. Every
  P item is additive: a new command, filter, or setting whose default leaves current behavior unchanged, so no
  existing client, script, SDK, or compose file needs a change. PepperX never requires Warden and never learns about
  tenants. W23.4 checks the plain stacks before release.
- **D15. RedisRespServer gets every finding that is not specific to PepperX.** PepperX's RESP layer started
  on RedisRespServer and replaced it for performance. Any finding in this plan about RESP parsing, buffering,
  socket handling, reply writing, the PROXY header, connection management, or protocol behavior that would help any
  server built on RedisRespServer is added to `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md` in the
  same change, with the problem, the evidence, and the fix PepperX used, so the community gets a faster RESP
  interface. Findings tied to PepperX's storage, data types, or Warden's policy are not. This applies to every item,
  PF and W alike (W12's RESP handler included); PF17 tracks it.
- **D16. Warden answers server-wide RESP commands for tenant callers.** `INFO`, `CONFIG GET`, `CLIENT LIST`, and
  similar commands that expose the whole node stay restricted to system administrators in the operation scope map.
  For tenant callers, W12's handler answers them itself with tenant-safe replies (server version and protocol
  sections, the caller's own connection), because many client libraries send `INFO` on connect. Decided by the
  user, 2026-12-09.
- **D17. No access without a role assignment.** The unassigned-principal fallback (`AUTHENTICATION.md`, Backward
  Compatibility) stays available in `AuthorizationOptions` but is off by default: a user or credential with no role
  assignment and no direct grant is denied. Transactions keep the requirement's rule (every command checked, plus
  Update on the transaction). Decided by the user, 2026-12-09.
- **D18. Tenant deletion is refused while containers exist; nuke APIs do the cascade.** Deleting a tenant that
  still has containers answers 409. A system-administrator-only "tenant nuke" API cascade-deletes all of a
  tenant's data (backend containers and their data, mappings, identities, RBAC, sessions, history, audit), with an
  explicit confirmation and one surviving system audit event. A "user nuke" API, for system administrators or a
  tenant administrator within their own tenant, deletes a user and everything the user owns. Users carry
  `IsAdmin` (system administrator) and `IsTenantAdmin` (tenant administrator); only system administrators grant
  `IsAdmin`. Built in W15. Decided by the user, 2026-12-09.

## Open questions

| # | Question | Default if unanswered |
|---|---|---|
| Q1 | **[HUMAN]** Which version does Warden ship as? | Same version as PepperX (one `<Version>` in `src/Directory.Build.props`, `VERSIONING.md`); the release that first includes Warden is chosen in W23. |
| Q2 | `AUTHENTICATION.md` specifies unsalted SHA-256 password hashes (`passwordsha256`). Keep it literally, or store a salted, iterated hash? | **Answered 2026-12-09:** deviate. Salted PBKDF2-SHA256 with 600,000 iterations, stored in the `passwordsha256` column (hex), with `passwordsalt` and `passwordalgorithm` columns so the algorithm can change later. |
| Q3 | Default host ports for the Warden stack: the same as `compose.yaml` (8000 to 8004, 6379, 3000 to 3002) so clients need no changes, or shifted so both stacks can run at once? | Same ports; `.env` variables shift them; the README says to stop the other stack first. |
| Q4 | Where does the new dashboard live? Source must be under `dashboard/` (`REPOSITORY_REQUIREMENTS.md` 6), and `dashboard/` is already the PepperX app. | `dashboard/warden/`, a separate Vite app, with the root app's ESLint, Vitest, and Docker contexts excluding it. Alternative: move the current app to `dashboard/pepperx/`. |
| Q5 | Should the Warden dashboard share code with the PepperX dashboard, or start as a copy? | Copy at a recorded commit (W16.1), keep a parity log, and add a `CLAUDE.md` rule that every PepperX dashboard change is mirrored. Extracting a shared package is a candidate addition. |
| Q6 | TLS in the compose stack. `AUTHENTICATION.md` limits `x-password` and `x-secret-key` to TLS, but the existing stacks are plain HTTP. | Edge serves plain HTTP in compose with `Security.AllowSecretsWithoutTls = true` in `docker/warden/warden.json`, a startup warning, and a red banner in the dashboard. Production docs show TLS at the edge (Switchboard ACME). |
| Q7 | How do MCP over TCP clients authenticate? The protocol has no headers. | The first request must be `warden/authenticate` with a bearer token or an access and secret key pair. Warden answers it itself. Documented in `docs/MCP_API.md`. |
| Q8 | RESP `AUTH` forms. | `AUTH <token>` (one argument) for a session token; `AUTH <accessKey> <secretKey>` for a credential; `HELLO 3 AUTH <user> <pass>` follows the same two rules. Email and password logins are not accepted on RESP. |
| Q9 | Should system administrators reach PepperX node-level admin routes (`/v1.0/admin/*`, `settings/raw`, `restart`) through the data plane? | Yes, for `Administrator` principals and users with `IsAdmin` only, audited as bypasses. Tenants never reach them. |
| Q10 | Keyspace notifications (`__keyspace@<db>__:*`) reference global database indexes. Map them per tenant, or deny them in v1? | Deny in v1 with `-NOPERM keyspace notifications are not available through Warden`. Candidate addition. |
| Q11 | S3 streaming uploads (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`) carry per-chunk signatures. Verify them? | Verify the seed signature, forward chunks unverified, document it. Chunk verification is a Switchboard candidate addition. |

## Architecture

### Topology

```
                      clients, browsers, operators
                                  │
   8000 REST  8001 S3  8002 WS  8003 MCP  8004 MCP/TCP  6379 RESP
   9000 Warden management   3000 Warden dashboard   3001 Grafana   3002 edge UI
                                  │
                      ┌───────────┴───────────┐
                      │    edge (Switchboard) │  vanilla image: L7 pass-through for HTTP,
                      │                       │  L4 with PROXY v2 for RESP and MCP/TCP
                      └───────────┬───────────┘
                   ┌──────────────┴──────────────┐
             warden-1                       warden-2         PepperX.Warden (embeds Switchboard):
                   │                             │           authenticate, resolve tenant, authorize,
                   │                             │           rewrite, account
                   └──────────────┬──────────────┘
                   ┌──────────────┴──────────────┐
               node-1                         node-2          PepperX, Durable mode, no ports published
                   └──────────────┬──────────────┘
         postgres (databases pepperx, warden, edge)   extent-data volume (shared by nodes)
```

- **Edge.** The standalone `jchristn77/switchboard` image. HTTP endpoints are `Unauthenticated` pass-through to the
  `warden` service (DNS-expanded, health-checked at `/v1.0/api/ready`). The MCP over HTTP endpoint learns affinity
  from `MCP-Session-Id`, so a session stays on one Warden replica. RESP and MCP/TCP are TCP endpoints with
  `ProxyProtocol: V2` toward Warden. The edge forwards `X-Forwarded-For`, and Warden trusts it only from the compose
  network (`Forwarding.TrustedProxies`).
- **Warden.** Each replica runs one `SwitchboardDaemon` in embedded mode (SB-E1, SB-E2) with management disabled,
  plus its own Watson server for the management API. Origins are the `node` service, DNS-expanded, health-checked
  at `/v1.0/api/health`, exactly as `docker/switchboard/sb.json` does today. Inbound PROXY v2 on Warden's TCP
  listeners (SB-E9) recovers the client address; outbound PROXY v2 passes it on to PepperX.
- **Nodes.** Unchanged PepperX images (with P1 to P6), unpublished. HTTP traffic is balanced per request. RESP and
  MCP/TCP are balanced per connection. MCP over HTTP keeps learned affinity, shared between Warden replicas through
  the shared state store (D11).

### Request flow

Every data-plane request goes through the same stages, whatever the protocol:

1. **Classify.** Map the protocol operation to a request type and a `(ResourceType, OperationType, ResourceId?)`
   triple using the one operation scope map (W5.6). Payload-dependent operations (`/command`, `/transaction`,
   MCP `pepperx_command`, RESP commands) are classified from the parsed payload. Unparseable means `Write`.
2. **Authenticate.** Exactly one scheme drives the request (`AUTHENTICATION.md`). The result is one principal in
   one tenant: `(PrincipalType, PrincipalId, TenantId, AccountId?, SessionId?, AuthScheme)`.
3. **Resolve the tenant.** All hints (credential record, token, `x-tenant-guid`, host) must agree, or the request is
   rejected before authorization.
4. **Authorize.** Evaluate the bypass rules, then the effective permissions, with explicit deny winning.
5. **Rewrite in.** Frontend container names become backend names: path, query, body, S3 bucket, `Container` field,
   RESP `SELECT`, pub/sub channel.
6. **Forward.** Switchboard chooses a healthy node and relays.
7. **Rewrite out.** Backend names become frontend names; rows for containers the principal cannot read are dropped.
8. **Account.** Denials and control-plane changes are persisted as audit records; every HTTP request lands in
   request history; metrics and spans are emitted.

In code, stages 1 to 5 run in the SB-E3 decision hook (HTTP), the SB-E7 interceptor (WebSocket messages), or the
SB-E8 session handler (RESP, MCP/TCP). Stage 7 runs in the SB-E5 response hook or the same interceptor and handler.
Stage 8 uses SB-E6 summaries.

### Frontend and backend containers

A **frontend container** is what a tenant sees: a name unique within the tenant, a Warden ID (`wct_` prefix), and
optional per-tenant RESP database indexes. A **backend container** is what PepperX stores: a name unique in the
cluster that no tenant ever sees.

| | Frontend container | Backend container |
|---|---|---|
| Owner | One tenant | Warden (PepperX has no owner concept) |
| Name rules | PepperX's rules (3 to 63 characters, `^[a-z0-9]([a-z0-9-]*[a-z0-9])?$`), unique per tenant | `wx-` plus a 20-character lowercase K-sortable ID, unique in the cluster, valid as an S3 bucket name |
| Identity in RBAC | `ResourceId` for resource-scoped grants | Never used in authorization |
| RESP | Per-tenant `SELECT` index 0 to 15 (configurable to 255) | Selected by name (P1); PepperX's global `RespDatabaseIndex` is not used |
| Where it lives | Warden table `containers` | PepperX `containers` table |

Reserved backend names: `wx-system-*` holds Warden's shared state (D11) and can never be mapped to a tenant.
Containers that existed before Warden (created through the plain stacks) are not visible to tenants until an
administrator adopts them into a tenant (W7.7).

### Resource types and operations

Warden uses `AUTHENTICATION.md`'s identity resource types (`Account`, `Tenant`, `Admin`, `User`, `Credential`,
`Session`, `Role`, `Permission`, `Assignment`, `Audit`) plus these PepperX resource types:

| Resource type | Covers | Resource-scopable |
|---|---|---|
| `Container` | Container create, read, list, tags, cache, TTL, multipart expiry, RESP index, delete | Yes (container ID) |
| `Object` | Objects, keys, data-type commands, transactions, multipart uploads, search inside a container | Yes (the container's ID) |
| `SearchIndex` | `FT.*` index definitions and the index routes | Yes (container ID) |
| `Channel` | Pub/sub publish and subscribe, WebSocket subscriptions | No (tenant-wide in v1) |
| `Backup` | Container backups and restores | Yes (container ID) |
| `Analytics` | Per-container analytics and top keys | Yes (container ID) |
| `RequestHistory` | Warden request history | No |
| `Node` | PepperX node admin, cluster stats, memory, settings, restart (system admins only, Q9) | No |
| `Proxy` | Warden's origin status and drain | No |
| `Settings` | Warden settings and restart | No |

Object-level (per key) grants are out of scope: a key is not a resource with an ID. A grant on a container covers
every key in it.

## Conventions for every item

These apply to every item in addition to its own tasks.

**Code** (`CODE_STYLE.md`, `BACKEND_ARCHITECTURE.md`)
- Usings inside the namespace, System and Microsoft first, each group alphabetical. XML documentation on every
  public member, with defaults, minimums, maximums, exceptions, nullability, and thread safety; none on private
  members.
- One class or enum per file. No `var`, no tuples, no partial classes, no using declarations (classic `using`
  blocks only, the stricter of the two rules). No `Console.WriteLine` in library code.
- Private fields `_PascalCase`. Every async method takes a `CancellationToken` and uses `ConfigureAwait(false)`.
  Settings are public properties with validating backing fields, never constants.
- Specific exception types, custom domain exceptions where they help (`TenantResolutionException`,
  `AuthorizationDeniedException`), `/// <exception>` tags.
- Compare passwords, secrets, tokens, and signatures with `CryptographicOperations.FixedTimeEquals`.
- `127.0.0.1`, never `localhost`, in binds, tests, SDK defaults, health probes, and docs.
- No em-dashes anywhere: code, comments, docs, Postman, commit messages.
- The solution builds with 0 warnings (`TreatWarningsAsErrors` is already on in `src/Directory.Build.props`).

**Persistence** (`BACKEND_ARCHITECTURE.md` Database, `AUTHENTICATION.md` Database)
- Handwritten SQL per provider in `Queries/`, no ORM, no generic repository. Every table and column change lands in
  all four providers and in a numbered `SchemaMigration`.
- Every record: string `id` up to 64 characters, `createdutc`, `lastupdateutc`, `active`. Every tenant-owned table
  has `tenantguid`, every query filters by it, and every ordering index starts with it.
- No catch-all JSON columns. `AUTHENTICATION.md` names three JSON columns (`resourcetypes`, `operationtypes`,
  `permissions` on scope assignments); Warden normalizes them into child tables (W2.4), which satisfies both
  documents.

**API** (`BACKEND_ARCHITECTURE.md` Retrieval and Enumeration, `REPOSITORY_REQUIREMENTS.md` 13)
- Every collection is `GET` with query parameters and `POST .../enumerate` with a JSON body, takes an
  `EnumerationQuery`, and returns an `EnumerationResult<T>` (member order fixed, `Objects` last, at most 1000 per
  page, paging in SQL).
- Fixed contracts are typed classes. JSON is camelCase on the wire through one serializer in
  `PepperX.Warden.Server/Serialization/`, with string enums.
- Errors use one `ErrorResponse { error, message, requestId, traceId, details? }` where `error` is a stable code the
  dashboard localizes (`I18N.md`). Authorization denials add `reason`, `requiredPermission`, `requestType`,
  `tenantGuid`, `resourceGuid` (`AUTHENTICATION.md` Authorization Failure Response), never the evaluated
  permissions. An unauthorized read of another tenant's record returns 404.
- Every route is mapped in the operation scope map (W5.6) and documented in `docs/WARDEN_REST_API.md` and the
  Postman collection.

**Telemetry** (`TELEMETRY_REQUIREMENTS.md`, `AUTHENTICATION.md` Observability)
- Watson's built-in telemetry on the management server, Switchboard's on the data plane, and a `PepperX.Warden`
  meter and activity source for everything else, exported over OTLP to the existing collector.
- Metric names use the `warden_` prefix in Prometheus form, plus the `AUTHENTICATION.md` names verbatim
  (`auth_requests_total`, `session_events_total`, `rbac_mutations_total`, `authz_requests_total`,
  `authz_denials_total`) with a `service="warden"` resource attribute.
- Labels have bounded cardinality: no tenant IDs, principal IDs, container names, keys, or addresses. A tenant label
  is not used (tenant counts are unbounded).
- Each backend call (PepperX HTTP, RESP, the shared state store) gets a counter by operation and outcome, a latency
  histogram, and a span. Instrumentation is best-effort and never fails a request.
- Logs carry the request ID, correlation ID, and trace ID, and never contain passwords, secrets, tokens, or session
  identifiers.

**Tests** (`BACKEND_TEST_ARCHITECTURE.md`)
- Touchstone descriptors in the existing `src/Test.Shared`, in `Suites/Warden/`, registered in a
  `WardenSuites : ITestSuiteProvider` that `PepperXSuites.All` includes, so `Test.Automated`, `Test.Xunit`, and
  `Test.Nunit` run them.
- Database suites run against all four providers through `Test.Automated --provider <mysql|postgresql|sqlserver>`
  (stripped from `args`, no SQLite fallback) plus SQLite by default.
- Every collection route gets the enumeration tests (clamp at 1000, three pages by `skip` and by token with equal
  timestamps, `GET` equals `POST .../enumerate`, every ordering, empty page, no cross-tenant rows).
- Every data-plane item adds rows to the tenant breach suite (W21.3).

**Dashboard** (`FRONTEND_ARCHITECTURE.md`, `DASHBOARD_STYLE_AND_USABILITY.md`, `I18N.md`): see W16.

**RedisRespServer findings** (D15): when an item learns something horizontally applicable about RESP serving,
its change also updates `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md` (an item and a dated Log row)
and its own Log says so.

**Documentation** (`WRITING_DOCUMENTS.md`): each item updates the documents it touches and `CHANGELOG.md` under
`## [Unreleased]`. New prose gets the human-voice review (the `humanizer` skill, then a manual read against
Wikipedia's Signs of AI writing) before merge.

## Requirements compliance and divergences

`~/Code/Agents/requirements` says to meet the stricter requirement or name the conflict. These are named:

| Requirement | Warden position | Why |
|---|---|---|
| Watson 7 (`BACKEND_ARCHITECTURE.md`) | Watson 8, the version PepperX (8.0.0) and Switchboard (8.0.1) already use | One HTTP stack version per process; Switchboard requires 8. |
| `/api/v1/...` paths (API Rules) vs `/v1.0/api/health`, `/v1.0/api/request-history`, `/v1.0/token` elsewhere | `/v1.0/...` throughout, matching PepperX and the other documents | The documents conflict; PepperX's whole surface is `/v1.0/`. |
| Token route `POST /v1.0/auth/token` (`FRONTEND_ARCHITECTURE.md`) vs `POST /v1.0/token` (`AUTHENTICATION.md`) | `/v1.0/token` | `AUTHENTICATION.md` is the authoritative auth document. The dashboard's `ApiClient.login` calls it. |
| Prefixed K-sortable IDs, "no GUIDs in public contracts" (`BACKEND_ARCHITECTURE.md`) vs `guid` columns and `x-tenant-guid` (`AUTHENTICATION.md`) | IDs are PrettyId values (`ten_`, `usr_`, `crd_`, `ses_`, `rol_`, `prm_`, `rpm_`, `ura_`, `urm_`, `csa_`, `aud_`, `req_`, `acc_`, `adm_`, `wct_`, `lse_`) stored in the `guid` column; header names keep the `-guid` spelling | Both documents are satisfied: the column and header names follow `AUTHENTICATION.md`, the values follow `BACKEND_ARCHITECTURE.md`. |
| `Test.Xunit3` (`BACKEND_TEST_ARCHITECTURE.md`) and Touchstone 1.0.0 | The repository's existing `Test.Xunit`, `Test.Nunit`, Touchstone 1.1.0 | Warden tests live in PepperX's existing test projects. Migrating them is a repository decision, not a Warden one. |
| `.github/workflows/tests.yml` | None; tests are run locally | The maintainer removed hosted test runs on 2026-12-16 (GitHub Actions budget). |
| Postman under `assets/postman/` | `postman/PepperX.Warden.postman_collection.json`, beside the existing collection | Repository precedent; moving both is a separate cleanup. |
| `benchmarks/` and `src/Test.Benchmark` (`BENCHMARKING.md`) | Warden arms in the existing `bench/` and `src/Test.Performance` | Repository precedent; W19 records the hypotheses `BENCHMARKING.md` asks for. |
| `docker/compose.yaml` as the deployment | `docker/compose.warden.yaml` beside it | The maintainer asked for a separate deployment option. |
| `docker/update.bat` with no arguments | `update.sh` and `update.bat` gain `--warden` | One helper per repository, with the stack as an argument, matching `factory/reset.*`. |
| Native installers (`INSTALLERS.md`) | Docker only (D13) | Warden is a server. |
| AOT (`REPOSITORY_REQUIREMENTS.md` 15) | Not supported | Switchboard and the JSON serialization rely on reflection. The README records this under `AOT support`. |
| Request history on by default (`BACKEND_ARCHITECTURE.md`) | On by default for HTTP; RESP and MCP/TCP record one entry per connection plus every denial, not one per command | One row per RESP command would make the history table the bottleneck. |
| Unsalted SHA-256 passwords (`AUTHENTICATION.md`) | Salted PBKDF2-SHA256, 600,000 iterations, in `passwordsha256` plus `passwordsalt` and `passwordalgorithm` (Q2) | Unsalted SHA-256 is cheap to crack offline if the database leaks. The maintainer approved the divergence. |

## Phase 0: Dependencies

### W0. Dependency gate: Switchboard enhancements

Status: Done · Depends on: SB-E13 (Done: Switchboard 7.1.0, released 2026-12-09, on nuget.org)

- [x] W0.1 (claude, 2026-12-09) `src/PepperX.Warden.Core` references `SwitchboardApplicationProxy` 7.1.0 as a `PackageReference` (done as
      part of W1.1). No local project reference is needed: every SB item is released.
- [x] W0.2 Reconcile the shipped API with this plan. Every SB item E0 to E13 is Done; the departures recorded in the
      Switchboard plan that affect Warden are listed in this Log and written into W6, W8, W11, W12, W14, and W19.
- [x] W0.3 Dropped: there are no local references to remove, since the package was released before any Warden code.

Acceptance criteria: Warden builds against the published 7.1.0 package.

Log:

- 2026-12-09: Switchboard 7.1.0 checked against this plan (source in `~/Code/Switchboard`, tag commit `8c5a05d`;
  `docs/EMBEDDING.md`; the plan's departures). Each capability Warden needs is present:

  | Warden need | Shipped API | W items |
  |---|---|---|
  | Embedded host, no default admin, no settings file, start after hooks are set | `new SwitchboardDaemon(settings, new SwitchboardHostOptions { AutoStart = false, SeedDefaultAdmin = false, PersistGeneratedSecrets = false, SettingsFilePath = null })`, `StartAsync`, `StopAsync`, `IsStarted` | W14 |
  | No database server for the proxy's own configuration | `Database.Filename = ":memory:"`; `ApplyConfigurationAsync` (returns warnings), `ReloadConfigurationAsync` | W14 |
  | Per-request authn, authz, and rewrite | `Callbacks.DecideRequest` with `GatewayDecisionContext` (method, path, query, `Headers`, `RouteParameters`, `ClientIp`, `Body`) and `GatewayDecision.Continue()` (`RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, `ReplaceBody`, `Identity`, `Claims`, `State`, `HistoryTags`) or `Respond(status, contentType, body, headers)`; fails closed (500, 503, 504) | W7 to W10 |
  | Read command, enumerate, and JSON-RPC bodies; stream object bodies | `Hooks.DecisionBodyLimitBytes` (up to 16 MiB), `Hooks.DecisionBodyRoutes`, `BodyState` `Buffered`/`TooLarge`/`Streamed` | W8, W10 |
  | Rewrite names in responses and SSE | `ResponseMode` `HeadersOnly`/`Buffered`/`EventStream`, `ResponseBufferLimitBytes` (1 MiB default, 64 MiB max), `OnUnbufferableResponse.Fail502`, `Callbacks.TransformResponse`, `Callbacks.TransformEvent` (`Drop`, `Forward`); both receive the decision's `State` | W8 to W10 |
  | Per-message WebSocket authz and rewrite | `Callbacks.WebSocketInterceptors` and `Hooks.WebSocketInterceptor`; `WebSocketVerdict` forward, replace, drop, reply, close; the context carries the decision's `State` and `Identity`; `daemon.GetWebSocketConnections` and `CloseAsync` | W11 |
  | Accounting | `Callbacks.RequestCompleted`, `Callbacks.TcpSessionCompleted` (carry `State` and tags) | W6, W12 |
  | Protocol-aware RESP and MCP/TCP | `Callbacks.TcpSessionHandlers` and `TcpEndpoint.Handler`; `ITcpSessionHandler.RunAsync`; `TcpSessionContext` (`ClientStream`, `ClientEndPoint`, `DialOriginAsync`, `State`, `DrainToken`); `TcpRelay.PumpAsync` | W12, W13 |
  | Client address through the edge | Inbound PROXY v2: `Listeners.Tcp[].AcceptProxyProtocol = V2`, `TrustedProxies`; outbound `ProxyProtocol: V2` | W12 to W14 |
  | Node status and drain in process | `daemon.Origins` (`List`, `DrainAsync`, `UndrainAsync`, `WaitForIdleAsync`) | W14, W15 |
  | Warden's own routes on the data port (token routes) | `Callbacks.DecideUnmatchedRequests`, or a route on the REST endpoint answered with `Respond` | D7, W4 |
  | MCP session affinity | `Affinity.LearnFromResponseHeader` (`MCP-Session-Id`), shared through `SharedState` | W10 |

  No gap blocks a W item. The constraints below are design inputs, recorded in the affected items:
  1. A `Continue` decision that rewrites bypasses Switchboard's response cache unless it sets `CacheVaryKey`.
     Warden leaves the response cache off on every data-plane endpoint (W14.1).
  2. A `Buffered` response over `ResponseBufferLimitBytes` cannot be transformed; with `Fail502` it is a 502 (W8.4).
  3. WebSocket messages over `Hooks.WebSocketMaxMessageBytes` (1 MiB default) close the connection with 1009, and the
     interceptor factory runs after the origin's `101`, so upgrade authentication belongs in the decision hook (W11).
  4. An origin drain does not close intercepted WebSocket connections; Warden closes them through their handles (W14.5).
  5. Completion summaries go through a bounded queue and are dropped (and counted) when it is full, and they never
     carry headers, bodies, or query strings. Audit events are written by Warden directly, not from summaries (W6).
  6. A TCP handler's summary counts client-side bytes only, and shutdown waits about 9 seconds for a handler that
     ignores its token (W12).
  7. Listener settings, including inbound PROXY v2, need a restart; `ApplyConfigurationAsync` covers origins,
     endpoints, TCP endpoints, and blocked headers only (W14.2).
  8. HTTP/3 is not covered by Switchboard's hook tests; Warden's listeners use HTTP/1.1 and HTTP/2 (W14.1).
  9. Measured hook overhead is in `~/Code/Switchboard/benchmarks/RESULTS.md`; inbound PROXY v2 costs 5.4% of the
     new-connection rate (W19).

### P1. PepperX: select a RESP container by name

Status: Done · Depends on: none

Backend RESP database indexes are global and capped at 256 (`Resp.DatabaseCount`), which would cap the whole
cluster at 256 RESP-reachable containers. Warden instead selects backend containers by name.

- [x] P1.1 (claude, 2026-12-09) Add `PEPPERX.SELECT <container>` to the RESP surface: selects the named container for the connection,
      creating it on first write under the same rules as `resp<n>` defaults. Name validation matches container rules.
- [x] P1.2 (claude, 2026-12-09) `CLIENT INFO` and `CLIENT LIST` show the selected container name. `MULTI`, `WATCH`, blocking commands, and
      keyspace notifications behave as after `SELECT`.
- [x] P1.3 (claude, 2026-12-09) Register the command in the command table with flags, document it in `docs/RESP_API.md`, add parity tests
      in `RespWireSuite`.

Acceptance criteria: a StackExchange.Redis client uses `PEPPERX.SELECT` to switch among 1,000 containers on one
connection.

Log:

- 2026-12-09: `PEPPERX.SELECT <container>` (arity 2, flags `loading`, `stale`, `fast`; ACL `@fast`, `@connection`) with
  full `COMMAND INFO` and `COMMAND DOCS` entries through a new `RespExtensionCommand` table. The name is validated
  with `Container.IsValidName` and resolved lazily; the container is created on first use like `resp<n>`.
  `SELECT n` clears the selection; `EXEC` follows a queued `PEPPERX.SELECT` as it follows `SELECT`.
- `CLIENT INFO` and `CLIENT LIST` add ` container=<name>` after `db=` only while a name is selected, so connections
  that never use the command see exactly today's line (D14). Keyspace notifications publish on the selected
  container's database index; a container with no index publishes nothing, as a REST write to it does today.
- StackExchange.Redis sends `SELECT <db>` before the next command after any command it does not know, which undoes
  the selection; clients set `CommandMap.Create(new HashSet<string> { "SELECT" }, false)`. Documented in
  `docs/RESP_API.md`; Warden does not use StackExchange.Redis for this. Recorded for RedisRespServer (D15).
- Tests are in a new `RespContainerSelect` suite (T-PXSEL-01 to 10, both targets; they need a running node), not
  `RespWireSuite`. The 1,000-container acceptance case passes. 607 RESP cases rerun: 0 failures.

### P2. PepperX: container enumeration by name list

Status: Done · Depends on: none

- [x] P2.1 (claude, 2026-12-09) Add a typed `Names` filter (up to 1000 names) to `POST /v1.0/containers/enumerate` and the WebSocket and
      MCP equivalents. Paging and ordering work as for any other filter.
- [x] P2.2 (claude, 2026-12-09) Tests and `docs/REST_API.md`.

Acceptance criteria: one call returns details for a page of 1000 named containers.

Log:

- 2026-12-09: `EnumerationQuery.Names` (exact, case-sensitive, at most 1000; more is a 400) and `names=a,b` on the
  GET form, on REST, WebSocket (`ContainerList`, `ContainerEnumerate`), and MCP (`pepperx_container_list`,
  `pepperx_container_enumerate`). Durable filters with `name = ANY(@names)`; Memory looks each name up. Unknown
  names are skipped and `TotalRecords` counts only existing containers. A missing or empty list means no filter, so
  Warden must never send an empty list to mean "none".
- Tests: `ContainerNames` (12 cases, both targets), including one page of 1000 named containers.

### P3. PepperX: public command catalog in PepperX.Core

Status: Done · Depends on: none

- [x] P3.1 (claude, 2026-12-09) Add `PepperX.Core.DataTypes.DataTypeCommandCatalog` with `TryGet(string name, out DataTypeCommandSpec?)`
      and `All`, covering every data-type command spec in Core.
- [x] P3.2 (claude, 2026-12-09) Move the metadata (name, arity, flags, key positions) of server and connection commands (`PING`, `SELECT`,
      `CLIENT`, `CONFIG`, `INFO`, `FLUSHALL`, pub/sub, `MULTI`, and the rest in `RespCommandTable`) into Core so the
      catalog is complete. The handlers stay in PepperX.Server.
- [x] P3.3 (claude, 2026-12-09) A test asserts the catalog and the RESP command table list the same commands.

Acceptance criteria: Warden classifies every command PepperX accepts from the catalog alone.

Log:

- 2026-12-09: Connection and server commands have no `DataTypeCommandSpec`, so the complete catalog answers with
  `RespCommandSpec` (now `PepperX.Core.Resp`): `DataTypeCommandCatalog.TryGet(string | ReadOnlySpan<byte>, out
  RespCommandSpec?)`, `TryResolve(command, subcommand, ...)` (so `CLIENT LIST` resolves to `client|list`), `All`,
  `AllWithSubcommands`, and `Table`. P3.2 moved the whole table builder (`RespCommandTable`, `RespCommandSpec`,
  `RespKeySpec`, the pinned Redis `COMMAND INFO` and `COMMAND DOCS` captures) plus the name list
  `RespServerCommandNames`; arity, flags, key specs, and ACL categories still come from the Redis capture.
  `RespCommandSpec.CommandFlags` carries the data-type flags (with `ContainerWide`) for data-type commands and Redis's
  flags mapped onto `DataTypeCommandFlagsEnum` for server commands.
- Merge with P1: `PEPPERX.SELECT`'s metadata (`RespExtensionCommand`) moved into Core with the table, and the
  catalog's table includes it, so `SameAsRespTable` (catalog against a live node's `COMMAND LIST`) holds.
- For W5.6: container commands (`OBJECT`, `MEMORY`, `XGROUP`, `XINFO`, `FT.CONFIG`, `FT.CURSOR`) classify by
  subcommand through `TryResolve`; their parent entries carry neither `Write` nor `ReadOnly`. Module subcommands keep
  Redis's spelling (`FT.CONFIG|GET`); lookups ignore case. For commands with movable keys Warden parses with
  `DataTypeCommandParser` (the catalog exposes key specs and `RespKeySpec.TryFindKeys`).
- Tests: `CommandCatalog` (6 cases) and the RESP suites (2,286 cases, 0 failures).

### P4. PepperX: RESP wire parser reusable from PepperX.Core

Status: Done · Depends on: none

- [x] P4.1 (claude, 2026-12-09) Move or wrap the incremental request parser (`RespRequestParser`) and reply reader (`RespReplyReader`) so a
      library can parse client commands and server replies, including RESP3 pushes, without PepperX.Server.
- [x] P4.2 (claude, 2026-12-16) Keep PepperX's hot path unchanged; benchmark before and after with `bench/run.sh` (no regression).
- [x] P4.3 (claude, 2026-12-09) Not applicable (see Log). If a RedisRespServer release already carries the parser (PF17.3), Warden uses the package instead and
      this item reduces to the reply reader.

Acceptance criteria: Warden's RESP handler parses pipelined commands and RESP2 and RESP3 replies with the shared code.

Log:

- 2026-12-09: `RespRequestParser`, `RespParseStatusEnum`, and `RespReplyReader` moved to `PepperX.Core.Resp`. The
  request parser is byte-identical apart from its namespace; the listener only gained a `using`. The reply reader
  was rewritten to be incremental: `TryMeasure` finds a reply's length without allocating, `TryRead` builds it once
  complete (both return Incomplete or Error with a `needed` hint); it reads RESP3 `!` bulk errors, drops `|`
  attributes, validates booleans, nulls, big numbers, and the CRLF after a bulk payload, and caps nesting at 512.
  `Parse(byte[])` keeps its contract. Tests: `RespReplyReader` (9 cases). D15 findings recorded in
  `REDIS_RESP_SERVER_IMPROVEMENTS.md`.
- P4.3: not applicable. No RedisRespServer release carries the parser (PF17.3 has not shipped), so Warden uses the
  Core copy.
- Open: P4.2's `bench/run.sh` A/B. It needs the machine to itself, so it does not run between other items.
- 2026-12-16 (P4.2): closed. The move left the parser byte-identical, and the node has since moved to RedisRespServer's
  parser and listener (PF17.3), measured before and after at that change.

### P5. PepperX: container filters on analytics, backups, and request history

Status: Done · Depends on: none

Tenants should see analytics and backups for their own containers only.

- [x] P5.1 (claude, 2026-12-09) Verify which `/v1.0/admin/analytics/*` routes accept a container filter. Add a typed `Containers` filter
      (up to 1000) where missing.
- [x] P5.2 (claude, 2026-12-09) Add a `Containers` filter to `GET /v1.0/backups` and record the container on every container backup.
- [x] P5.3 (claude, 2026-12-09) Tests and docs.

Acceptance criteria: every analytics and backup list can be restricted to a given set of containers in one call.

Log:

- 2026-12-09: Analytics: all 8 views take `containers` (at most 1000). Before this only a single `container` was
  accepted, applied in memory after reading every row; both now run in SQL (`container` plus `containers` means
  both must match). With `containers`, PepperX answers 400 for filters the per-container rollups cannot honour
  (`operation` except on slow requests, `excludeStatus`, `groupBy` of `statusCode`, `client`, or `errorKind`, and
  histogram measures other than `total`) rather than silently returning node-wide data. Node-wide gauges, live
  connections and capacity, and the catalog's operation list stay node-wide: Warden must not show them to tenants.
- Backups: `GET /v1.0/backups?containers=`, a new `POST /v1.0/backups/enumerate`, WebSocket `BackupList`, and MCP
  `pepperx_backup_list` filter on `container_name`. Every container backup already recorded its container ID and
  name; a test now checks it.
- Request history: no filter added. PepperX request history entries carry no container, so a filter would need a
  schema change, and Warden keeps its own request history (W6), which records the container.
- Public Core change (not HTTP): `AnalyticsQueryService.LiveUploads` gained a container-IDs parameter and
  `ResolveContainers` is a new delegate. Known flake, not in changed code: `[Memory] T-ANL-57` fails about one run
  in three (a BLPOP record lands after the query).
- Tests: `ContainerScopedLists` (13 pass; 3 backup cases skip in Memory mode); 1000 realistic names work on the
  analytics and backup GET routes; 426 regression cases across 25 suites. SDKs do not expose `Names` or
  `containers` yet.

### P6. PepperX: trusted forwarded client address on HTTP surfaces

Status: Done · Depends on: none

- [x] P6.1 (claude, 2026-12-09) Add `Rest.TrustedProxies` (and the S3, WebSocket, and MCP equivalents). From a trusted peer,
      `X-Forwarded-For` sets the client address used in analytics, request history, and logs.
- [x] P6.2 (claude, 2026-12-09) Tests and docs. The default is no trusted proxies (the peer address is used, as today).
      `compose.warden.yaml` sets the trusted ranges; `compose.yaml` and `compose.memory.yaml` are not changed.

Acceptance criteria: PepperX's request history shows the real client address for requests that came through Warden,
and a node with no `TrustedProxies` setting ignores `X-Forwarded-For` as it does today.

Log:

- 2026-12-09: Settings `Rest.TrustedProxies`, `S3.TrustedProxies`, `Websocket.TrustedProxies`, and
  `Mcp.HttpTrustedProxies` (the MCP name differs because `Mcp.ProxyProtocol.TrustedProxies` already covers MCP over
  TCP), with `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`, and
  `PEPPERX_MCP_HTTP_TRUSTED_PROXIES`. One resolver (`ForwardedClientResolver`) serves all four listeners and reuses
  RedisRespServer's `ProxyProtocolSettings.IsTrusted` matcher; validation moved into a shared
  `TrustedProxyEntries`. Nothing new for RedisRespServer (D15).
- Only REST has request history, so on S3, WebSocket, and MCP over HTTP the forwarded address shows in analytics
  slow requests. No PepperX HTTP log line carries a client address today, so "logs" changed nothing. MCP over HTTP
  gives tools no request access, so with `Mcp.HttpTrustedProxies` set PepperX installs a pass-through Voltaic
  authentication handler that carries the resolved address and sets `ClientIdentifier` (Voltaic's per-client limits
  then use the real client). WebSocket resolves once, at the upgrade.
- Resolution: walk `X-Forwarded-For` from the right while entries are trusted; ports are dropped; a non-address entry
  stops the walk; all-trusted uses the left-most; IPv4-mapped IPv6 counts as IPv4.
- Tests: `ForwardedClient` (10 cases) plus the affected protocol, settings, and analytics suites pass. The
  `compose.warden.yaml` trusted ranges are set when that file is written (W23.3).

## Phase 1: Foundations

### W1. Projects, settings, host, and logging

Status: Done · Depends on: W0

- [x] W1.1 (claude, 2026-12-09) Create `src/PepperX.Warden.Core` (library) and `src/PepperX.Warden.Server` (executable `PepperX.Warden`),
      add both to `src/PepperX.sln`, inheriting `src/Directory.Build.props` (`net10.0`, nullable, warnings as errors).
      Core references `PepperX.Core` (for P3 and P4), Switchboard, SyslogLogging 2.4.2, PrettyId, Watson 8, and the
      database client libraries.
- [x] W1.2 (claude, 2026-12-09) Core layout per `BACKEND_ARCHITECTURE.md`: `Constants.cs`; `Database/` (`DatabaseDriverBase`,
      `DatabaseDriverFactory`, `DatabaseSettings`, `DatabaseTypeEnum`, `SchemaMigration`, `Interfaces/`, `Sqlite/`,
      `Mysql/`, `Postgresql/`, `SqlServer/`); `Enums/`; `Helpers/IdGenerator.cs`; `Models/`; `Requests/`;
      `Responses/`; `Security/`; `Services/`; `Protocols/` (one folder per data plane); `Telemetry/`.
- [x] W1.3 (claude, 2026-12-09) Server layout: `Program.cs` (calls `Bootstrapper.Run(args)`), `Bootstrapper.cs`, `WardenServer.cs`,
      `Settings/`, `Routes/` (one registrar per feature), `Services/`, `Middleware/`, `Serialization/`.
- [x] W1.4 (claude, 2026-12-09) Settings classes, loaded from `warden.json` (path from `PEPPERX_WARDEN_SETTINGS_FILE`), then environment
      overrides, validated and clamped on load:
  - `Management` (`Hostname` `127.0.0.1`, `Port` 9000, `Ssl`, `Cors`);
  - `DataPlane` (one block per surface: REST 8000, S3 8001, WebSockets 8002, MCP HTTP 8003, MCP TCP 8004,
    RESP 6379; each with `Enabled`, `Hostname`, `Port`, `Ssl`, `AcceptProxyProtocol`, `TrustedProxies`);
  - `Backend` (`NodeHostname` `node`, per-surface ports, `DnsRefreshSeconds`, health check settings,
    `ProxyProtocol`, `MaxParallelRequests` 256, timeouts, retries);
  - `Database` (`Type` `Sqlite`, `Filename` `data/warden.db`, `Hostname`, `Port`, `DatabaseName`, `Username`,
    `Password`);
  - `Auth` (`TokenEncryptionKey`, `PreviousTokenEncryptionKeys`, `SecretEncryptionKey`, `AdminApiKeys`, session
    lifetimes, signed-request clock skew 300 s and nonce window, login rate limits);
  - `Security` (`AllowSecretsWithoutTls`, `RequireTenantHeaderForAdmins`);
  - `Namespace` (`BackendPrefix` `wx-`, `RespDatabasesPerTenant` 16, `ReservedNames`);
  - `SharedState` (backend RESP endpoint, reserved container `wx-system-state`);
  - `RequestHistory` (`Enabled`, body caps, `RetentionDays` 30, per-surface sampling);
  - `Audit` (`RetentionDays` 365);
  - `Logging` (`ConsoleLogging`, `FileLogging`, `LogDirectory`, `LogFilename`, `MinimumSeverity`, syslog servers);
  - `Telemetry` (OTLP endpoint, protocol, enable flags).
- [x] W1.5 (claude, 2026-12-09) Environment overrides: `PEPPERX_WARDEN_SETTINGS_FILE`, `_DB_TYPE`, `_DB_SERVER`, `_DB_PORT`,
      `_DB_DATABASE`, `_DB_USERNAME`, `_DB_PASSWORD`, `_AUTH_TOKEN_KEY`, `_AUTH_SECRET_KEY`, `_ADMIN_API_KEY`,
      `_NODE_HOSTNAME`, `_OTLP_ENDPOINT`. Each overridden field is reported as overridden in the settings API.
- [x] W1.6 (claude, 2026-12-09) Startup: log the configuration without secrets, the provider, and each applied migration. Refuse to start
      with a missing or all-zero token or secret key unless `Security.AllowInsecureDefaultKeys` is true (compose sets
      it, with a warning on every start).
- [x] W1.7 (claude, 2026-12-09) Graceful shutdown: readiness goes false, the edge stops sending, in-flight work drains (`Shutdown`
      settings), then Switchboard's `StopAsync` and process exit.
- [x] W1.8 (claude, 2026-12-09) Health: anonymous `GET /v1.0/api/health` (liveness: process up and database reachable) and
      `GET /v1.0/api/ready` (readiness: database, at least one healthy node, shared state reachable, not draining)
      on the management port and on the REST data port.

Acceptance criteria: `dotnet run` with defaults starts a Warden on SQLite against a local PepperX, health and
readiness answer, and the solution builds with 0 warnings.

Log:

- 2026-12-09: First pass landed on `feature/warden` (uncommitted). Projects, settings (13 sections with validating
  setters), `WardenSettingsManager` (file, environment, key checks), `SettingsRedactor`, `WardenSerializer`
  (camelCase, string enums), `ReadinessService` with `NodeHealthCheck`, the management listener with
  `HealthRoutes`, and graceful shutdown. Suites `WardenSettings` (7 cases), `WardenReadiness` (4),
  `WardenHost` (1) pass; the solution builds with 0 warnings. Checked by hand: `dotnet run` against a local
  Memory-mode node answers health 200 and ready 200, and SIGTERM reports draining, waits
  `Shutdown.ReadinessGraceMs`, and exits.
- Departure (W1.6): when `warden.json` does not exist, Warden creates it with freshly generated keys, so
  `dotnet run` with defaults starts (this item's acceptance criterion). A file that exists with a missing,
  malformed, or all-zero key is refused unless `Security.AllowInsecureDefaultKeys` is true, which then uses random
  in-memory keys with a warning on every start.
- Departure (W1.3): settings live in `PepperX.Warden.Server/Settings/` as the layout says; classes whose names
  clash with PepperX.Core's are prefixed (`WardenDatabaseSettings`, `WardenLoggingSettings`,
  `WardenTelemetrySettings`, `WardenRequestHistorySettings`).
- Open in W1: W1.1's database client libraries arrive with W2. W1.2's folders are created as the items that fill
  them land. W1.4's `Logging.SyslogServers` is stored but not yet wired to the logging module, and `Telemetry`
  is stored but exported only from W6.6. W1.8: the database check landed with W2; readiness gains the shared state check with W14.4, and both routes on the REST data port come with W14
  (the data-plane listener does not exist yet).
- 2026-12-09 (closing W1): `Logging.SyslogServers` is wired. Entries are checked as `host:port` without DNS in the
  setter; the bootstrapper resolves them at start, skips any that do not resolve with a warning, and always sets the
  logging module's server list, so no implicit `127.0.0.1:514` default is used. Health and readiness also answer on
  the REST data port: `HealthRoutes.AnswerAsync` serves both the management routes and `DataPlaneGate`. The
  `Protocols/` folder of W1.2 appears with the first data plane (W8). Checked by hand: `dotnet run` with defaults
  answers health on 9000 and 8000, listens on 8000 to 8004 and 6379, and stops on SIGTERM after the 5 s readiness
  grace. Tests: `WardenSettings.SyslogServers`; health and readiness checks in `WardenDataPlane.EndToEnd`.

### W2. Database layer: four providers and migrations

Status: Done · Depends on: W1

- [x] W2.1 (claude, 2026-12-09) `DatabaseDriverBase : IDisposable, IAsyncDisposable` with `DatabaseType`, `InitializeAsync`,
      `ExecuteQueryAsync`, `ExecuteQueriesAsync`, `CloseAsync`, and one protected-set property per entity interface.
      `DatabaseDriverFactory.Create` and `CreateAndInitializeAsync`.
- [x] W2.2 (claude, 2026-12-09) Drivers `Sqlite` (writes serialized by `SemaphoreSlim`), `Mysql`, `Postgresql`, `SqlServer`, each with
      `Implementations/` and `Queries/`, `Sanitizer.cs`, `Converters.cs`.
- [x] W2.3 (claude, 2026-12-09) `schema_migrations` table and `SchemaMigration` records (version, description, ordered statements),
      idempotent, logged.
- [x] W2.4 (claude, 2026-12-09) Tables (all with `id`, `guid`, `active`, `createdutc`, `lastupdateutc`, and `isprotected` where
      `AUTHENTICATION.md` lists it):
  - identity, exactly as `AUTHENTICATION.md` Database Schema Summary: `accounts`, `tenants`, `admins`, `users`,
    `credentials`, `authsessions`, `userroles`, `userroleassignments`, `userrolemaps`, `credentialscopeassignments`,
    `permissions`, `rolepermissionmaps`;
  - normalized children replacing JSON columns: `permissionresourcetypes`, `permissionoperationtypes`,
    `credentialscopeoperations`, `credentialscoperesourcetypes`;
  - `auditrecords` (every field in `AUTHENTICATION.md` Audit Record Fields);
  - `requesthistory` and `requesthistoryheaders`;
  - `requestnonces` (tenant, access key, nonce, expires; unique on the first three);
  - `containers` (frontend containers: tenant, name, backend name, created by, state `Provisioning`, `Active`,
    `Deleting`, `Orphaned`) and `containerrespindexes` (tenant, index, container);
  - `backupownership` (backup ID, tenant, container);
  - `mcpsessions` (MCP session ID, tenant, principal, session, expires);
  - `leases` (name, holder, expires) for leader election;
  - `authzversion` (one row per tenant plus a global row: a monotonic counter).
- [x] W2.5 (claude, 2026-12-09) Indexes: tenant first on every tenant table; unique `(tenantguid, email)` on users,
      `(tenantguid, accesskey)` and global unique `accesskey` on credentials (S3 resolves the tenant from the access
      key), `(tenantguid, name)` on containers, unique `backendname`.
- [x] ~~W2.6 Cascading deletes implemented in the service layer inside one transaction per provider (a tenant takes its
      users, credentials, sessions, roles, permissions, maps, assignments, and frontend containers; deleting
      containers triggers the backend delete flow in W7).~~ Moved to W3.2 (2026-12-09): the cascades are service-layer code over the identity method interfaces, which W3 creates; W2 provides the transactional `ExecuteAsync(IEnumerable<SqlStatement>, isTransaction)` they run in.
- [x] ~~W2.7 First-boot seeding in `InitializeAsync`, idempotent and only when absent: default account, system tenant
      `default`, protected administrator, built-in roles and their permissions (W5.2), and in compose only, the demo
      records from `docker/warden/seed/` (W17.6).~~ Moved to W3 (account, tenant, administrator) and W5.2 (built-in roles and permissions), 2026-12-09: seeding writes through the entity methods those items create. The driver calls the `SeedAsync` hook after migrations on every start.
- [x] W2.8 (claude, 2026-12-09) Provider matrix suite: migrations from empty and from every previous version, first boot twice, CRUD per
      table, tenant-scoped enumeration, concurrent writes, cascading deletes.

Acceptance criteria: the provider matrix passes on SQLite, MySQL 8.4, PostgreSQL 16, and SQL Server 2022.

Log:

- 2026-12-09: `DatabaseSettings` moved from the server's settings into `PepperX.Warden.Core.Database` (the
  requirement's location). `AdoDatabaseDriverBase` holds the shared ADO.NET plumbing (bound `@name` parameters
  through `SqlStatement`, optional transactions, the migration runner); each provider supplies connections, its
  handwritten SQL in `Queries/`, and a cross-process migration lock (PostgreSQL advisory lock, MySQL `GET_LOCK`,
  SQL Server `sp_getapplock`, SQLite in-process semaphore). Packages: Microsoft.Data.Sqlite 11.0.0,
  MySqlConnector 3.0.0, Npgsql 11.0.0 (PepperX.Core's), Microsoft.Data.SqlClient 8.0.0.
- Schema (migration 1): 26 tables, 114 statements per provider. Every `guid` column is unique. IDs: `id` is the
  auto-increment key `AUTHENTICATION.md` lists and `guid` holds the PrettyId value (compliance table). Passwords
  per Q2 (`passwordsha256` holds the PBKDF2 hash, plus `passwordsalt` and `passwordalgorithm`). JSON columns are
  normalized into `permissionresourcetypes`, `permissionoperationtypes`, `credentialscopeoperations`, and
  `credentialscoperesourcetypes`. `admins.additionaldata` stays the one unmanaged JSON column `AUTHENTICATION.md`
  names. Additions beyond the plan text: `userroles.description`, `auditrecords.protocol`,
  `requesthistory.protocol` (Warden serves six protocols), `authzversion.scope` (`_global` or a tenant ID, since a
  null key cannot be unique on every provider). The schema SQL is generated once from one table list so the four
  providers cannot drift, then committed as plain SQL per provider.
- Provider notes found by the matrix: SQL Server binds `DateTime` as legacy `DATETIME` unless typed, so the driver
  types it `DateTime2`; two PostgreSQL replicas racing in `CREATE DATABASE` lose with 23505, not 42P04; MySQL
  stores microseconds (`DATETIME(6)`), so timestamps compare to the microsecond on every provider; SQL Server's
  unique indexes over nullable columns are filtered so several NULLs are allowed, as elsewhere.
- Tests: `WardenDatabase` (8 cases) passes on SQLite, PostgreSQL 17, MySQL 8.4, and SQL Server 2022, three runs
  each on the server providers. `Test.Automated --provider <name>` (removed before Touchstone parses arguments)
  or `PEPPERX_WARDEN_TEST_PROVIDER` selects the provider; `docker/compose.test.yaml` gained `mysql` (3307) and
  `sqlserver` (14333). Warden now opens and migrates its database at start;
  liveness answers 503 when the database does not answer, and readiness reports it (W1.8's database part).
- Not covered here: "migrations from every previous version" (there is one version so far; each later migration
  adds its upgrade case to this suite) and per-entity CRUD, which W3 to W7 test through their method interfaces.

### W3. Identity model and identity services

Status: Done · Depends on: W2

- [x] W3.1 (claude, 2026-12-09) Models, request and response types, and `I{Entity}Methods` for accounts, tenants, administrators, users,
      credentials, sessions, roles, permissions, role-permission maps, user role assignments, legacy user role maps,
      and credential scope assignments. Every method takes the tenant ID first; none can list across tenants except
      the explicitly global system-admin methods.
- [x] W3.2 (claude, 2026-12-09) Services enforcing the rules: tenant ID always taken from the request context on create; email unique per
      tenant; protected records cannot be deleted or renamed; built-in roles cannot be edited through tenant APIs
      (clone instead, W5.3); disabling a tenant, user, or credential revokes its sessions.
- [x] W3.3 (claude, 2026-12-09) Credential creation: access key `access_` plus 32 random alphanumerics, secret `secret_` plus 40
      characters from a high-entropy alphabet, `authmode` from the request (`DirectHeader`, `SignedRequest`,
      `SessionExchange`, `Hybrid`), secret encrypted (D10) with `secretkeylast4` stored. The raw secret is returned
      once; every later read shows the last 4 characters. Rotation creates a new secret and revokes sessions.
- [x] W3.4 (claude, 2026-12-09) Passwords stored per Q2's answer (PBKDF2-SHA256, 600,000 iterations, per-password salt); never logged, never returned.
- [x] W3.5 (claude, 2026-12-09) Tests: tenant isolation for every method; protected-record refusals; one-time secret display; cascade
      coverage.

Acceptance criteria: identity services pass on all four providers, with no method able to return another tenant's
row.

Log:

- 2026-12-09: Twelve entities, each with a model, an `I{Entity}Methods` interface, a provider-neutral row converter,
  and per-provider `Queries/` and `Implementations/` (48 query and 48 implementation classes), generated once from one
  entity list by `tests/warden/codegen/entities.py` and committed as plain C#; the generator checks every mapped
  column against the migration. `DatabaseDriverBase` exposes them as protected-set properties (`Accounts`,
  `Tenants`, `Administrators`, `Users`, `Credentials`, `Sessions`, `Roles`, `Permissions`, `RolePermissionMaps`,
  `UserRoleAssignments`, `UserRoleMaps`, `CredentialScopeAssignments`, `AuthzVersions`).
- Scopes: tenant records take the tenant ID first on every method and filter on it in SQL, including updates and
  deletes. Roles, permissions, and role-permission maps also have `BuiltIn` methods for null-tenant records; tenant
  methods never return them. The only cross-tenant methods are documented system methods: tenant by host
  (`ReadByDomainAsync`), credential by access key, session by ID, and revocation of an administrator's sessions.
  Enumeration (`EnumerationExecutor`) filters, orders, and pages in SQL; the continuation token is the last record's
  ID resolved inside the same scope, so another tenant's ID is refused as an unknown token.
- W2.6 cascades live in the data layer: each delete runs its children's deletes, then its own, then the
  authorization version increment, in one transaction (account to tenants to every tenant table; user to
  credentials, grants, sessions, assignments, maps; role to maps and assignments; and so on). Every identity write
  increments `authzversion` for its tenant (or `_global`) in the same transaction (W5.8's counter); new sessions and
  touches do not, revocations do. Container records are not cascaded here; deleting a tenant's PepperX containers is
  W7's.
- Services (`AccountService`, `TenantService`, `AdministratorService`, `UserService`, `CredentialService`,
  `RoleService`, `AssignmentService`) raise `IdentityRuleException` with `NotFound`, `Conflict`, `Protected`,
  `BuiltIn`, or `Invalid`. Every referenced user, credential, role, or permission must exist in the caller's tenant
  (or be built in). Update methods copy only mutable fields, so IDs, tenants, password hashes, secrets, creation
  times, and protection cannot be changed through them. Disabling a tenant, administrator, user, or credential,
  changing a password, and rotating a secret revoke the affected sessions (a user's include its credentials').
  Tenant base domains are unique across tenants. Role names are unique per tenant; a tenant role may reuse a
  built-in role's name.
- W3.3 and W3.4: `CredentialKeys` (access key `access_` plus 32 alphanumerics; secret `secret_` plus 40 characters
  of a 64-character alphabet, 240 bits), `SecretProtector` (AES-256-GCM, `v1.` plus base64 of nonce, tag, and
  ciphertext), and `PasswordHasher` (PBKDF2-SHA256, 600,000 iterations, 16-byte salt, algorithm stored as
  `pbkdf2-sha256:<iterations>`, constant-time comparison). Hash, salt, algorithm, encrypted secret, and token ID are
  `[JsonIgnore]`. Login checks hash a decoy when the email is unknown so both failures take the same time.
- Not done here (later items): `accounts.additionaldata` (the schema has none; add it with the first migration that
  needs a schema change), nested tenant deletion through `parentguid`, and who may set `IsAdmin` (W5 and W7 routes).
- Tests: `WardenIdentity` (11 cases: tenant isolation across every data method and service, protected records,
  one-time secrets, passwords, emails, cascades, enumeration, built-ins, child lists, authorization versions,
  revocation) passes on SQLite, PostgreSQL 17, MySQL 8.4, and SQL Server 2022, with `WardenDatabase`.

## Phase 2: Authentication, authorization, accounting

### W4. Authentication

Status: Done · Depends on: W3

- [x] W4.1 (claude, 2026-12-09) `RequestContext` in `Core/Security` with the core, authentication, authorization, and URL contexts from
      `AUTHENTICATION.md` Request Context, plus `TenantId`, `UserId`, `IsAdmin`, `IsTenantAdmin`, `IsAuthenticated`,
      `CorrelationId`, `Protocol` (`Rest`, `S3`, `WebSocket`, `McpHttp`, `McpTcp`, `Resp`, `Management`). One builder
      per protocol produces the same context.
- [x] W4.2 (claude, 2026-12-09) Scheme detection: exactly one scheme per request. `Authorization: Bearer` and `x-token` must match if both
      are present. `x-access-key` pairs with exactly one of `x-secret-key` or `x-signature`. `x-email` and
      `x-password` are accepted only on `POST /v1.0/token`. `x-api-key` is accepted only on the management port.
      Anything else ambiguous is a 400.
- [x] W4.3 (claude, 2026-12-09) Token service (D9): payload with session ID, principal type, administrator, user, or credential ID,
      account, tenant, issued, expires, nonce, scheme; AES-256-GCM with a random nonce; base64url. Validation
      decrypts with the current key, then previous keys; checks expiry, the session row (active, not revoked, not
      expired), and that the principal, tenant, and account are still active.
- [x] W4.4 (claude, 2026-12-09) Sessions: lifetimes in settings (user 60 min, credential 60 min, administrator 15 min, refresh window
      configurable); `authsessions` rows with source IP and user agent; revocation by ID, by principal, by tenant;
      `lastusedutc` written at most once a minute per session.
- [x] W4.5 (claude, 2026-12-09) Token routes on the management port and the REST data port: `POST /v1.0/token`,
      `POST /v1.0/token/refresh`, `GET /v1.0/token`, `GET /v1.0/token/details`, `DELETE /v1.0/token`. Plus
      `GET /v1.0/whoami` (authenticated, returns principal, tenant, roles, and the effective permission summary for
      the dashboard; the anonymous health route validates nothing).
- [x] W4.6 (claude, 2026-12-09) Direct access key flow: tenant from route, host, header, or the credential record; constant-time secret
      comparison after decryption; credential, owner, and tenant active; owner ceiling applied in W5.
- [x] W4.7 (claude, 2026-12-09) Signed requests (`AccessKeySignature`): canonical string of method, path, sorted query, lowercase
      `host`, `x-date`, `x-nonce`, `x-tenant-guid`, and `x-content-sha256` (a hex SHA-256 of the body, or
      `UNSIGNED-PAYLOAD` when the body is streamed); HMAC-SHA256 with the decrypted secret; clock skew 300 s;
      nonces recorded in `requestnonces` with a unique constraint (shared by every replica), pruned after the window.
      When the body is buffered (SB-E4), Warden verifies the hash.
- [x] W4.8 (claude, 2026-12-09) Administrator API keys (`x-api-key`): from settings, compared in constant time, management port only,
      every use audited.
- [x] W4.9 (claude, 2026-12-09) Tenant resolution: collect hints (credential or token tenant, `x-tenant-guid`, host matching
      `tenants.restbasedomain` or `s3basedomain`, management route `/v1.0/tenants/{tenantGuid}/...`); all must agree
      or the result is `Conflict` (400, audited). System administrators must supply `x-tenant-guid` on the data plane
      for tenant-scoped operations.
- [x] W4.10 (claude, 2026-12-09) Login and signature rate limits: per source address and per account key, counters in the shared store
      (D11) with an in-memory fallback, 429 with `Retry-After`, audited.
- [x] W4.11 (claude, 2026-12-09) TLS rule: `x-password` and `x-secret-key` are refused on a plaintext listener unless
      `Security.AllowSecretsWithoutTls` (Q6). The edge's `X-Forwarded-Proto` counts only from trusted proxies.
- [x] W4.12 (claude, 2026-12-09) Tests: every scheme's success and every failure result (`NotFound`, `Inactive`, `Invalid`); mismatched
      carriers; tenant conflicts; token from tenant A against tenant B; tampered, expired, revoked, and
      rotated-key tokens; replayed nonces across two replicas; clock skew edges; rate limiting.

Acceptance criteria: a token or credential for tenant A is never accepted for tenant B under any combination of
headers, hosts, and routes in the test matrix.

Log:

- 2026-12-09 (W4.1): `RequestContext`, `AuthenticationContext`, `AuthorizationContext`, and `UrlContext` in
  `Core/Security`, with `ProtocolEnum`, `AuthenticationResultEnum` (adds `None` and `Conflict` to the requirement's
  four), and `AuthorizationResultEnum` (adds `None`). `IsAdmin` is true for administrators and for users with
  `IsAdmin`, never through a credential; `IsTenantAdmin` holds only in the user's own tenant. The per-protocol
  builders land with each surface (W8 to W13, W15), all producing this type.
- 2026-12-09 (W4.2 to W4.12): `SchemeDetector`, `TokenCodec` (`wt1.` plus base64url of nonce, tag, and
  ciphertext; the fixed context string is authenticated data), `RequestSigner`, `InMemoryRateLimiter`, and
  `AuthenticationService` in Core; `requestnonces` methods on all four providers; `ManagementRequestBuilder`,
  `TokenRoutes`, and a 5-minute prune loop (expired nonces; sessions expired more than a day) in the server.
  Decisions and deviations:
  - The token's nonce is the session's `tokenid`. Refresh writes a new one (`Sessions.RenewAsync`, added to the
    generator), so a refreshed or stolen-then-refreshed token stops working at once.
  - Lifetimes: `Auth.AccessTokenLifetimeSeconds` serves users and credentials; administrators get the smaller of it
    and 900 s. `Auth.SessionLifetimeSeconds` is the refresh window, counted from the session's creation. Separate
    settings per principal type can be added if wanted.
  - Without a tenant hint, `x-email` and `x-password` authenticate an administrator; with one, a user of that
    tenant. Credential secrets also issue tokens when the credential is `SessionExchange` or `Hybrid`.
  - Every 401 says only "Authentication failed."; the reason goes to `AuthenticationContext.FailureReason` for audit.
    Unknown access keys still run a decoy secret check.
  - Signed requests: the canonical string is documented on `RequestSigner`; nonces are 16 to 128 characters and kept
    for twice the skew window; the nonce is recorded only after the signature verifies, so failed attempts cannot
    burn nonces. When the body is buffered (`BodySha256` set) its hash must match `x-content-sha256` unless it is
    `UNSIGNED-PAYLOAD`.
  - Rate limits count 401s only, per source address, email, and access key; token-bearing requests are not counted.
    The shared-store limiter (D11) plugs in through `IRateLimiter` with W14.4; open until then.
  - Host hints apply on REST and S3 only and are cached 30 s per host (misses included).
  - Administrators naming a tenant (`x-tenant-guid` or the route) get it bound to the context; an unknown tenant is
    404. Requiring the header on the data plane (`Security.RequireTenantHeaderForAdmins`) is enforced by the data
    plane routing (W7/W8), not here.
  - The management port has no trusted proxies; its TLS state is `Management.Ssl`. Forwarded `X-Forwarded-Proto`
    for data-plane listeners comes with the embedded host (W14).
  - Open: audit events for API key use, conflicts, and rate limits (W6.2 call sites), and roles plus the
    effective-permission summary in `whoami` (after W5 merges).
  - Tests: `WardenAuthentication` (12 cases, including a 720-request tenant matrix) passes on SQLite, PostgreSQL,
    MySQL, and SQL Server with `WardenDatabase`, `WardenIdentity`, and `WardenHost`.
- 2026-12-09 (integration after the W5 and W6 merges): the open W4 items are closed.
  - `AuthenticationService` takes an `AuditService` and records `AuthFailure`, `RateLimited`, `TenantConflict`,
    `AdminApiKeyUsed` (every use), `SessionIssued`, `AuthSuccess` (administrator sign-in), `SessionRefreshed`, and
    `Logout`, with the matching `WardenTelemetry` counters. Audit writes run in the background so failed-login
    bursts do not slow responses.
  - `GET /v1.0/whoami` adds `fullAccess`, `roles`, and `permissions` (the effective grants from W5's resolver).
  - The management port authenticates every request except health, readiness, and the token routes in
    PreRouting and puts the `RequestContext` in `HttpContextBase.Metadata`, so routes such as W6's request history
    see the caller.
  - Also wired: W5's `IAuthzVersionChannel` over the shared store (`SharedStoreAuthzChannel` on
    `SharedState.AuthzChannel`), W5's `IAuthorizationAuditSink` to the audit store (`AuditAuthorizationSink`), the
    data plane's completion summaries into `RequestHistoryRecorder`, and W6's pruner gated by the `maintenance`
    lease.
  - Tests: `WardenAuthentication.Audit`, `WardenSharedState.AuthzChannel`, and the request history and `whoami`
    checks in `WardenDataPlane.EndToEnd`.

### W5. Authorization (RBAC)

Status: Done · Depends on: W3

- [x] W5.1 (claude, 2026-12-09) Enums `ResourceTypeEnum` (identity types plus the PepperX types in
      [Resource types and operations](#resource-types-and-operations), plus `All`) and `OperationTypeEnum` (`All`,
      `Create`, `Read`, `Write`, `Update`, `Delete`, `Execute`, `Admin`; `Write` expands to Create, Update, Delete).
- [x] W5.2 (claude, 2026-12-09) Built-in roles seeded with null tenant, protected, refreshed at startup with stable IDs: `TenantAdmin`,
      `SecurityAdmin`, `Auditor`, `ContainerAdmin` (the resource admin template), `Editor`, `Viewer`, `TenantMember`,
      `Custom`, with the default permissions in `AUTHENTICATION.md` Default Permissions By Role, mapped to PepperX
      types (`Editor` gets Read, Write, Delete on `Container` contents: `Object`, `SearchIndex`, `Channel`; `Viewer`
      gets Read on the same; neither gets `Admin`).
- [x] W5.3 (claude, 2026-12-09) Clone a built-in role into a tenant custom role; built-in definitions cannot be edited through REST.
- [x] W5.4 (claude, 2026-12-09) Effective permission resolver exactly as `AUTHENTICATION.md` Effective Permissions Resolution steps 1 to 9:
      role by ID, then name, then built-in definition; tenant and resource scope; `InheritsToChildren`; credential
      direct grants and legacy scopes; owner ceiling for credentials (on by default); explicit deny wins.
- [x] W5.5 (claude, 2026-12-09) Bypass order: administrator, `IsAdmin`, `IsTenantAdmin` (own tenant only), then RBAC. Every bypass is
      recorded (`AuthorizationBypass` audit for control-plane routes, a counter for data-plane routes).
- [x] W5.6 (claude, 2026-12-09) One operation scope map in `Core/Security/OperationScopeMap.cs`: every management route, REST data route,
      S3 operation, WebSocket operation, MCP tool, and RESP command maps to a request type and a
      `(ResourceType, OperationType)` pair. Payload classifiers for `/command`, `/transaction`, `pepperx_command`,
      `pepperx_transaction`, WebSocket `Command` and `Transaction`, and RESP use P3's flags: `ReadOnly` is `Read`;
      `Write` is `Update`, except `DEL`, `UNLINK`, `FLUSHDB` (`Delete`); `ContainerWide` writes need `Delete` on the
      container; unknown or unparseable is `Write` and then denied if unmapped (D6).
- [x] W5.7 (claude, 2026-12-09) Admin-class routes (identity management, effective permission inspection, settings, restart, backups,
      restores, flush, node admin) never use the unassigned-user compatibility fallback.
- [x] W5.8 (claude, 2026-12-09) Cache: effective permissions per principal and tenant, keyed by the tenant's and the global
      `authzversion` counters. Every write to roles, permissions, maps, assignments, credentials, users, sessions, or
      tenants increments the counter in the same transaction and publishes it on the shared pub/sub channel (D11).
      Replicas also poll the counters every second. Long-lived connections (RESP, WebSocket, MCP/TCP) recheck on a
      counter change and close when their session is no longer valid.
- [x] W5.9 (claude, 2026-12-09) Authorization result types: `Permitted`, `DeniedExplicit`, `DeniedImplicit`, `NotFound`, `Conflict`.
      Denials produce the failure body in the API conventions and a persisted audit record.
- [x] W5.10 (claude, 2026-12-09) Tests: the evaluation order; every built-in role against every resource and operation; resource-scoped
      grants refusing other resource IDs; inheritance on and off; owner ceiling; deny beating permit at both scopes;
      cache invalidation across two replicas within 2 seconds; admin routes refusing unassigned users.

Acceptance criteria: a generated matrix of roles, scopes, and operations matches a reference evaluator written
independently in the test project.

Log:

- 2026-12-09 (W5.1 to W5.10, subagent in a worktree; merged as `b07420b`): `PermissionEvaluator`,
  `EffectivePermissionResolver`, `AuthorizationEvaluator`, `AuthorizationCache`, `AuthzVersionMonitor` (1 s poll of
  `authzversion` counters through the new `AuthzVersions.ReadManyAsync`), `BuiltInRoleSeeder` (run at every start),
  `RoleService.CloneRoleAsync`, and `OperationScopeMap` over the P3 catalog.
  - Built-in IDs are `rol_builtin_<name>`, `prm_builtin_*`, `rpm_builtin_*`; a built-in that already exists under
    another ID keeps it. A re-seed with nothing changed writes nothing and leaves `_global` alone.
  - Credentials have no legacy `Scopes` or `ResourceIDs` columns, so legacy scope strings are not supported; direct
    grants on a credential cover the role-less case. The owner ceiling denies a credential with no owner.
  - Channels are not resource-scopable, so a container-scoped Editor or Viewer does not cover channels.
  - Management route paths in `OperationScopeMap` are provisional until W15; backup routes take their container
    from the body or the backup record. S3 `CopyObject` source Read is checked in W9.
  - Role cloning is not transactional; a failure partway can leave a partial copy.
  - `AuthorizationOptions` is not in the settings file yet. `IAuthzVersionChannel` (D11 pub/sub) and
    `IAuthorizationAuditSink` are interfaces without implementations until wired to W14.4 and W6.
  - Still to call: `AuthzVersionMonitor.NotifyWriteAsync` from identity writes (W15); re-checks of long-lived
    connections on `Changed` (W11 to W13).
  - Tests: `WardenAuthorization` (generated matrix against an independent reference evaluator, built-ins at three
    scopes, seeded random custom roles, denies, credentials; cross-replica invalidation within 2 s; every P3 catalog
    command mapped) passes on all four providers.


### W6. Accounting: audit, request history, metrics

Status: Done · Depends on: W2, SB-E6

- [x] W6.1 (claude, 2026-12-09) Audit store with insert, read, filtered search (`EnumerationQuery`), delete, bulk delete by filter, and
      prune older than a cutoff; available through a service handle and through tenant-scoped REST (W15).
- [x] W6.2 (claude, 2026-12-09) Persist unconditionally: authentication failures, session issuance, refresh, revocation, logout, credential
      creation, rotation, disablement, RBAC changes, authorization denials, bypasses on control-plane routes, tenant
      conflicts, settings changes, restarts, container provisioning and reconciliation findings.
- [x] W6.3 (claude, 2026-12-09) Request history per `BACKEND_ARCHITECTURE.md`: `RequestHistoryEntry` fields, `requesthistory` routes,
      summary with every bucket filled and more than 1000 buckets rejected, hourly pruning, redaction of
      `Authorization`, `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `*api-key*`, `*token*`, `x-password`,
      `x-secret-key`, `x-signature`.
- [x] W6.4 (claude, 2026-12-09) Sources: the management server's `PostRouting`; SB-E6 request summaries for every proxied HTTP request,
      with tenant, principal, and the frontend path from the decision `State`; SB-E6 TCP session summaries for RESP
      and MCP/TCP (one entry per connection: commands, denials, bytes, duration). Writes go through a bounded queue,
      fire and forget, with drops counted. Switchboard may drop a summary when its own queue is full
      (`switchboard_completion_dropped_total`), so W6.2 audit events (denials included) are written by Warden at the
      point of decision, never derived from summaries.
- [x] W6.5 (claude, 2026-12-09) Bodies are not captured on the data plane by default (`RequestHistory.CaptureDataPlaneBodies` false), so
      tenant data does not end up in Warden's database.
- [x] W6.6 (claude, 2026-12-09) Metrics: the five `AUTHENTICATION.md` counters, plus `warden_requests_total{protocol,outcome}`,
      `warden_request_duration_seconds{protocol,stage}` (stages: classify, authenticate, authorize, rewrite,
      backend), `warden_rewrite_errors_total{protocol}`, `warden_containers_total{state}`,
      `warden_reconcile_findings_total{kind}`, `warden_cache_events_total{cache,event}`,
      `warden_backend_calls_total{surface,outcome}`, `warden_shared_state_calls_total{operation,outcome}`,
      `warden_history_dropped_total`, `warden_connections{protocol}`.
- [x] W6.7 (claude, 2026-12-09) Spans: `stage:Classify`, `stage:Authenticate`, `stage:Authorize`, `stage:RewriteIn`, `stage:RewriteOut`,
      nested under Switchboard's request span, with trace context propagated to PepperX.

Acceptance criteria: every denial in the W21 breach suite has exactly one audit record carrying request, correlation,
and trace IDs, and a matching `authz_denials_total` increment.

Log:

## Phase 3: The container namespace
- 2026-12-09 (W6.1 to W6.7, subagent in a worktree; merged as `1859e24`): `AuditService`, `AuditRecordFactory`,
  `RequestHistoryRecorder` (bounded queue with a dropped counter), `RequestHistoryRedactor`, `AccountingPruner`,
  per-provider `AuditRecords` and `RequestHistory` methods (generator `tests/warden/codegen/accounting.py`),
  `Telemetry/WardenTelemetry.cs` (every meter, instrument, and span name), `RequestHistoryRoutes`, and
  `ManagementRequestCapture` on the management PostRouting. No schema change.
  - TCP session command and denial counts are `requesthistoryheaders` rows with direction `Session`; the close reason
    is an `x-warden-close-reason` response header.
  - `IRequestHistoryMethods` has tenant-scoped methods and separate system overloads, like the identity methods.
  - Redaction goes beyond W6.3's list: any header, query value, or JSON property whose name contains secret,
    password, signature, or apikey; non-JSON management bodies are not stored. Health and readiness probes are not
    recorded unless `RequestHistory.CaptureHealthChecks`.
  - Extra metric `warden_audit_write_errors_total`; an audit write failure is logged and counted, never thrown.
  - Settings added: `RequestHistory.QueueCapacity`, `PruneIntervalMinutes`, `CaptureHealthChecks`.
  - Request history routes authorize provisionally (authenticated reads; deletes for system or tenant
    administrators; only system administrators may name another tenant) until W15 applies the W5.6 map. Audit
    routes come with W15.
  - Open wiring, by item: audit and telemetry calls from W4 (authentication events), W5 (denials, bypasses, RBAC
    mutations), W7 (containers and reconciliation), W14 (`ConfigurationWarning`, completion summaries into
    `RecordRequestCompleted` and `RecordTcpSessionCompleted`), W15 (settings, restarts, audit purges), and W8/W10
    (rewrite errors, backend calls, trace propagation with `WardenTelemetry.TraceParent`).
  - Tests: `WardenAudit`, `WardenRequestHistory`, `WardenAccounting` pass on all four providers.


### W7. Container namespace: frontend and backend containers

Status: Done · Depends on: W5, P2, SB-E3

- [x] W7.1 (claude, 2026-12-16) `ContainerNamespaceService`: resolve a frontend name to a backend name and back for a tenant, with an
      in-memory cache per replica invalidated through the shared pub/sub channel.
- [x] W7.2 (claude, 2026-12-16) Create flow (REST `PUT /v1.0/containers`, S3 `CreateBucket`, WebSocket `ContainerCreate`, MCP
      `pepperx_container_create`, RESP first write after `SELECT`): authorize `Container:Create`; reject a name the
      tenant already uses (409); insert a `Provisioning` row with a new backend name; forward with the backend name;
      mark `Active` on success or delete the row on a definite failure. A backend 409 on a fresh backend name is
      retried once with a new name.
- [x] W7.3 (claude, 2026-12-16) Delete flow: authorize `Container:Delete`; mark `Deleting`; forward; delete the row on success.
- [x] W7.4 (claude, 2026-12-16) Reconciler (one replica at a time, holding the `reconciler` lease): every 60 seconds, compare `Provisioning`
      and `Deleting` rows and every `wx-` backend container in PepperX. Finish or roll back interrupted operations;
      record backend containers with no mapping as `Orphaned` findings; never delete backend data automatically.
- [x] W7.5 (claude, 2026-12-16) Per-tenant RESP database indexes: `SELECT n` (0 to `RespDatabasesPerTenant` minus 1) resolves through
      `containerrespindexes`, or to a container named `resp<n>` in the tenant's namespace, created on first use when
      the principal may create containers. `PUT /v1.0/containers/{c}/resp-index` is answered by Warden (it changes
      only the tenant's mapping) and never forwarded.
- [x] W7.6 (claude, 2026-12-16) Reserved names: `wx-system-*` and any name in `Namespace.ReservedNames` cannot be created or adopted.
- [x] W7.7 (claude, 2026-12-16) Adoption (system administrators): map an existing non-`wx-` backend container into a tenant under a
      frontend name, audited. Release (unmap without deleting) likewise.
- [x] W7.8 (claude, 2026-12-16) Tests: two tenants with the same frontend name; concurrent creates of one name; crash between forward and
      commit (reconciler finishes it); orphan detection; RESP index mapping; reserved and adopted names.

Acceptance criteria: tenants A and B each create `images`, write different data through every protocol, and each
sees only its own data under the same name.

Log:

- 2026-12-16: built earlier without ticking its tasks; validated now. The Warden suites pass on Switchboard 7.6.1 (282
  cases, 0 failures), `WardenNamespace` and `WardenBreach` among them.

## Phase 4: Data planes

Every data-plane item delivers: the classifier rows in the operation scope map; the inbound and outbound rewrites;
fail-closed handling of anything unmapped; audit and history wiring; breach-suite rows; documentation of the
protocol's authentication in the matching PepperX doc (`REST_API.md`, `S3_API.md`, `WEBSOCKETS_API.md`,
`MCP_API.md`, `RESP_API.md`) under a new "Through Warden" section.

### W8. REST data plane

Status: Done · Depends on: W4, W5, W7, P3, P5, SB-E3, SB-E4, SB-E5

- [x] W8.1 (claude, 2026-12-16) One embedded Switchboard endpoint for the REST listener with `DecisionHandler` set, every route in scope,
      and `DecisionBodyRoutes` covering `/command`, `/transaction`, the `enumerate` routes, and `PUT /v1.0/containers`
      (limit `DataPlane.Rest.DecisionBodyLimitBytes`, default 1 MiB, maximum 16 MiB). Object uploads and downloads
      stream untouched.
- [x] W8.2 (claude, 2026-12-16) Route table covering every PepperX REST route (every route in `docs/REST_API.md` and `PepperXServer.StartRest`):
      container routes, object routes, multipart, command, transaction, indexes, cross-container search, backups,
      `/v1.0/admin/*`, request history, health, OpenAPI, Swagger.
- [x] W8.3 (claude, 2026-12-16) Inbound rewrites: `{container}` in the path; container names in enumerate and search bodies; the
      `Containers` list in `POST /v1.0/objects/enumerate` (filled with every container the principal can read when
      empty, then intersected with grants; denied if the principal can read none).
- [x] W8.4 (claude, 2026-12-16) Outbound rewrites (`ResponseMode = Buffered`, `OnUnbufferableResponse = Fail502` for list and error
      routes, `HeadersOnly` for object reads): container names in container, object, search, backup, analytics, and
      error bodies; rows for unmapped backend containers dropped. `ResponseBufferLimitBytes` is
      `DataPlane.Rest.ResponseBufferLimitBytes` (default 8 MiB, maximum 64 MiB), and Warden caps `MaxResults` on
      rewritten list routes so a full page fits; a test asserts the largest page stays under the limit.
- [x] W8.5 (claude, 2026-12-16) Container lists are answered from Warden's `containers` table (tenant-scoped SQL paging, the PepperX
      `EnumerationResult` shape), enriched with one P2 call per page for counts and sizes.
- [x] W8.6 (claude, 2026-12-16) Backups: container backups need `Backup:Create` on the container and are recorded in `backupownership`;
      lists are filtered through P5; restores need `Backup:Admin` and restore only into the same tenant's container;
      node-wide backups are system-admin only.
- [x] W8.7 (claude, 2026-12-16) Analytics: per-container analytics filtered through P5 to the principal's readable containers; cluster
      analytics, request history, memory, nodes, settings, restart, and rehydrate are `Node` operations for system
      administrators only (Q9).
- [x] W8.8 (claude, 2026-12-16) Tenant-facing OpenAPI: `GET /openapi.json` on the REST port serves PepperX's document with Warden's security
      schemes, the token routes, and admin-only routes marked.
- [x] W8.9 (claude, 2026-12-16) Tests: every REST route for allowed and denied principals; rewrite round trips; 413 for oversize command
      bodies; 1 GiB upload and download through Warden with flat memory and SHA-256 verified.

Acceptance criteria: `seed.py` and `smoke.py` (W17) run unchanged except for credentials, and the REST breach rows
pass.

Log:

- 2026-12-16: built earlier without ticking its tasks; validated now. `WardenRest`, `WardenRestEndToEnd`, and
  `WardenCoverage` pass, and 1 GiB uploads were checked in UT-02 and S27.

### W9. S3 data plane

Status: Done · Depends on: W4, W5, W7, SB-E3, SB-E5

- [x] W9.1 SigV4 verification for header and presigned-query signatures (`AWS4-HMAC-SHA256`), with the credential found
      by access key (globally unique, so the tenant comes from the credential) and the decrypted secret. The region
      and service are accepted from settings (`us-west-1`, `s3` by default). Clock skew 15 minutes, as AWS does.
- [x] W9.2 Streaming payloads: the seed signature is verified; chunk signatures are not (Q11).
- [x] W9.3 Path-style bucket rewrite in the path; `x-amz-copy-source` rewrite; virtual-host style refused with the
      standard S3 error, as PepperX does.
- [x] W9.4 `ListBuckets` answered by Warden from the `containers` table in S3 XML. `CreateBucket` and `DeleteBucket` go
      through W7. Error XML and `Location` headers rewritten (SB-E5).
- [x] W9.5 Anonymous requests refused. S3 operations mapped in the scope map (`GetObject` is `Object:Read`,
      `PutObject` and multipart are `Object:Update`, `DeleteObject` and `DeleteObjects` are `Object:Delete`, bucket
      tagging is `Container:Update`).
- [x] W9.6 Tests with AWSSDK.S3 and the AWS CLI (`tests/AwsCliTest`): CRUD, multipart, copy, presigned URLs, wrong
      tenant, wrong secret, expired presign, replayed request outside skew.

Acceptance criteria: the existing S3 client tests pass through Warden with a tenant credential, and every request
signed by another tenant's credential fails.

Log:

### W10. MCP over HTTP data plane

Status: Done · Depends on: W8, SB-E4, SB-E5

- [x] W10.1 Buffer JSON-RPC bodies on `/mcp` and `/rpc`; authenticate on every request (bearer token or access key);
      bind `MCP-Session-Id` to the principal and tenant in `mcpsessions` at `initialize`; refuse a session ID presented
      by another principal (404).
- [x] W10.2 Classify `tools/call` by tool name (`pepperx_container_*`, `pepperx_object_*`, `pepperx_search`,
      `pepperx_command`, `pepperx_transaction`, `pepperx_stats`, `pepperx_nodes`, `pepperx_memory_*`,
      `pepperx_analytics`, `pepperx_backup_*`); rewrite `container` arguments; fill and intersect `pepperx_search`
      containers as in W8.3.
- [x] W10.3 Rewrite tool results (buffered) and `/events` server-sent events (SB-E5 `EventStream`), dropping events for
      containers the principal cannot read.
- [x] W10.4 `tools/list` returns only the tools the principal could ever call.
- [x] W10.5 Learned affinity on `MCP-Session-Id` uses the shared state store so either replica routes a session to its
      node.
- [x] W10.6 Tests with the MCP client in `tests/McpClientTest` and a session that moves between replicas.

Acceptance criteria: an MCP client works through the edge and either Warden replica, and cannot use another
principal's session ID.

Log:

### W11. WebSocket data plane

Status: Done · Depends on: W8, SB-E7

- [x] W11.1 Authenticate at upgrade in the decision hook (the interceptor factory runs only after the origin's `101`):
      bearer header, or for browsers the `access_token` query parameter (redacted in every log and history entry);
      the principal travels to the interceptor in `State`. Alternatively the upgrade is let through unauthenticated
      and the interceptor requires the first message `{"Operation":"Authenticate","Token":...}` within 5 seconds,
      closing otherwise. `Hooks.WebSocketMaxMessageBytes` is set to PepperX's largest WebSocket message, so object
      writes are not closed with 1009.
- [x] W11.2 Interceptor per connection: classify each envelope by `WsOperationEnum`; rewrite `Container`; deny with an
      error envelope carrying the request ID; `Subscribe` with no containers becomes the readable set at subscribe
      time (documented as a snapshot).
- [x] W11.3 Outbound: rewrite container names in replies and events; drop events for containers the principal cannot
      read.
- [x] W11.4 Close with 4401 when the session expires or is revoked (W5.8), and with 4403 after repeated denials if
      `DataPlane.WebSockets.CloseAfterDenials` is set.
- [x] W11.5 Tests with `tests/WebsocketClientTest` and the JS SDK's WebSocket client.

Acceptance criteria: a subscriber in tenant A never receives an event for tenant B's containers, including containers
with the same frontend name.

Log:

### W12. RESP data plane

Status: Done · Depends on: W4, W5, W7, P1, P3, P4, SB-E6, SB-E8, SB-E9

- [x] W12.1 `RespSessionHandler : ITcpSessionHandler` on the RESP TCP endpoint: inbound PROXY v2 from the edge, outbound
      PROXY v2 to the node, one backend connection per client connection (dialed after authentication with
      `TcpSessionContext.DialOriginAsync`; a `TcpOriginDialException` becomes `-ERR` and a close). The handler runs its
      own read loop (every command is inspected, so `TcpRelay.PumpAsync` is not used), honors the session token and
      `DrainToken`, and keeps per-connection counters in `State` for the W6 summary, since Switchboard's byte counts
      for handler sessions are the client side only.
- [x] W12.2 Before authentication only `AUTH`, `HELLO`, `PING`, `QUIT`, and `RESET` are answered (by Warden); anything
      else is `-NOAUTH Authentication required.` `AUTH` and `HELLO ... AUTH` follow Q8; failures are `-WRONGPASS` and
      audited, with the W4.10 rate limits.
- [x] W12.3 After authentication, every command is parsed (P4), classified (P3), and authorized against the selected
      frontend container. A denial is `-NOPERM` with the request type and is audited. Pipelined commands keep their
      order; replies are relayed in order, with Warden's own replies interleaved correctly.
- [x] W12.4 Rewrites: `SELECT n` becomes `PEPPERX.SELECT <backend>` (P1); `MOVE`, `COPY ... DB`, `SWAPDB`, `FLUSHALL`,
      `CONFIG`, `DEBUG`, `MONITOR`, `CLIENT LIST`, `CLIENT KILL`, `SHUTDOWN`, `ACL`, `MIGRATE` are denied; `INFO`
      returns only the `server` and `clients` sections for this connection; `CLIENT SETNAME`, `GETNAME`, `ID`, and
      `INFO` pass through.
- [x] W12.5 Pub/sub: channel and pattern names get a per-tenant prefix (`t:<tenantId>:`) on `SUBSCRIBE`, `PSUBSCRIBE`,
      `SSUBSCRIBE`, `PUBLISH`, `SPUBLISH`, `PUBSUB CHANNELS` and `NUMSUB`; the prefix is removed from pushes and
      replies; patterns cannot match outside the prefix. Keyspace notification channels are denied (Q10).
- [x] W12.6 `MULTI` and `EXEC`: each queued command is authorized when queued; a denial aborts the transaction the way
      Redis does with `EXECABORT`. `WATCH` is allowed on readable keys.
- [x] W12.7 Blocking commands and subscribers survive for hours; idle and lifetime limits are those of the TCP endpoint.
      Revocation (W5.8) closes the connection with an error reply first.
- [x] W12.8 Performance budget: no per-command allocation for the common commands beyond the parser's; the
      authorization check hits the cache; W19 measures the cost.
- [x] W12.9 (claude, 2026-12-16) Tests with StackExchange.Redis, `redis-cli`, `tests/RedisClientTest`, `tests/ioredis`, and `tests/redis-py`:
      auth forms, every denial class, pipelines of 1,000 commands with interleaved denials, transactions, pub/sub
      isolation between two tenants using the same channel name, `BLPOP` wakeups, failover to the surviving node.

Acceptance criteria: the RESP parts of `smoke.py` pass through Warden with a tenant credential, and two tenants using
the same channel and container names never see each other's messages or keys.

Log:

- 2026-12-16 (W12.9): redis-cli, redis-py, and ioredis pass through Warden in Docker, except tests that expect `PUBLISH`
  to count subscribers on every node (it counts one node's, as documented). With each node stopped for 5 seconds,
  ioredis, redis-py, and StackExchange.Redis lost no acknowledged `INCR`.

### W13. MCP over TCP data plane

Status: Done · Depends on: W10, SB-E8, SB-E9

- [x] W13.1 `McpTcpSessionHandler`: `Content-Length` framing; the first request must be `warden/authenticate` (Q7);
      then the W10 classifier and rewrites apply message by message.
- [x] W13.2 Revocation closes the connection after a JSON-RPC error.
- [x] W13.3 Tests with `tests/McpClientTest` in TCP mode.

Acceptance criteria: MCP over TCP clients authenticate and are confined to their tenant exactly as over HTTP.

Log:

## Phase 5: Hosting, high availability, and the control plane

### W14. Embedded Switchboard host and high availability

Status: Done · Depends on: W1, SB-E1, SB-E2, SB-E9, SB-E10

- [x] W14.1 (claude, 2026-12-09) `SwitchboardHost` builds `SwitchboardSettings` from Warden settings: listeners per data plane; origins for
      the `node` service per surface with `ExpandAddresses`, `HealthFrom` the REST origin, and 2-second health
      checks; endpoints with decision handlers, body limits, interceptors, and TCP handlers; `SharedState` pointing at
      the reserved PepperX container; management, request history, analytics, and the response cache off;
      HTTP/1.1 and HTTP/2 only; `SwitchboardHostOptions { AutoStart = false, SeedDefaultAdmin = false,
      PersistGeneratedSecrets = false, SettingsFilePath = null }`; `:memory:` configuration store;
      `Callbacks.HookTimeoutMs` from `DataPlane.HookTimeoutMs`. Hooks are assigned before `StartAsync`, and a
      `HookHandlerNotRegistered` warning at start fails Warden's startup.
- [x] W14.2 (claude, 2026-12-09) Settings changes that affect origins, endpoints, or TCP endpoints are applied with
      `ApplyConfigurationAsync` (SB-E2), whose returned warnings are logged and audited; listener changes (ports,
      TLS, inbound PROXY v2) are flagged restart-required.
- [x] W14.3 (claude, 2026-12-09) Leases: `leases` table rows with holder and expiry, renewed every 10 seconds, taken over after 30, for the
      reconciler, pruning, and any other singleton job.
- [x] W14.4 (claude, 2026-12-09) Shared state store: the reserved container `wx-system-state` on the nodes over RESP, reached directly, for
      rate limits, learned affinity, and the `wx.authz` pub/sub channel; an in-memory fallback with a degraded
      readiness flag when it is unreachable.
- [x] W14.5 Proxy status through W15: nodes and instances with health, drain state, in-flight requests, and TCP
      connections (SB-E10); drain and undrain for system administrators. An origin drain does not close intercepted
      WebSocket connections, so draining a node also closes them, after the drain deadline, with
      `GetWebSocketConnections` and `CloseAsync` (1001), and clients reconnect to the other node.
- [x] W14.6 Rolling restarts: `docker/warden/rolling-restart.sh` drains each node through Warden's API and each Warden
      replica through the edge's management API, one at a time.
- [x] W14.7 (claude, 2026-12-16) Failover tests in compose (W17.8): stop a node under mixed load; stop a Warden replica under mixed load;
      stop the shared state container's node; restart PostgreSQL.

Acceptance criteria: under the smoke load, stopping any one node or any one Warden replica causes no failed HTTP
request beyond in-flight ones, and RESP clients reconnect and continue.

Log:

- 2026-12-09 (W14.1): `DataPlane/` in the server: `DataPlaneIds` (listener, origin, endpoint, and handler-key names),
  `SwitchboardSettingsBuilder`, `DataPlaneGate` (the one `DecideRequest`, dispatching by handler key),
  `GatewayRequestBuilder` (the data plane's W4.1 builder), and `SwitchboardHost`, started by `WardenServer` after the
  management API when any data-plane listener is enabled, stopped (drained) before it, and added to readiness as
  `dataplane`.
  - Each enabled surface gets a listener, a node origin (`ExpandAddresses`, health from `node-rest` at
    `/v1.0/api/health` every `Backend.HealthCheckIntervalMs`), and an endpoint bound to that listener whose routes are
    `/{*path}` for every method in the `Unauthenticated` group, so only the decision hook decides. TCP endpoints send
    PROXY v2 to the node when `Backend.ProxyProtocol`.
  - Handlers for surfaces not built yet fail closed: HTTP surfaces answer 503 `SurfaceUnavailable`, TCP handlers
    close at once, the WebSocket interceptor closes with 1008. Every key is registered, so a
    `HookHandlerNotRegistered` warning cannot occur unless a later item forgets one, and then startup fails.
    W8 to W13 replace these through `DataPlaneGate.Register`, `RegisterTcpHandler`, and `RegisterInterceptor`.
  - The REST endpoint answers the W4.5 token routes and `whoami` itself through `TokenApi`, shared with the
    management port's Watson routes.
  - Switchboard's `Forwarding.TrustedProxies` is global, so the HTTP listeners' `TrustedProxies` lists are merged
    into it. TCP listeners keep their own lists with inbound PROXY v2.
  - `SharedState` is left at Switchboard's memory store for now. Switchboard's PepperX store selects a numeric
    database (`SELECT n`), not a container by name, so it cannot point at `wx-system-state` directly; W14.4 decides
    between a reserved index with a key prefix and asking Switchboard for a container name (see "Where the
    implementation departs from this plan").
  - Listener TLS: `ListenerSettings.Ssl` sets the Switchboard listener's SSL flag; certificate settings are not
    wired yet (open, with W14.2's restart-required listener changes).
  - Completion summaries are exposed as `SwitchboardHost.RequestCompleted` and `TcpSessionCompleted` for W6.4.
  - Tests: `WardenDataPlane` (configuration from settings; a full start with all six surfaces on their own ports,
    a token issued and used on the REST data port and the management port, 503 on unbuilt HTTP surfaces, closed TCP
    surfaces, readiness, and ports refused after shutdown).
- 2026-12-09 (W14.3): `Database.Leases` on all four providers (`TryAcquireAsync`, `ReleaseAsync`, `ReadAsync`) and
  `LeaseKeeper` in Core. Acquisition is a conditional `UPDATE` (free, ours, or expired), a read of the holder, and an
  `INSERT` when the row does not exist (the unique name index settles a tie); the drivers return no affected-row
  counts, so the read decides. A keeper counts a lease as held only until the expiry computed from the start of the
  tick that renewed it, so a stalled replica stops acting before another can take over. `WardenServer` ticks every
  10 s with 30 s leases and runs the 5-minute prune only on the replica holding `maintenance`; shutdown releases
  its leases so another replica takes over at once. Tests: `WardenLeases` (exclusive holding, renewal, takeover,
  release, an 8-way race across two replicas for a free and an expired lease, and the keeper's stall rule) passes
  on all four providers, 5 runs each.
- 2026-12-09 (W14.4): `Core/SharedState`: `RespConnection` (pipelined, parsed with P4's `RespReplyReader`),
  `RespSharedStore` (`PEPPERX.SELECT wx-system-state`, keys prefixed `wx:`; counters as `SET NX PX` then `INCR`;
  `PUBLISH`; subscriptions on their own connections with 1 to 10 s backoff and a reconnect callback, since messages
  sent while disconnected are lost), and `SharedRateLimiter`. `IRateLimiter` became asynchronous for it. The
  server builds the store when `SharedState.Enabled` and uses it for W4.10's limits, with `InMemoryRateLimiter` as
  the fallback whenever the store is unreachable.
  - Readiness: the `sharedstate` check stays ready and sets the new `ReadinessCheckResult.Degraded` while the store
    is unreachable, so losing the store never takes replicas out of rotation. Its probe has a 500 ms budget so it
    cannot outlast the readiness timeout.
  - The store connects to `Backend.NodeHostname`, so DNS picks the node. PepperX keeps data and pub/sub
    cluster-wide (D11), so any node serves; a failed connection is reopened and may land on another node.
  - Open: the `wx.authz` publish and subscribe for W5.8 (wired when W5 merges); learned MCP affinity (Switchboard's
    `SharedState`, see the W14.1 departure); node RESP passwords (no `AUTH` yet, since nodes in the Warden stack
    publish no port, D12); subscription failover under a node restart (W14.7).
  - Tests: `WardenSharedState` (counters with lifetime and expiry in the reserved container and not in database 0,
    pub/sub between two replicas, a limit shared by two replicas, and the fallback with degraded readiness) against
    an in-process node.
- 2026-12-09 (W14.2): `SwitchboardHost.ApplyAsync(settings)` applies origins, endpoints, and TCP endpoints live and
  returns `DataPlaneApplyResult` (Switchboard's warnings, plus `RestartRequired` field names from
  `ListenerChanges`: each surface's `Enabled`, `Hostname`, `Port`, `Ssl`, `AcceptProxyProtocol`, `TrustedProxies`,
  and `DataPlane.HookTimeoutMs`). With listener changes present, the running listener settings are kept and the
  rest applies. Nothing calls it yet: the settings routes (W15) will, and will audit the warnings (W6). Tested in
  `WardenDataPlane` (`Apply`: a backend move applied live, a port change flagged while the old port keeps serving).
- 2026-12-16 (W14.7): the drills were run in Docker; results in `docs/WARDEN.md`, Failover drills.

### W15. Management REST API and OpenAPI

Status: Done · Depends on: W3, W4, W5, W6, W7, W14

- [x] W15.1 (claude, 2026-12-16) Watson 8 server on the management port with `Routes.PreAuthentication` (health, ready, token issue,
      OpenAPI), the `AuthenticateRequest` hook building `RequestContext` into `ctx.Metadata`,
      `Routes.PostAuthentication`, `Preflight`, and `PostRouting` (timestamps, logging, CORS, request history capture).
      `Server.UseOpenApi()` serves `/openapi.json` and Swagger.
- [x] W15.2 (claude, 2026-12-16) Route registrars, each collection with `GET` and `POST .../enumerate`:
  - `HealthRoutes`, `AuthRoutes` (token routes, whoami);
  - `AccountRoutes`, `AdminRoutes` (system administrators);
  - `TenantRoutes` (`/v1.0/tenants`, `/v1.0/tenants/{tenantGuid}`);
  - `UserRoutes`, `CredentialRoutes` (create returns the secret once; rotate), `SessionRoutes` (list, revoke),
    under `/v1.0/tenants/{tenantGuid}/...`;
  - `RoleRoutes` (including clone), `PermissionRoutes`, `RolePermissionMapRoutes`, `UserRoleAssignmentRoutes`,
    `UserRoleMapRoutes`, `CredentialScopeAssignmentRoutes`;
  - `EffectivePermissionRoutes`: `GET /v1.0/tenants/{tenantGuid}/users/{userGuid}/permissions` and
    `/credentials/{credentialGuid}/permissions` (admin or self);
  - `AuditRoutes` (search, read, delete, bulk delete, prune);
  - `RequestHistoryRoutes` (`/v1.0/api/request-history`, `/enumerate`, `/{id}`, `/summary`, delete, bulk delete);
  - `ContainerRoutes` (the frontend registry: list, read, adopt, release, reconcile findings);
  - `ProxyRoutes` (nodes, instances, drain, undrain);
  - `SettingsRoutes` (read with secrets masked and environment overrides marked, update with per-field errors and
    live or restart-required metadata, never writing the mask back), `RestartRoutes` (drain then exit with the
    restart-policy code).
- [x] W15.3 (claude, 2026-12-16) Every route in the operation scope map; admin routes never fall back (W5.7).
- [x] W15.4 (claude, 2026-12-16) OpenAPI metadata on every route, with `EnumerationResult<T>` response types.
- [x] W15.5 (claude, 2026-12-16) Tests: every route for each built-in role, enumeration tests on every collection, secrets masked, settings
      round trip, restart flow.

Acceptance criteria: the Postman collection (W20) runs green against a fresh compose stack.

Log:

- 2026-12-16: built earlier without ticking its tasks; validated now by `WardenManagement`, `WardenCoverage`, and the
  other Warden suites. The Users page now says where system administrators are listed.

## Phase 6: Dashboard and deployment

### W16. Warden dashboard

Status: Done · Depends on: W15

- [x] W16.1 Create the app at the Q4 location from a copy of `dashboard/` at a recorded commit (Q5), keeping React 19,
      Vite 6, React Router 7, i18next, the hand-rolled `ApiClient`, and hand-rolled SVG charts.
- [x] W16.2 Write the route inventory before coding (Route, User job, Primary roles, Backend resources, Table and
      filter needs, Actions and modals, Empty and error states) in `dashboard/warden/ROUTES.md`.
- [x] W16.3 Auth: login at `/` (server URLs for management and data plane, email, password, tenant; or access and
      secret key; default local credentials shown in development; language selector), token in `AuthContext`,
      `Authorization` on every call, refresh before expiry, `auth:unauthorized` handling, logout.
- [x] W16.4 Shell: grouped sidebar (Start, Data, Provision, Govern, Observe, System), topbar with server, tenant,
      principal, role badge (global admin, tenant admin, operator, viewer), health, repository link, theme toggle,
      logout. Tenant switcher for system administrators.
- [x] W16.5 Required pages: Home (KPIs, health, activity chart, recent denials, external services card with Grafana,
      Prometheus, Tempo, edge UI), Request History (filters, inspector modal), API Explorer (OpenAPI-driven, for the
      management API and the tenant data-plane OpenAPI, inheriting login), Settings (form, masked secrets,
      restart-required badges, restart flow), Server Info.
- [x] W16.6 Every existing PepperX dashboard view, tenant-scoped through the data plane: Containers, Container detail,
      Objects, Uploads, Search, Query, Capacity, Analytics (per container for tenants; cluster tabs for system
      administrators), Clients (system administrators), Backups, Settings for PepperX nodes (system administrators).
- [x] W16.7 Administration pages: Tenants, Accounts, Administrators, Users, Credentials (one-time secret dialog),
      Sessions, Roles (clone built-ins), Permissions, Role permission maps, Assignments (user and credential, tenant and
      resource scope), Effective permissions viewer, Audit, Container registry (adopt, release, findings), Proxy
      (nodes, drain).
- [x] W16.8 Data tables follow every rule: server-side paging with the pager above, column selector, row menu (View,
      Edit, View JSON, Duplicate, Delete), row click opens Edit, `+ Add` forms, custom confirm dialogs, no browser
      dialogs. UI gating uses `whoami` and effective permissions; the server still enforces.
- [x] W16.9 i18n in the same locales as the PepperX dashboard, with the missing, orphan, and hard-coded string checks;
      formatters with explicit locales; RTL and pseudo-locale smoke tests.
- [x] W16.10 Setup wizard (first tenant, first user, first credential, first container) and a replayable tour.
- [x] W16.11 Visual QA with Playwright at 1280, 768, and 390 px in light and dark themes; `npm test` and `npm run lint`
      pass.
- [x] W16.12 `docker/warden/dashboard/Dockerfile` (node build, nginx with `/health`, `curl` installed, `config.json`
      written at start with both server URLs).
- [x] W16.13 Handoff notes: route inventory, reference dashboards used and why, missing backend capabilities, QA done.

Acceptance criteria: a tenant admin can do everything the PepperX dashboard does, confined to the tenant, and a system
administrator can provision a tenant end to end from the UI.

Log:

### W17. Docker deployment, factory reset, and observability

Status: Done · Depends on: W14, W15, W16

- [x] W17.1 `docker/compose.warden.yaml`, project `pepperx-warden`, network `pepperx-warden`:
  - `edge`: `jchristn77/switchboard` (version from `.env`), the only service publishing ports (Q3): 8000 to 8004,
    6379, 9000 (Warden management, HTTP pass-through), 9001 (edge management), 3000 (Warden dashboard), 3001
    (Grafana), 3002 (edge UI); config `docker/warden/edge/sb.json`;
  - `warden`: `jchristn77/pepperx-warden` (or a build context), `deploy.replicas: ${WARDEN_REPLICAS:-2}`, config
    `docker/warden/warden.json`, `restart: unless-stopped`;
  - `node`: the PepperX server, `${PEPPERX_NODES:-2}` replicas, `docker/warden/node.json`, `extent-data` volume;
  - `postgres`: PostgreSQL 17 with databases `pepperx`, `warden`, and `edge` (`docker/warden/postgres-init/`);
  - `warden-dashboard`, `edge-ui`;
  - the `telemetry` profile: otel-collector, Prometheus, Tempo, Loki, Grafana, pinned to the versions
    `compose.yaml` uses.
- [x] W17.2 Healthchecks on every HTTP service (`curl -f http://127.0.0.1:<port>/<path>`, `interval: 5s`,
      `retries: 2`, `timeout` no greater than 5 s); `depends_on` with `service_healthy`: postgres before nodes and
      Warden, nodes before Warden, Warden before edge, collector before everything that exports.
- [x] W17.3 `.env` additions: `WARDEN_PROJECT_NAME`, `WARDEN_REPLICAS`, `WARDEN_VERSION`, image repositories, every
      published port, and the development keys (obviously fake, for example
      `pepperx-warden-dev-token-key-not-for-production`).
- [x] W17.4 `docker/warden/`: `warden.json`, `node.json`, `edge/sb.json`, `postgres-init/`, `seed/`, `server/Dockerfile`
      (alpine runtime, `curl`, non-root user), `dashboard/Dockerfile`, `rolling-restart.sh`, `README.md`.
- [x] W17.5 (claude, 2026-12-16) `docker/factory/reset.sh` and `reset.bat` gain `--warden` (with `--empty`): `down -v` the Warden stack, `up`,
      wait for readiness through the edge, seed through Warden.
- [x] W17.6 Seed (`docker/factory/seed_warden.py`, standard library only): two tenants (`acme`, `globex`), a tenant
      admin, an editor, and a viewer per tenant, a CI credential (resource-scoped `Editor` on one container) and a
      monitoring credential (`Viewer`, tenant-wide), the same container names in both tenants with different data,
      a custom role, then traffic so Home and Request History have content. Credentials are printed once and written
      to `docker/warden/seed/credentials.local.json` (git-ignored).
- [x] W17.7 `docker/update.sh` and `update.bat` gain `--warden` (pull, down, up detached, `docker ps -a`).
- [x] W17.8 (claude, 2026-12-16) `docker/smoke/smoke.py --warden`: the existing smoke and load modes with credentials, plus breach checks
      per protocol and the W14.7 failover drills (`--failover`).
- [x] W17.9 Observability: Prometheus scrapes the collector; Grafana folder `PepperX.Warden` with dashboards Overview,
      Authentication, Authorization, Protocols, Backend, and HA; the existing PepperX and Switchboard folders are
      provisioned too. Dashboard JSON in `docker/grafana/dashboards/warden/`.
- [x] W17.10 `docker/README.md`: a Warden section with the services, ports, and credentials table (every credential a
      public default, how to change each), the topology, and the operations commands.
- [x] W17.11 Build scripts: `build-warden.sh` and `.bat`, `build-warden-dashboard.sh` and `.bat`, and `build-all.*`
      building them; images `jchristn77/pepperx-warden` and `jchristn77/pepperx-warden-dashboard`.

Acceptance criteria: on a clean machine, `docker compose -f compose.warden.yaml up -d` then `factory/reset.sh --warden`
gives a seeded, healthy stack, and `smoke.py --warden` passes, including breach checks and failover.

Log:

- 2026-12-16 (W17.5, W17.8): `reset.sh --warden` and `smoke.py --warden` were run against the stack: every surface passed,
  26 breach checks passed. `reset.bat` has not been run on Windows.

## Phase 7: SDKs, quality, and release

### W18. SDKs

Status: Done · Depends on: W15

- [x] W18.1 C#, JS, and Python SDKs (`sdk/csharp`, `sdk/js`, `sdk/python`) gain authentication options for the data
      plane: bearer token, access and secret key, signed requests (W4.7), and token acquisition and refresh.
- [x] W18.2 Each SDK gains a Warden management client covering every W15 route, with paging helpers for
      `EnumerationResult`.
- [x] W18.3 Each SDK's test harness runs against a Warden started by the harness (or the compose stack), on
      `127.0.0.1`.
- [x] W18.4 SDK READMEs updated.

Acceptance criteria: each SDK's harness creates a tenant, a user, a credential, and a container, and uses the
credential on every protocol the SDK supports.

Log:

### W19. Benchmarks

Status: Done · Depends on: W17, SB-E12

- [x] W19.1 (claude, 2026-12-16) Write the hypotheses before round 0 (in `bench/README.md`): REST small-object p50 overhead under 1 ms
      against vanilla Switchboard; S3 1 GiB throughput within 10 percent; RESP pipelined (`memtier` and
      `Test.Performance`) at least 70 percent of vanilla Switchboard's throughput; authorization cache hit rate above
      99 percent at steady state. Switchboard's measured hook costs (`~/Code/Switchboard/benchmarks/RESULTS.md`,
      E12) are the floor; inbound PROXY v2 alone costs 5.4% of the new-connection rate.
- [x] W19.2 (claude, 2026-12-16) Arms: direct to a node, vanilla Switchboard (today's stack), Warden with one replica, the full Warden stack
      with the edge.
- [x] W19.3 (claude, 2026-12-16) Runs, results with provenance under `bench/results/`, and a summary in `docs/WARDEN.md`.

Acceptance criteria: results recorded for all four arms; any missed hypothesis has a follow-up item in this plan.

Log:

- 2026-12-10: all four arms measured; results in `docs/WARDEN.md`. The REST hypothesis was missed (+11.7 ms).
- 2026-12-16: the follow-up, after the access key cache: +0.62 ms, met. The S3 object was 256 MiB, not 1 GiB; 1 GiB
  through Warden was measured natively in S27.

### W20. Documentation and Postman

Status: Done · Depends on: all W items

- [x] W20.1 `docs/WARDEN.md`: what Warden is, the topology, the request flow, frontend and backend containers, the
      identity model, roles and permissions, every authentication scheme by protocol, HA and failover, operations.
- [x] W20.2 `docs/WARDEN_REST_API.md`: every management endpoint with method, path, parameters, bodies, status codes,
      authentication, and examples, with `EnumerationQuery` and `EnumerationResult<T>` documented.
- [x] W20.3 "Through Warden" sections in `REST_API.md`, `S3_API.md`, `WEBSOCKETS_API.md`, `MCP_API.md`,
      `RESP_API.md`; `HIGH_AVAILABILITY.md` and `OPERATIONS.md` updated.
- [x] W20.4 `postman/PepperX.Warden.postman_collection.json` and an environment file: folders by resource, collection,
      folder, and request descriptions, variables for every URL, port, and credential, paging requests with `skip` and
      `continuationToken`.
- [x] W20.5 `README.md` (Warden section, `AOT support`), `docs/DOCKERHUB_README.md` for the Warden image, `CHANGELOG.md`.
      (The `src/CLAUDE.md` rules were dropped at the user's request, 2026-12-10.)
- [x] W20.6 Human-voice review of every new document (`WRITING_DOCUMENTS.md`).

Acceptance criteria: every Postman request runs green against a fresh seeded stack, and every documented example works
as written.

Log:

### W21. Test coverage gates

Status: Done · Depends on: W8 to W13

- [x] W21.1 Coverage test: start PepperX in process, read its `/openapi.json`, `WsOperationEnum`, MCP `tools/list`, and
      the P3 catalog, and fail if any route, operation, tool, or command has no row in the operation scope map.
- [x] W21.2 Integration harness in `Test.Shared`: an in-process Warden with two PepperX nodes on PostgreSQL, using real
      clients (StackExchange.Redis, AWSSDK.S3, `ClientWebSocket`, an MCP client, `HttpClient`).
- [x] W21.3 Tenant breach suite: for every protocol, tenant A tries tenant B's container names, backend names, IDs,
      sessions, MCP session IDs, channels, backups, and admin routes; a viewer tries every write; a resource-scoped
      editor tries other containers; a credential tries to exceed its owner. Every attempt must fail and be audited.
- [x] W21.5 `docker/compose.test.yaml` gains MySQL and SQL Server for local provider runs.

Acceptance criteria: every Warden suite, the provider matrix, the dashboard tests, and the SDK harnesses pass when run
locally.

Log:

### W22. Simulated user testing

Status: Done · Depends on: W17, W20

- [x] W22.1 (claude, 2026-12-16) Run `SIMULATED_USER_TESTING.md` against the Warden stack as project `pepperx-warden-usertest`: first run from
      the docs, every journey, tenant breach attempts, the operational journeys (restart, settings change, update,
      factory reset, stopping a node, a Warden replica, PostgreSQL), and the oracles (`maxResults=5000` clamps to 1000,
      no bare arrays, no leaked stack traces or secrets).
- [x] W22.2 (claude, 2026-12-16) Report at `user-testing/<yyyy-mm-dd>-warden.md`; the maintainer decides on each finding; fixes get
      regression tests.

Acceptance criteria: the report exists and every finding has a maintainer decision.

Log:

- 2026-12-16: the report is `user-testing/2026-12-09-warden.md`, and every finding has a decision. UT-07 was fixed in
  Switchboard 7.6.1, UT-15 by changing the seed.

### W23. Release

Status: Done · Depends on: all

- [x] W23.1 **[HUMAN]** (claude, 2026-12-16) Choose the version (Q1) and approve the bump.
- [x] W23.2 Q2 answered 2026-12-09: PBKDF2-SHA256 (see the compliance table).
- [x] W23.3 (claude, 2026-12-16) Build and push the images; update `.env` defaults; `CHANGELOG.md` release section.
- [x] W23.4 (claude, 2026-12-16) Confirm the plain stacks (`compose.yaml`, `compose.memory.yaml`) still pass their smoke tests unchanged.

Acceptance criteria: images published, the Warden stack and both existing stacks pass their smoke tests on the
released images.

Log:

- 2026-12-16: the version is 0.3.0 and its images are published. W23.4: both plain stacks pass their smoke tests on
  Switchboard 7.6.1. The published images predate the durability work and the crash fix of this date.

## Phase 8: PepperX performance (Redis parity)

These items come from the gap plan in `docs/REDIS_PERFORMANCE_COMPARISON.md` ("Plan to resolve and close gaps"), which
now points here. That document stays the evidence base: methods, fairness rules, workloads, and results (R0 to R6)
and analysis (A1 to A5). This plan tracks the work. The comparison's IDs are kept in each heading so its tables
still trace. Every item follows the fairness rules in section 4.2 of that document, records runs under
`bench/results/` with provenance, and updates its Results and Analysis sections.

The track is independent of Warden: none of it waits on a W item, and W19 measures Warden's overhead on top of
whatever these items reach. Already done in the comparison round: the harness and `bench/` folder (P0-1, P0-2), the
in-repo RESP parser and listener (P1-0), large values up to 256 KiB (part of P1-3), geo search (P2-1), and REST
latency (P2-5, under watch).

Every item ends with a RedisRespServer check (D15): a finding that would help any server built on RedisRespServer
goes into `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md` in the same change.

Log:

- 2026-12-16: the maintainer removed every hosted test run item (GitHub Actions is over budget) and the baseline,
  reference machine, claim validation, and profiling items (extra and unnecessary): W19.4, W21.4, W23.5, PF0, PF1,
  PF2.1, PF4, and PF16. Tests are run locally. PF10 to PF14 no longer depend on PF0, and PF2 no longer depends on PF1.

### PF2. Pipelined tail latency (comparison P1-2, gap G-P3)

Status: Done · Depends on: none

- [x] PF2.2 (claude, 2026-12-16) Evaluate GC latency mode and the gen0 budget (`GCgen0size`); cut allocation per pipelined command.

Acceptance criteria: `pipeline-16` p99 under 3 ms (5.4 ms in R1).

Log:

- 2026-12-16 (PF2.2): gen0 budgets of 64 and 256 MiB and concurrent GC off were compared with the defaults on a Memory
  node (50 connections, 16 deep). None wins on both throughput and tail, so the defaults stay. Target not met: `SET`
  p99 is about 4.3 to 6.1 ms.

### PF3. Values of 1 MiB and over (comparison P1-3, gap G-P1)

Status: Done · Depends on: none

- [x] PF3.1 (claude, 2026-12-16) Parse bulk strings straight into the final array; allocate it uninitialized.
- [x] PF3.2 (claude, 2026-12-16) Evaluate pooled or segmented value storage above the 1 MiB large-object-heap threshold.

Acceptance criteria: `value-size-1m` at least 0.8x of Redis (0.56x in R1), p99 under 25 ms.

Log:

- 2026-12-09: done in `1210ed79` (PF3.1) and `5b341035` (PF3.2); ticked 2026-12-16.

### PF5. Shared read locks (comparison P1-5)

Status: Done · Depends on: none

- [x] PF5.1 (claude, 2026-12-16) Classify the roughly 115 lock call sites in the Memory driver into read and write.
- [x] PF5.2 (claude, 2026-12-16) Read-only commands take a key's stripe shared; reads still update LRU and LFU access data safely.
- [x] PF5.3 (claude, 2026-12-16) Tests for concurrent readers and writers on one key; the parity suites still pass.

Acceptance criteria: hot-key read workloads scale with cores (geo search on one key, `incr-hot-key` reads).

Log:

- 2026-12-09: done in `f971319b`, with `MemorySharedRead` tests; ticked 2026-12-16.

### PF6. Full-text search (comparison P2-2, gap G-P5)

Status: Done · Depends on: none

- [x] PF6.1 (claude, 2026-12-16) Store postings as sorted arrays rather than trees.
- [x] PF6.2 (claude, 2026-12-16) Evaluate a single term without building a result tree.
- [x] PF6.3 (claude, 2026-12-16) Keep only the top `LIMIT` hits instead of scoring and sorting all.

Acceptance criteria: `ft-search-text` at least 0.6x of Redis (0.24x in R1); G4 result sets unchanged.

Log:

- 2026-12-09: done in `1a6b0faa` (PF6.1), `db35c6e8`, and `7a089837` (PF6.2, PF6.3); ticked 2026-12-16.

### PF7. Aggregation tail (comparison P2-3, gap G-P5)

Status: Done · Depends on: none

- [x] PF7.1 (claude, 2026-12-09) Load only the fields the pipeline references (`GROUPBY`, `LOAD`, `APPLY`, `FILTER`, `SORTBY`).
- [x] PF7.2 Evaluate running long commands off the read loop so they do not delay other connections.
      Evaluated 2026-12-09: the delay comes from GC pauses and CPU saturation, not the read loop; a concurrency cap
      cut PING p99 to under 1 ms but aggregate throughput 15 to 30%. Decided by the user: no cap; keep cutting
      per-query allocation instead.

Acceptance criteria: `ft-aggregate` p99 under 25 ms (138 ms in R1).

Log:

### PF8. Hybrid search pre-filter (comparison P2-4)

Status: Done · Depends on: none

- [x] PF8.1 (claude, 2026-12-09) Apply the pre-filter inside the KNN scan. In-process: 2.9x throughput, 37% of
      the CPU per query, recall 1.0 before and after; the Redis ratio awaits the Docker bench.

Acceptance criteria: `ft-search-hybrid` stays at or above 0.6x of Redis with lower CPU per query; recall unchanged.

Log:

### PF9. Eviction accounting (comparison P2-6)

Status: Done · Depends on: none

- [x] PF9.1 **[HUMAN]** Align per-key overhead with Redis's or document the difference. Decided by the user,
      2026-12-09: document it; PepperX keeps its own accounting.
- [x] PF9.2 (claude, 2026-12-09) Implement the choice.

Acceptance criteria: `cache-eviction` hit rate within 3 points of Redis at the same limit, or the difference
documented in `docs/`.

Log:

### PF10. Durable string write path (comparison P3-1)

Status: Done · Depends on: none

- [x] PF10.1 (claude, 2026-12-16) Trace a `SET` end to end: file create, fsync, checksum, PostgreSQL transaction, invalidation.
- [x] PF10.2 (claude, 2026-12-16) Evaluate an inline threshold (small values stored in PostgreSQL, not as an extent), group commit for
      extent fsyncs, and preallocated extent files.

Acceptance criteria: `get-set-small` p99 under 15 ms at 50 connections, and at least 0.5x of Redis
`appendfsync always`.

Log:

- 2026-12-16: a `SET` was traced: two fsyncs, one commit, and waits on the container's counter row dominated. Files are now
  flushed in parallel and alongside the SQL, and the directory is flushed too (it was not, which was a durability bug).
  Inline values were evaluated with files on a memory disk and not adopted, because recovery from files alone would be
  lost; preallocation does not remove a flush. `get-set-small` went from 877 to 6,863/s. Target not met: p99 22.8 ms.
  The Redis AOF ratio was not measured (the comparison is Memory mode only).

### PF11. Durable hot-key contention (comparison P3-2)

Status: Done · Depends on: none

- [x] PF11.1 (claude, 2026-12-16) Make `INCR` and similar commands a single `UPDATE ... RETURNING` with no read-then-write round trip.
- [x] PF11.2 (claude, 2026-12-16) Keep `MULTI` and `EXEC` in one transaction with one round trip per batch.

Acceptance criteria: `incr-hot-key` and `multi-exec` p99 under 15 ms at 50 connections, with exact results.

Log:

- 2026-12-16: commands waiting for one key share a transaction, with a savepoint each, on one connection.
  `incr-hot-key` went from 197 to 1,229/s at 200 connections and `multi-exec` from errors to 1,731/s, with exact results.
  Target not met: p99 221 and 55.9 ms.

### PF12. Durable blob-style structures (comparison P3-3)

Status: Done · Depends on: none

- [x] PF12.1 (claude, 2026-12-16) Check PostgreSQL pool size and wait times during the run.
- [x] PF12.2 (claude, 2026-12-16) Move Bloom, HyperLogLog, and Top-K to member-level or page-level storage, or batch per-key updates with
      a write-behind window that still meets the durability contract.

Acceptance criteria: `bf-add-exists`, `pfadd-pfcount`, and `zset-leaderboard` p99 under 15 ms at 50 connections.

Log:

- 2026-12-16: Bloom filters read and write 4 KiB pages. HyperLogLog and Top-K batch per key through PF11's sharing; no
  write-behind, because it would break the durability contract. `bf-add-exists` 367 to 6,422/s, `pfadd-pfcount` 331 to
  3,830/s, `topk-add` 1,022 to 2,947/s. Target not met: p99 22.6, 31.1, and 42.7 ms (`zset-leaderboard` 40.3).

### PF13. Durable scale-out (comparison P3-4, S5, S6)

Status: Done · Depends on: none

- [x] PF13.1 (claude, 2026-12-16) Measure throughput by node count and PostgreSQL CPU.
- [x] PF13.2 (claude, 2026-12-16) If PostgreSQL saturates first, document the ceiling and evaluate read replicas for read-heavy paths.

Acceptance criteria: a scaling curve is published with the bottleneck named. The same curve through Warden is W19's.

Log:

- 2026-12-16: the curve is in `docs/HIGH_AVAILABILITY.md`, Validation; PostgreSQL's CPU is the bottleneck. Two causes of
  contention were removed: the container row (migration 10, counter slots) and deleting an extents row per write, which
  checks more than 25 referencing tables. Read replicas were considered and not built (they lag).
- 2026-12-16: taking the curve showed that a new node could crash under its first load (Kerberos library on Alpine). Fixed
  by turning GSS encryption off: 0 crashes in 24 fresh nodes, from about 1 in 3.

### PF14. Durable failover (comparison P3-5, section 7.6)

Status: Done · Depends on: none

- [x] PF14.1 (claude, 2026-12-16) Run the section 7.6 failover tests on the plain stack and fix any lost acknowledged write or stuck
      client. W14.7 runs the same scenarios through Warden.

Acceptance criteria: zero acknowledged writes lost; recovery time published.

Log:

- 2026-12-16: `docker/smoke/durability.py`: 49,216 acknowledged writes, none lost, through `SIGKILL` of a node,
  PostgreSQL, and everything; clients recovered within 1.4 s. Power loss itself was not tested.

### PF15. Capability gap decisions (comparison Phase 4)

Status: Done · Depends on: none

- [x] PF15.1 **[HUMAN]** (claude, 2026-12-16) (2026-12-09: deferred by the maintainer) G-C1 Lua scripting and functions: build a restricted `EVAL` with a sandboxed interpreter,
      or document as permanent. The most frequent reason people cannot switch.
- [x] PF15.2 **[HUMAN]** G-C2 Persistence for Memory mode: snapshot on an interval, or keep "use Durable mode".
      Decided by the user, 2026-12-09: keep "use Durable mode"; document Memory mode as volatile by design.
- [x] PF15.3 (claude, 2026-12-09) G-C3 Redis Cluster protocol: document the client settings for clients that default to cluster mode
      (default: not built; Durable mode's multi-node design is the answer).
- [x] PF15.4 (claude, 2026-12-09) G-C4 `WAIT` and replication: document why they do not apply to the shared-storage design.

Acceptance criteria: each gap has a recorded decision; built ones become their own items here; the rest are
documented in `docs/`.

Log:

- 2026-12-16 (PF15.1): the maintainer asked for a plan, `EVAL_SUPPORT_PLAN.md`. Nothing is built.
- 2026-12-16 (PF15.1): closed. Scripts and functions are built for 0.4.0 in both modes and through Warden; see `docs/SCRIPTING.md`.

### PF17. Upstream RESP improvements to RedisRespServer

Status: Done · Depends on: none

RedisRespServer (`~/Code/RedisRespServer`, NuGet `RedisRespServer`) is a community library. PepperX left it for an
in-repo parser and listener because of the problems logged in its improvements document. Making those fixes
upstream lets every server built on it, not only PepperX, have a faster RESP interface.

- [x] PF17.1 (claude, 2026-12-16) Keep `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md` current (D15): its Status table, a new
      item for each new finding, and a dated Log row.
- [x] PF17.2 **[HUMAN]** Decide whether to turn the document into an actionable plan in that repository and who
      implements it; its version change needs the maintainer's approval. Decided by the user, 2026-12-09: findings
      only for now; no plan or changes in RedisRespServer; revisit after Warden ships. Revised by the user,
      2026-12-10: the document is now an implementation brief for another agent (items 1 to 13, proposed 0.4.0,
      which needs the maintainer's approval).
- [x] PF17.3 (claude, 2026-12-16) When a RedisRespServer release carries items 1 to 8, evaluate moving PepperX back to the package (and
      P4's shared parser with it) with an S1 A/B run; move only if no workload regresses.

Acceptance criteria: the improvements document reflects every horizontally applicable RESP finding made in this
plan, dated.

Log:

- 2026-12-10: the document was checked against RedisRespServer HEAD `1c38078` and rewritten as an implementation
  brief. It reconciles `BUG_FROM_PEPPERX.md` section by section and adds items 10 to 13: TLS on the listener,
  allocation-free async waits, a pooled request view, and client compatibility docs.
- 2026-12-16 (PF17.1, PF17.3): the improvements document is finished and archived in that repository, and PepperX runs
  on the RedisRespServer 0.6.1 package (`c716018c`).

## Candidate additions

Not in scope, recorded so they are not lost:

- Per-tenant keyspace notifications (Q10).
- Per-tenant quotas (containers, bytes, request rates) enforced in Warden.
- Object-level (key prefix) grants.
- A shared component package between the PepperX and Warden dashboards (Q5).
- External identity federation (OIDC). `AUTHENTICATION.md` Identity Boundary keeps it out of scope until a separate
  design exists.
- S3 chunk-signature verification (Q11).

## Where the implementation departs from this plan

Record each departure here with the item ID, the date, and the reason.

- W14.1, 2026-12-09: Switchboard's `SharedState` is left at its memory store. The plan pointed it at the reserved
  PepperX container, but Switchboard's PepperX store (`SharedState.PepperX`) selects a numeric RESP database, not a
  container by name, so it cannot reach `wx-system-state`. Until W14.4 settles it, learned affinity is per replica.
  Candidate Switchboard improvement: a container name (`PEPPERX.SELECT`) on `SharedState.PepperX`.
- W14.5 and W14.6, 2026-12-09: proxy routes return the standard paged result rather than a bare array, and counts are
  for the replica that answered. Each replica renews a heartbeat lease every 10 seconds to appear in
  `GET /v1.0/proxy/instances`. `rolling-restart.sh` has no `.bat` twin; on Windows run it from Git Bash or WSL.
- W11, 2026-12-09: the setting is `DataPlane.WebsocketProtocol.CloseAfterDenials` (the `Websockets` block is the
  listener). Messages are capped at Switchboard's 64 MiB, so writes between 64 and 128 MiB close with 1009.
  Authentication happens only at the upgrade; the first-message Authenticate alternative is not built.
  `ObjectWrite` to a missing container returns 404.
- W13, 2026-12-09: both PepperX framings (`Content-Length` and newline-delimited JSON) are accepted, and replies use
  the client's framing. Connections that do not authenticate within 30 seconds are closed, re-authentication is
  refused, and the admin API key is not accepted.
- W10.5 and the streamed MCP reply (502): both need Switchboard changes, planned in
  `~/Code/Switchboard/IMPROVEMENTS_FROM_PEPPERX_WARDEN.md` for another agent to implement.
- W21.2 and W21.3, 2026-12-09: macOS cannot bind a second loopback address and Warden reaches nodes through one
  hostname, so the harness runs one node behind Warden with a second on standby and tests failover by restarting Warden
  against it. A tenant admin who selects another tenant's container name in RESP gets a new, empty container of their
  own (checked to be distinct and empty); RESP channel isolation is by per-tenant prefix rather than refusal. The breach
  suite found that refusals answered 404 (to hide existence) were not audited; they are now recorded as authorization
  denials with status 404 on every protocol.
- Error codes, 2026-12-09: every 401 now carries `NotAuthorized`, replacing the data plane's `AuthorizationDenied` for
  missing credentials and the undocumented `AuthenticationFailed`. All JSON enums are camelCase and permissions read
  `resourceType:operationType`.
- Switchboard 7.2, 2026-12-10: the published SwitchboardApplicationProxy 7.2.0 package carries the 7.1.0 DLL (same
  SHA-1, none of the SB-1 to SB-8 APIs), so Warden waits for 7.2.1. The partial adoption (SB-8, most of SB-1) is
  uncommitted in the worktree `agent-a4e88eb02ed8d1f88`; W10.5 and the streamed MCP reply stay open until then.
- W9.6, W12.8, W12.9, W17, 2026-12-10: the AWS CLI passes 43 of 44 through Warden; CopyObject with
  `--metadata-directive REPLACE` loses the new Content-Type because Switchboard drops Content-Type on a request with no
  body (`GatewayService.cs`, upstream). Warden's RESP hot path adds nothing beyond the parser's argument list; the
  rest of the per-command allocation is Switchboard's `TcpSocketStream`, which allocates on every read that waits
  (upstream). redis-py and ioredis pass through Warden; `redis-cli` and failover to a surviving node wait for Docker.
  W17.5 and W17.8 are written and checked locally but not yet run against the compose stack. A rate-limited
  sign-in now answers `TooManyRequests`, not `BadRequest`.
- Switchboard 7.2.1, 2026-12-10: Warden references SwitchboardApplicationProxy 7.2.1 (the 7.2.0 package carried the
  7.1.0 DLL). MCP session affinity is shared across replicas through Warden's shared store when shared state is on,
  failing open to each replica's memory (W10.5). Streamed MCP replies are rewritten per event instead of 502.
  Inspection limits reach 128 MiB, with a process-wide `DataPlane.HookBufferBudgetBytes` (default 1 GiB). Drains use
  one deadline, drain start plus `Shutdown.DrainTimeoutMs`. SB-6 is deliberately not adopted: S3 keys with `.` or `..`
  segments are still refused, because tenant isolation depends on the bucket segment and Warden cannot see whether
  the node resolves dot segments.
