# Warden dashboard route inventory

Written before the first line of Warden view code (W16.2), as `DASHBOARD_STYLE_AND_USABILITY.md` asks, and kept
current as routes land. The sidebar is built from the same list, so a route that is missing here is missing from the
product.

Two servers sit behind every page. The **management API** (port 9000 in compose) owns identity, access control,
audit, request history, settings, and proxy status. The **data plane** (the PepperX REST surface on port 8000, behind
Warden) owns containers, objects, search, and the rest of what the PepperX dashboard already does. A route's
"Backend resources" column names the server, and routes marked W15 depend on management routes that do not exist yet:
their paths come from the provisional table in `src/PepperX.Warden.Core/Security/OperationScopeMap.cs` and live in one
module, `src/warden/api/wardenApi.js`, so they can be reconciled in one place when W15 lands.

Roles use the plan's four badges. **Global admin** is a Warden administrator or a user with `IsAdmin`. **Tenant
admin** is a user with `IsTenantAdmin`, confined to their tenant. **Operator** is anyone whose effective permissions
include a write on a PepperX resource type (built-in `Editor`, `ContainerAdmin`, `SecurityAdmin`, and custom roles that
grant writes). **Viewer** is everything else that can sign in. The UI hides what a role cannot use; the server still
decides.

## Status key

| Status | Meaning |
|---|---|
| Built | Works against routes that exist today (W4 token routes, W6 request history, health). |
| Skeleton | Page, table, forms, and states are built against the typed client; the backing W15 routes are assumed. The page shows a "not available on this server" state while the route answers 404. |
| Later | Not built in this pass. The plan item that delivers it is named. The sidebar entry is present and opens a page that says which backend item it is waiting for. |

## Start

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/` | Sign in with email and password (tenant optional), or with an access key and secret | Everyone | Management `POST /v1.0/token`, `GET /v1.0/whoami` | None | Language selector, password reveal, method switch (password or access key), server URL fields | Wrong credentials, rate limited (429 with `Retry-After`), server unreachable, secrets refused without TLS | Built |
| `/dashboard/home` | See what Warden is doing right now and where to go next | All | `GET /v1.0/api/health`, `/v1.0/api/ready`, request history summary, recent failed requests; tenant, user, and credential counts (W15) | Range control (hour, day, week, month) on the activity chart | KPI cards link to their pages; bucket click opens Request History for that window; quick actions (add tenant, add user, add credential, open API Explorer); external services card | Health unreachable; request history disabled; counts unavailable until W15 (cards show a dash and a note) | Built (counts Skeleton) |
| Setup wizard (modal) | First tenant, first user, first credential, first container | Global admin | W15 tenant, user, credential routes; data plane container create | None | Stepper with skip and replay | Fresh install detection | Later (W16.10) |

## Data

All Data pages reach PepperX through the Warden data plane with the session token, confined to the active tenant.

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/containers` | Create, inspect, and delete the tenant's containers | Tenant admin, operator, viewer (read) | Data plane `/v1.0/containers` | Prefix, tags, created range, ordering, server paging | Create, detail, cache, RESP index, TTL, delete with typed confirmation | No containers yet; data plane unreachable | Later (W16.6, needs W8) |
| `/dashboard/containers/:container` | Browse and edit objects in one container | Operator, viewer (read) | Data plane objects and values | Prefix, value type, created range | Upload, value viewer and editor, console, delete | Empty container | Later (W16.6) |
| `/dashboard/objects` | Same object manager with a container picker | Operator, viewer | Data plane | As above | As above | No container selected | Later (W16.6) |
| `/dashboard/uploads` | Find and abort stuck multipart uploads | Operator | Data plane multipart routes | Container picker | Abort with confirmation | None in progress | Later (W16.6) |
| `/dashboard/search` | Search metadata across the tenant's containers | Operator, viewer | Data plane `/v1.0/objects/enumerate` | Containers, prefix, tags, labels | View object | No matches | Later (W16.6) |
| `/dashboard/query` | Run `FT.SEARCH` and `FT.AGGREGATE` | Operator, viewer | Data plane index routes | Container, index | Create and drop index, run query | Query Engine unavailable | Later (W16.6) |
| `/dashboard/backups` | Back up and restore containers | Tenant admin | Data plane `/v1.0/backups` (Admin on Backup) | Container filter | Create, restore, delete | Memory mode explanation | Later (W16.6) |
| `/dashboard/clients` | Copy client snippets with credentials filled in | Global admin | Data plane connection info | None | Copy | None | Later (W16.6) |

## Provision

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/tenants` | Create, rename, deactivate, and delete tenants; switch into one | Global admin | W15 `/v1.0/tenants`, `/v1.0/tenants/enumerate`, `/v1.0/tenants/{tenantGuid}` | Search by name, created range, ordering, server paging | `+ Add`, View, Edit, View JSON, Duplicate, Delete (typed name), Switch to tenant | No tenants; W15 missing | Skeleton |
| `/dashboard/accounts` | Group tenants under accounts | Global admin | W15 `/v1.0/accounts` | Search, ordering, paging | `+ Add`, View, Edit, View JSON, Delete | No accounts; W15 missing | Skeleton |
| `/dashboard/administrators` | Manage system administrators | Global admin | W15 `/v1.0/admins` | Search, ordering, paging | `+ Add` (password set once), View, Edit, View JSON, Delete | Protected administrator cannot be deleted | Skeleton |
| `/dashboard/users` | Manage the tenant's users | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/users` | Search, ordering, paging | `+ Add`, View, Edit, View JSON, Duplicate, Delete, Revoke sessions, Effective permissions | No users; W15 missing | Skeleton |
| `/dashboard/credentials` | Issue, rotate, disable, and delete access keys | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/credentials`, `.../{c}/rotate` | Search, ordering, paging | `+ Add` then one-time secret dialog, Rotate (secret shown once), View, Edit, View JSON, Delete, Effective permissions | Secret never shown again after the dialog closes | Skeleton |
| `/dashboard/registry` | See which PepperX container backs each tenant container; adopt pre-Warden containers; release; review findings | Global admin (adopt, release, findings); tenant admin (read) | W15 `/v1.0/tenants/{t}/containers`, `/containers/adopt`, `/containers/{id}/release`, `/v1.0/containers/findings` | Search, paging; findings as a second table | Adopt (backend name, frontend name), Release with confirmation, View JSON | No findings; W7 and W15 missing | Skeleton |

## Govern

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/roles` | Review built-in roles and manage custom ones | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/roles`, `/roles/builtin`, `/roles/{r}/clone` | Search, paging; built-in badge | `+ Add`, Clone, View, Edit (custom only), View JSON, Delete (custom only) | Built-in roles cannot be edited | Skeleton |
| `/dashboard/permissions` | Define permit and deny grants | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/permissions` | Search, paging | `+ Add`, View, Edit, View JSON, Duplicate, Delete | None defined | Skeleton |
| `/dashboard/role-permissions` | Attach permissions to roles | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/rolepermissionmaps` | Paging | `+ Add`, View, View JSON, Delete | None | Skeleton |
| `/dashboard/assignments` | Give users and credentials roles at tenant or resource scope | Tenant admin, global admin | W15 `/userroleassignments`, `/userrolemaps`, `/credentialscopeassignments` under `/v1.0/tenants/{t}` | One tab per assignment type; paging | `+ Add` (principal, role, scope, resource, inherits), View, Edit, View JSON, Delete | None | Skeleton |
| `/dashboard/effective-permissions` | Answer "what can this principal do?" | Tenant admin, global admin; any principal for itself | `GET /v1.0/whoami` (self, built); W15 `/users/{u}/permissions`, `/credentials/{c}/permissions` | Principal picker | Copy as JSON | Principal has no grants (D17: denied) | Built (self) and Skeleton (others) |
| `/dashboard/sessions` | See and revoke active sessions | Tenant admin, global admin | W15 `/v1.0/tenants/{t}/sessions`, `DELETE .../{s}`, `DELETE /users/{u}/sessions` | Paging | View, View JSON, Revoke with confirmation | None active | Skeleton |
| `/dashboard/audit` | Investigate denials, sign-ins, and changes | Tenant admin, global admin (all tenants), auditor | W15 `/v1.0/audit` (system), `/v1.0/tenants/{t}/audit`, `/audit/delete`, `/audit/prune` | Event type, principal, outcome, created range, paging | View, View JSON, Delete, Prune with confirmation | No records in range | Skeleton |

## Observe

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/requests` | Find traffic, understand failures, inspect exchanges | Tenant admin, global admin, operator | `GET /v1.0/api/request-history`, `/summary`, `/{id}`, `DELETE` single and bulk (W6, exists) | Method, status code, path contains, protocol, user, tenant (global admin), from and to; server paging | View (inspector with bodies), View JSON, Delete, Delete matching with confirmation | Request history disabled; nothing retained; no matches; 403 for viewers | Built |
| `/dashboard/analytics/:tab` | Chart PepperX traffic for the tenant's containers, or the cluster | Operator, global admin (cluster tabs) | Data plane `/v1.0/admin/analytics/*` | The PepperX toolbar | As PepperX | As PepperX | Later (W16.6) |
| `/dashboard/capacity` | Storage and memory use | Global admin | Data plane `/v1.0/admin/*` | None | None | Memory mode | Later (W16.6) |
| `/dashboard/explorer` | Run any management or data plane route with the session token | Developer, operator, admin | `GET /openapi.json` on the management port (exists); data plane OpenAPI (W8) | Tag groups, search | Execute, copy curl, destructive confirmation | OpenAPI missing; request failed | Built (management); data plane Later |

## System

| Route | User job | Primary roles | Backend resources | Table and filter needs | Actions and modals | Empty and error states | Status |
|---|---|---|---|---|---|---|---|
| `/dashboard/proxy` | See PepperX nodes and Warden replicas; drain and undrain nodes | Global admin | W15 `/v1.0/proxy/nodes`, `/proxy/instances`, `/proxy/nodes/{n}/drain`, `/undrain` | None (bounded lists) | Drain and undrain with confirmation, View JSON | W14 and W15 missing | Skeleton |
| `/dashboard/settings` | Edit `warden.json` through a form; restart | Global admin (edit), others read | W15 `GET` and `PUT /v1.0/settings`, `POST /v1.0/restart` | None | Save, restart with confirmation, restart-required banner | Secrets masked as `[redacted]` and sent only when changed | Skeleton |
| `/dashboard/node-settings` | Edit PepperX node settings | Global admin | Data plane `/v1.0/admin/settings` (Q9) | None | As PepperX | As PepperX | Later (W16.6) |
| `/dashboard/server` | Confirm which server, version, session, and identity are in use | All | `GET /v1.0/api/health`, `/v1.0/api/ready`, `GET /v1.0/token/details`, `GET /v1.0/whoami` | None | Copy server URLs and IDs | Unreachable | Built |

## Shell

The topbar shows the management server, the active tenant (with a switcher for global admins), the principal, the role
badge, live health from `/v1.0/api/health` every 15 seconds, the repository link, the language selector, the theme
toggle, and logout. The sidebar groups follow the plan (Start, Data, Provision, Govern, Observe, System) and hide items
the role cannot use: a viewer never sees Provision or Settings, and only global admins see Tenants, Accounts,
Administrators, Proxy, and node routes.
