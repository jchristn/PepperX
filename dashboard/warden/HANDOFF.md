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
| W16.6 Data pages | Live through the data plane: Containers, Container detail (objects), Objects, Uploads, Search, Query. Later: Backups, Clients, Analytics, Capacity, Node settings (see "Missing backend capabilities"). |
| W16.7 Administration pages | Live: Tenants (delete refused explained, nuke), Accounts, Administrators, Users (admin flag rules, nuke), Credentials (one-time secret, rotate), Container registry (adopt, release, RESP index, findings, reconcile), Roles (clone with a name), Permissions, Role permissions, Assignments, Effective permissions, Sessions, Audit (tenant and system scope, delete, prune). Skeleton: Proxy (W14 routes are not registered; the page says so). |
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

Every path lives in `WARDEN_ROUTES` in `src/warden/api/wardenApi.js`: 118 routes. 114 are confirmed against the
server's `/openapi.json` (115 operations; only `GET /swagger` is unused). The four W14 proxy routes stay
`assumed: true` (`ASSUMED_ROUTE_IDS`) and answer 404 "No route matches" today, which the Proxy page shows as "not
available on this server". `src/warden/__tests__/fixtures/management-routes.json` is the server's route list; a test
fails if a confirmed route is missing from it or an assumed one appears in it.

### What changed in the reconciliation

- No path or method of the 96 previously assumed routes was wrong.
- Added: `DELETE /v1.0/tenants/{t}/nuke?confirm=<tenant id>`, `DELETE /v1.0/tenants/{t}/users/{u}/nuke`,
  `PUT /v1.0/tenants/{t}/containers/{c}/resp-index` (`{ index }`), and the system audit routes `GET` and `DELETE
  /v1.0/audit/{id}`, `POST /v1.0/audit/delete`, `POST /v1.0/audit/prune`.
- Shapes fixed: enums are camelCase on records (`hybrid`, `permit`, `tenant`, `active`) and accepted in either case
  in requests; `principalType` on token answers and the permission summary's `type` and `scope` are PascalCase.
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

1. **CORS on answers Warden builds itself (W8).** Data plane responses that Warden answers without forwarding
   (`RestSurface.Answer` in `src/PepperX.Warden.Server/DataPlane/Rest/RestSurface.cs`, used for `GET
   /v1.0/containers`, `POST /v1.0/containers/enumerate`, and every refusal) carry no `Access-Control-Allow-Origin`,
   so a browser on another origin cannot read them: the container list and every data plane error fail in the
   browser. Forwarded answers keep PepperX's CORS headers and work. Not fixed here: the fix adds the header in
   `Answer` (and the refusal paths) from the data plane's CORS setting, more than one line.
2. **Doubled `Access-Control-Allow-Origin` on the management `/openapi.json` (W15).** The answer carries `*` twice
   (Watson's OpenAPI handler and Warden's `CorsPolicy.Apply` both add it); browsers reject a doubled header, so the
   API Explorer cannot load the route list from another origin. Using `Headers.Set` instead of `Headers.Add` in
   `CorsPolicy.Apply` would likely fix it, but `Set` would also override other answers' values, so it is left to
   the server owner.
3. `/v1.0/admin/analytics/*` is not mapped by Warden's data plane (denied, "the operation is not mapped"), so
   Analytics stays "later". `/v1.0/admin/stats`, `/v1.0/admin/settings`, and `/v1.0/backups` are forwarded for a
   system administrator (stats are denied to tenants, "system administrators only"); Capacity, Backups, Clients,
   and Node settings were not wired in this pass and stay "later". Backups could not be exercised: the local node
   runs in Memory mode (409 `NotSupportedInMode`).
4. The W14 proxy routes are not registered.
5. A data plane object write answers PepperX's `ContainerId` (`ctr_...`), the backend container ID, to the tenant.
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
- Fixed: the tenant switcher listed only the first 100 tenants. It now pages through all of them (`listAll` in
  `src/warden/api/enumeration.js`, advancing by the records received, up to 50000).

## QA done

Run on 2026-12-09 in `dashboard/warden/`:

- `npm test`: 12 files, 294 tests pass, including the route table against the server's route list, the D18 dialogs
  and admin flag rules (`admin.test.jsx`), the data plane client (`dataPlane.test.js`), and the setup wizard and
  tour (`setup.test.jsx`).
- `npm run lint`: clean. `npm run i18n:check`: 1965 keys, nothing missing, orphaned, drifted, or badly encoded.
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
