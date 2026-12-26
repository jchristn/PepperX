# PepperX.Warden

PepperX has no authentication, no tenants, and no access control. That is deliberate: a PepperX controller is meant to
sit behind something that decides who may call it. Without that something, anyone who can reach a port can run
`FLUSHALL`, delete a container, or read the controller's raw settings.

PepperX.Warden is that something. It is a separate .NET server that takes over every port a PepperX deployment
exposes (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, and RESP, and since 0.7.0 NFS and SMB when turned on), embeds Switchboard to relay traffic to the
controllers, and puts authentication, tenant resolution, role-based access control, name rewriting, and accounting in
the middle of every call. The design gives each tenant its own container namespace, so two tenants can each own a
container called `images` and never see each other's data.

Warden first ships in PepperX 0.3.0. All six data planes, the management API, controller drain, the dashboard, and the
Docker stack are built, and the [failover drills](#failover-drills) have been run. The table below lists each part. The plan, with its decisions and progress logs, is [`archive/WARDEN_PLAN.md`](../archive/WARDEN_PLAN.md), and
every management route is documented in [`WARDEN_REST_API.md`](WARDEN_REST_API.md).

Warden is optional. PepperX alone, and PepperX behind a vanilla Switchboard (`docker/compose.yaml`,
`docker/compose.memory.yaml`), keep working as they do today, with no authentication.

---

## Contents

- [What runs in this version](#what-runs-in-this-version)
- [Topology](#topology)
- [Request flow](#request-flow)
- [Frontend and backend containers](#frontend-and-backend-containers)
- [Identity](#identity)
- [Roles and permissions](#roles-and-permissions)
- [Authentication](#authentication)
- [Accounting](#accounting)
- [High availability](#high-availability)
- [Performance](#performance)
- [Configuration](#configuration)
- [Running Warden locally](#running-warden-locally)
- [See also](#see-also)

---

## What runs in this version

| Part | State |
|---|---|
| Settings (`warden.json`), environment overrides, key checks, logging, graceful shutdown | Built |
| Warden's database on SQLite, MySQL, PostgreSQL, or SQL Server, with migrations | Built |
| Identity records: accounts, tenants, administrators, users, credentials, sessions, roles, permissions, assignments | Built, managed through the management API |
| First-run bootstrap: default account, tenant, and administrator | Built: see [First run](#first-run) |
| Authentication: session tokens, access and secret keys, signed requests, administrator API keys, tenant resolution, rate limits | Built |
| Authorization: built-in roles, effective permissions, the operation scope map, caching and invalidation | Built, applied to every management request and every data-plane request |
| Audit records, request history, metrics, traces, and log export over OTLP | Built |
| Token routes and `whoami` on the management port and the REST data port | Built |
| Health and readiness on the management port and the REST data port | Built |
| Embedded Switchboard with all six data-plane listeners, controller origins, and health checks | Built |
| TLS on the management port and every data-plane listener, from a PFX file or PEM certificate and key | Built: see [Listener TLS](#listener-tls) |
| Leases for singleton jobs, the shared state store, cross-replica authorization invalidation | Built |
| Container namespace: frontend and backend containers, the reconciler, per-tenant RESP indexes, adoption (W7) | Built, used by every data plane and the management API |
| REST data plane (W8) | Built: see [Through Warden](REST_API.md#through-warden) in `REST_API.md` |
| S3 data plane (W9) | Built: see [Through Warden](S3_API.md#through-warden) in `S3_API.md` |
| WebSocket data plane (W11) | Built: see [Through Warden](WEBSOCKETS_API.md#through-warden) in `WEBSOCKETS_API.md` |
| RESP data plane (W12) | Built: see [Through Warden](RESP_API.md#through-warden) in `RESP_API.md` |
| MCP over HTTP data plane (W10) | Built: see [Through Warden](MCP_API.md#through-warden) in `MCP_API.md`. A session's controller is shared between replicas through the shared state store (W10.5), and replies the controller streams are rewritten event by event |
| MCP over TCP data plane (W13) | Built: see [MCP over TCP through Warden](MCP_API.md#mcp-over-tcp-through-warden) in `MCP_API.md` |
| Files over NFS and SMB | Off by default: see [`FILES.md`](FILES.md#through-warden) for both |
| NFS data plane (FP9) | Built with client certificates, off by default: see [`WARDEN_NFS.md`](WARDEN_NFS.md). Kerberos tickets wait for OpenNFS 0.4.0 |
| SMB data plane (FP10) | Built with access keys, SMB passwords, and Kerberos, off by default: see [`WARDEN_SMB.md`](WARDEN_SMB.md) |
| Management API: accounts, administrators, tenants (with delete and nuke), users (with the admin flags and user nuke), credentials, sessions, roles, permissions, assignments, audit, request history, the container registry, settings, and restart (W15) | Built: see [`WARDEN_REST_API.md`](WARDEN_REST_API.md) |
| Controller status and drain through the API (W14.5), `docker/warden/rolling-restart.sh` (W14.6) | Built: see [Proxy](WARDEN_REST_API.md#proxy) |
| Failover drills under load (W14.7) | Run on 2026-12-16: see [Failover drills](#failover-drills) |
| Warden dashboard (W16) | Built under `dashboard/warden`, every page wired: the data pages (Backups, Snapshots, Analytics, and Capacity included) through the REST data plane, and Clients and controller settings for system administrators |
| `docker/compose.warden.yaml`, images, factory reset, Grafana dashboards (W17) | Built ([`docker/README.md`](../docker/README.md#pepperxwarden)), with seed data (`factory/reset.sh --warden`, W17.6) and `smoke.py --warden` with breach checks (W17.8) |

The data-plane listeners all open, and each one refuses anything it cannot classify. The REST, S3, WebSocket,
MCP over HTTP, RESP, and MCP over TCP ports forward PepperX's APIs for authenticated, authorized callers. That is
the fail-closed rule (decision D6): a request, message, command, or tool Warden has no row for is refused, never
forwarded, and audited. On the REST port, a method and path that PepperX itself does not serve gets `404 NotFound`;
a route PepperX has but Warden refuses (a system-only route for a tenant caller, a command Warden has not mapped)
gets `403`. On the S3 port, an operation PepperX does not implement gets `501 NotImplemented`, the answer the controller
itself would give; Warden answers it after authentication, audits it, and never forwards it. An unsigned S3 request
is `403 AccessDenied` before that.

---

## Topology

The deployment (decision D3) is one compose file with a vanilla Switchboard at the edge, two or more Warden
replicas behind it, and two or more PepperX controllers behind those:

```
                      clients, browsers, operators
                                  │
   8000 REST  8001 S3  8002 WS  8003 MCP  8004 MCP/TCP  6379 RESP
   2049 NFS (20048, 32803, 111 for v3)  445 SMB   (off by default)
   9000 Warden management   3000 Warden dashboard   3001 Grafana   3002 edge UI
                                  │
                      ┌───────────┴───────────┐
                      │    edge (Switchboard) │  vanilla image: L7 pass-through for HTTP,
                      │                       │  L4 with PROXY v2 for RESP, MCP/TCP, NFS, SMB
                      └───────────┬───────────┘
                   ┌──────────────┴──────────────┐
             warden-1                       warden-2         PepperX.Warden (embeds Switchboard):
                   │                             │           authenticate, resolve tenant, authorize,
                   │                             │           rewrite, account
                   └──────────────┬──────────────┘
                   ┌──────────────┴──────────────┐
               node-1                         node-2          PepperX, Durable mode, no ports published
                   └──────────────┬──────────────┘
         postgres (databases pepperx, warden, edge)   storage-1  storage-2  storage-3 (a volume each)
```

That is `docker/compose.warden.yaml`; [`docker/README.md`](../docker/README.md#pepperxwarden) covers its
services, ports, and default credentials.

| Component | Role |
|---|---|
| **Edge Switchboard** | The standalone Switchboard image and the only container that publishes ports. HTTP is passed through to the `warden` service, health-checked at `/v1.0/api/ready`. RESP and MCP over TCP are passed through at layer 4 with a PROXY protocol v2 header, so Warden learns the client's address; so are NFS and SMB. Configured in `docker/warden/edge/sb.json`. |
| **Warden replica** | One `PepperX.Warden` process. It runs a Watson server for the management API (port 9000) and one embedded `SwitchboardDaemon` for the six data-plane listeners, and serves NFS and SMB itself when they are turned on. Replicas are interchangeable: anything they must agree on lives in the Warden database or the shared state container. |
| **PepperX controllers** | Ordinary PepperX controllers in Durable mode. In the Warden stack they publish no port (decision D12), so the only way in is through Warden. A controller that is reachable directly is exactly as open as it is without Warden. |
| **Warden database** | Warden's own database, separate from PepperX's: identity, sessions, signed-request nonces, roles and grants, audit records, request history, leases, and the authorization version counters. SQLite by default; MySQL, PostgreSQL, and SQL Server are supported. Every replica must point at the same server database. |
| **`wx-system-state`** | A reserved PepperX container that holds hot shared state: rate-limit counters and the authorization change channel. Warden reaches it directly over RESP, not through its own data plane. |

Inside a replica, the embedded Switchboard has one origin per surface, all pointing at `Backend.NodeHostname` with
DNS expansion, so every address that name resolves to becomes a controller (or, with `Backend.Nodes`, one origin per surface
for each listed controller; see [A static controller list](#a-static-controller-list)). Only the REST origin is health-checked
(`GET /v1.0/api/health` every `Backend.HealthCheckIntervalMs`); the other five take their health from it, so a controller
leaves and rejoins every surface together. Only that health check takes a controller out of rotation: a controller that passes it but fails
requests keeps receiving traffic until you [drain](#draining-a-controller) it. Switchboard's own management API, request history, and analytics are
turned off, and its configuration lives in an in-memory store, so Warden needs no second database for it. HTTP requests are balanced
round robin. RESP and MCP over TCP connections go to the controller with the fewest open ones (since 0.7.0; before, round robin). NFS and SMB do not
pass through the embedded Switchboard: a replica sends its NFS calls to one controller, and its SMB calls to one, until that one cannot be reached
([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#behind-warden)). Warden
sends a PROXY v2 header to the controllers' RESP and MCP over TCP ports when `Backend.ProxyProtocol` is true (the default),
so a controller that accepts the header records the real client address rather than Warden's
([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#proxy-protocol)).

### A static controller list

DNS discovery needs one name that resolves to every controller, with every controller on the same ports. When that does not fit
(controllers on hosts with no shared DNS name, a fixed inventory you would rather list, or several controllers on one host, each on
its own ports), list the controllers in `backend.nodes` instead:

```json
"backend": {
  "restPort": 8000,
  "nodes": [
    { "name": "node-1", "hostname": "10.0.1.11" },
    { "name": "node-2", "hostname": "10.0.2.11" },
    { "name": "node-3", "hostname": "10.0.2.12", "restPort": 18000, "s3Port": 18001, "websocketsPort": 18002,
      "mcpHttpPort": 18003, "mcpTcpPort": 18004, "respPort": 16379 }
  ]
}
```

| Field | Meaning |
|---|---|
| `name` | Required. The controller's ID in the proxy API (`/v1.0/proxy/nodes/node-1/drain`) and the suffix of its origins. 1 to 32 lowercase letters, digits, and hyphens, starting and ending with a letter or digit; unique in the list |
| `hostname` | Required. A host name or address. It names one controller: unlike `nodeHostname`, it is not expanded to every address it resolves to |
| `restPort`, `s3Port`, `websocketsPort`, `mcpHttpPort`, `mcpTcpPort`, `respPort` | The controller's port for that surface. 0 or left out takes the `backend` port of the same name, so controllers on their own hosts need only a name and a host |

An empty list (the default) keeps `nodeHostname` discovery exactly as described above. A non-empty list replaces it:
`nodeHostname` and `dnsRefreshSeconds` are not used. Each listed controller becomes one origin per surface, named
`node-rest@node-1`, `node-s3@node-1`, and so on; the controller's REST origin is health-checked and its other five follow it,
so a listed controller leaves and rejoins every surface together, as an expanded one does. Every surface balances across all
listed controllers and fails over between them, with the same health checks, retries, PROXY v2, concurrency limits, drains,
and MCP session affinity as DNS discovery. The proxy API names a listed controller by its `name` (or by any of its origin
names, `node-rest@node-1`), and `hostname` in its answer is the configured host.

Warden's own calls to the controllers (container create and delete, the container reconciler, the reads the REST data plane
makes for itself, the `nodes` readiness check, and the `wx-system-state` connection) use the list too: the readiness
check probes every listed controller, and the other calls go to one controller and move to the next listed controller only when a
connection cannot be made, so they never wait on a controller that is down. The list is checked when the settings load:
a controller without a name or host, a repeated name, two controllers on one REST endpoint, or more than 64 controllers stops startup.
Changing the list through `PUT /v1.0/settings` is saved and needs a restart, like every other `backend` field.

---

## Request flow

Every data-plane request passes through the same eight stages, whatever the protocol:

1. **Classify.** Map the operation to a request type and a `(ResourceType, OperationType)` pair with the operation
   scope map. Payload-dependent operations (`/command`, `/transaction`, MCP `pepperx_command`, RESP commands) are
   classified from the parsed payload.
2. **Authenticate.** Exactly one scheme drives the request, and the result is one principal in one tenant.
3. **Resolve the tenant.** Every tenant hint must agree, or the request is rejected before authorization.
4. **Authorize.** Bypass rules first, then the principal's effective permissions, with explicit deny winning.
5. **Rewrite in.** Frontend container names become backend names: in the path, the query, the body, the S3 bucket,
   the WebSocket `Container` field, RESP `SELECT`, and pub/sub channels.
6. **Forward.** Switchboard picks a healthy controller and relays.
7. **Rewrite out.** Backend names become frontend names, and rows for containers the caller cannot read are dropped.
   On S3 the owner changes too: a controller calls itself `pepperx`, so in listings and ACLs Warden reports the tenant
   instead (its GUID as `Owner/ID`, its name as `DisplayName`), and it checks `x-amz-expected-bucket-owner` against
   the tenant GUID before forwarding.
8. **Record.** Denials and control-plane changes become audit records; HTTP requests land in request history; metrics
   and spans are emitted.

On the connection protocols (WebSockets, RESP, MCP over TCP) authentication happens when the connection opens, and
the other stages run for every message or command on it. A revoked session or disabled principal closes the
connection.

The stage that will surprise people coming from a plain proxy is the classifier. Warden does not keep its own list
of which RESP commands read and which write. It reads PepperX's command catalog (decision D8), so a read-only command
needs `Read`, a write needs `Update`, `DEL` and `UNLINK` need `Delete` on objects, and container-wide writes such as
`FLUSHDB` need `Delete` on the container. Anything the map has never heard of, or a payload that does not parse, is
classified as a `Write` and denied. A coverage suite (`WardenCoverage`) fails the test run when PepperX adds a route,
WebSocket operation, MCP tool, or command that Warden has not mapped, so a new PepperX feature cannot slip through
Warden unchecked. The same suite fails when a REST row names no route in PepperX's `/openapi.json`, so the REST rows
are an exact copy of PepperX's route table. That is what lets the REST port answer a method and path with no row
`404 NotFound` (PepperX does not serve it) rather than `403`. The answer comes only after authentication: an
anonymous caller is refused as before, and the attempt is audited as `AuthorizationDenied` with the `NotFound`
result and request type `Unmapped`.

---

## Frontend and backend containers

A tenant sees **frontend containers**: names unique within the tenant, following PepperX's naming rules (3 to 63
characters, lowercase letters, digits, and hyphens). PepperX stores **backend containers**: names unique in the
cluster, made of the prefix `wx-` (`Namespace.BackendPrefix`) and a 20-character lowercase sortable ID, valid as S3
bucket names. Warden records the mapping in its `containers` table and rewrites names in both directions on every
protocol, so tenant A's `images` and tenant B's `images` are two different backend containers that neither tenant
ever sees by their real names.

On top of the mapping:

- Creating a container inserts a `Provisioning` row, forwards the create with a fresh backend name, and marks it
  `Active` on success. Deleting marks it `Deleting` first.
- A reconciler on one replica at a time (it holds the `reconciler` lease) finishes or rolls back interrupted
  creates and deletes every `Namespace.ReconcileIntervalSeconds` (60), and records `wx-` backend containers with no
  mapping as `Orphaned` findings. It never deletes backend data on its own. System administrators read the findings
  at `GET /v1.0/containers/findings`.
- RESP database indexes are per tenant. `SELECT 3` in tenant A resolves to one of tenant A's containers, and Warden
  sends `PEPPERX.SELECT <backend name>` to the controller. Each tenant gets `Namespace.RespDatabasesPerTenant` indexes
  (16 by default).
- Names starting `wx-system-` are reserved for Warden and can never be mapped into a tenant. Containers created
  before Warden, through the plain stacks, stay invisible to tenants until a system administrator adopts one into a
  tenant (`POST /v1.0/tenants/{tenantGuid}/containers/adopt`); release does the reverse and keeps the data.

The registry and these operator routes are in [WARDEN_REST_API.md](WARDEN_REST_API.md#containers).

### Protection of a tenant's containers

PepperX stores data under protection policies (see [STORAGE.md](STORAGE.md)). Through Warden:

- Creating policies, and everything else under `/v1.0/admin/storage`, is for system administrators.
- A system administrator [publishes a policy](WARDEN_REST_API.md#protection-policies) to no tenant, all tenants, or named
  tenants. A tenant lists what it is offered at `GET /v1.0/tenants/{tenantGuid}/protection-policies` on the management
  API.
- Whoever may create a container may name a published policy in `ProtectionPolicyId`. Whoever holds `Container:Update` on a
  container may move it to one with `PUT /v1.0/containers/{name}/protection`, or the WebSocket operation
  `ContainerProtectionUpdate`. A policy of `null` returns to the default, and a policy the container already has is kept
  also when it is no longer published.
- Only a system administrator may set `Volatile` or ask for `Reprotect`. A tenant's change leaves `Volatile` as it is, and
  applies to what is written from then on.
- Anything else is `403 ProtectionNotAllowed`, audited as a denial. The message is the same for a policy that is not
  offered and one that does not exist.
- When the storage cannot hold the policy, the answer is `409 PolicyUnsatisfiable`, without PepperX's count of hosts.

### Analytics through Warden

PepperX keeps analytics per controller, and Warden narrows the per-container views (`series`, `breakdown`, `histogram`,
`slow-requests`, `top-keys`, over REST, WebSockets, and MCP) to the containers the caller may read analytics for
(`Analytics:Read`). The controller always receives a `containers` list, so another tenant's traffic is never counted:

- **No container named.** Warden sends every container of the tenant the caller can read analytics for. A tenant
  with no containers yet gets the controller's empty answer, `200`, not a `403`.
- **`containers` named.** The list is narrowed to the caller's own names; when none is left the answer is
  `403 AuthorizationDenied` ("the caller can read analytics for none of the named containers").
- **`container` named.** A name the tenant does not have is `404`.
- **Groupings the controller does not keep per container.** With a container list, `groupBy` `operation`, `statusClass`,
  `statusCode`, `commandFamily`, `client`, or `errorKind`, the `operation` filter, and a histogram `measure` other
  than `total` answer the controller's `400`. The Warden dashboard does not ask for them: those charts say
  "Not kept per container".

A system administrator who sends `x-tenant-guid` sees that tenant's containers, as its principals do. The controller-wide
views (`gauges`, `live`, `catalog`, and clearing analytics) are for system administrators only. The details are in
[REST_API.md, Through Warden](REST_API.md#through-warden) and
[ANALYTICS.md](ANALYTICS.md#restricting-to-a-set-of-containers).

---

## Identity

Warden follows the identity model in the shared `AUTHENTICATION.md` requirements, with every record scoped to a
tenant except the few that are global by nature.

| Record | ID prefix | Notes |
|---|---|---|
| Account | `acc_` | Optional parent of tenants and administrators. A disabled account disables what hangs under it. |
| Tenant | `ten_` | The isolation boundary. Every tenant-owned table carries the tenant ID, and every query filters on it. |
| Administrator | `adm_` | A system administrator, outside any tenant. |
| User | `usr_` | A person in one tenant. Email addresses are unique per tenant, not globally. |
| Credential | `crd_` | A non-interactive principal owned by a user: an access key and a secret key. |
| Session | `ses_` | One issued token's server-side record. |
| Role, permission, and their maps | `rol_`, `prm_`, `rpm_` | Tenant roles, plus built-in roles with no tenant. |
| Role assignment, legacy role map, credential grant | `ura_`, `urm_`, `csa_` | Who holds what, at tenant or resource scope. |

IDs are K-sortable PrettyId values with a type prefix. Frontend containers have `wct_` IDs.

A user also carries two flags (decision D18). `IsAdmin` makes the user a system administrator, with the same reach as
an administrator record; only a system administrator may set or clear it. `IsTenantAdmin` makes the user an
administrator of its own tenant; a system administrator or another tenant administrator of the same tenant may set
it. Only a system administrator may change, delete, or nuke a user that has `IsAdmin`. The full rules are in
[WARDEN_REST_API.md](WARDEN_REST_API.md#the-admin-flags).

A few more rules shape what the management API allows:

- **Passwords** are stored as salted PBKDF2-SHA256 with 600,000 iterations and a 16-byte salt, in the
  `passwordsha256` column with the algorithm recorded beside it. `AUTHENTICATION.md` asks for unsalted SHA-256; the
  maintainer approved the stronger hash (plan Q2). A login for an unknown email still hashes a decoy, so both
  failures take the same time.
- **Credential access keys** are `access_` plus 32 letters and digits, globally unique (S3 finds the tenant from
  the access key alone). **Secret keys** are `secret_` plus 40 characters from a 64-character alphabet. Secrets are
  stored encrypted with AES-256-GCM under `Auth.SecretEncryptionKey`, not hashed, because signed requests and S3
  SigV4 need the raw secret on the server (decision D10). The secret is returned once at creation; after that only
  its last four characters are shown.
- **Tenant names** are unique, ignoring case: a create or rename to a name another tenant has is `409 Conflict`.
  Tenants that already shared a name are left alone; each start logs a warning and writes a `ConfigurationWarning`
  audit record per shared name until all but one are renamed.
- **Protected** records cannot be deleted or renamed, and built-in roles cannot be edited by tenants (they can be
  cloned into a tenant role instead).
- **Disabling** a tenant, administrator, user, or credential, changing a password, or rotating a secret revokes the
  affected sessions at once.
- **Deleting** a tenant is refused with `409 TenantHasContainers` while the tenant still has containers (decision
  D18). An empty tenant is deleted with its users, credentials, sessions, roles, and grants. The **tenant nuke**
  (`DELETE /v1.0/tenants/{tenantGuid}/nuke?confirm=<tenantGuid>`, system administrators only) deletes everything
  instead: the tenant's backend containers and their data, its identity and RBAC records, its request history, and
  its audit records, leaving one system audit record with the counts. If a backend container cannot be deleted, the
  tenant is disabled and kept, and the nuke can be run again. The **user nuke** deletes one user with its
  credentials, grants, sessions, and request history. Both are described in
  [WARDEN_REST_API.md](WARDEN_REST_API.md#nuking-a-tenant).

### First run

At every start Warden seeds the built-in roles. When `bootstrap.enabled` is true (the default), it also creates a
protected default account (`acc_default`, `bootstrap.accountName`), a protected default tenant (ID `default`,
`bootstrap.tenantName`), and a protected administrator (`adm_default`, `bootstrap.administratorEmail`,
`admin@pepperx` by default). Each is created only while there is no record of its kind at all: a database that
already has an account, a tenant, or an administrator gets no default one beside it.

The administrator's password comes from `bootstrap.administratorPassword` (or `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD`),
`password` by default. `admin@pepperx` / `password` are public development defaults: change the password, or set
your own before the first start, before the server is reachable by anyone else. When Warden creates the
administrator with the default password it logs a warning (never the password itself):

```
[FirstRunSeeder] the bootstrap administrator admin@pepperx uses the default credentials; change the password before this server is reachable by others
```

To get a random password instead, set `bootstrap.administratorPassword` to an empty string (or set
`PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` to an empty value). Then, and only when no administrator exists yet, Warden
generates a 24-character password and writes it, with the email, to `bootstrap.passwordFile`
(`data/bootstrap-admin.txt`), readable only by the user Warden runs as. The log says where the file is and never
prints the password:

```
[WardenServer] bootstrap administrator admin@pepperx created; its generated password is in /srv/warden/data/bootstrap-admin.txt (readable only by this user). Sign in, change it, and delete the file.
```

If the file cannot be written, the administrator is not created, so there is never an administrator nobody can
sign in as. An administrator API key (`Auth.AdminApiKeys`) works as well, on the management port only.

Legacy note: databases created by earlier releases keep their system tenant under the old ID `ten_default`. When
that tenant exists, Warden does not create a second system tenant `default` beside it; it logs an Info line and
carries on, and the [example data](#example-data) goes into `ten_default` instead. The administrator those
databases already have is kept as it is, with its email and password.

#### Example data

When `bootstrap.exampleData` is true (the default; `PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA`), the first run also puts
an example container, `example`, in the default tenant, holding one object, `hello.txt` (`text/plain`), that says
what it is and how to fetch it over REST and S3. Read it as the administrator:

```bash
TOKEN=$(curl -s -X POST http://127.0.0.1:8000/v1.0/token -H "x-email: admin@pepperx" -H "x-password: password" | jq -r .token)
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" "http://127.0.0.1:8000/v1.0/containers/example/object?key=hello.txt"
```

Over S3, sign with a credential of the default tenant that may read it, for example one granted the `Viewer` role
(S3 has no administrator sign-in):

```bash
AWS_ACCESS_KEY_ID=<access key> AWS_SECRET_ACCESS_KEY=<secret key> \
  aws s3 cp s3://example/hello.txt - --endpoint-url http://127.0.0.1:8001 --region us-west-1
```

It is an ordinary container of the tenant: it is provisioned through the same flow as a user's create (a `wx-`
backend name and a row in the container registry), so REST, S3, the other data planes, and the dashboard see it
like any other, and it is audited as a `ContainerProvisioned` system event with no principal. Delete it whenever
you like.

- **When.** Controllers are often not up when Warden starts, so the seeding runs in the background once readiness passes
  (the data plane listening and at least one controller healthy), retrying with backoff (1 second doubling to 30) for
  about half an hour. It never delays or fails startup. If it gives up, it logs a warning, records nothing, and the
  next start tries again.
- **Once.** A replica takes the lease `bootstrap:example-data` before it does anything and checks again under it, so
  replicas starting together seed it once; the tenant's unique container names back that up. When it is done Warden
  records it in the lease `bootstrap:example-data:done`, which never expires. From then on the example is never
  created again, so a deleted example container stays deleted after a restart.
- **Only into an empty tenant.** It is seeded only when it was never seeded and the default tenant has no
  containers at all. If the tenant already has containers, nothing is created and it is recorded as done. A
  database bootstrapped by an earlier release therefore gets the example on upgrade only when its default tenant is
  empty; otherwise it gets nothing, then or later. A container named `example` that someone else created counts as
  done and is left as it is.
- **Opting out.** Set `bootstrap.exampleData` to false, or `PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA=false`. Nothing is
  recorded while it is off, so turning it on later still seeds an empty default tenant. With `bootstrap.enabled`
  false there is no example data either.

---

## Roles and permissions

A permission names resource types, operation types, and whether it permits or denies. A role is a set of
permissions. A role assignment gives a role to a user at one of two scopes: **tenant** (every resource of those types
in the tenant) or **resource** (one container, by ID). Credentials get the same kind of grant directly.

Warden uses the identity resource types from `AUTHENTICATION.md` (`Account`, `Tenant`, `Admin`, `User`, `Credential`,
`Session`, `Role`, `Permission`, `Assignment`, `Audit`) plus these:

| Resource type | Covers | Can be scoped to one container |
|---|---|---|
| `Container` | Create, read, list, tags, cache, TTL, RESP index, delete | Yes |
| `Object` | Objects, keys, data-type commands, transactions, multipart uploads, search inside a container | Yes |
| `ObjectVersion` | Permanent deletion of an object version or delete marker in a versioned container (`Delete`) | Yes |
| `SearchIndex` | `FT.*` index definitions and the index routes | Yes |
| `Channel` | Pub/sub publish and subscribe, WebSocket subscriptions | No, tenant-wide |
| `Script` | Lua scripts and functions over RESP, REST, and WebSockets, when scripting is enabled ([Scripts and functions](#scripts-and-functions)) | No, tenant-wide |
| `Backup` | Container backups and restores | Yes |
| `Snapshot` | Which snapshots a container has (`Read`), taking, deleting, rollback, restore, and schedules ([Snapshots and clones](#snapshots-and-clones)) | Yes |
| `SnapshotContent` | `Read`: what is inside a snapshot, on every protocol, and clones made from it | Yes |
| `Analytics` | Per-container analytics and top keys | Yes |
| `RequestHistory` | Warden's request history | No |
| `Node` | PepperX controller administration (system administrators only) | No |
| `Proxy` | Warden's controller status and drain | No |
| `Settings` | Warden settings and restart | No |

Operations are `Create`, `Read`, `Update`, `Delete`, `Execute`, `Admin`, and `All`. `Write` is shorthand for Create,
Update, and Delete. There are no per-key grants: a grant on a container covers every key in it.

### Built-in roles

Warden seeds these at every start with no tenant, marks them protected, and gives them stable IDs (`rol_builtin_`
plus the lowercase name, such as `rol_builtin_editor`), so every tenant can assign them.

| Role | Meant for | Permissions |
|---|---|---|
| `TenantAdmin` | Tenant scope | Every operation on every resource type in the tenant |
| `SecurityAdmin` | Tenant scope | `Admin` on users, credentials, sessions, roles, permissions, assignments, audit, and the tenant; `Read` on those plus request history |
| `Auditor` | Tenant scope | `Read` on users, credentials, sessions, roles, permissions, assignments, audit, the tenant, and request history |
| `ContainerAdmin` | One container | Every operation on the container, its objects and object versions, search indexes, backups, snapshots, and analytics |
| `Editor` | One container | `Read`, `Write`, and `Delete` on objects, search indexes, channels, and scripts; `Read` on the container and on `Snapshot` |
| `Viewer` | One container | `Read` on the container, its objects, search indexes, channels, and scripts, and on `Snapshot` |
| `TenantMember` | Tenant scope | `Read` on the tenant record |
| `Custom` | Template | None |

### Object versions

A versioned container keeps every version of an object, and a delete without a version ID only adds a delete marker,
so it stays recoverable. Removing a specific version or delete marker is permanent, and it is its own permission:
`ObjectVersion:Delete`. Of the built-in roles only `TenantAdmin` (through `All`) and `ContainerAdmin` hold it; an
`Editor` can overwrite and delete (leaving markers) but cannot remove a version. Reading and listing versions, and
restoring one, need the same permissions as reading and writing objects. Changing a container's versioning, retention,
or S3 lifecycle configuration is `Container:Update`. The versioning model itself is described in
[`VERSIONING.md`](VERSIONING.md).

| Surface | Operation | Needs |
|---|---|---|
| REST | `GET /v1.0/containers/{c}/versioning`, `GET .../retention` | `Container:Read` |
| REST | `PUT /v1.0/containers/{c}/versioning`, `PUT .../retention` | `Container:Update` |
| REST | `GET /v1.0/containers/{c}/versions`, `POST .../versions/enumerate`; object `GET`, `HEAD`, and `/metadata` with `versionId` | `Object:Read` |
| REST | `POST /v1.0/containers/{c}/object/restore` | `Object:Update` |
| REST | `DELETE /v1.0/containers/{c}/object` with `versionId` (without one it stays `Object:Delete`) | `ObjectVersion:Delete` |
| WebSockets | `ContainerVersioningRead`, `ContainerRetentionRead` | `Container:Read` |
| WebSockets | `ContainerVersioningUpdate`, `ContainerRetentionUpdate` | `Container:Update` |
| WebSockets | `ObjectVersionList` / `ObjectVersionRestore` | `Object:Read` / `Object:Update` |
| WebSockets | `ObjectDelete` with `VersionId` (in the envelope or its body) | `ObjectVersion:Delete` |
| MCP | `pepperx_container_set_versioning`, `pepperx_container_set_retention` | `Container:Update` |
| MCP | `pepperx_object_versions` / `pepperx_object_restore_version` | `Object:Read` / `Object:Update` |
| MCP | `pepperx_object_delete` with `versionId` | `ObjectVersion:Delete` |
| S3 | `GetBucketVersioning`, `GetBucketLifecycleConfiguration` | `Container:Read` |
| S3 | `PutBucketVersioning`, `PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle` | `Container:Update` |
| S3 | `ListObjectVersions`; `GetObject` and `HeadObject` with `versionId` | `Object:Read` |
| S3 | `DeleteObject` with `versionId` (including `versionId=null`) | `ObjectVersion:Delete` |
| S3 | `DeleteObjects` whose body names a `VersionId` in any entry | `Object:Delete` and `ObjectVersion:Delete` |

A version ID counts whatever the spelling of its parameter or property. Warden reads a `DeleteObjects` body before
deciding (up to `DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes`, 4 MiB by default, `aws-chunked` bodies decoded),
and forwards it unchanged. A body it cannot read (too large, malformed, or with a document type definition) is
treated as naming a version, so it needs `ObjectVersion:Delete`. RESP has no command that addresses a version.

A denied permanent delete is audited with the version IDs in the record's status description, and a permanent delete
the controller accepts is audited as `ObjectVersionDeleted` with the same detail (on MCP, when Warden forwards the call).
`ListVersionsResult` has its bucket rewritten to the frontend name, as `ListBucketResult` does.

The "meant for" column is advice, not a rule: any assignment carries its own scope. One consequence of `Channel`
not being scopable is easy to miss. An `Editor` assigned to one container gets no channel access, because a channel
grant only counts at tenant scope. Assign `Editor` at tenant scope, or add a tenant-scoped channel permission, if
that user needs pub/sub. The same is true of `Script`: an `Editor` or `Viewer` of one container cannot run scripts
until it also has `Script:Read` at tenant scope.

### Snapshots and clones

A snapshot is a read-only view of a container at one instant; a clone is a new container copied from a snapshot, or
from a container as it is now through an implicit snapshot ([SNAPSHOTS.md](SNAPSHOTS.md) describes both). A Durable
controller keeps snapshots in PostgreSQL; a Memory-mode controller keeps them in memory, where a restart loses them.
Warden serves the controller's snapshot routes on the REST data port with the same paths and bodies. Container
names in paths, bodies, and responses are the tenant's frontend names, rewritten in both directions as on every other
route. The resource type is `Snapshot`, scopable to one container like `Backup`; a clone also needs `Container:Create`.
Of the built-in roles, `TenantAdmin` holds every snapshot operation through `All`, and `ContainerAdmin` holds every
snapshot operation on its container. `Editor` and `Viewer` hold `Snapshot:Read` only: they
see which snapshots and clones there are, with details, space, and schedules, and can do nothing with them. Listing or reading what is
inside a snapshot needs `SnapshotContent:Read`, on every protocol, and so does a clone from one. To let someone open snapshots, or
take them, assign a custom role with `SnapshotContent:Read` or `Snapshot:Create`. A clone is a container like any other once it is
made: a role assigned to it, or to the whole tenant, applies to it.

| Route | Request type | Needs |
|---|---|---|
| `POST /v1.0/containers/{c}/snapshots` | `SnapshotCreate` | `Snapshot:Create` |
| `GET /v1.0/containers/{c}/snapshots` (`maxResults`, `continuationToken`, `kind`) | `SnapshotList` | `Snapshot:Read` |
| `POST /v1.0/containers/{c}/snapshots/enumerate` | `SnapshotEnumerate` | `Snapshot:Read`; `MaxResults` is capped as on the GET form |
| `GET /v1.0/containers/{c}/snapshots/{s}` | `SnapshotRead` | `Snapshot:Read` |
| `DELETE /v1.0/containers/{c}/snapshots/{s}` | `SnapshotDelete` | `Snapshot:Delete` |
| `GET /v1.0/containers/{c}/snapshots/{s}/objects` | `SnapshotObjectList` | `SnapshotContent:Read` |
| `POST /v1.0/containers/{c}/snapshots/{s}/objects/enumerate` | `SnapshotObjectEnumerate` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/snapshots/{s}/object?key=` | `SnapshotObjectRead` | `SnapshotContent:Read` |
| `HEAD /v1.0/containers/{c}/snapshots/{s}/object?key=` | `SnapshotObjectHead` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/snapshots/{s}/object/metadata?key=` | `SnapshotObjectReadMetadata` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/snapshots/{s}/fs/entry` | `SnapshotFileRead` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/snapshots/{s}/fs/entries` | `SnapshotFileList` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/snapshots/{s}/fs/data` | `SnapshotFileDataRead` | `SnapshotContent:Read` |
| `GET /v1.0/containers/{c}/fs/objects/{id}/snapshots` | `SnapshotFolderList` | `Snapshot:Read` |
| `POST /v1.0/containers/{c}/snapshots/{s}/rollback` | `SnapshotRollback` | `Snapshot:Admin` |
| `POST /v1.0/containers/{c}/snapshots/{s}/rollback/preview` | `SnapshotRollbackPreview` | `Snapshot:Admin` (it names live keys) |
| `POST /v1.0/containers/{c}/snapshots/{s}/restore` | `SnapshotRestore` | `Snapshot:Admin` on the container, and on `TargetContainer` when the body names one |
| `POST /v1.0/containers/{c}/snapshots/{s}/clone` | `CloneFromSnapshot` | `SnapshotContent:Read` on the container and `Container:Create` |
| `POST /v1.0/containers/{c}/clone` | `CloneFromContainer` | `Snapshot:Create` on the container and `Container:Create` |
| `GET /v1.0/containers/{c}/clone` | `CloneRead` | `Container:Read` |
| `GET /v1.0/containers/{c}/snapshot-space` | `SnapshotSpaceRead` | `Snapshot:Read` |
| `GET /v1.0/containers/{c}/lineage` | `ContainerLineageRead` | `Container:Read` |
| `GET /v1.0/containers/{c}/snapshot-schedules` | `SnapshotScheduleList` | `Snapshot:Read` |
| `POST /v1.0/containers/{c}/snapshot-schedules/enumerate` | `SnapshotScheduleEnumerate` | `Snapshot:Read` |
| `GET /v1.0/containers/{c}/snapshot-schedules/{name}` | `SnapshotScheduleRead` | `Snapshot:Read` |
| `POST /v1.0/containers/{c}/snapshot-schedules/{name}/preview` | `SnapshotSchedulePreview` | `Snapshot:Read` |
| `PUT /v1.0/containers/{c}/snapshot-schedules/{name}` | `SnapshotScheduleUpdate` | `Snapshot:Admin` |
| `DELETE /v1.0/containers/{c}/snapshot-schedules/{name}` | `SnapshotScheduleDelete` | `Snapshot:Admin` |
| `GET /v1.0/snapshots` (`container`, `containers=a,b`, `maxResults`, `continuationToken`, `kind`) | `SnapshotListAll` | Narrowed to the tenant's containers whose snapshots the caller may read, including containers deleted since |
| `POST /v1.0/snapshots/enumerate` (`Container`, `Containers`, `MaxResults`, `ContinuationToken`, `Kind` in the body) | `SnapshotEnumerateAll` | Narrowed as `GET /v1.0/snapshots` is; Warden replaces `Containers` with the selected backend names |
| `GET /v1.0/snapshots/{id}` | `SnapshotReadById` | `Snapshot:Read` on the snapshot's container |
| `DELETE /v1.0/snapshots/{id}` | `SnapshotDeleteById` | `Snapshot:Delete` on the snapshot's container |

A snapshot is named in a path by its identifier (`snp_...`) or its name. A container or snapshot of another tenant is
`404`, as for any other container route. In `GET .../lineage`, containers of other tenants are hidden (their backend
names never reach the caller), so a tenant never learns the names of clones it does not own.

**Clones.** Both clone routes create a container in the caller's tenant: the body's `Name` is a frontend name, and
Warden provisions it the way it provisions a container create (the same name rules, `Container:Create`, a
`Provisioning` registry row with a fresh `wx-` backend name), then asks the controller to clone into that backend name
and marks the row `Active` when it accepts. A clone the controller refuses (no such snapshot, or snapshots not kept in
its mode) removes the row, is audited as `ContainerProvisionFailed`, and returns the controller's answer. A clone that was waited
for and whose copy failed (`409 CloneFailed`) stays the tenant's container, to read and delete. `GET .../clone` reads the clone record of a container made by a clone, with the source
container's frontend name. `POST .../restore` with a `TargetContainer` that does not exist creates it in the tenant
the same way, once Warden has checked that the request selects something and that the snapshot is `Ready`.

**Ownership.** Warden records which tenant owns each snapshot (`snapshotownership`) and each backup
(`backupownership`) in its database, in all four providers (schema version 4). It writes a row when it sees a snapshot
or backup created over REST or WebSockets and, when it deletes a container, for every snapshot and backup the controller still holds for that container. So after a tenant
deletes a container, its snapshots and backups stay the tenant's:

- They are listed by the container's old name, in `GET /v1.0/containers/{old name}/snapshots` and in
  `GET /v1.0/snapshots`, and can be read and deleted there and by ID.
- Their objects can be listed and read.
- Rollback, snapshot create, clone of the live container, and schedules answer `404`, because there is no container.
- Restore needs a `TargetContainer`.
- Clone works.

The same holds when the tenant has since made another container with that name. `GET /v1.0/containers/{name}/snapshots` lists the
snapshots of both, told apart by `ContainerId`, and a snapshot named in a path is looked for in the live container first and then in
the earlier ones, so use its ID when both have one of that name. A delete by name is about the live container only (`404` when it has none of that name), and when the container
is deleted, a name that several earlier ones used answers `409`: delete those by ID. A restore of an earlier container's snapshot needs a
`TargetContainer`, which can be the new container of that name. Over RESP and S3 the name means the live container only.

**Audit.** A snapshot taken (`SnapshotCreated`), a snapshot deleted (`SnapshotDeleted`), a rollback
(`SnapshotRolledBack`), a restore (`SnapshotRestored`), and a clone (`ContainerCloned`) are audited when the
controller accepts them, with the frontend container name; denials are audited as `AuthorizationDenied` like every
other data-plane denial. Reads are in request history only.

**Other protocols.**

| Surface | Operation | Needs |
|---|---|---|
| WebSockets | `SnapshotCreate` (envelope `Container`, body as the REST create) | `Snapshot:Create` |
| WebSockets | `SnapshotList`: with `Container`, that container's snapshots; without, the tenant's snapshots, narrowed as `GET /v1.0/snapshots` is | `Snapshot:Read` |
| WebSockets | `SnapshotRead`, `SnapshotSpace`, `SnapshotScheduleList`, `SnapshotScheduleRead` (envelope field `Snapshot` names the snapshot) | `Snapshot:Read` |
| WebSockets | `SnapshotObjectList`, `SnapshotObjectRead` | `SnapshotContent:Read` |
| WebSockets | `SnapshotDelete` | `Snapshot:Delete` |
| WebSockets | `SnapshotRestore` (a `TargetContainer` that does not exist is created in the tenant) | `Snapshot:Admin`, and `Container:Create` to create the target |
| WebSockets | `CloneCreate` with the envelope's `Snapshot`; without it | `SnapshotContent:Read`; `Snapshot:Create`. Both need `Container:Create` for the new container |
| WebSockets | `CloneRead`, `ContainerLineage` | `Container:Read` |
| MCP | `pepperx_snapshot_create` | `Snapshot:Create` |
| MCP | `pepperx_snapshot_list`, `pepperx_snapshot_read`, `pepperx_snapshot_space`, `pepperx_snapshot_schedule_list`, `pepperx_snapshot_schedule_read` | `Snapshot:Read` |
| MCP | `pepperx_snapshot_object_list`, `pepperx_snapshot_object_read` | `SnapshotContent:Read` |
| MCP | `pepperx_snapshot_delete`, `pepperx_snapshot_restore`, `pepperx_clone_create`, `pepperx_clone_read`, `pepperx_container_lineage` | As the WebSocket operations of the same names |
| S3 | `GetObject`, `HeadObject`, `ListObjects`, `ListObjectsV2` with the header `x-pepperx-snapshot` or the query parameter `?snapshot=` | `SnapshotContent:Read` on the bucket (request types `SnapshotGetObject` and so on) |
| S3 | Any other operation that names a snapshot | Authorized as without the snapshot; the controller refuses it with `405` |
| RESP | `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>` | `SnapshotContent:Read` on the container |

WebSocket and MCP creates, deletes, restores, and clones are audited like their REST routes. WebSocket creates and
deletes also update `snapshotownership`; snapshots taken over MCP are recorded when their container is deleted. Warden provisions a clone's container itself, on every protocol. Over RESP,
`PEPPERX.SNAPSHOT.SELECT` names the tenant's container (or one it deleted whose snapshots it still owns; the select never
creates a container); after it, reads on the connection come from the snapshot, and
each needs `SnapshotContent:Read` on that container. Writes answer `READONLY`; `MULTI`, `WATCH`, and scripts are refused.
`PEPPERX.SNAPSHOT.SELECT NONE`, `SELECT`, `PEPPERX.SELECT`, or `RESET` returns the connection to live data.

### Scripts and functions

Scripts and functions work through Warden when `scripting.enabled` is true. It is false by default, and Warden then
denies every `EVAL`, `EVALSHA`, `SCRIPT`, `FCALL`, and `FUNCTION` command for every caller, system administrators
included. What runs depends on the port:

| Port | With `scripting.enabled` |
|---|---|
| RESP | All of these commands |
| REST and WebSockets | `EVAL`, `EVALSHA`, `FCALL`, and their `_RO` forms in `/command` and `/transaction`, if the controller's `Resp.Scripting.AllowOnCommandInterface` is also true. `SCRIPT` and `FUNCTION` are denied |
| MCP | Nothing |

The permissions are the same on every port:

| Commands | Needs |
|---|---|
| `EVAL`, `EVAL_RO`, `EVALSHA`, `EVALSHA_RO`, `FCALL`, `FCALL_RO` | `Script:Read`, and `Container:Read` on the selected container |
| `SCRIPT EXISTS`, `FUNCTION LIST`, `FUNCTION STATS`, `FUNCTION DUMP` | `Script:Read` |
| `SCRIPT LOAD`, `FUNCTION LOAD` | `Script:Create` |
| `SCRIPT FLUSH`, `FUNCTION DELETE`, `FUNCTION FLUSH` | `Script:Delete` |
| `SCRIPT KILL`, `FUNCTION KILL`, `FUNCTION RESTORE` | `Script:Admin` |
| `SCRIPT HELP`, `FUNCTION HELP` | A signed-in caller |
| `SCRIPT DEBUG` | Always denied |

`Script:Read` lets a caller run a script; it does not add any right to the commands in it. Before the first script of
a connection, Warden sends the controller a list of the commands the caller may run in each of its containers
([`PEPPERX.SCRIPTCONTEXT`](RESP_API.md#rules-for-the-scripts-of-a-connection-pepperxscriptcontext)), worked out by the
same evaluator that decides direct commands. Over RESP, Warden sends a new list when the caller's permissions change, and checks
again before `EXEC` for scripts and commands queued in `MULTI`. If the controller does not accept the list, Warden denies the script.
[REST and WebSockets](#scripts-over-rest-and-websockets) send it with each request.

A command is allowed inside a script exactly when the caller may send it directly, with these exceptions for tenant
callers:

- `PUBSUB` subcommands and `INFO` are refused in scripts. Warden rewrites or writes those replies itself, and it cannot
  do that inside a script.
- A container created after the list was sent can be used by number from a script within 10 seconds, or as soon as the
  connection selects it.

Each tenant has its own cached scripts and function libraries, and cannot see, run, flush, or kill another tenant's. A
script's `PUBLISH` reaches only the tenant's own channels, and `SELECT` in a script uses the tenant's database numbers.
`maxConcurrentPerTenant` and `maxDurationMs` can lower the controller's limits but not raise them. System administrators
without a tenant use the controller's own databases, scripts, and limits.

A script can hide a refused command from its caller with `pcall`, but not from the audit: Warden asks the controller after the
script and records each refused command as `AuthorizationDenied` with the script's SHA-1 or the function's name, and how
often it was refused. Keys and arguments are not recorded. The controller lists at most 32 different refusals at a time; one more
record then says how many others there were.
Loading, removing, restoring, and killing is recorded as `ScriptManaged`,
also when the transaction it was queued in is discarded or the connection ends before the controller answers; the record says so.

#### Scripts over REST and WebSockets

Each request carries its own list, which names only the container of the request
([how the controller reads it](REST_API.md#rules-from-a-proxy-scriptcontext)). Compared with RESP:

- `SELECT`, `MOVE`, `FLUSHALL`, and `COPY` to another database are refused in the script.
- A `/command` script in a container that does not exist is `404`. A transaction creates the container, as any other
  transaction that writes does, and needs `Object:Update` on it.
- A caller that sends a `ScriptContext` property or a `PEPPERX.*` command gets `403`, and the attempt is audited.
- A controller that is too old to know these rules, or that does not allow scripts on REST, does not run the script. The
  caller gets `403` with `Scripts are not available: Warden could not give the node the caller's permissions.`
- The controller reports the commands it refused with its response. Warden audits them and removes the report. If the
  connection ends before the report arrives, Warden records that instead.

Scripts need a tenant here, because the rules belong to one. With `security.requireTenantHeaderForAdmins` false, a
system administrator can send commands without a tenant, but a script then gets `403`. Warden therefore reads the
`/command` and `/transaction` bodies of these administrators too, and the limits for inspected bodies
(`dataPlane.restProtocol.decisionBodyLimitBytes`, and `411` without a `Content-Length`) apply to them.

Warden refuses scripts over MCP, whatever the controller allows, because a tool result has no separate place for the controller's report
of refused commands.

Nuking or deleting a tenant also removes its scripts and libraries from every controller, if the RESP port is enabled. While
scripting is enabled, a controller that cannot be reached leaves the tenant in place (`503`), so that you can run it again. With scripting enabled, both take about two seconds longer:
the tenant is disabled first, and Warden waits until every replica must have noticed before it removes the scripts.

### How a request is decided

The order is fixed:

1. **The gate.** Every mapped operation names one of four gates. `Anonymous` operations (health, readiness,
   OpenAPI, token issue) pass. Unauthenticated callers and unmapped operations are denied (on the REST data
   port, a method and path PepperX does not serve is answered `404 NotFound` instead; see the classifier above).
2. **Bypasses.** An administrator (or an administrator API key) passes. A user with `IsAdmin` passes. A user with
   `IsTenantAdmin` passes inside their own tenant only. A credential never inherits its owner's bypass.
3. **The tenant check.** The principal's tenant must be the request's tenant.
4. **Authenticated-only operations** pass for any principal without an RBAC check: connection housekeeping such as
   `PING`, MCP `initialize`, token refresh, and `whoami`. Operations gated `SystemOnly` (controller administration, Warden
   settings, proxy control, accounts, tenants, and administrators) are never permitted by tenant RBAC, whatever a
   role grants.
5. **RBAC.** Warden computes the principal's effective permissions: each active assignment's role is found by ID,
   then by name, then by built-in definition, and expanded at the assignment's scope. A credential's direct grants
   are merged in. A matching deny wins over any permit; otherwise every concrete operation the request needs must be
   permitted, or the request is denied.

Two rules sit on top of that. A credential is held to its owner's access (the **owner ceiling**, on by default), so
it can never do more than the user who owns it, and a credential with no owner is denied. And, by decision D17,
**there is no access without an assignment**. `AUTHENTICATION.md` describes a compatibility fallback that treats a
user with no assignments as a tenant member and a credential with no grants as unrestricted. Warden has that
fallback (`AuthorizationOptions.UnassignedFallback`), but it is off and this version offers no setting to turn it on.
A freshly created user or credential can authenticate and can do nothing until someone assigns it a role. Admin-class
operations never use the fallback in any case.

Every bypass and every denial is recorded. Denials return the error body described in `AUTHENTICATION.md`
(reason, required permission, request type, tenant, and resource), never the permissions Warden evaluated.

Effective permission sets are cached per principal and tenant. Every write to identity or RBAC records bumps a
version counter for the tenant (or a global one) in the same transaction, and each replica drops cached sets when a
counter moves. Replicas hear about changes two ways: every identity and RBAC write through the management API
publishes a message on the `wx.authz` channel in the shared state container, and each replica also polls the
counters every second, which covers a missed message. In tests a change on one replica is seen by the other within
two seconds.

The evaluator is tested against an independent reference evaluator, and it decides every management request and
every data-plane request.

---

## Authentication

Each request presents exactly one scheme. Mixing schemes, or sending half of one, is a `400`.

| Scheme | Headers | Where it is accepted |
|---|---|---|
| Session token | `Authorization: Bearer <token>` or `x-token: <token>` (if both are sent they must match) | Management port and REST data port |
| Email and password | `x-email`, `x-password` | Only on `POST /v1.0/token`, to get a token |
| Access key and secret | `x-access-key`, `x-secret-key` | Management port and REST data port, for credentials in `DirectHeader` or `Hybrid` mode; also on `POST /v1.0/token` for `SessionExchange` or `Hybrid` |
| Signed request | `x-access-key`, `x-signature`, `x-date`, `x-nonce`, `x-tenant-guid`, `x-content-sha256` | Management port and REST data port, for credentials in `SignedRequest` or `Hybrid` mode |
| Administrator API key | `x-api-key` | Management port only |

Every failure is the same `401` with the message `Authentication failed.`; the real reason goes to the audit record,
not to the caller. An unknown access key still runs a decoy secret check.

### Access key cache

Each replica keeps the access keys that authenticated recently: the credential (its secret still encrypted), its
owner, its tenant, and the tenant's account, so a key on a hot path is not read from the database on every request
(UT-05). The cache is keyed by access key, never by secret. A request answered from the cache still has its secret
or signature checked against the credential, the credential's expiry checked, and its authorization decided as
usual; a signed request still records its nonce.

An entry is dropped as soon as the authorization version of its tenant, or the global one, moves. Every write that
can stop a key (disabling or deleting the credential, disabling its owner or tenant, disabling the account, rotating
the secret) moves the tenant's version in the same transaction, and the management API publishes it on the shared
authorization channel, the same signal that rechecks RESP, WebSocket, and MCP over TCP sessions. So a change takes
effect on the next request on the replica that made it and, with `sharedState.enabled`, on every other replica as
soon as the channel delivers it; without shared state, within the 1 second version poll. As a backstop an entry is
never used for longer than `auth.keyCacheSeconds` (30) after it was loaded. Setting it to 0 turns the cache off.
Cache events are counted in `warden_cache_events_total{cache="access_key"}`.

### Session tokens

`POST /v1.0/token` issues a token. With `x-email` and `x-password` and a tenant hint (`x-tenant-guid`, the route, or
a host that matches the tenant's domain), it signs in a user of that tenant. Without a tenant hint, the same headers
sign in an administrator. With an access key and secret, it signs in a credential whose mode allows session
exchange.

```bash
curl -X POST http://127.0.0.1:9000/v1.0/token \
  -H "x-tenant-guid: ten_mxgodfhy_CXurpQqrgZ9" -H "x-email: ana@acme.example" -H "x-password: ..."
```

```json
{ "token": "wt1.VbofrZxAvcX76UPi...", "expiresUtc": "2026-12-09T23:03:55.831841Z", "sessionId": "ses_mxgodp2v_93H1AFdlWgm", "principalType": "user", "tenantId": "ten_mxgodfhy_CXurpQqrgZ9" }
```

Users are created with `PUT /v1.0/tenants/{tenantGuid}/users`; see [WARDEN_REST_API.md](WARDEN_REST_API.md#users).

A token is AES-256-GCM over a small payload (session, principal, tenant, account, issue and expiry times, a nonce, and
the scheme), with a random nonce per token, written as `wt1.` plus base64url (decision D9). Validating it decrypts
with `Auth.TokenEncryptionKey`, then with each of `Auth.PreviousTokenEncryptionKeys`, so a key can be rotated without
signing everyone out. Decrypting is not enough: the session row must be active and unexpired, and the principal,
tenant, and account must all still be active.

User and credential tokens live `Auth.AccessTokenLifetimeSeconds` (3600 by default). Administrator tokens live the
smaller of that and 15 minutes. `POST /v1.0/token/refresh` with a valid token returns a new one for the same session,
and the old token stops working at once, because the session's token nonce changes. A session can be refreshed until
`Auth.SessionLifetimeSeconds` (7 days by default) after it was created.

| Route | Does |
|---|---|
| `POST /v1.0/token` | Issue a token |
| `POST /v1.0/token/refresh` | Replace the presented token with a new one |
| `GET /v1.0/token` | Check the presented token |
| `GET /v1.0/token/details` | Describe the token's session, principal, and tenant |
| `DELETE /v1.0/token` | Revoke the session (log out) |
| `GET /v1.0/whoami` | The caller, their roles, and their effective permissions |

All six answer on the management port and on the REST data port. Warden answers them itself; they never reach a
controller (decision D7).

### Signed requests

A signed request proves possession of the secret without sending it. The canonical string is these values, one per
line:

1. the method, uppercase;
2. the path as sent;
3. the query, sorted by name then value, as `name=value` pairs joined with `&`, each part RFC 3986 encoded;
4. the `Host` header, lowercase;
5. `x-date`, ISO 8601 with a UTC offset, such as `2026-12-09T15:04:05Z`;
6. `x-nonce`, 16 to 128 characters;
7. `x-tenant-guid`;
8. `x-content-sha256`: the lowercase hex SHA-256 of the body, or `UNSIGNED-PAYLOAD` for a streamed body.

`x-signature` is the lowercase hex HMAC-SHA256 of that string under the secret key. The request is refused if
`x-date` is more than `Auth.SignedRequestClockSkewSeconds` (300) away from Warden's clock, or if the nonce was seen
before. Nonces live in the Warden database with a unique constraint, so a replay is caught whichever replica receives
it, and they are kept for twice the skew window. A nonce is recorded only after the signature checks out, so failed
attempts cannot use up someone else's nonces. When Warden has the body in hand, the hash must match.

### Tenant resolution

Before anything is authorized, the request is pinned to one tenant. The hints are the tenant carried by the token or
credential, an `x-tenant-guid` header, a host that matches a tenant's REST or S3 base domain (REST and S3 only), and
a management route under `/v1.0/tenants/{tenantGuid}/`. On S3, a host one label under a tenant's S3 base domain
(`{bucket}.s3.acme.example`, [virtual-hosted style](S3_API.md#virtual-hosted-style-addressing)) is that tenant's hint
too. They must all agree. If they do not, the answer is a `400`
and an audit record of type `TenantConflict`. A token issued in tenant A is never accepted for tenant B, whatever
headers come with it. The authentication tests check this with a 720-request matrix of headers, hosts, and routes.

On the management port, a user or credential whose route names another tenant gets a `404` rather than a `400`, so
tenant IDs cannot be probed; the `TenantConflict` audit record is still written.

Administrators have no tenant of their own. When they name one with `x-tenant-guid` or a route, it is bound to the
request, and an unknown tenant is a `404`.

### Secrets over plain HTTP

`x-password` and `x-secret-key` are refused on a listener without TLS (`400`) unless
`Security.AllowSecretsWithoutTls` is true. The compose stack sets it, behind its edge on a private network
(plan Q6). Signed requests and tokens are not affected. A listener counts as TLS when its `ssl` is true, which needs a
certificate ([Listener TLS](#listener-tls)).

### Listener TLS

The management port and every data-plane listener can terminate TLS. Set `ssl` to true and give a certificate in one
of two forms:

| Fields | Form |
|---|---|
| `pfxCertificateFile`, `pfxCertificatePassword` | A PKCS#12 (PFX) file holding the certificate and its private key; the password may be left out when the file has none |
| `pemCertificateFile`, `pemPrivateKeyFile` | A PEM certificate (optionally followed by its intermediates) and its unencrypted PEM private key (PKCS#8, PKCS#1, or SEC1) |

```json
"management": { "port": 9000, "ssl": true, "pfxCertificateFile": "/etc/warden/tls/warden.pfx", "pfxCertificatePassword": "..." },
"dataPlane": {
  "rest": { "port": 8000, "ssl": true, "pemCertificateFile": "/etc/warden/tls/warden.crt", "pemPrivateKeyFile": "/etc/warden/tls/warden.key" },
  "resp": { "port": 6379, "ssl": true, "pemCertificateFile": "/etc/warden/tls/warden.crt", "pemPrivateKeyFile": "/etc/warden/tls/warden.key" }
}
```

Certificates are loaded once at start. Startup stops (exit code 2) with a message naming the setting when a listener
with `ssl` has no certificate, has both forms, names a file that does not exist, has a wrong PFX password, has a key
that does not match, holds no private key, or is outside its validity dates. A disabled listener needs no
certificate, and certificate fields on a listener whose `ssl` is false are ignored. Changing any of them needs a
restart. `pfxCertificatePassword` is redacted wherever settings are logged or returned.

The management port uses Watson's TLS and the HTTP surfaces (REST, S3, WebSockets, MCP over HTTP) use the embedded
Switchboard's, both with the loaded certificate. Switchboard relays TCP bytes unchanged and does not terminate TLS on
its TCP listeners, so on RESP and MCP over TCP Warden performs the handshake itself before reading the first command;
a client has 10 seconds to complete it. Clients connect with `rediss://` (RESP) or a TLS socket (MCP over TCP).

### Rate limits

Failed authentication is counted per client address. After
`Auth.LoginRateLimitAttempts` failures (10) in `Auth.LoginRateLimitWindowSeconds` (300), further attempts from that address get a `429`
with `Retry-After` and an audit record, even with the right secret. Behind a load balancer, set `trustedProxies`, or all clients have
its address and share one limit.

Failing on purpose does not lock others out of what they use:

- An access key is counted only when the client address is unknown. Access keys are not secret (every presigned URL shows one).
- An email has a limit of its own against guesses from many addresses, ten times as high (100 failures). An address from which that
  user or administrator signed in with the password in the last 30 days is exempt from it, so while somebody guesses from many
  addresses, the person still signs in from the usual ones. From a new address they get a `429` until the window ends.
- Open connections are not closed because of failed sign-ins.

Only failures count. Tokens
that are not Warden's are counted apart, per address, and get a `429` after the same number. A token that has expired or was
revoked always gets a `401`, on which clients end their session, and a valid token is never refused because of others. An
IPv6 address counts with its whole /64 network. The counters live in the shared state container, so all replicas share one budget; when that
container is unreachable, each replica counts on its own. Apart from these limits, a caller with more than 100 refusals of
any kind in five seconds is [throttled](#accounting) for a few seconds.

Every failure is written to the shared counter at once. Reading the counters is what a successful request pays for,
so with the [access key cache](#access-key-cache) on, a replica reuses a key's count for up to one second instead of
reading it on every request; a failure on that replica drops the reused count, so its next attempt reads the shared
counter again. On one replica the limit is therefore exact, as before. Across replicas, a limit reached on one
replica is seen on another within one second: in that second another replica can accept a request from a client
address or key that has just been limited elsewhere, and it lets through at most one more failed attempt per key
before it rereads the count. With `auth.keyCacheSeconds` set to 0, the counters are read on every request.

### By protocol

REST and the management port use the headers above. The other protocols cannot all carry headers, so each has its
own form:

| Protocol | Authentication | State |
|---|---|---|
| S3 | AWS Signature Version 4 (header and presigned), with the tenant found from the globally unique access key; 15 minutes of clock skew, as AWS allows. Streaming uploads have their seed signature checked, and in the signed modes every chunk and trailer signature as the body is forwarded (Switchboard request body filter; each chunk held until it verifies, a failure is `403 SignatureDoesNotMatch` and the upstream request is aborted; `dataPlane.s3Protocol.verifyChunkSignatures`). A body whose `x-amz-content-sha256` is a hex digest is hashed: before the decision when it is up to 1 MiB, otherwise as it is forwarded, with the last block held until the hash is known; a mismatch is `400 XAmzContentSHA256Mismatch`, the upstream request is aborted, and nothing is stored. | Built (W9): [S3_API.md](S3_API.md#through-warden) |
| RESP | `AUTH <token>` for a session token, `AUTH <accessKey> <secretKey>` for a credential, and `HELLO 3 AUTH` with the same two forms. Email and password are not accepted. Before authenticating, only `AUTH`, `HELLO`, `PING`, `QUIT`, and `RESET` are answered. | Built (W12): [RESP_API.md](RESP_API.md#through-warden) |
| MCP over HTTP | Bearer token or access key on every request; the `MCP-Session-Id` issued at `initialize` is bound to its principal and tenant. | Built: see [Through Warden](MCP_API.md#through-warden) (W10) |
| WebSockets | Bearer token at the upgrade, or an `access_token` query parameter for browsers. | Built: see [Through Warden](WEBSOCKETS_API.md#through-warden) (W11) |
| MCP over TCP | The first request must be `warden/authenticate` with a token or an access and secret key pair. | Built: see [MCP over TCP through Warden](MCP_API.md#mcp-over-tcp-through-warden) (W13) |

---

## Accounting

Accounting has three outputs, and they answer different questions.

**Audit records** answer "who did what to security". They are written at the point of decision, never inferred from
logs, so a dropped log line cannot hide a denial. This version writes them for authentication failures, rate limiting,
tenant conflicts, every use of an administrator API key, administrator sign-ins, session issue, refresh, and logout,
authorization denials and bypasses, every identity and RBAC change made through the management API, credential
creation and rotation, settings changes, restarts, audit purges, container provisioning, deletion, adoption, and
release, reconciliation findings, and tenant and user nukes. On the data plane, only denials and refusals
(`AuthorizationDenied`), container lifecycle (`ContainerProvisioned` and `ContainerDeleted`, whether by a REST or MCP
container create or delete or an S3 `CreateBucket` or `DeleteBucket`), and permanent version deletes
(`ObjectVersionDeleted`) are audited, and so are changes to scripts and function libraries (`ScriptManaged`),
to the protection of a container (`ContainerPolicyChanged`), to which tenants may choose a protection policy
(`ProtectionPolicyPublished`), to storage nodes and volumes (`StorageNodeStateChanged`: drained, undrained, or
retired), and to snapshots (`SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `SnapshotRestored`, and
`ContainerCloned`; see [Snapshots and clones](#snapshots-and-clones)). Successful object reads and writes are not audited on any protocol, by design,
so audit volume does not grow with traffic: a REST, WebSocket, RESP, or MCP object write, and an S3 `PutObject`,
`CopyObject`, `DeleteObject` or `DeleteObjects` that leaves a delete marker, `CompleteMultipartUpload`, or POST
upload, each writes no audit record when it succeeds. Each such HTTP request is in request history (with its
request type, tenant, principal, and status), and each is counted in the metrics. A failed sign-in's record names its target, the access key
or email that was tried, in `statusDescription`, and never the password, secret, token, or API key; a failure on an
existing access key or user lands in its tenant, with `credentialId` and `userId`. Email addresses are personal data, so audit retention and
purges apply to them. An expired session token writes `SessionExpired` (in place of `AuthFailure`). A credential that authenticates writes `CredentialUsed`, at most once per credential every
`Audit.CredentialUsedIntervalSeconds` (300) on each replica, so a credential on a hot path does not write a row per
request. Each settings warning at startup (and each tenant name several tenants share, and each warning the embedded Switchboard returns) writes
`ConfigurationWarning`. Data-plane events are stored in the background. Equal events of one caller within five seconds
become one record whose reason or description ends in a count, such as `(250 times, last at 2026-12-16T20:15:04Z)`. Events
that differ are never merged: each target that a caller was refused has a record of its own. A caller's denials and its other
events have separate room, so denials do not displace them.

A caller that is refused too often is throttled instead. More than `audit.throttleRefusals` refusals (100) within
`audit.throttleWindowSeconds` (5) throttle it for `audit.throttleSeconds` (5). Its requests meanwhile do not extend that, so a
key that a faulty program shares with others works again in between. Refusals are denials, failed sign-ins, tenant conflicts, expired sessions, and rate-limited attempts. A
throttled caller's requests are neither evaluated nor forwarded: an HTTP request gets `429 TooManyRequests` with
`Retry-After` (on S3, `503 SlowDown`), a command on an open RESP connection gets `-ERR too many refused requests`, and a
message on an open WebSocket or MCP connection is refused with the error code `TooManyRequests`. These requests are not recorded
one by one: one `RateLimited` record per caller and throttle, with `denialReason` `throttled` and the caller's principal,
key, or address, says `N requests refused unevaluated while throttled`, with the first and last time and the request
types, written when the throttle ends, once a minute while it lasts, and when Warden stops. Every request that was evaluated keeps its record,
so a target cannot be hidden among evaluated ones: it is either recorded by itself or counted in a throttle record. The
caller is the same one the audit queue uses (below): the principal, the key or user that was tried, or, without a valid
credential, the client address. Another key or user of the same tenant, another tenant, and a valid credential from the
same address are not throttled. A connection's periodic credential recheck is never throttled. Each replica counts on its own
(at most 100,000 callers at once; beyond them a caller is not counted), and `audit.throttleRefusals` 0 turns the throttle
off. With the defaults, a caller that keeps being refused writes about 100 records every five seconds at most, and one for
each throttle.

Refusals of a presigned URL or an upload form count against its key only from the client address that sent them. Whoever holds
such a URL can have it refused, for example with another tenant in a header, but the key keeps working everywhere else. Other
presigned URLs and forms of the same key are throttled with it for clients at the same address. Behind a load balancer, set
`trustedProxies`, or all clients have its address.

The room for waiting records is divided first into shares: each tenant has one for its principals and one for refused
attempts on its keys and users, administrators with their API keys have one, and so do all requests without a valid
credential together. Inside a share it is divided between the callers: the principal, the key or user that was tried, or the
client address (an IPv6 /64 network). Only the events of a share can shorten its
records, unless more than 20,000 wait in all shares together: each is sure of 100 then. A caller keeps up to 500 records
of denials and 500 of other events waiting, and a share 1,000; beyond that, callers with fewer than 20 still get theirs. The
rest are dropped, and only counted: the record `events that were too many to store one by one` has their number. Such a
record always has one event type and one tenant, and the caller too unless a share has 2,000 of them, or 100 while the
queue is full. `ScriptManaged` and `ObjectVersionDeleted` have the same room again: a principal, or an administrator API key, that
causes more of them than its part faster than the database stores them waits for it, for up to five seconds at a time.
Nobody else waits.

What waits is bounded in units, a record of up to 1,024 characters each, with these summaries counted too: 20,000 units, and
beyond them, for each share, 100 units of events, 100 of `ScriptManaged` and `ObjectVersionDeleted`, and 100 summaries, and
one summary for each event type and tenant. Each tenant has two shares, so the bound grows with the number of tenants whose
events flood at once.

While the database does not take records, also when it can still be read, they wait in memory, within the same limits. A
record loses its details only when the database refuses that record and takes others.
Warden stores what it still has when it stops, for up to five seconds. Characters that a database cannot store (NUL and
half of a surrogate pair) are replaced with U+FFFD, and text is cut to its column. A failed write is logged and counted
(`warden_audit_write_errors_total`), never thrown back at the caller. A tenant that a request only names, in
`x-tenant-guid`, a host name, or an expired token, is not recorded as its tenant: the record has no tenant, and
`details` says `claimed tenant: ten_...`. Records are
kept `Audit.RetentionDays` (365). They are read and deleted through `/v1.0/tenants/{tenantGuid}/audit` and, for
system administrators, `/v1.0/audit` ([WARDEN_REST_API.md](WARDEN_REST_API.md#audit)).

**Request history** answers "what traffic came in". Every management request and every proxied HTTP request is
recorded, with tenant and principal where known. A RESP, MCP over TCP, NFS, or SMB connection is one entry, not one per command,
because a row per RESP command would make the history table the bottleneck, and so is an accepted WebSocket upgrade.
Such a connection entry's duration is how long the connection was open, so the summary counts it but leaves it out of
the average latency (`totalConnections`, [WARDEN_REST_API.md](WARDEN_REST_API.md#request-history)). Health and readiness probes
(`/v1.0/api/health` and `/v1.0/api/ready`, on the management port and the REST data port) are left out unless
`RequestHistory.CaptureHealthChecks` is true. Data-plane bodies are not captured (`CaptureDataPlaneBodies` is
false), so tenant data does not end up in Warden's database. Credentials are scrubbed before anything is stored:
`Authorization`, `Proxy-Authorization`, cookies, and any header, query value, or JSON property whose name contains
`token`, `secret`, `password`, `signature`, or `apikey`. Writes go through a bounded queue
(`RequestHistory.QueueCapacity`); when it is full, entries are dropped and counted in `warden_history_dropped_total`.
Entries are kept `RequestHistory.RetentionDays`: 30 days by default, and 60 days in the Docker stack
(`docker/warden/warden.json`).

The request history routes are on the management port:

| Route | Does |
|---|---|
| `GET /v1.0/api/request-history` | List, with filters |
| `POST /v1.0/api/request-history/enumerate` | List with a JSON query |
| `GET /v1.0/api/request-history/summary` | Counts in time buckets, at most 1000 per answer (a 60-day range needs buckets of 87 minutes or more) |
| `GET /v1.0/api/request-history/{id}` | Read one entry |
| `DELETE /v1.0/api/request-history/{id}` | Delete one entry |
| `DELETE /v1.0/api/request-history` | Delete by filter |

Reading needs `RequestHistory:Read` and deleting needs `RequestHistory:Delete`; both are admin-class. Tenant
administrators can do both, the `SecurityAdmin` and `Auditor` roles can read, and other users can do neither. A tenant caller sees
only its own tenant, and only system administrators may name another tenant with `tenantId`. Details are in
[WARDEN_REST_API.md](WARDEN_REST_API.md#request-history).

**Metrics and traces** answer "how is it running". Warden emits the five counters `AUTHENTICATION.md` names
(`auth_requests_total`, `session_events_total`, `rbac_mutations_total`, `authz_requests_total`, `authz_denials_total`)
and its own `warden_*` instruments (requests, stage durations, rewrite errors, backend and shared-state calls, cache
events, connections, containers, reconcile findings, and NFS and SMB operations), from a meter and an activity source both named
`PepperX.Warden`. The S3 data plane adds the S3 outcome counters a controller keeps (see S3 outcomes in
[TELEMETRY.md](TELEMETRY.md)), seen from the proxy: `warden_s3_requests_total` (`operation`, `status_class` with
`not_modified` for a `304`, `auth`), `warden_s3_conditional_requests_total` (`operation`, `outcome`),
`warden_s3_checksums_total` (`operation`, `algorithm`, `outcome`: the controller's verdict on a checksum the client sent,
read from its answer), and `warden_s3_refused_headers_total` (`operation`, `header_family`, `refused_by`: `warden`
before forwarding, or `node` for an ACL header or `AES256` the controller refused), and
`warden_s3_chunk_signatures_total` (`operation`, `outcome`: `verified` when every chunk and trailer signature of a
signed streaming upload verified as Warden forwarded it, `failed` when it refused one with `403 SignatureDoesNotMatch`;
S19.3). The span of a forwarded conditional or checksummed request carries
`warden.s3.condition`, `warden.s3.checksum.algorithm`, and `warden.s3.checksum.outcome`. `warden_file_operation_duration_seconds`
(`protocol`, `operation`, `outcome`) times NFS and SMB operations, and the meters and spans of OpenNFS and OpenCIFS are exported
with Warden's own ([WARDEN_NFS.md](WARDEN_NFS.md#audit-history-and-telemetry),
[WARDEN_SMB.md](WARDEN_SMB.md#audit-history-and-telemetry)). Labels never include tenant
IDs, principal IDs, container names, keys, or addresses. Export is over
OTLP to `Telemetry.OtlpEndpoint`, with `service=warden` on every signal, and is off until an endpoint is set and
`EnableMetrics`, `EnableTracing`, or `EnableLogs` is true. With `EnableLogs`, every line Warden logs at or above
`Logging.MinimumSeverity` is also exported as an OTLP log record: the body is the line, the record carries the trace
and span of the request that wrote it, and the attributes `warden.log.severity` (the original severity name) and
`warden.log.component` (the `[Component]` the line starts with) are added. Console, file, and syslog logging are not
affected.

Retention runs on one replica at a time: the replica holding the `maintenance` lease prunes request history and audit
records every `RequestHistory.PruneIntervalMinutes`, and expired sessions and nonces every 5 minutes.

---

## High availability

Warden is built to run as two or more identical replicas, and the compose stack runs two. The rules that make that
work are below; [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#behind-warden) walks through what happens when each
piece stops.

**Everything durable is in the Warden database.** Sessions, nonces, grants, audit, history, and leases are rows, so
any replica can validate any token, catch any replayed nonce, and see any grant. SQLite is a local file and suits one
replica; use MySQL, PostgreSQL, or SQL Server for more than one.

**Every replica needs the same keys.** `Auth.TokenEncryptionKey` must match across replicas or a token issued by one
is rejected by the other. `Auth.SecretEncryptionKey` must match or credential secrets cannot be read.

**Singleton jobs use leases.** A lease is a row with a holder and an expiry. Each replica renews its leases every 10
seconds for 30 seconds, and another replica takes over a lease that has expired. A replica counts a lease as held only
until the expiry computed from the start of the tick that renewed it, so a replica that stalls stops acting before
anyone else can take over. On shutdown, a replica releases its leases so another picks them up at once. The
`maintenance` lease gates pruning and the `reconciler` lease gates the container reconciler. Each replica also
renews a heartbeat lease, which is how `GET /v1.0/proxy/instances` lists the replicas.

**Hot shared state lives in `wx-system-state`.** Warden opens its own RESP connection to `Backend.NodeHostname` on
`Backend.RespPort` (with `Backend.Nodes`, to one listed controller, moving to the next when it cannot connect), selects the reserved container with `PEPPERX.SELECT`, and prefixes every key with `wx:`.
Rate-limit counters, the `wx.authz` channel, the `wx.containers` name-cache channel, and the `wx.proxy` drain
channel live there. Any controller can serve
it, because PepperX keeps data and pub/sub cluster-wide; a broken connection is reopened and may land on another controller.
Messages published while a replica's subscription is down are lost, which is why authorization invalidation also polls
the database every second.

**Losing the shared state degrades; it does not take Warden down.** When the container is unreachable, rate limits
fall back to per-replica counters and the readiness check named `sharedstate` reports `ready: true` with
`degraded: true`. A replica stays in rotation, because a missing rate-limit counter is not a reason to refuse all
traffic.

How MCP over HTTP sessions are routed between replicas is covered in
[MCP_API.md](MCP_API.md#through-warden).

### Health and readiness

| Route | Answers | Ports |
|---|---|---|
| `GET /v1.0/api/health` | Liveness: `200` while the process runs and its database answers, `503` otherwise | Management and REST data |
| `GET /v1.0/api/ready` | Readiness: `200` when every check passes and the replica is not draining, `503` otherwise | Management and REST data |

Both are anonymous. Readiness reports five checks:

- `nodes`: at least one PepperX controller answers its health route.
- `database`: Warden's database answers, with its provider and schema version.
- `sharedstate`: `wx-system-state` is reachable. When it is not, the check is degraded but stays ready.
- `proxy`: how many controllers are in rotation (healthy and not drained). Degraded, but still ready, when none is, and
  when a controller that is not drained fails its health checks (the detail names it): the replica still serves through
  the other controllers, but has lost capacity. A drained controller is out of rotation on purpose and does not count.
- `dataplane`: the embedded Switchboard is listening, and its own health checks see a healthy controller for every
  enabled surface, so the first data-plane request after a `200` finds a controller on any protocol.

With two healthy controllers and the shared state container reachable, the answer looks like this:

```bash
curl http://127.0.0.1:9000/v1.0/api/ready
```

```json
{
  "ready": true,
  "draining": false,
  "timestampUtc": "2026-12-09T18:03:35.66346Z",
  "checks": [
    { "name": "nodes", "ready": true, "detail": "2 of 2 nodes healthy", "degraded": false, "durationMs": 71.1 },
    { "name": "database", "ready": true, "detail": "Sqlite, schema version 1", "degraded": false, "durationMs": 0.3 },
    { "name": "sharedstate", "ready": true, "detail": "reachable", "degraded": false, "durationMs": 1.2 },
    { "name": "proxy", "ready": true, "detail": "2 of 2 node(s) in rotation", "degraded": false, "durationMs": 0.3 },
    { "name": "dataplane", "ready": true, "detail": "listening, 2 of 2 nodes healthy", "degraded": false, "durationMs": 0.1 }
  ]
}
```

### Shutdown

On `SIGTERM` or `SIGINT`, a replica marks itself draining, so readiness answers `503` and
`GET /v1.0/proxy/instances` shows it shutting down. It then waits `Shutdown.ReadinessGraceMs` (5000) for the edge's
health checks to notice, stops the embedded Switchboard and the management listener, releases its leases, flushes
the request history queue, and exits.

### Draining a controller

A system administrator drains a PepperX controller with `POST /v1.0/proxy/nodes/{nodeId}/drain`. The drain is a row in the
Warden database, so every replica applies it: the one that answered at once, the others when the `wx.proxy` message
arrives or within 10 seconds. New requests and connections go to the other controllers while those in flight finish.
Each replica drains the controller in its embedded Switchboard with one deadline, the drain start plus
`Shutdown.DrainTimeoutMs`: at that moment Switchboard moves MCP session pins, closes TCP sessions, and closes the
controller's WebSockets with `1001`, and the clients reconnect elsewhere. A replica that applies the drain later uses the
same deadline, and an undrain before it cancels the closes. The
routes are in [WARDEN_REST_API.md](WARDEN_REST_API.md#proxy), and `docker/warden/rolling-restart.sh` uses them to
restart a whole stack one container at a time.

### Failover drills

`smoke.py load --warden --failover` stops one part of the stack at a time while REST, S3, WebSocket, RESP, and both
MCP transports are under load. Run on 2026-12-16 on the Docker stack (two controllers, two Warden replicas, the edge on
Switchboard 7.6.1), each part stopped for 8 seconds in a 140-second run:

| Stopped | What clients saw |
|---|---|
| A PepperX controller | One failed request (an MCP call answered `502` as the controller stopped) |
| A Warden replica | No failures |
| The controller that holds the shared state | One MCP over HTTP session answered `404 Session not found`, so its client must initialize again; one MCP over TCP connection dropped and was back within 1 second |
| PostgreSQL (restarted) | Errors on every protocol but RESP `SET`/`GET` and pub/sub for about 4 seconds, then everything recovered without help |

Redis clients in a counting loop (`INCR`) through Warden while each controller was stopped for 5 seconds:

| Client | Acknowledged | Failed | Longest gap | Final count |
|---|---:|---:|---:|---|
| ioredis | 3,965 | 0 | 2.1 s | Exact |
| redis-py | 3,879 | 0 | 2.1 s | Exact |
| StackExchange.Redis | 4,659 | 2 | 1.0 s | Exact |

`PUBLISH` through Warden returns the number of subscribers on the controller it reached, not in the whole stack
([RESP_API.md](RESP_API.md)), so a client test that expects `1` can see `0`.

---

## Performance

What Warden costs, measured with `bench/warden.sh` (W19) on the Docker stack: the same workloads sent to one
PepperX controller (`direct`), a vanilla Switchboard in front of both controllers (`switchboard`, today's stack), one Warden
replica (`warden`), and the whole stack through the edge (`edge`). The Warden arms authenticate every HTTP request
with an access key and secret key, and RESP once per connection with `AUTH`. Sixteen closed-loop workers, 10
seconds measured after 3 seconds of warmup, three runs per arm in rotating order, the median run by throughput.
The full results, with commit, image digests, and host, are in
`bench/results/warden-0b7f9c3+dirty-20261210T033322Z.json`; the method is in [bench/README.md](../bench/README.md).

Docker Desktop on an Apple silicon Mac (18 CPUs, 7.7 GiB for the VM), controllers in Durable mode on PostgreSQL 17,
Switchboard 7.2.0 at the edge and 7.2.1 inside Warden.

| Workload | `switchboard` ops/s | `warden` ops/s | `warden` / `switchboard` | p50 added by Warden | `edge` ops/s |
|---|---:|---:|---:|---:|---:|
| REST GET, 1 KiB | 6,233 | 1,081 | 17% | +11.7 ms | 972 |
| REST PUT, 1 KiB | 687 | 596 | 87% | +7.2 ms | 557 |
| S3 GetObject, 1 KiB | 3,223 | 878 | 27% | +13.9 ms | 739 |
| RESP GET | 9,353 | 8,944 | 96% | +0.11 ms | 8,168 |
| RESP GET, 16-deep pipeline | 17,176 | 15,501 | 90% | +1.3 ms | 15,448 |
| RESP connect, `AUTH`, `PING` | 3,257 | 1,113 | 34% | +5.0 ms | 948 |
| S3 256 MiB PUT and GET | 372 MiB/s | 364 MiB/s | 98% | | 326 MiB/s |

Against the hypotheses written before the first run:

| Hypothesis | Result |
|---|---|
| REST small-object p50 within 1 ms of `switchboard` | Missed: +11.7 ms, and a sixth of the throughput |
| S3 large-object throughput within 10 percent | Met: 98% (the edge's second hop: 88%) |
| RESP pipelined throughput at least 70 percent | Met: 90% |
| Authorization cache hit rate above 99 percent at steady state | Met: 42,893 hits and no misses in two minutes of REST load (`warden_cache_events_total{cache="authorization"}`) |

Where the REST and S3 time goes. Under this load Warden's `authenticate` stage averages 12.6 ms
(`warden_request_duration_seconds{stage="authenticate"}`); authorization, classification, and rewriting together
stay under 0.03 ms. Authenticating an access key read two failed-sign-in counters (the client address and the
key) from the shared state container on a controller, then the credential, its owner, and the tenant from Warden's
database, and every request writes a request history row. The same requests with a bearer token run about 2.4
times faster. The first round found the shared state store sending every command over one connection behind a
lock; it now keeps a pool (this table is after that fix: before it, the stack reached 733 REST GETs a second with
22 ms in `authenticate`). RESP pays the authentication once per connection, which is why its overhead is small; a
client that reconnects for every command pays it every time (`resp-connect-auth`).

The table above was measured before the [access key cache](#access-key-cache) (UT-05), which removes the database
reads and, on most requests, the counter reads from an access key's requests. Measured in process on an Apple
silicon Mac (one Warden replica on SQLite with shared state on, one Memory controller, REST GET of a 1 KiB object with an
access key and secret, 16 closed-loop clients, 10 seconds after 3 seconds of warmup, median of three runs), the
cache took REST GETs from 541 a second with `auth.keyCacheSeconds` at 0 to 15,078 a second, and the p50 from
29.2 ms to 1.04 ms. The same requests with a bearer token ran at 333 a second in both runs.

**Measured again on the Docker stack** (2026-12-16, with the access key cache, Switchboard 7.6.1 at the edge and
inside Warden, and the faster Durable writes of 0.3.0; same host and method, 8 seconds measured per run,
`bench/results/warden-4136759f+dirty-20261216T202505Z.json`):

| Workload | `direct` ops/s | `switchboard` ops/s | `warden` ops/s | `warden` / `switchboard` | p50 added by Warden | `edge` ops/s |
|---|---:|---:|---:|---:|---:|---:|
| REST GET, 1 KiB | 4,413 | 3,581 | 3,084 | 86% | +0.62 ms | 2,629 |
| REST PUT, 1 KiB | 1,399 | 1,315 | 1,279 | 97% | +0.23 ms | 1,098 |
| S3 GetObject, 1 KiB | 3,353 | 2,597 | 3,144 | 121% | -0.44 ms | 2,254 |

The first hypothesis, a REST p50 within 1 ms of `switchboard`, is now met. The runs vary: one of the three Warden PUT
runs reached only 249 a second, and the S3 rows of `switchboard` ranged from 1,737 to 2,597, so read the S3 row as "no
measurable cost", not as a gain. The `direct` and `switchboard` arms are not comparable with the first table, which ran
on an emptier host.

A bearer token costs more than an access key, because its session is read from Warden's database on each request. On
the same stack (PostgreSQL), listing containers with 16 clients ran at 1,500 to 2,100 requests a second with a token and
2,400 to 3,200 with a key. The 333 a second above is Warden on SQLite.

S3 through Warden after the S3 work (S27, rerun after S31). `bench/s3.sh` runs a Warden in front of its own controller,
natively on one host (Apple M5 Max, macOS 26.6, controllers in Durable mode, Warden on SQLite with its defaults), for the
build before the S3 work (`4f7d1814`) and after it. Round 1 measured `497508e1`, round 2 `60f90c66` (after S31, on a
busier host). Medians of three runs, one 1 GiB object at a time:

| Workload | Direct, before | Warden, before | Direct, after | Warden, after |
|---|---:|---:|---:|---:|
| `GetObject`, 1 GiB, round 1 | 2,726 MiB/s | 2,197 MiB/s | 3,698 MiB/s | 3,479 MiB/s |
| `GetObject`, 1 GiB, round 2 | 2,408 MiB/s | 1,675 MiB/s | 3,315 MiB/s | 2,825 MiB/s |
| Controller's peak memory during that `GetObject` | +2,043 MiB | +2,043 MiB | +3 MiB | +3 MiB or less |
| `PutObject`, 1 GiB, no checksum sent, round 1 | 492 MiB/s | 485 MiB/s | 378 MiB/s | 371 MiB/s |
| `PutObject`, 1 GiB, no checksum sent, round 2 | 483 MiB/s | 418 MiB/s | 595 MiB/s | 630 MiB/s |
| `PutObject`, 1 GiB, `x-amz-checksum-sha256`, round 1 | 493 MiB/s | 467 MiB/s | 423 MiB/s | 411 MiB/s |
| `PutObject`, 1 GiB, `x-amz-checksum-sha256`, round 2 | 370 MiB/s | 429 MiB/s | 579 MiB/s | 558 MiB/s |
| `PutObject`, 1 KiB, `If-Match`, p50, round 1 | 9.6 ms | 12.0 ms | 14.2 ms | 16.0 ms |
| `PutObject`, 1 KiB, `If-Match`, p50, round 2 | 9.2 ms | 10.1 ms | 9.2 ms | 10.3 ms |

Warden's own working set stayed within 2 MiB of its starting value during every 1 GiB transfer. In round 1 Warden
cost 3 to 6 percent of large-object throughput on both builds; round 2 ran while other jobs loaded the host, and its
direct and Warden rows differ by up to 15 percent in either direction, which is that load rather than Warden. A
`before` controller ignores `If-Match`, so its row is an unconditional overwrite. Round 1's slower `after` uploads were the
controller's default CRC64NVME checksum and its hashes in series, not Warden; S31 removed both costs (see
[S3_API.md](S3_API.md#performance) and `bench/README.md`). Warden verifies chunk signatures as well
([By protocol](#by-protocol)), but these runs measured that cost on a controller only (`S3.VerifyChunkSignatures`), not
through Warden.

Caveats. In some runs the `direct` arm drove PostgreSQL past its 100 connections (`53300: sorry, too many clients
already`, surfacing as 500s from the controller) and the connect-heavy arms ran the harness out of ephemeral ports; the
median runs above carry at most 160 such errors out of 74,788 operations. The S3 object is 256 MiB rather than
W19's 1 GiB, to fit the 7.7 GiB VM.

---

## Configuration

Warden reads `warden.json` from the working directory, or from the path in `PEPPERX_WARDEN_SETTINGS_FILE`. When the
file does not exist, Warden writes one with defaults and two freshly generated keys, so the first `dotnet run` starts.
When the file exists but a key is missing, malformed, or all zeros, Warden refuses to start (exit code 2) with a line
that names the key, unless `Security.AllowInsecureDefaultKeys` is true; then it uses a random in-memory key and warns
on every start. Keys are base64 of 32 bytes.

JSON property names are camelCase. A file generated by this version (keys shortened):

```json
{
  "management": { "hostname": "127.0.0.1", "port": 9000, "ssl": false, "corsOrigins": [ "*" ] },
  "dataPlane": {
    "rest":      { "enabled": true, "hostname": "127.0.0.1", "port": 8000, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "s3":        { "enabled": true, "hostname": "127.0.0.1", "port": 8001, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "websockets":{ "enabled": true, "hostname": "127.0.0.1", "port": 8002, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "mcpHttp":   { "enabled": true, "hostname": "127.0.0.1", "port": 8003, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "mcpTcp":    { "enabled": true, "hostname": "127.0.0.1", "port": 8004, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "resp":      { "enabled": true, "hostname": "127.0.0.1", "port": 6379, "ssl": false, "acceptProxyProtocol": false, "trustedProxies": [] },
    "s3Protocol": {
      "regions": [ "us-west-1" ], "service": "s3", "clockSkewSeconds": 900, "maxPresignedExpirySeconds": 604800,
      "listBufferLimitBytes": 8388608, "errorBufferLimitBytes": 65536, "deleteObjectsBodyLimitBytes": 4194304,
      "baseDomains": [], "postObjectEnabled": true, "verifyChunkSignatures": true
    },
    "restProtocol": {
      "decisionBodyLimitBytes": 1048576, "responseBufferLimitBytes": 8388608, "errorBufferLimitBytes": 65536,
      "maxListResults": 1000
    },
    "mcpProtocol": {
      "decisionBodyLimitBytes": 16777216, "responseBufferLimitBytes": 33554432, "sessionTtlSeconds": 3600,
      "affinityTtlSeconds": 300
    },
    "websocketProtocol": {
      "maxMessageBytes": 134217728, "closeAfterDenials": 0, "allowQueryToken": true, "recheckIntervalSeconds": 30,
      "maxPendingRequests": 10000
    },
    "hookTimeoutMs": 5000, "hookBufferBudgetBytes": 1073741824
  },
  "backend": {
    "nodes": [], "nodeHostname": "node", "restPort": 8000, "s3Port": 8001, "websocketsPort": 8002, "mcpHttpPort": 8003,
    "mcpTcpPort": 8004, "respPort": 6379, "dnsRefreshSeconds": 10, "healthCheckIntervalMs": 2000,
    "healthCheckTimeoutMs": 1500, "proxyProtocol": true, "maxParallelRequests": 256, "tenantShare": 0.5,
    "maxTcpConnections": 10000, "requestTimeoutMs": 300000, "connectTimeoutMs": 2000, "retries": 1
  },
  "database": {
    "type": "sqlite", "filename": "data/warden.db", "hostname": "127.0.0.1", "port": 0, "databaseName": "warden",
    "commandTimeoutSeconds": 30, "maxPoolSize": 100, "requireTls": false
  },
  "auth": {
    "tokenEncryptionKey": "1TaeXfbK...", "previousTokenEncryptionKeys": [], "secretEncryptionKey": "DQ8gqowo...",
    "adminApiKeys": [], "accessTokenLifetimeSeconds": 3600, "sessionLifetimeSeconds": 604800,
    "signedRequestClockSkewSeconds": 300, "loginRateLimitAttempts": 10, "loginRateLimitWindowSeconds": 300,
    "keyCacheSeconds": 30
  },
  "security": { "allowSecretsWithoutTls": false, "requireTenantHeaderForAdmins": true, "allowInsecureDefaultKeys": false },
  "namespace": {
    "backendPrefix": "wx-", "respDatabasesPerTenant": 16, "reservedNames": [], "cacheSeconds": 300,
    "fallbackCacheMs": 2000, "reconcileIntervalSeconds": 60, "pendingGraceSeconds": 120
  },
  "sharedState": { "enabled": true, "container": "wx-system-state", "authzChannel": "wx.authz", "containerChannel": "wx.containers" },
  "requestHistory": {
    "enabled": true, "captureDataPlaneBodies": false, "maxBodyBytes": 65536, "retentionDays": 30,
    "dataPlaneSampleRate": 1, "queueCapacity": 10000, "pruneIntervalMinutes": 60, "captureHealthChecks": false
  },
  "scripting": {
    "enabled": false, "maxConcurrentPerTenant": 4, "maxDurationMs": 5000, "auditFunctionSource": false, "allowLog": false
  },
  "audit": {
    "retentionDays": 365, "credentialUsedIntervalSeconds": 300, "throttleRefusals": 100, "throttleWindowSeconds": 5,
    "throttleSeconds": 5
  },
  "logging": {
    "consoleLogging": true, "fileLogging": true, "logDirectory": "logs", "logFilename": "warden.log",
    "minimumSeverity": "Info", "syslogServers": []
  },
  "telemetry": { "enableMetrics": false, "enableTracing": false, "enableLogs": false, "otlpProtocol": "grpc" },
  "shutdown": { "readinessGraceMs": 5000, "drainTimeoutMs": 30000 },
  "bootstrap": {
    "enabled": true, "exampleData": true, "accountName": "Default", "tenantName": "default",
    "administratorEmail": "admin@pepperx", "administratorPassword": "password", "passwordFile": "data/bootstrap-admin.txt"
  }
}
```

Fields that default to null (`database.username`, `database.password`, `telemetry.otlpEndpoint`, and each
listener's `pfxCertificateFile`, `pfxCertificatePassword`, `pemCertificateFile`, and `pemPrivateKeyFile`) are left
out of the generated file. A section or field left out of an existing file takes its default. Out-of-range values
are refused when the file loads, with the field and its limits in the message.

The Docker stack's `docker/warden/warden.json` differs from these defaults in a few places, among them: the
database is PostgreSQL with `database.maxPoolSize` 50, `requestHistory.retentionDays` is 60, the listeners bind
`0.0.0.0` and trust the private address ranges, the edge's RESP and MCP over TCP connections carry PROXY v2
(`acceptProxyProtocol`), as do NFS and SMB (`nfs.proxyProtocol`, `smb.proxyProtocol`),
`security.allowSecretsWithoutTls` is true, metrics and traces are exported, and the keys come from environment
variables.

| Section | What it controls | Notes for this version |
|---|---|---|
| `management` | The management API listener (port 9000), its TLS certificate ([Listener TLS](#listener-tls)), and `corsOrigins`, the origins allowed by CORS. The same list governs the REST, S3, and MCP over HTTP data ports: Warden answers their preflights itself and replaces a controller's CORS headers with its own (S3 preflights follow S3's rules, as on a controller with `S3.CorsOrigins`) | `corsOrigins` changes apply live through `PUT /v1.0/settings` |
| `dataPlane` | One listener per surface, on PepperX's own ports so clients only add credentials, each with its own TLS certificate settings ([Listener TLS](#listener-tls)). `acceptProxyProtocol` and `trustedProxies` take the client address from the edge: PROXY v2 on RESP and MCP over TCP, `X-Forwarded-For` on the HTTP surfaces. `hookTimeoutMs` bounds each Switchboard hook call. `hookBufferBudgetBytes` (default 1 GiB, 0 for no limit) bounds the memory every surface holds at once for bodies, replies, events, and WebSocket messages being inspected; when it is spent, a REST or MCP body is `503` with `Retry-After: 1` and a WebSocket closes with `1013`. The inspection limits of `restProtocol`, `mcpProtocol`, and `websocketProtocol` go up to 128 MiB, PepperX's largest message | Changing a listener, `hookTimeoutMs`, or `hookBufferBudgetBytes` needs a restart |
| `backend` | The PepperX controllers: hostname (resolved to every address it has) or a static list of controllers (`nodes`, see [A static controller list](#a-static-controller-list)), ports, DNS refresh, health checks (`healthCheckIntervalMs`, default 2000, from 250 to 60000; the embedded Switchboard's probe timeout is capped at the interval; two failed checks in a row take a controller out of rotation and two passed ones bring it back, and failed requests never do, because a client can cause them), PROXY v2 toward the controllers, per-controller concurrency, request timeout, and retries. `maxParallelRequests` (default 256) is the most HTTP requests Warden sends to one controller at once; further ones wait, and beyond four times that number (at least 1,024) they get `429`. `tenantShare` is how many of them one tenant may have under way over REST, S3, and MCP over HTTP, on all controllers together for each replica: a fraction below 1 of `maxParallelRequests` (at least 1 request), a whole number of requests from 1 to 65536, or 0 for no limit, for a deployment with one tenant. The default, 0.5, is half, so **two tenants together can still use every request and make the others wait**. To prevent that, set a smaller share, such as 0.25, with which it takes four tenants, or 0.1, with which it takes ten; each tenant then also has fewer requests at once when the controller is idle. A request counts until its response is sent in full, so slow downloads of one tenant leave the rest to others; a further request of that tenant waits up to 2 seconds (at most half of `dataPlane.hookTimeoutMs`) for one of its own to end, and then gets `429` with `Retry-After: 1`, over S3 `503 SlowDown`, with nothing changed. A request keeps its place for as long as it runs; there is no time limit. Should the embedded Switchboard ever drop the report that a request ended (its queue holds 100,000), Warden logs a warning, and the place comes back once a request other than `GET /` or `HEAD /` arrives while its listener serves nothing else. On a listener that is never that quiet, and for a lost `GET /` or `HEAD /` (over S3, `ListBuckets`), it stays taken until Warden restarts. WebSocket connections are not counted | `PUT /v1.0/settings` saves changes and its answer says which apply live and which need a restart |
| `database` | Warden's own database: `sqlite`, `mysql`, `postgresql`, or `sqlServer`. Port 0 means the provider's default. `maxPoolSize` (default 100, from 1 to 1000) caps the connections each replica opens to a database server; replicas × `maxPoolSize`, plus every other client of the same server, must fit within its connection limit (PostgreSQL's `max_connections`) | Migrations run at start, under a cross-process lock |
| `auth` | Token and secret keys, previous token keys for rotation, administrator API keys, token and session lifetimes, signed-request clock skew, failed-login limits, and `keyCacheSeconds`, the longest a replica keeps an authenticated access key ([Access key cache](#access-key-cache); default 30, 0 to 300, 0 turns it off) | Administrator tokens are capped at 900 seconds whatever `accessTokenLifetimeSeconds` says. `keyCacheSeconds` needs a restart |
| `dataPlane.s3Protocol` | S3 data plane: accepted regions and service, clock skew, longest presigned expiry, buffer limits for list and error bodies Warden rewrites and for `DeleteObjects` bodies and [browser form uploads](S3_API.md#browser-based-post-uploads) it inspects (64 KiB to 64 MiB; a larger form is `400 EntityTooLarge`, and form uploads also need the controller to list Warden in `S3.TrustedProxies`), `baseDomains`, host names shared by every tenant under which a request is [virtual-hosted style](S3_API.md#virtual-hosted-style-addressing) (a tenant's own `s3BaseDomain` works too), `postObjectEnabled` (default `true`; `false` refuses browser form uploads with `403 AccessDenied`), and `verifyChunkSignatures` (default `true`: the chunk and trailer signatures of a signed streaming upload are [verified as Warden forwards it](S3_API.md#through-warden), each chunk held until it verifies; `false` checks only the seed signature). Every field here applies at once when changed through `PUT /v1.0/settings` | |
| `dataPlane.mcpProtocol`, `dataPlane.websocketProtocol` | MCP over HTTP and WebSocket limits and policy: body and reply buffers, session lifetimes, message size, closing after denials, the browser `access_token` parameter, the credential recheck interval | Described in [MCP_API.md](MCP_API.md#through-warden) and [WEBSOCKETS_API.md](WEBSOCKETS_API.md#through-warden) |
| `dataPlane.restProtocol` | REST data plane limits: `decisionBodyLimitBytes` (bodies Warden inspects: container create, enumerations, commands, transactions, backups; default 1 MiB, at most 128 MiB), `responseBufferLimitBytes` (JSON responses Warden rewrites; default 8 MiB), `errorBufferLimitBytes` (error bodies on streamed routes; default 64 KiB), `maxListResults` (page cap; default 1000) | A command or transaction body over the limit is refused with `413`. Object bodies are not inspected and have no Warden size limit: REST and S3 uploads stream to the controller, which enforces `Storage.MaxObjectBytes` |
| `security` | `allowSecretsWithoutTls`, `allowInsecureDefaultKeys`, and `requireTenantHeaderForAdmins` | `requireTenantHeaderForAdmins` is enforced on the REST data plane: an administrator calling a tenant route without `x-tenant-guid` gets `400 TenantRequired` |
| `namespace` | Backend name prefix, RESP indexes per tenant, reserved frontend names, how long a replica caches a resolved name (`cacheSeconds` with the shared channel, `fallbackCacheMs` without), the reconciler interval, and how long an in-flight create or delete is left alone before the reconciler acts (`pendingGraceSeconds`) | |
| `sharedState` | Whether the `wx-system-state` container is used, its name, the authorization channel, and the container-name invalidation channel. It also holds learned MCP session routes (`MCP-Session-Id` to controller), so every replica sends a session to the controller that issued it | When `enabled` is false, each replica keeps its rate limits and MCP session routes in memory |
| `requestHistory` | Recording, body capture and size cap, retention (`retentionDays`, default 30, from 1 to 3650), sampling of data-plane requests, queue size, prune interval, and `captureHealthChecks` (default false: health and readiness probes on the management port and the REST data port are not recorded) | The Docker stack keeps 60 days. `retentionDays` applies live through `PUT /v1.0/settings` |
| `scripting` | [Scripts and functions](#scripts-and-functions) over RESP, REST, and WebSockets: `enabled` (default false); `maxConcurrentPerTenant` (default 4, 0 to 1024) and `maxDurationMs` (default 5000, 0 to 600000), where 0 means the controller's limit; `auditFunctionSource` (default false) keeps the source of each loaded library, up to 64 KiB, in the audit record's `details`; `allowLog` (default false) lets `redis.log` write to the controller's log | Applies live |
| `audit` | Retention in days; `credentialUsedIntervalSeconds`, the shortest gap between two `CredentialUsed` records for one credential (0 turns them off); and the [throttle of callers refused too often](#accounting): `throttleRefusals` (default 100, 0 to 1,000,000, 0 turns it off), `throttleWindowSeconds` (default 5, 1 to 3600), and `throttleSeconds` (default 5, 1 to 3600) | The throttle settings need a restart |
| `logging` | Console and file logging, minimum severity, syslog servers as `host:port` | A syslog server that does not resolve at start is skipped with a warning |
| `telemetry` | OTLP export of metrics (`enableMetrics`), traces (`enableTracing`), and log lines (`enableLogs`) to `otlpEndpoint` | Nothing is exported until `otlpEndpoint` is set |
| `shutdown` | `readinessGraceMs`, the wait for the edge to notice a stopping replica, and `drainTimeoutMs`, the one drain deadline: how long a drained controller keeps its WebSockets, TCP sessions, and MCP session pins, and how long a stopping replica waits for work in flight before closing its WebSockets with `1001` | A changed `drainTimeoutMs` applies to the next controller drain at once and to shutdown after a restart |
| `bootstrap` | The [first run](#first-run): whether it runs, whether it seeds the [example data](#example-data) (`exampleData`), the default account and tenant names, the administrator's email, password, and password file | |

The authorization options are not in `warden.json` in this version; they run at their defaults: the owner ceiling
on, the unassigned fallback of D17 off, at most 100,000 cached effective permission sets per replica (the cache is
cleared when it fills), and the authorization version counters polled every second. The other caches are set
here: the access key cache by `auth.keyCacheSeconds` and the container name cache by `namespace.cacheSeconds` and
`namespace.fallbackCacheMs`.

### Environment variables

Each variable overrides one field, and Warden logs which fields came from the environment at start.

| Variable | Field |
|---|---|
| `PEPPERX_WARDEN_SETTINGS_FILE` | Path of `warden.json` |
| `PEPPERX_WARDEN_DB_TYPE` | `database.type` (`Sqlite`, `Mysql`, `Postgresql`, `SqlServer`) |
| `PEPPERX_WARDEN_DB_SERVER` | `database.hostname` |
| `PEPPERX_WARDEN_DB_PORT` | `database.port` |
| `PEPPERX_WARDEN_DB_DATABASE` | `database.databaseName`, or `database.filename` for SQLite |
| `PEPPERX_WARDEN_DB_USERNAME` | `database.username` |
| `PEPPERX_WARDEN_DB_PASSWORD` | `database.password` |
| `PEPPERX_WARDEN_AUTH_TOKEN_KEY` | `auth.tokenEncryptionKey` |
| `PEPPERX_WARDEN_AUTH_SECRET_KEY` | `auth.secretEncryptionKey` |
| `PEPPERX_WARDEN_ADMIN_API_KEY` | `auth.adminApiKeys` (replaces the list with this one key) |
| `PEPPERX_WARDEN_NODE_HOSTNAME` | `backend.nodeHostname` |
| `PEPPERX_WARDEN_S3_BASE_DOMAINS` | `dataPlane.s3Protocol.baseDomains` (comma-separated) |
| `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED` | `dataPlane.s3Protocol.postObjectEnabled` (`true` or `false`) |
| `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES` | `dataPlane.s3Protocol.verifyChunkSignatures` (`true` or `false`) |
| `PEPPERX_WARDEN_SCRIPTING_ENABLED` | `scripting.enabled` (`true` or `false`) |
| `PEPPERX_WARDEN_SCRIPTING_MAX_CONCURRENT_PER_TENANT` | `scripting.maxConcurrentPerTenant` |
| `PEPPERX_WARDEN_SCRIPTING_MAX_DURATION_MS` | `scripting.maxDurationMs` |
| `PEPPERX_WARDEN_SCRIPTING_AUDIT_FUNCTION_SOURCE` | `scripting.auditFunctionSource` (`true` or `false`) |
| `PEPPERX_WARDEN_SCRIPTING_ALLOW_LOG` | `scripting.allowLog` (`true` or `false`) |
| `PEPPERX_WARDEN_OTLP_ENDPOINT` | `telemetry.otlpEndpoint` |
| `PEPPERX_WARDEN_BOOTSTRAP_EMAIL` | `bootstrap.administratorEmail` |
| `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` | `bootstrap.administratorPassword` (set but empty: generate a random password) |
| `PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA` | `bootstrap.exampleData` (`true` or `false`) |

---

## Running Warden locally

From a scratch directory:

```bash
dotnet run --project /path/to/PepperX/src/PepperX.Warden.Server
```

The first run writes `warden.json`, creates `data/warden.db` and `logs/warden.log`, applies the schema, seeds the
built-in roles and the default account, tenant `default`, and administrator `admin@pepperx` (password `password`),
and listens on 9000 (management) and 8000 to 8004 and 6379 (data plane). `Ctrl+C` drains
for five seconds and exits.

Three things catch people out on one machine.

First, Warden's data ports default to PepperX's own ports, and Warden looks for controllers at the host name `node`, which
only resolves inside the compose network. To put Warden in front of a controller on the same host, move one set of ports.
Pointing `backend.nodeHostname` at `127.0.0.1` without doing so makes Warden probe its own REST port and its own RESP
port: readiness then reports `1 of 1 nodes healthy` while no controller is involved at all. To run two or more controllers on
this machine behind one Warden, give each controller its own ports and list them in
[`backend.nodes`](#a-static-controller-list), all with `"hostname": "127.0.0.1"`; a hostname cannot do it, because every
address it resolves to gets the same ports.

Second, the PROXY header. Warden sends one to the controller's RESP and MCP over TCP ports, and a controller does not expect it by
default. `AUTH` then fails after 15 seconds with `ERR the PepperX node did not answer`, while REST and S3 work. Either set `backend.proxyProtocol` to `false`, or let
the controller accept the header, which also gives it the real client addresses
([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#proxy-protocol)):

```json
"Resp": { "ProxyProtocol": { "Enabled": true, "TrustedProxies": [ "127.0.0.1/32" ] } },
"Mcp":  { "ProxyProtocol": { "Enabled": true, "TrustedProxies": [ "127.0.0.1/32" ] } }
```

Access keys and secret keys are refused without TLS. On one machine, set `security.allowSecretsWithoutTls` to `true`.

Third, the way in. Sign in with the bootstrap administrator, `admin@pepperx` with password `password` (or set
`PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` before the first run; empty writes a generated one to
`data/bootstrap-admin.txt`), or set an API key:

```bash
PEPPERX_WARDEN_ADMIN_API_KEY=dev-admin-key dotnet run --project /path/to/PepperX/src/PepperX.Warden.Server
curl -H "x-api-key: dev-admin-key" http://127.0.0.1:9000/v1.0/whoami
```

```json
{"principalType":"administrator","scheme":"adminApiKey","isAdmin":true,"isTenantAdmin":false,"fullAccess":true,"roles":[],"permissions":[]}
```

The same key on the REST data port is refused with a `400`, by design: API keys are management-only. From there,
create a tenant and a user with the management API ([WARDEN_REST_API.md](WARDEN_REST_API.md)), sign in as that user,
and use any data port: REST, S3, WebSockets, MCP over HTTP, RESP, or MCP over TCP.

---

## See also

- [`WARDEN_REST_API.md`](WARDEN_REST_API.md): every management route, with examples
- [`FILES.md`](FILES.md): files over NFS and SMB, with and without Warden
- [`WARDEN_NFS.md`](WARDEN_NFS.md): NFS through Warden
- [`WARDEN_SMB.md`](WARDEN_SMB.md): SMB through Warden
- [`archive/WARDEN_PLAN.md`](../archive/WARDEN_PLAN.md): decisions D1 to D18, every work item, and the progress logs
- [`HIGH_AVAILABILITY.md`](HIGH_AVAILABILITY.md#behind-warden): the PepperX cluster Warden sits in front of, and how the Warden tier fails over
- [`RESP_API.md`](RESP_API.md#through-warden): RESP through Warden, and `PEPPERX.SELECT`, which Warden uses to reach containers by name
- [`REST_API.md`](REST_API.md#through-warden), [`S3_API.md`](S3_API.md#through-warden), [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md#through-warden), [`MCP_API.md`](MCP_API.md#through-warden): each protocol through Warden
- [`OPERATIONS.md`](OPERATIONS.md): running and operating PepperX controllers
- [`TELEMETRY.md`](TELEMETRY.md): the observability stack Warden's metrics and traces feed
- [`docker/README.md`](../docker/README.md#pepperxwarden): the Warden compose stack, its ports, and its default credentials
