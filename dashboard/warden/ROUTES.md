# Warden dashboard route inventory

Written before the first line of Warden view code (W16.2), as `DASHBOARD_STYLE_AND_USABILITY.md` asks, and kept
current as routes land. The sidebar is built from the same list, so a route that is missing here is missing from the
product.

## Navigation: sidebar entries and tabs

The sidebar is short: related pages sit under one entry as tabs, the pattern Armada and Pneuma use. Each tab has its
own URL, `/dashboard/<section>/<tab>`, so the back button and bookmarks land on it, and the section's own URL opens
the first tab the caller may open. A tab the caller cannot use is not shown, and an entry with no tab left is not
shown either; a typed URL for such a tab answers "not allowed". `src/warden/navigation.js` is the one table behind
the sidebar, the router, the tab strips, page titles, and the tour.

| Group | Sidebar entry | Tabs (URL under `/dashboard/`) |
|---|---|---|
| Start | Home | `home` |
| Start | Setup wizard | `setup` |
| Data | Data | Containers `data/containers` (and `data/containers/:container`), Objects `data/objects`, Uploads `data/uploads`, Search `data/search`, Query `data/query`, Container registry `data/registry`, Backups `data/backups`, Snapshots `data/snapshots`, Connect `data/connect` |
| Data | Analytics | `analytics/:tab` (the views are a select, not tabs: an owner decision in the copied PepperX view) |
| Govern | Tenants | Tenants `tenancy/tenants`, Accounts `tenancy/accounts` |
| Govern | Access | Users `access/users`, Credentials `access/credentials`, Roles `access/roles`, Permissions `access/permissions`, Role permissions `access/role-permissions`, Assignments `access/assignments`, Effective permissions `access/effective-permissions` |
| Govern | Activity | Request history `activity/requests`, Audit `activity/audit`, Sessions `activity/sessions` |
| System | Cluster | `cluster` (and `cluster/storage-nodes/:id`) |
| System | Storage | Overview `storage/overview`, Volumes `storage/volumes`, Policies `storage/policies`, Jobs `storage/jobs`, Rebalance `storage/rebalance` (and `storage/rebalance/:id`) |
| System | Controller | Capacity `node/capacity`, Clients `node/clients`, Controller settings `node/settings` |
| System | System | Settings `system/settings`, Proxy `system/proxy`, Administrators `system/administrators`, Server `system/server` |
| System | API Explorer | `explorer` |

Every page's old URL (`/dashboard/users`, `/dashboard/node-settings`, `/dashboard/containers/:container`) redirects to
its tab with the query string and hash, and so do the copied PepperX views' absolute paths (`/containers/:container`,
`/data/objects?...`, `/node/settings#analytics-settings`, `/analytics/:tab`, `/cluster/...`, `/storage/...`).

The page tables below keep their plan sections (Start, Data, Provision, Govern, Observe, System); the table above is
where each page sits in the sidebar.

Two servers sit behind every page. The **management API** (port 9000 in compose) owns identity, access control,
audit, request history, settings, and proxy status. The **data plane** (the PepperX REST surface on port 8000, behind
Warden) owns containers, objects, search, and the rest of what the PepperX dashboard already does. A route's
"Backend resources" column names the server. Every management path lives in one module, `src/warden/api/wardenApi.js`,
reconciled with the server's `/openapi.json` (W15 and the W14.5 proxy routes); none is assumed now.

The topbar badge names the broadest authority the principal holds, in this precedence (`ROLE_BADGES` in
`src/warden/auth/access.js`): **System administrator** (a Warden administrator or a user with `IsAdmin`), **Tenant
administrator** (`IsTenantAdmin`, the built-in `TenantAdmin` role, or full access), **Security administrator**
(`SecurityAdmin`, or grants that change identity resources), **Container administrator** (`ContainerAdmin`, or every
operation on containers), **Operator** (`Editor`, or grants that write data), **Auditor** (`Auditor`, or grants that read
identity, audit, or request history), **Viewer** (`Viewer`, or grants that read data), and **Member** (`TenantMember`,
or nothing above). Built-in roles are recognised by name; custom roles are classified by their grants. The UI hides what
a role cannot use; the server still decides.

## Status key

| Status | Meaning |
|---|---|
| Built | Works against the live server: management routes confirmed by W15's OpenAPI, or the data plane (W8). |
| Skeleton | Page, table, forms, and states are built against the typed client; the backing routes are assumed. No page is in this state now; the Proxy page was the last. |
| Later | Not built in this pass. The plan item that delivers it is named. The sidebar entry is present and opens a page that says which backend item it is waiting for. |

## Start

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/` | Sign in with email and password (tenant optional), or with an access key and secret | Everyone | Management `POST /v1.0/token`, `GET /v1.0/whoami` | None | Language selector, password reveal, method switch (password or access key), server URL fields | Wrong credentials, rate limited (429 with `Retry-After`), server unreachable, secrets refused without TLS | Built |
| `/dashboard/home` | See what Warden is doing right now and where to go next | All | `GET /v1.0/api/health`, `/v1.0/api/ready`, request history summary, recent failed requests; user and credential counts of the active tenant (W15) | Range control (hour, day, week, month) on the activity chart | KPI cards link to their pages; bucket click opens Request History for that window; quick actions (setup wizard, add tenant, add user, add credential, open API Explorer); "Take the tour"; external services card | Health unreachable; request history disabled | Built |
| `/dashboard/setup` | First tenant, first user, first credential, first container | Global admin, tenant admin (own tenant) | `PUT /v1.0/tenants`, `PUT .../users`, `PUT .../credentials`; data plane `PUT /v1.0/containers` | None | Stepper with back, skip, and run again; one-time secret dialog; "Take the tour" | A refused step shows the server's message and can be skipped; no data plane URL explained | Built |
| Tour (overlay) | Learn where things are | Everyone | None | None | Started from Home or the setup page; Back, Next, End, Escape | None | Built |

## Data

All Data pages reach PepperX through the Warden data plane (W8) with the session token and `x-tenant-guid`, confined to
the active tenant. A system administrator must choose a tenant first. When the data plane does not answer, the page
says where it looked.

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/data/containers` | Create, inspect, and delete the tenant's containers, and choose how each is protected | Tenant admin, operator, viewer (read) | Management `GET /v1.0/tenants/{t}/protection-policies` (what the tenant may choose); data plane `/v1.0/containers`, `GET` and `PUT .../protection` (Container:Read, Container:Update); `PUT .../versioning` and `.../retention` (Container:Update) | Prefix, tags, created range, ordering, server paging; Versioning column (state badge) | Create, detail, cache, RESP index, TTL, delete with typed confirmation; versioning section (state, noncurrent versions, noncurrent bytes, delete markers; Enable with a warning that it cannot return to unversioned, Suspend; retention: days 1 to 36500, newer noncurrent versions 1 to 100, expired delete marker cleanup), whose controls are hidden without Container:Update | No containers yet; data plane unreachable; a node without versioning shows no versioning section | Built |
| `/dashboard/data/containers/:container` | Browse and edit objects in one container | Operator, viewer (read) | Data plane objects and values; `GET .../versions`, `GET .../object?versionId=` (Object:Read), `POST .../object/restore` (Object:Update), `DELETE .../object?versionId=` (ObjectVersion:Delete) | Prefix, value type, created range; "Show versions" (versioned or suspended containers, Object:Read) swaps in the version listing, paged by key and version markers | Upload, value viewer and editor, console, delete (a versioned container says a delete leaves a marker); Versions (one key's history); per version: Download, Restore as current, Undelete (latest is a delete marker), Delete permanently with a warning, each hidden without its permission | Empty container; no versions match; a delete marker read by version ID (405) says it has no content | Built |
| `/dashboard/data/objects` | Same object manager with a container picker | Operator, viewer | Data plane | As above | As above | No container selected | Built |
| `/dashboard/data/uploads` | Find and abort stuck multipart uploads | Operator | Data plane multipart routes | Container picker | Abort with confirmation | None in progress | Built |
| `/dashboard/data/search` | Search metadata across the tenant's containers | Operator, viewer | Data plane `/v1.0/objects/enumerate` | Containers, prefix, tags, labels | View object | No matches | Built |
| `/dashboard/data/query` | Run `FT.SEARCH` and `FT.AGGREGATE` | Operator, viewer | Data plane index routes | Container, index | Create and drop index, run query | Query Engine unavailable | Built |
| `/dashboard/data/backups` | Back up and restore the tenant's containers | Tenant admin, global admin (in the chosen tenant) | Data plane `GET /v1.0/backups` (narrowed to the tenant), `POST /v1.0/backups` (a container of the tenant; a whole-node backup is never offered here; `IncludeVersions`), `GET` and `DELETE /v1.0/backups/{id}`, `POST /v1.0/backups/{id}/restore` (Admin on Backup) | Container filter, page size, continuation paging | Create (container, retention, include all versions, wait or follow progress), detail, restore (target, clear with typed confirmation), delete with confirmation | Memory-mode node: the node's `409 NotSupportedInMode` answer, code and message, with what it means; no backups yet | Built |
| `/dashboard/data/snapshots` | Take, browse, roll back, restore, and clone snapshots of the tenant's containers, and schedule them | Tenant admin, global admin (in the chosen tenant), container admin; anyone with Snapshot:Read (read) | Data plane `GET /v1.0/snapshots` (narrowed to the tenant's containers whose snapshots the caller may read, deleted containers included; `kind`, continuation paging), `GET` and `DELETE /v1.0/snapshots/{id}`; per container `GET` and `POST /v1.0/containers/{c}/snapshots` (Snapshot:Read, Snapshot:Create), `GET .../snapshots/{s}/objects` and `.../object[/metadata]` (Snapshot:Read), `POST .../snapshots/{s}/rollback`, `.../rollback/preview` (Compare with live and the dialog), and `.../restore` (Snapshot:Admin; restore also on `TargetContainer`), `POST .../snapshots/{s}/clone` (Snapshot:Read and Container:Create), `POST /v1.0/containers/{c}/clone` (Snapshot:Create and Container:Create), `GET .../clone` (Container:Read), `GET .../snapshot-space` (Snapshot:Read), `GET .../lineage` (Container:Read), `GET`, `PUT`, and `DELETE .../snapshot-schedules[/{name}]` and `POST .../snapshot-schedules/{name}/preview` (Read, Admin, Admin, Admin on Snapshot) | Container picker ("All snapshots" or one container, `?container=` in the URL), kind, page size, continuation paging; Container column with a Deleted badge in the tenant-wide view; objects browser by prefix with noncurrent versions, paged | Take snapshot (name, description, retention days or an expiry time), detail (state, as of, objects, versions, size, exclusive bytes, writer pause, expiry) with the object browser and an object's value, record, and download, compare with live, rollback (what would change, a safety snapshot on by default, typed container name without one, result with the failed keys and Undo), restore (every object, listed keys, or a prefix; target container; overwrite), clone a snapshot and clone the container now (new name, keep the implicit snapshot, wait or follow progress; links to the new container), delete and multi-delete with confirmation; space card (snapshots, live bytes, held only by snapshots, shared); lineage (source, clones, copy progress); schedules (add or edit with cron and keep rules and a preview of the next run, enable or disable, delete with confirmation). Actions the caller's permissions do not allow are hidden | Controller without snapshot support: its `409 NotSupportedInMode` answer, code and message, with what it means; no snapshots yet; a deleted container's snapshot cannot be rolled back and restores only into a named target | Built |
| `/dashboard/data/connect` | Connect an S3 client to the tenant's buckets through Warden (S22.4) | Everyone (a viewer reads with its own credential) | `GET /v1.0/tenants/{t}` (the tenant's `s3BaseDomain`); `GET /v1.0/settings` for system administrators (shared `dataPlane.s3Protocol.baseDomains`, the first region, `postObjectEnabled`); Warden's S3 port from `s3Url` in `config.json` | None | Endpoints (path-style; virtual-hosted per base domain, tenant's first) with copy; access key, region, bucket, key, addressing style, and base domain inputs; AWS CLI, boto3, JavaScript v3, and AWSSDK.S3 tabs, each with everyday calls, a presigned URL, and a presigned POST, with copy; links to `docs/S3_API.md`. The secret is never shown: snippets read `AWS_SECRET_ACCESS_KEY` | No tenant chosen (path-style and shared domains only); not a system administrator (shared domains not readable, said so); POST uploads off (warning); no base domain (virtual-hosted disabled, says where to set one) | Built |
| `/dashboard/node/clients` | See the node's listeners and copy client snippets | Global admin | Data plane `GET /v1.0/admin/settings` (forwarded to system administrators), `/v1.0/containers` for the curl container picker | None | Copy | A note names the node and says clients connect through Warden's ports with a Warden credential | Built |

## Provision

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/tenancy/tenants` | Create, rename, deactivate, and delete tenants; switch into one | Global admin | `/v1.0/tenants`, `/v1.0/tenants/enumerate`, `/v1.0/tenants/{tenantGuid}` | Search by name, created range, ordering, server paging; S3 endpoint column (`{bucket}.{s3BaseDomain}` on the S3 port, S22.3) | `+ Add`, View, Edit, View JSON, Duplicate, Delete (typed name), S3 connection (the endpoints and snippets with the tenant's `s3BaseDomain`, S22.4), Nuke tenant (typed tenant ID, system admins, not protected tenants) | Delete refused with 409 `TenantHasContainers` opens a dialog (registry link, nuke); 503 `TenantNukeIncomplete` shows the remaining containers and Run again | Built |
| `/dashboard/tenancy/accounts` | Group tenants under accounts | Global admin | `/v1.0/accounts` | Search, ordering, paging | `+ Add`, View, Edit, View JSON, Delete | No accounts; None | Built |
| `/dashboard/system/administrators` | Manage system administrators | Global admin | `/v1.0/admins` | Search, ordering, paging | `+ Add` (password set once), View, Edit, View JSON, Delete | Protected administrator cannot be deleted | Built |
| `/dashboard/access/users` | Manage the tenant's users | Tenant admin, global admin | `/v1.0/tenants/{t}/users` | Search, ordering, paging | `+ Add`, View, Edit, View JSON, Duplicate, Delete, Revoke sessions, Effective permissions, Nuke user (typed email); `IsAdmin` toggle for system admins only, `IsTenantAdmin` for system and tenant admins | No users; an `IsAdmin` user is read-only to tenant admins | Built |
| `/dashboard/access/credentials` | Issue, rotate, disable, and delete access keys | Tenant admin, global admin | `/v1.0/tenants/{t}/credentials`, `.../{c}/rotate` | Search, ordering, paging | `+ Add` then one-time secret dialog, Rotate (secret shown once), S3 connection (snippets with the access key, S22.4), View, Edit, View JSON, Delete, Effective permissions | Secret never shown again after the dialog closes | Built |
| `/dashboard/data/registry` | See which PepperX container backs each tenant container; adopt pre-Warden containers; release; review findings | Global admin (adopt, release, findings); tenant admin (read) | `/v1.0/tenants/{t}/containers` (`ContainerRegistryEntry`), `/containers/adopt`, `/containers/{id}/release`, `/containers/{id}/resp-index`, `/v1.0/containers/findings` (`?refresh=true` reconciles) | Search, paging; findings as a second table | Adopt (backend name, frontend name), Release with confirmation, Set RESP index, Reconcile, View JSON | No findings | Built |

## Govern

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/access/roles` | Review built-in roles and manage custom ones | Tenant admin, global admin | `/v1.0/tenants/{t}/roles`, `/roles/builtin`, `/roles/{r}/clone` | Search, paging; built-in badge | `+ Add`, Clone (asks for the new name), View, Edit (custom only), View JSON, Delete (custom only) | Built-in roles cannot be edited | Built |
| `/dashboard/access/permissions` | Define permit and deny grants | Tenant admin, global admin | `/v1.0/tenants/{t}/permissions` | Search, paging | `+ Add`, View, Edit, View JSON, Duplicate, Delete | None defined | Built |
| `/dashboard/access/role-permissions` | Attach permissions to roles | Tenant admin, global admin | `/v1.0/tenants/{t}/rolepermissionmaps` | Paging | `+ Add`, View, View JSON, Delete | None | Built |
| `/dashboard/access/assignments` | Give users and credentials roles at tenant or resource scope | Tenant admin, global admin | `/userroleassignments`, `/userrolemaps`, `/credentialscopeassignments` under `/v1.0/tenants/{t}` | One tab per assignment type; paging | `+ Add` (principal, role, scope, resource, inherits), View, Edit, View JSON, Delete | None | Built |
| `/dashboard/access/effective-permissions` | Answer "what can this principal do?" | Tenant admin, global admin; any principal for itself | `GET /v1.0/whoami` (self, built); `/users/{u}/permissions`, `/credentials/{c}/permissions` | Principal picker | Copy as JSON | Principal has no grants (D17: denied); `bypass` badge for administrators | Built |
| `/dashboard/activity/sessions` | See and revoke active sessions | Tenant admin, global admin | `/v1.0/tenants/{t}/sessions`, `DELETE .../{s}`, `DELETE /users/{u}/sessions` | Paging | View, View JSON, Revoke with confirmation | None active | Built |
| `/dashboard/activity/audit` | Investigate denials, sign-ins, and changes | Tenant admin, global admin (all tenants), auditor | `/v1.0/audit` (system), `/v1.0/tenants/{t}/audit`, `/audit/delete`, `/audit/prune` | Event type, principal, protocol, request type (each labelled with its S3 operations), status code (each labelled with its S3 error codes) (S22.5), tenant (system view), created range, paging; Request type, Status code, and Protocol columns (hidden by default) | View, View JSON, Delete, Prune with confirmation (both scopes) | No records in range | Built |

## Observe

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/activity/requests` | Find traffic, understand failures, inspect exchanges | Tenant admin, global admin, operator | `GET /v1.0/api/request-history`, `/summary`, `/{id}`, `DELETE` single and bulk (W6, exists) | Method, status code (suggesting the S3 statuses with their error codes, S22.5), path contains, protocol, user, tenant (global admin), from and to; server paging | View (inspector with bodies), View JSON, Delete, Delete matching with confirmation | Request history disabled; nothing retained; no matches; 403 for viewers | Built |
| `/dashboard/analytics/:tab` | Chart PepperX traffic for the tenant's containers, or the node | Anyone with `Analytics:Read` (TenantAdmin, ContainerAdmin); global admin for the node-wide views | Data plane `/v1.0/admin/analytics/series`, `breakdown`, `histogram`, `slow-requests`, `top-keys` (narrowed by Warden to the tenant's containers); `gauges`, `live`, `catalog`, and `/v1.0/api/request-history` for system administrators | The PepperX toolbar; a tenant's container filter lists its own containers (the catalog is built from them) | As PepperX | Tenants see Protocols, Throughput, Latency, Errors, and Hotspots; a node-wide view redirects to Protocols; charts that group by operation or status show the node's 400 (per-container rollups are kept per protocol), explained in a note | Built |
| `/dashboard/node/capacity` | Storage and memory use | Global admin (node view; tenant view of the chosen tenant), anyone with `Container:Read` (tenant view) | Node: data plane `/v1.0/admin/stats`, `/admin/memory`, `/admin/memory/top-keys`, `/admin/rehydrate`. Tenant: `/v1.0/containers/enumerate` and one object enumeration per container | Node and Tenant tabs for a global admin | Rehydrate (Durable node) | Bytes are not reported per tenant: `-`; object total unknown past 200 containers or when a count fails | Built |
| `/dashboard/explorer` | Run any management or data plane route with the session token | Developer, operator, admin | `GET /openapi.json` on the management port (exists); data plane OpenAPI (W8) | Tag groups, search | Execute, copy curl, destructive confirmation | OpenAPI missing; request failed | Built (management); data plane Later |

## System

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/system/proxy` | See the controllers, the storage nodes, and the Warden replicas; drain and resume controllers; know when a drained controller is idle | Global admin (the server answers 403 to anyone else, tenant admins included) | Data plane `GET /v1.0/admin/storage/nodes` (a read-only card: the proxy never sends clients to a storage node); `GET /v1.0/proxy/nodes` and `/proxy/instances` (paged `EnumerationResult`, every page read), `POST /proxy/nodes/{nodeId}/drain` and `/undrain` (address or instance name such as `node-rest@10.0.0.7`) | None (bounded lists). Nodes: address and port, health with the last check (error on hover), state (in rotation, draining, drain recorded, leaving DNS, no longer resolves) with an Idle badge, drain deadline, requests, TCP sessions, and WebSockets in flight. Replicas: ID with "This replica", alive or expired, shutting down, version (only the answering replica's), started, heartbeat and its expiry, leases | Drain (danger) and Resume with confirmation, node details (each surface's instance, port, health, drain, counts, and the JSON), replica JSON. A banner names the replica that answered, since the counts are its own; the page refreshes every 5 seconds while a node drains | No nodes resolve; a list that fails shows its error and Retry; 403 says the role is not allowed; drain of an unknown node shows the server's 404 message; 503 `DataPlaneUnavailable` likewise | Built |
| `/dashboard/system/settings` | Edit `warden.json` through a form; restart | Global admin (edit), others read | `GET` and `PUT /v1.0/settings`, `POST /v1.0/restart` | None | S3 card for `dataPlane.s3Protocol` (S22.2): shared base domains one per line with invalid and normalized hints, POST uploads, chunk-signature verification (`verifyChunkSignatures`, a live switch, S19.3), regions and the rest, each with help linking `docs/S3_API.md`; Save, restart with confirmation, restart-required banner, warnings, "not persisted" banner | Secrets masked as `[redacted]` and sent only when changed; per-field errors from 400 `InvalidSettings` | Built |
| `/dashboard/cluster` | See every controller and storage node, and take a storage node out of service | Global admin | Data plane `GET /v1.0/admin/cluster`, `/v1.0/admin/storage/nodes`, `/health`; `POST .../nodes/{id}/drain`, `/undrain`, `/retire` (forwarded to system administrators) | Two tables with server paging | Drain (moves the data of a storage node), cancel, return to service, retire with typed confirmation, how to add storage nodes; a note links to Proxy for stopping client traffic | The last answer stays with its age when a refresh fails; older node without the routes; changes are off in Memory mode, with the reason | Built |
| `/dashboard/cluster/storage-nodes/:id` | Follow one storage node: its volumes, work, and space | Global admin | Data plane `GET /v1.0/admin/storage/nodes/{id}`, `/volumes`, `/jobs` | Volumes with server paging | As above, for the node and each volume | No such storage node, with the way back | Built |
| `/dashboard/storage/overview` | Know whether data is safe | Global admin | Data plane `GET /v1.0/admin/storage/health`, `/nodes`, `/volumes`, `/jobs`, `/policies`, `/orphans`; `POST .../orphans/purge` | None | Files without a record (look, then delete with a typed word) | Unknown when there is no answer, never "healthy" | Built |
| `/dashboard/storage/volumes` | Find a full or failing disk | Global admin | Data plane `GET /v1.0/admin/storage/volumes` and its actions | Storage node, state, and health; server paging | Drain, cancel, return to service, retire | None match | Built |
| `/dashboard/storage/policies` | Decide how data is protected, and which tenants may choose what | Global admin | Data plane `/v1.0/admin/storage/policies`; management `GET` and `PUT /v1.0/protection-policies/{policyId}/publication`, `GET /v1.0/tenants` | Server paging; "Published to" column (one request per row) | New, edit, make default, delete, Publish to tenants (none, all, or 1 to 1000 chosen; the tenants are searched and paged on the server) | A publication that cannot be read says so in its cell, with Retry; a refused save stays in the dialog | Built |
| `/dashboard/storage/jobs` | See what repair and drains are doing | Global admin | Data plane `GET /v1.0/admin/storage/jobs` | Kind, state, storage node; server paging | Details, retry | None | Built |
| `/dashboard/storage/rebalance`, `/:id` | Even out the fill of the storage nodes | Global admin | Data plane `/v1.0/admin/storage/rebalance/plans` | Server paging | Dry run, start, pause, resume, cancel | No plans | Built |
| `/dashboard/node/settings` | Edit PepperX node settings | Global admin | Data plane `GET` and `PUT /v1.0/admin/settings` (`?scope=cluster` for all controllers) and `/settings/raw`, `GET /v1.0/admin/settings/cluster`, `DELETE /v1.0/admin/settings/cluster/{name}`, `POST /v1.0/admin/restart`, analytics settings and reset (forwarded to system administrators, Q9) | None | As PepperX, without the Appearance card (theme and language are in the topbar); a note links to Warden's own settings | As PepperX | Built |
| `/dashboard/system/server` | Confirm which server, version, session, and identity are in use | All | `GET /v1.0/api/health`, `/v1.0/api/ready`, `GET /v1.0/token/details`, `GET /v1.0/whoami` | None | Copy server URLs and IDs | Unreachable | Built |

## Shell

The topbar shows the management server, the active tenant (with a switcher for global admins), the principal, the role
badge, live health from `/v1.0/api/health` every 15 seconds, the repository link, the language selector, the theme
toggle, and logout. Below 1280 px the role badge goes, and below 960 px the tenant label, the address's copy button,
and the language globe; the server address is what gives way (it ellipsizes, with the full URL in its title), so
nothing overlaps at 768 px. The sidebar has four groups (Start, Data, Govern, System) and twelve entries, and hides what the role
cannot use (see "Navigation" above): a viewer never sees Tenants, Setup, or Controller, and only global admins see
Cluster, Storage, the Tenants, Accounts, Administrators, Proxy, Settings, Clients, and Controller settings tabs and the PepperX view of Capacity.
