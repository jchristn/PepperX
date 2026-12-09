# Warden dashboard handoff (W16.13 draft)

Status as of 2026-12-09, on `feature/warden`. This is a draft: W15 (the management API) is not built, so the
administration pages run against an assumed contract, listed in full below, to be reconciled when W15 lands.

## What is built

| Item | State |
|---|---|
| W16.1 App from a copy of `dashboard/` | Done. Source commit and deliberate differences in `PARITY.md`. |
| W16.2 Route inventory | Done before coding: `ROUTES.md`. |
| W16.3 Auth | Done against the W4 token API: email and password (optional tenant) or access key and secret; session restore through `whoami`; refresh before expiry; logout revokes the token; a 401 anywhere ends the session. |
| W16.4 Shell | Done: grouped sidebar (Start, Data, Provision, Govern, Observe, System) filtered by role; topbar with server and health, tenant (switcher for administrators), principal, role badge, language, theme, repository link, sign out. |
| W16.5 Required pages | Home, Request history, API Explorer, and Server work against today's routes (W1, W4, W6). Settings is built against the assumed W15.2 contract. |
| W16.7 Administration pages | Skeletons on the assumed W15 contract: Tenants, Accounts, Administrators, Users, Credentials (one-time secret dialog, rotate), Container registry (adopt, release, findings), Roles (clone, built-ins read-only), Permissions, Role permissions, Assignments (three tabs), Effective permissions (self works today), Sessions (revoke), Audit (system or tenant scope, prune), Proxy (nodes, instances, drain). |
| W16.8 Table rules | In `ResourcePage`: server paging with the pager above, search, Name and Created sort through `ordering`, column selector (saved per table), row menu (View, Edit, View JSON, Duplicate, Delete), row click opens Edit or View, typed confirmation for tenant deletion. |
| W16.9 i18n | Done: six locales, `warden.*` keys in `src/i18n/warden/`; missing, orphan, drift, and encoding checks (`npm run i18n:check`, also a test); hard-coded JSX string lint rule; pseudo-locales `en-XA` (long) and `ar-XB` (right to left) in development. |
| W16.12 Docker | Done: `docker/warden/dashboard/` (node build, nginx, `/health`, curl health check, `config.json` written at start). Not yet wired into a compose file (W17.1). |
| W16.6, W16.10, W16.11 | Not started. The data plane pages are routed to a "coming soon" state until W8. |

## Route inventory

`ROUTES.md`, one row per page with group, user job, roles, backend routes, table and modal behavior, and status.

## Reference dashboards used and why

- The PepperX dashboard (`dashboard/`) is the base, per Q5: the same toolchain, tokens, components (tables, pager,
  modals, charts, body viewer, JSON viewer), and locales, so the two consoles look and behave alike.
- The requirement documents in `~/Code/Agents/requirements/` (dashboard style and usability, frontend architecture)
  set the shell, table, modal, and i18n rules.
- No other dashboard was copied from in this pass.

## Assumed W15 contract

Every path lives in one place, `WARDEN_ROUTES` in `src/warden/api/wardenApi.js`: 15 existing routes (W1, W4, W6) and
96 assumed W15 routes, each marked `assumed: true`. `ASSUMED_ROUTE_IDS` lists them. The paths follow
`OperationScopeMap.cs`; when W15 lands, compare that table with the server's `/openapi.json` and fix any difference
there and nowhere else.

### Routes

Collections follow one pattern: `GET` list with query parameters, `POST .../enumerate` with the same fields in the
body, `PUT` on the collection to create, and `GET`, `PUT`, `DELETE` on an item.

| Scope | Collections (pattern above) | Extra routes |
|---|---|---|
| System | `/v1.0/accounts`, `/v1.0/admins`, `/v1.0/tenants` | `GET /v1.0/audit` and `POST /v1.0/audit/enumerate` (every tenant); `GET /v1.0/proxy/nodes`; `GET /v1.0/proxy/instances`; `POST /v1.0/proxy/nodes/{nodeId}/drain` and `/undrain`; `GET` and `PUT /v1.0/settings`; `POST /v1.0/restart`; `GET /v1.0/containers/findings` |
| Tenant, under `/v1.0/tenants/{tenantGuid}` | `users`, `credentials`, `roles`, `permissions`, `rolepermissionmaps`, `userroleassignments`, `userrolemaps`, `credentialscopeassignments` | `sessions` (list, enumerate, `DELETE` one); `users/{u}/sessions` (`DELETE` all); `users/{u}/permissions` and `credentials/{c}/permissions` (`GET`); `credentials/{c}/rotate` (`POST`); `roles/builtin` (`GET`); `roles/{r}/clone` (`POST`); `audit` (list, enumerate, read, delete one, `POST audit/delete`, `POST audit/prune`); `containers` (list, enumerate, read, `POST containers/adopt`, `POST containers/{c}/release`) |

### Query and answer shapes

- List query parameters: `maxResults`, `skip`, `continuationToken`, `ordering` (`CreatedDescending`,
  `CreatedAscending`, `NameAscending`, `NameDescending`), `search`, `createdAfterUtc`, `createdBeforeUtc` (the
  fields of `PepperX.Warden.Core.Requests.EnumerationQuery`, camelCase).
- Lists answer `EnumerationResult<T>` in camelCase: `objects`, `totalRecords`, `recordsRemaining`, `endOfResults`,
  `continuationToken`, `maxResults`, `skip`, `totalMs`.
- Records are the W2 models in camelCase. Fields the pages read beyond the models: `Credential.secretKeyLast4`;
  `Permission.resourceTypes` and `operationTypes` as arrays (W2.4 child rows flattened onto the record);
  `Role.isBuiltIn`; `isProtected` on any record that may not be changed; `UserRoleAssignment.roleName`.
- Credential create and rotate answer `{ credential, secretKey }` (`CredentialSecret`), the only time the secret is
  sent (D10).
- Effective permissions (`.../permissions`) answer the `whoami` summary: `fullAccess`, `roles`, `permissions[]` with
  `name`, `type`, `resourceTypes`, `operationTypes`, `scope`, `resourceId`, `role`.
- Settings `GET` answers the redacted settings with secrets as `[redacted]` and `overriddenFields` (dotted paths set
  by environment variables). `PUT` takes only the changed fields, nested, and answers `SettingsUpdateResult`:
  `{ settings, appliedLive[], restartRequired[], errors[{ field, message }] }`; a 400 carries the same `errors` in
  `ErrorResponse.details`.
- Audit prune takes `{ olderThanUtc }`; audit delete-many and request-history delete-many answer `{ deletedCount }`.
- Container adopt takes `{ backendName, name }`. A frontend container carries `state` (`Provisioning`, `Active`,
  `Deleting`, `Orphaned`), `backendName`, and `respIndex`. A finding carries `kind`, `backendName`, `tenantId`,
  `detail`, `createdUtc`.
- Proxy nodes answer `ProxyNode[]` (`id`, `hostname`, `port`, `healthy`, `draining`, `lastCheckUtc`) or an
  `EnumerationResult` of them; instances answer `WardenInstance[]` (`id`, `hostname`, `version`, `draining`,
  `lastHeartbeatUtc`).
- A route the server does not have answers 404 with `NotFound` and "No route matches" (as today), or 405. The
  dashboard shows "not available on this server" for those, and a normal error for every other failure.

## Missing backend capabilities

1. W15, the whole management API above. Every administration page shows the "not available" state until then.
2. CORS preflight on the management port. Today the server sends `Access-Control-Allow-Origin: *` but has no
   `OPTIONS` handler, and the dashboard's requests carry `Authorization`, `Content-Type: application/json`,
   `x-email`, `x-password`, `x-tenant-guid`, `x-access-key`, `x-secret-key`, `x-correlation-id`, and
   `Accept-Language`, so a browser on another origin sends a preflight first. W15.1 needs to answer it.
3. A first administrator. Nothing is seeded yet (W3 and W5.2 now own seeding), so there is no account to sign in
   with on a fresh server; the login page's development sign-ins stay empty until then.
4. The data plane (W8) for the W16.6 pages, and W14 for node settings and the proxy routes.
5. `whoami.tenantName` is used for the tenant chip when present; the tenant ID is shown otherwise.

## Open items

- The CLAUDE.md rule from Q5 (mirror every `dashboard/` change into `dashboard/warden/` or log it in `PARITY.md`)
  is not added; that needs the owner.
- The 47 orphan keys removed from the copied catalogs are orphans in `dashboard/src/i18n/` as well.
- Compose wiring (W17.1) for the dashboard image.
- W16.11 asks for 768 and 390 px as well; the smoke test covers 1280 px only.

## QA done

Run on 2026-12-09 in `dashboard/warden/`:

- `npm test`: 9 files, 279 tests pass. That covers the copied PepperX suites plus 40 Warden tests: transport,
  route table, enumeration, access, session timing, sign-in, role gating, the missing-route state, and the
  i18n checks and pseudo-locales.
- `npm run lint`: clean, with the hard-coded string rule on.
- `npm run i18n:check`: 1853 keys; no missing, orphan, drifted, or badly encoded entries.
- `npm run build`: succeeds. Vite warns that the locales chunk is over 500 kB, because all six catalogs are
  bundled together, as in the PepperX dashboard.
- `qa/warden-smoke.mjs` against `vite preview` with a mocked API: 15 pages at 1280 px in the light and dark
  themes, with no console errors, raw keys, or horizontal overflow. The screenshots were reviewed. That review
  fixed a crowded topbar and card content that sat flush with the card edge.
- Docker: the image builds. `/health` answers 200 and the in-container curl health check passes.
  `config.json` reflects the environment, and `/dashboard/users` falls back to `index.html`.
- Not done: 768 and 390 px (W16.11), and runs against a live Warden server.
