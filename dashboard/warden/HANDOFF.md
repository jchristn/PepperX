# Warden dashboard handoff (W16.13)

Status as of 2026-12-09, on `feature/warden`, after W15 (the management API) and W8 (the REST data plane) landed. The
dashboard was reconciled with a live Warden's `/openapi.json`, wired to it, and checked against a local Warden and a
local PepperX node.

## What is live and what is not

| Item | State |
|---|---|
| W16.1 App from a copy of `dashboard/` | Done. Source commit and deliberate differences in `PARITY.md`. |
| W16.2 Route inventory | Done: `ROUTES.md`, kept current. |
| W16.3 Auth | Live: email and password (optional tenant) or access key and secret; session restore through `whoami`; refresh before expiry; logout revokes the token; a 401 from either server ends the session. |
| W16.4 Shell | Live: grouped sidebar filtered by role; topbar with server and health, tenant switcher (system administrators), principal, role badge, language, theme, repository link, sign out. Fits 390 px. |
| W16.5 Required pages | Live: Home, Request history, API Explorer, Server, Settings. |
| W16.6 Data pages | Live through the data plane: Containers, Container detail (objects), Objects, Uploads, Search, Query, Backups, Snapshots, Analytics (tenant views, plus the node-wide ones for system administrators), Capacity (node and tenant views). Node pages for system administrators: Clients, Node settings. |
| W16.7 Administration pages | Live: Tenants (delete refused explained, nuke), Accounts, Administrators, Users (admin flag rules, nuke), Credentials (one-time secret, rotate), Container registry (adopt, release, RESP index, findings, reconcile), Roles (clone with a name), Permissions, Role permissions, Assignments, Effective permissions, Sessions, Audit (tenant and system scope, delete, prune), Proxy (nodes and replicas, drain and resume with confirmation, drain deadline, in-flight counts for the replica that answered). |
| W16.8 Table rules | Done in `ResourcePage`: server paging with the pager above, search and per-page filters, sort through `ordering`, column selector (saved per table), row menu (View, Edit, View JSON, Duplicate, Delete, plus page actions), row click opens Edit or View, `+ Add` forms, custom confirm dialogs (no browser dialogs). Gating uses `whoami`; the server still decides. |
| W16.9 i18n | Done: six locales (1965 keys), missing, orphan, drift, encoding, and hard-coded string checks; pseudo-locales in development. |
| W16.10 Setup wizard and tour | Live: `/dashboard/setup` (tenant, first user, credential with one-time secret, first container through the data plane; skip, back, run again) and a tour started from Home or the setup page. |
| W16.11 Visual QA | Done against the live Warden: `qa/warden-live.mjs` at 1280, 768, and 390 px in light and dark (see "QA done"). |
| W16.12 Docker | Done earlier: `docker/warden/dashboard/`. Not yet in a compose file (W17.1). |

Nothing is mocked in the running app any more. Mocks remain only in the unit tests (`src/warden/__tests__/`) and the
older smoke script `qa/warden-smoke.mjs`.

## Route inventory

`ROUTES.md`: one row per page with group, user job, roles, backend routes, table and modal behavior, and status.

## Reference dashboards used and why

- The PepperX dashboard (`dashboard/`) is the base, per Q5: the same toolchain, tokens, components, and locales, so the
  two consoles look and behave alike. The data pages are the PepperX views themselves, given a Warden client.
- The requirement documents in `~/Code/Agents/requirements/` (dashboard style and usability, frontend architecture)
  set the shell, table, modal, and i18n rules.

## Reconciled management contract

Every path lives in `WARDEN_ROUTES` in `src/warden/api/wardenApi.js`: 118 routes, all confirmed against the server's
`/openapi.json` (119 operations; only `GET /swagger` is unused). No route is `assumed: true` any more
(`ASSUMED_ROUTE_IDS` is empty): the four W14.5 proxy routes were confirmed on 2026-12-09.
`src/warden/__tests__/fixtures/management-routes.json` is the server's route list, regenerated from that live
`/openapi.json`; a test fails if a confirmed route is missing from it or an assumed one appears in it.

### Proxy (W14.5)

- `GET /v1.0/proxy/nodes` and `GET /v1.0/proxy/instances` answer the standard paged `EnumerationResult`
  (`objects`, `totalRecords`, ...). `WardenApi.proxyNodes()` and `proxyInstances()` read every page (`listAll`).
- `ProxyNode`: `id` (the address; the drain routes take it or an instance name such as `node-rest@10.0.0.7`),
  `hostname`, `port`, `present`, `healthy`, `draining`, `drainRequested`, `drainStartedUtc`, `drainDeadlineUtc`,
  `lastCheckUtc`, `lastError`, `inFlightRequests`, `tcpConnections`, `webSocketConnections`, `idle`, `surfaces`,
  `reportedBy`. Null fields are left out of the JSON. Health and drain state are shared through the database; the
  counts are the answering replica's own, so the page names that replica in a banner.
- `WardenInstance`: `id`, `hostname`, `self`, `alive`, `draining` (the replica is shutting down, not a node drain),
  `startedUtc`, `lastHeartbeatUtc`, `expiresUtc`, `leases`, and `version` only for the replica that answered.
- Only system administrators: a tenant administrator gets 403 `AuthorizationDenied` ("system administrators only"),
  checked live. The sidebar hides the page from everyone else; the page shows the 403 as "not allowed".
- Drain of an unknown address answers 404 `NotFound` ("No node x is known to this replica."); without a running
  data plane, drain and undrain answer 503 `DataPlaneUnavailable`. The page shows the server's message in a toast.
- The routes are documented in `docs/WARDEN_REST_API.md` ([Proxy](../../docs/WARDEN_REST_API.md#proxy)); the
  dashboard follows `ProxyRoutes.cs`, `ProxyControl.cs`, the response models, and the live server.

### What changed in the reconciliation

- No path or method of the 96 previously assumed routes was wrong.
- Added: `DELETE /v1.0/tenants/{t}/nuke?confirm=<tenant id>`, `DELETE /v1.0/tenants/{t}/users/{u}/nuke`,
  `PUT /v1.0/tenants/{t}/containers/{c}/resp-index` (`{ index }`), and the system audit routes `GET` and `DELETE
  /v1.0/audit/{id}`, `POST /v1.0/audit/delete`, `POST /v1.0/audit/prune`.
- Shapes fixed: enums are camelCase on records (`hybrid`, `permit`, `tenant`, `active`) and accepted in either case
  in requests; `principalType` and `scheme` on token answers and the permission summary's `type` and `scope` are
  camelCase too (they were PascalCase before the server's enum casing was unified).
  Registry rows are `ContainerRegistryEntry` (container plus `respIndex`); states are `provisioning`, `active`,
  `deleting` (no `orphaned`). Findings are `{ kind, backendName, tenantId, containerId, name, detectedUtc }` with
  kinds `orphaned`, `missingBackend`, `provisionCompleted`, `provisionRolledBack`, `deleteCompleted`,
  `deleteRolledBack`; `GET /v1.0/containers/findings?refresh=true` runs a reconcile pass. Role clone requires
  `{ name }`. Settings `GET` lists `overriddenFields` in PascalCase dotted form (`Bootstrap.AdministratorEmail`);
  `PUT` answers `SettingsUpdateResult { settings, appliedLive, restartRequired, warnings, persisted }`, and a 400
  `InvalidSettings` carries `[{ field, message }]` in `details`. Restart answers 202. Effective permissions carry
  `bypass` for administrators.
- D18 behavior the pages rely on: a tenant delete with containers answers 409 `TenantHasContainers` with
  `details.containerCount`; a protected record answers 409 `Protected`; a wrong nuke confirmation answers 400
  `ConfirmationRequired`; a partial tenant nuke answers 503 `TenantNukeIncomplete` with the `TenantNukeResult` and
  `remainingContainers` in `details`; only a system administrator sets `IsAdmin` (403 otherwise); `IsTenantAdmin` is
  set by a system administrator or that tenant's administrator; only a system administrator may change a user that
  has `IsAdmin`; a tenant administrator may nuke only non-`IsAdmin` users of their tenant, never themselves.
- A non-administrator naming another tenant gets 404 "Not found."; a route the server lacks gets 404 "No route
  matches"; the dashboard shows the second as "not available on this server" and the first as a normal error.

## Data plane (W16.6)

`src/warden/api/dataPlaneClient.js` subclasses the copied PepperX `ApiClient`: every call goes to the data plane URL
(`dataUrl` in `config.json` or on the login page, Warden's REST port, 8000 in compose) with `Authorization: Bearer`
and `x-tenant-guid` set to the active tenant, reads Warden's camelCase errors, and ends the session on 401.
`src/warden/components/DataPlane.jsx` checks the data plane answers, asks a system administrator to choose a tenant,
and otherwise renders the PepperX view with that client.

## Missing backend capabilities and server bugs

1. Fixed: answers Warden builds itself on the data plane, and forwarded answers, now carry Warden's CORS headers
   (from `Management.CorsOrigins`), with the node's own `Access-Control-*` headers removed.
2. Fixed: the management `/openapi.json` carries one `Access-Control-Allow-Origin`.
3. Fixed on the server: `/v1.0/admin/analytics/*` is mapped. The per-container views (`series`, `breakdown`,
   `histogram`, `slow-requests`, `top-keys`) need `Analytics:Read` (TenantAdmin and ContainerAdmin grant it, Viewer
   does not) and are narrowed to the tenant's containers: Warden always sends the node a `containers` list (P5).
   The node-wide `gauges`, `live`, and `catalog`, `/v1.0/admin/*`, and the node's request history are for system
   administrators. `WardenRestEndToEnd` checks the narrowing after a recorder flush, both tenants' rows, the breach
   cases (another tenant's name or backend name in `container` or `containers`), Viewer and an ungranted principal,
   and a system administrator with a tenant header. All five pages are wired now (see "Later pages" below).
4. Fixed: the W14 proxy routes are registered (W14.5).
5. Fixed: a data plane object write answers Warden's container ID, never the node's `ctr_...`.
6. Signing in over plain HTTP needs `security.allowSecretsWithoutTls: true` on the server.

## Open items

- Fixed: object downloads in the copied views (`ObjectsView`, `ObjectModals`, `ObjectValueModal`) were plain links
  to `client.objectUrl` with no token and answered 401 through Warden (its REST data plane takes `access_token` only
  on WebSocket upgrades). `WardenDataClient.downloadObject` now fetches the payload with the session headers and
  saves it from a blob; the views use it when the client has it (`PARITY.md`).
- Fixed: the summary cards of the Containers, Objects, and Uploads views called `/v1.0/admin/stats`, which Warden
  denies to tenants and which for a system administrator counts the whole node. `WardenDataClient.statistics()` now
  answers the same shape from the data plane for the active tenant: the containers the caller can see and each
  one's object count (up to 200 containers). Byte totals and free storage are not known per tenant, so those cards
  show `-`. A tenant-scoped usage route on Warden would fill them.
- The CLAUDE.md rule from Q5 (mirror every `dashboard/` change or log it in `PARITY.md`) needs the owner.
- Compose wiring (W17.1) for the dashboard image.
- Fixed: the topbar at 768 px drew the language selector over the server URL and the tenant switcher. The context
  group's children did not shrink; now the server address ellipsizes, the actions keep their size, the role badge
  goes below 1280 px, and below 960 px the tenant label, the address's copy button, and the language globe go.
- Open: a tenant's analytics charts that group by operation, status class, status code, client, or error kind (and
  the TTFB histogram) show the node's `400`, because per-container rollups are kept per protocol only. A tenant
  catalog of operations would need per-container operation rollups on the node.
- Open: Clients lists the node's own listeners and builds snippets from the node's RESP port; in a Warden stack the
  client-facing ports are Warden's. A note says so; Warden does not yet report its own data plane listeners to the
  dashboard (`GET /v1.0/settings` has them for system administrators).
- Open: the node view of Capacity names containers by backend name (`wx-...`); mapping them to tenant and name would
  need the registry's backend index on the page.
- Fixed: the tenant switcher listed only the first 100 tenants. It now pages through all of them (`listAll` in
  `src/warden/api/enumeration.js`, advancing by the records received, up to 50000).

## Later pages (W16.6, 2026-12-09)

- Backups: the copied `BackupsView` with the tenant's client. Create offers only the tenant's containers (a whole-node
  backup is for system administrators without a tenant). On a Memory-mode node the page asks `GET /v1.0/backups`
  first and shows the node's answer: `409 NotSupportedInMode` and its message ("Backups are not available in Memory
  mode: a Memory-mode node keeps no extent files. Use a Durable-mode node."), with what it means.
- Snapshots (SN13): Warden's own page (`src/warden/views/dataPlane/SnapshotsPage.jsx` and `SnapshotModals.jsx`; there
  is no PepperX snapshots view to copy), laid out like Backups. "All snapshots" lists `GET /v1.0/snapshots`, which
  Warden narrows to the tenant's containers and which keeps the snapshots of containers deleted since (shown with a
  Deleted badge: they open, browse, restore into a named target, clone, and delete, but do not roll back). Choosing a
  container lists its snapshots and adds take snapshot, clone the container now, the space card, its lineage
  (`SnapshotLineage.jsx`), and its schedules. An object of a snapshot opens in `SnapshotObjectModal.jsx` (value, record,
  download through `GET .../snapshots/{s}/object`). Roll back and "Compare with live" show the same preview
  (`SnapshotParts.jsx`, `POST .../rollback/preview`), and the schedule form previews the next run (`POST .../preview`).
  Adding a schedule sends `CreateOnly`, so it never replaces one. The calls are on `WardenDataClient`. On a Memory-mode
  node the page asks `GET /v1.0/snapshots` first and shows the
  node's `409 NotSupportedInMode` answer, as Backups does. The tab is gated on `Snapshot:Read`, the objects in a snapshot on `SnapshotContent:Read`, and actions the
  caller's permissions do not allow are hidden. Tests: `src/warden/__tests__/snapshots.test.jsx`.
- Analytics: the copied `AnalyticsView` at `/dashboard/analytics/:tab`. A tenant principal gets Protocols, Throughput,
  Latency, Errors, and Hotspots; its catalog is built by `WardenDataClient.analyticsCatalog` from its own containers
  (the node's catalog lists every tenant's containers and node-wide operation counts, so Warden keeps it for system
  administrators). A system administrator gets every view: the per-container ones for the chosen tenant, the
  node-wide ones (Requests, Connections, Uploads, Capacity, Inventory, Keyspace) for the node. A note on the page says
  which is which.
- Capacity: system administrators see the node (`CapacityView`, `/v1.0/admin/stats` and the memory report) and, with a
  tenant chosen, a Tenant tab; everyone else with `Container:Read` sees the tenant view: containers and objects
  counted through the data plane, `-` for bytes and free storage.
- Clients and Node settings: system administrators only, through the forwarded admin routes, each with a note naming
  the node (`GET /` through Warden: name, version, mode) and the data plane URL. Node settings links to Warden's own
  Settings and leaves out the copied Appearance card.

## QA done

Run on 2026-12-09 in `dashboard/warden/`:

- `npm test`: 12 files, 294 tests pass, including the route table against the server's route list, the D18 dialogs
  and admin flag rules (`admin.test.jsx`), the data plane client (`dataPlane.test.js`), and the setup wizard and
  tour (`setup.test.jsx`).
- `npm run lint`: clean. `npm run i18n:check`: 1965 keys (2001 after the Proxy pass), nothing missing, orphaned, drifted, or badly encoded.
- `npm run build`: succeeds (Vite warns that the locales chunk is over 500 kB, as in the PepperX dashboard).
- Live: a Warden built from this branch (management and REST data plane on local ports) in front of a PepperX node in
  Memory mode, no Docker. `qa/warden-live.mjs` signed in as a system administrator and visited 25 pages, the D18
  dialogs (delete refused, tenant nuke, user form, user nuke), and two tour steps at 1280, 768, and 390 px in light
  and dark: no horizontal overflow, raw keys, or unexpected console errors; 186 screenshots in
  `qa-output-live/` (gitignored), reviewed. It ran with `WARDEN_QA_CORS_SHIM=1` because of server bugs 1 and 2;
  without it the run reports them. The review fixed wide tables widening the page, a topbar and pager that did not
  fit a phone, and nuke confirmations that showed the value to type uppercased.
- The setup wizard was run end to end against the live servers: new tenant, user, credential (secret shown once),
  and a container created through the data plane, then opened.

### Proxy pass (2026-12-09)

- `npm test`: 14 files, 318 tests pass, including `proxy.test.jsx` (node state, the replica banner, deadline, drain
  and resume behind a confirmation, cancel without a call, a vanished node, 403, tenant administrators kept out) and
  the proxy client tests in `api.test.js` (every page read, node IDs encoded, `node-rest@...` accepted).
- `npm run lint` clean; `npm run i18n:check` 2001 keys, clean; `npm run build` succeeds.
- Live, no Docker: a PepperX node in Memory mode and a Warden built from this branch (`PepperX.Warden.dll`, SQLite,
  management, data plane, and node on free 127.0.0.1 ports, bootstrap administrator `admin@pepperx` / `password`).
  Checked with curl first: both lists paged, drain by `node-rest@127.0.0.1` and undrain by address, 404 for an
  unknown node, 403 for a tenant administrator. Then `WARDEN_QA_DRAIN=1 node qa/warden-live.mjs` at 1280, 768, and
  390 px in light and dark: 25 pages, the D18 dialogs, the node details and drain dialogs, and a real drain and
  resume through the page, 204 screenshots, no failures, no CORS shim. The review moved Drain and Resume into the
  node cell so they stay visible when the table scrolls on a phone, folded the last check and heartbeat expiry into
  cells, and joined the refresh note to the replica banner.

### Later pages pass (2026-12-09)

- `npm test`: 18 files, 338 tests pass, including Backups (`dataPages.test.jsx`: the node's `NotSupportedInMode`
  answer, the probe, the tenant-only create options), Analytics (`analyticsPage.test.jsx`: views by role, the
  filtered view select, the redirect, the notes), Capacity (`capacityPage.test.jsx`: `-` for bytes, the unknown
  object total, the Node and Tenant tabs, no admin route for a tenant), the node pages (`nodePages.test.jsx`), and
  the data plane client (node and tenant statistics, the tenant catalog built from its own containers).
  `shell.test.jsx` now unmounts before restoring `fetch`: a Home page left mounted had polled a live server on
  127.0.0.1:9000 and ended the next test's session.
- `npm run lint` clean; `npm run i18n:check` 2017 keys, clean; `npm run build` succeeds.
- Server: `WardenRestEndToEnd` gained the analytics narrowing and breach checks; `dotnet build PepperX.sln` 0
  warnings. Every Warden suite (31): 190 pass, 4 skip (shared-state cases that need Redis), 1 fails: WardenAccounting
  ManagementCapture (PostRouting), "server started", because Docker holds 127.0.0.1 ports 8000 and 9000.
- Live, no Docker: a PepperX node in Memory mode and a Warden built from this branch (SQLite, free 127.0.0.1 ports,
  bootstrap administrator), two seeded tenants with containers and objects. `qa/warden-live.mjs` at 1280, 768, and
  390 px in light and dark: 35 pages (Backups, Clients, six Analytics views, Capacity and its Tenant tab, and Node
  settings added), the D18 dialogs, the Proxy dialogs, and a tenant administrator pass (`WARDEN_TENANT_EMAIL`,
  `WARDEN_TENANT_PASSWORD`, `WARDEN_TENANT_ID`: 7 pages, Clients and Node settings absent from the sidebar and
  refused by URL), 306 screenshots, no failures, reviewed. The review fixed the 768 px topbar overlap and a note icon
  squeezed to a dot. `WARDEN_QA_PAGES` and `WARDEN_QA_PAGES_ONLY` limit a run to some pages.
