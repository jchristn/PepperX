# PepperX.Warden management API

Warden's control plane: tenants, accounts, administrators, users, credentials, sessions, roles and permissions,
audit, request history, the container registry, controller status and drain, and settings. It listens on its own port
(9000 by default, `management.port` in `warden.json`), apart from the data-plane ports that carry PepperX's own APIs
(decision D7 in [`archive/WARDEN_PLAN.md`](../archive/WARDEN_PLAN.md)). What Warden is and how a request flows through it is in
[`WARDEN.md`](WARDEN.md). How PepperX's REST API behaves through Warden's data port is in
[REST_API.md, Through Warden](REST_API.md#through-warden).

A running Warden serves its own description of this API, generated from the same route definitions it serves:

- OpenAPI document: `http://127.0.0.1:9000/openapi.json`
- Swagger UI: `http://127.0.0.1:9000/swagger`

If this file and `/openapi.json` disagree, the OpenAPI document wins for the list of routes and their shapes. The
places where this file knows more than the OpenAPI document (filters it leaves out, the ordering values it does not
list) are called out where they apply. Every example below was captured from a real Warden in front of a real
PepperX controller; IDs and timestamps are from that run, and tokens and secrets are shortened.

---

## Contents

- [Conventions](#conventions)
- [Who may call what](#who-may-call-what)
- [Paging: EnumerationQuery and EnumerationResult](#paging-enumerationquery-and-enumerationresult)
- [Errors](#errors)
- [Health and OpenAPI](#health-and-openapi)
- [Tokens](#tokens)
- [Accounts](#accounts)
- [Administrators](#administrators)
- [Tenants](#tenants)
- [Users](#users)
  - [SMB passwords](#smb-passwords)
- [Credentials](#credentials)
  - [Client certificates](#client-certificates)
- [File protocols](#file-protocols)
  - [Kerberos realms](#kerberos-realms)
- [Sessions](#sessions)
- [Roles](#roles)
- [Permissions](#permissions)
- [Role permission maps](#role-permission-maps)
- [User role assignments](#user-role-assignments)
- [User role maps](#user-role-maps)
- [Credential scope assignments](#credential-scope-assignments)
- [Audit](#audit)
- [Request history](#request-history)
- [Containers](#containers)
- [Protection policies](#protection-policies)
- [Settings and restart](#settings-and-restart)
- [Proxy](#proxy)
- [See also](#see-also)

---

## Conventions

### Base URL

Every example uses `http://127.0.0.1:9000`, the default management listener. The token routes and `whoami` also
answer on the REST data port (`http://127.0.0.1:8000` by default); nothing else in this file does.

### Authentication

Every route except health, readiness, `/openapi.json`, `/swagger`, and `POST /v1.0/token` needs exactly one of
these:

| Scheme | Headers |
|---|---|
| Session token | `Authorization: Bearer <token>`, or `x-token: <token>`. Sending both with different tokens is a `400`. |
| Administrator API key | `x-api-key: <key>`, a key from `auth.adminApiKeys`. Management port only; on the REST data port it is a `400`. |
| Access key and secret | `x-access-key` and `x-secret-key`, for a credential in `DirectHeader` or `Hybrid` mode. |
| Signed request | `x-access-key`, `x-signature`, `x-date`, `x-nonce`, `x-tenant-guid`, `x-content-sha256`, for a credential in `SignedRequest` or `Hybrid` mode. The canonical string is in [WARDEN.md](WARDEN.md#signed-requests). |

Sending two schemes at once is refused before anything else happens:

```json
{ "error": "BadRequest", "message": "More than one authentication scheme was presented.", "requestId": "ee74a5c1-0311-416e-a3ee-6d088059f12b" }
```

A wrong password, an unknown or revoked token, an unknown API key, and a disabled principal all answer the same
`401` with `"message": "Authentication failed."`. The real reason is in the audit record. `x-password` and
`x-secret-key` are refused on a listener without TLS unless `security.allowSecretsWithoutTls` is true.

Most people use the API like this: sign in once with `POST /v1.0/token`, keep the token, and call
`POST /v1.0/token/refresh` before it expires. An administrator's token lives at most 15 minutes; a user's or a
credential's lives `auth.accessTokenLifetimeSeconds` (one hour by default).

### JSON

Property names are camelCase in both directions. Enum values are read case-insensitively, so `"Permit"`,
`"permit"`, and `"PERMIT"` are the same. Every enum value in a response is camelCase: on records
(`"permissionType": "permit"`, `"resourceScope": "tenant"`, `"authMode": "hybrid"`), in the effective-permission
summaries (`whoami`, `token/details`, `.../permissions`: `"type": "permit"`, `"scope": "tenant"`), and in
`principalType` and `scheme`. A permission is named `resourceType:operationType` (`"requiredPermission":
"tenant:admin"`) in denials and audit records alike. Compare enum values without regard to case.
Properties whose value is null are left out of responses.

Timestamps are ISO 8601 in UTC. IDs are K-sortable strings with a type prefix: `acc_`, `adm_`, `ten_`, `usr_`,
`crd_`, `ses_`, `rol_`, `prm_`, `rpm_`, `ura_`, `urm_`, `csa_`, `aud_`, `req_`, and `wct_` for containers.

### Create and update

Records are created with `PUT` on the collection and updated with `PUT` on the record, following the PepperX
convention. An update is partial: a property you leave out keeps its value. A create answers `201` with the
record; an update answers `200` with the record; a delete answers `204` with no body.

### Tenant routes

Routes under `/v1.0/tenants/{tenantGuid}/...` act in that tenant. A user or credential may only name its own
tenant; naming any other tenant, real or not, answers `404 NotFound` (and writes a `TenantConflict` audit record),
so a caller cannot probe for other tenants' IDs. System administrators may name any tenant; an unknown one is a
`404`. Administrators do not need `x-tenant-guid` on the management port: the route names the tenant.

---

## Who may call what

Every route has a row in Warden's operation scope map, and the row decides who may call it. A route with no row
cannot be registered: Warden refuses to start. There are five kinds of row.

**Anonymous.** Health, readiness, `/openapi.json`, `/swagger`, and `POST /v1.0/token`.

**Any authenticated caller.** The caller's own token routes and `GET /v1.0/whoami`.

**System administrators only.** Accounts, administrators, the tenant list, tenant create, delete, and nuke, the
system audit routes (`/v1.0/audit...`), container adoption, release, and findings, the proxy routes, settings,
and restart. Tenant
RBAC can never grant these, whatever a role says.

**Admin-class tenant routes.** Users, credentials, sessions, roles, permissions, the maps and assignments, tenant
audit, tenant update, and request history. Each needs a permission named in the section below, such as
`User:Admin` to create a user or `Audit:Read` to list audit records. These routes never use the unassigned-principal
fallback (decision D17).

**Container routes.** `GET .../containers` lists only the containers the caller may read; reading one needs
`Container:Read` on it, and setting its RESP index needs `Container:Update` on it.

Bypasses come before RBAC. Three kinds of caller skip the permission check:

| Caller | Bypass | Covers |
|---|---|---|
| An administrator (`adm_...`), signed in or with an API key | `Administrator` | Everything |
| A user with `isAdmin: true` | `IsAdmin` | Everything, in any tenant: a system administrator |
| A user with `isTenantAdmin: true` | `IsTenantAdmin` | Everything in its own tenant, except the system-administrators-only routes |

A credential never inherits its owner's bypass. Every bypass is audited (`authorizationBypass`), and so is every
denial (`authorizationDenied`).

A denial by RBAC looks like this. It names the permission that was missing, never the permissions the caller has:

```json
{
  "error": "AuthorizationDenied",
  "message": "The request is not permitted.",
  "requestId": "3b2d5cee-8cc3-4f70-b151-331d7ddf5912",
  "details": {
    "reason": "no permission grants User:Read",
    "requiredPermission": "user:read",
    "requestType": "UserList",
    "result": "deniedImplicit",
    "tenantGuid": "ten_mxgodfhy_CXurpQqrgZ9"
  }
}
```

A tenant administrator calling a system route gets the same shape with `"reason": "system administrators only"`.

### The admin flags

`isAdmin` and `isTenantAdmin` are properties of a user (decision D18). They are guarded more tightly than the rest of
the user record, and the rules apply on create, update, delete, nuke, and session revocation:

- Only a system administrator may set or clear `isAdmin`.
- Only a system administrator, or a tenant administrator of the same tenant, may set or clear `isTenantAdmin`.
- Only a system administrator may change, delete, nuke, or revoke the sessions of a user that has `isAdmin`, or
  create, change, rotate, or delete that user's credentials.
- Nobody may delete or nuke themselves.
- A tenant administrator may enable or disable nothing above its tenant: changing a tenant's `active` flag or its
  `accountId` is for system administrators.

A refusal under these rules is a `403` with error `Forbidden` and a sentence that says which rule applied:

```bash
# A tenant administrator tries to create a system administrator
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/users \
  -H "Authorization: Bearer $TENANT_ADMIN_TOKEN" -H "Content-Type: application/json" \
  -d '{"firstName":"Eve","email":"eve@acme.example","password":"correct-horse-3","isAdmin":true}'
```

```json
{ "error": "Forbidden", "message": "Only a system administrator may set or clear IsAdmin.", "requestId": "1757e8cf-9089-40d9-926a-ffaf1f7f47e9" }
```

The same body with `"isTenantAdmin": true` instead succeeds: tenant administrators can make more tenant
administrators in their own tenant.

---

## Paging: EnumerationQuery and EnumerationResult

Every collection has two list routes that return the same page: `GET` on the collection with query parameters,
and `POST .../enumerate` with an `EnumerationQuery` body. They answer an `EnumerationResult<T>`.

`EnumerationQuery`:

| Property | Query parameter | Notes |
|---|---|---|
| `maxResults` | `maxResults` | Page size. Default 100. Values outside 1 to 1000 are clamped, not refused. |
| `skip` | `skip` | Records to skip. Ignored when `continuationToken` is set. |
| `continuationToken` | `continuationToken` | The `continuationToken` of the previous page. An unknown token is a `400`. |
| `ordering` | `ordering` | `CreatedDescending` (default), `CreatedAscending`, `NameAscending`, `NameDescending`. The OpenAPI document lists only the first two. The name orderings sort accounts, tenants, roles, permissions, credentials, and containers by name, and users and administrators by email; on sessions, the maps and assignments, audit, and request history they are a `400` ("This resource cannot be ordered by name."). |
| `createdAfterUtc`, `createdBeforeUtc` | same names | Exclusive bounds on `createdUtc`. Not listed in the OpenAPI document for the `GET` routes. |
| `search` | `search` | Case-insensitive substring of the record's name (and access key, for credentials), of first name, last name, or email for users and administrators, of source IP or user agent for sessions, of path, request type, denial reason, or status description for audit records, and of path or URL for request history. Ignored on the maps and assignments. |

`EnumerationResult<T>`:

```json
{
  "success": true,
  "maxResults": 1,
  "skip": 0,
  "continuationToken": "ten_mxgodfhy_CXurpQqrgZ9",
  "endOfResults": false,
  "totalRecords": 2,
  "recordsRemaining": 1,
  "totalMs": 0.3643,
  "objects": [ { "id": "ten_mxgodfhy_CXurpQqrgZ9", "name": "acme", "region": "us-west-1", "...": "..." } ]
}
```

`totalRecords` counts everything that matches the filter; `recordsRemaining` counts what is after this page. Keep
calling with the returned `continuationToken` until `endOfResults` is true. The token is the ID of the last record on
the page, and paging by token is keyset paging, so records inserted while you page do not shift what you see the way
`skip` does.

```bash
curl -X POST http://127.0.0.1:9000/v1.0/tenants/enumerate \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"maxResults":1,"ordering":"CreatedDescending"}'

curl "http://127.0.0.1:9000/v1.0/tenants?maxResults=1&continuationToken=ten_mxgodfhy_CXurpQqrgZ9" \
  -H "Authorization: Bearer $TOKEN"
```

A few lists take extra filters, listed in their sections: credentials by `userId`, role permission maps by `roleId`
and `permissionId`, user role assignments and user role maps by `userId`, credential scope assignments by
`credentialId`. These are query parameters on the `GET` route only, and the OpenAPI document does not list them.

---

## Errors

Every error Warden raises on the management port has this body:

```json
{ "error": "Conflict", "message": "The email address is already used in this tenant.", "requestId": "daea9b48-f39e-4fb9-b4f4-30ad747b755a" }
```

`requestId` matches the request history entry and the audit record, when there is one. `traceId` appears when
tracing is on. `details` appears on some errors and is described with them.

| `error` | HTTP | Meaning |
|---|---|---|
| `BadRequest` | 400 | Malformed JSON, a value out of range, a missing required field, two authentication schemes, an unknown `ordering`, a bad continuation token |
| `ConfirmationRequired` | 400 | A tenant nuke without the matching `confirm` value |
| `InvalidSettings` | 400 | A settings update that failed validation; `details` lists `{ field, message }` pairs |
| `InvalidName`, `ReservedName`, `IndexOutOfRange` | 400 | Container adoption and RESP index errors |
| `NotAuthorized` | 401 | No credentials, or authentication failed, on the management API and every JSON data-plane surface (REST, WebSocket); Warden never answers `AuthenticationFailed` |
| `AuthorizationDenied` | 403 | The operation scope map or RBAC refused the request; `details` says what was needed |
| `Forbidden` | 403 | One of the identity rules above refused the change, or a tenant caller named another tenant in request history |
| `NotFound` | 404 | No such record, no such route, or a tenant the caller may not name. On the REST data port, also a method and path PepperX does not serve (audited, never forwarded); a PepperX route Warden refuses is `AuthorizationDenied` |
| `BackendContainerNotFound` | 404 | Adoption named a PepperX container that does not exist |
| `Conflict` | 409 | A duplicate name or email (tenant names are compared ignoring case) |
| `Protected` | 409 | The record is protected (the bootstrap account, tenant, and administrator) |
| `BuiltIn` | 409 | A built-in role or permission cannot be changed |
| `TenantHasContainers` | 409 | Tenant delete while the tenant still has containers; `details.containerCount` |
| `IndexInUse` | 409 | Another container in the tenant holds that RESP index |
| `TooManyRequests` | 429 | Too many failed sign-ins; see `Retry-After` |
| `Cancelled` | 499 | The client went away before the answer was ready |
| `TenantNukeIncomplete` | 503 | A tenant nuke could not delete every backend container or the tenant's scripts; `details` is the nuke result |
| `TenantScriptsRemain` | 503 | A tenant delete could not remove the tenant's scripts and function libraries from every controller |
| `BackendUnavailable`, `Unavailable` | 503 | The container services, the audit service, or restart are not available in this process |
| `DataPlaneUnavailable` | 503 | A controller drain or undrain on a replica with no data plane running |

---

## Health and OpenAPI

| Route | Answers |
|---|---|
| `GET /v1.0/api/health` | `200` while the process runs and its database answers, `503` otherwise |
| `GET /v1.0/api/ready` | `200` when every readiness check passes and the replica is not draining, `503` otherwise |
| `GET /openapi.json` | The OpenAPI 3 document for this port |
| `GET /swagger` | Swagger UI |

All four are anonymous. Health and readiness also answer on the REST data port.

```bash
curl http://127.0.0.1:9000/v1.0/api/health
```

```json
{ "status": "Healthy", "product": "PepperX.Warden", "version": "0.6.0", "startTimeUtc": "2026-12-09T22:02:09.500399Z", "uptimeMs": 234228.545 }
```

Readiness has five checks (`nodes`, `database`, `sharedstate`, `proxy`, `dataplane`; what each means is in
[WARDEN.md](WARDEN.md#health-and-readiness)). With the controller stopped it answers `503`:

```json
{
  "ready": false,
  "draining": false,
  "timestampUtc": "2026-12-10T18:02:12.955876Z",
  "checks": [
    { "name": "nodes", "ready": false, "detail": "0 of 1 nodes healthy", "degraded": false, "durationMs": 0.5758 },
    { "name": "database", "ready": true, "detail": "Sqlite, schema version 1", "degraded": false, "durationMs": 0.1431 },
    { "name": "sharedstate", "ready": true, "detail": "degraded: per-replica fallback (The node closed the connection.)", "degraded": true, "durationMs": 0.2605 },
    { "name": "proxy", "ready": true, "detail": "0 of 1 node(s) in rotation; unhealthy: 127.0.0.1", "degraded": true, "durationMs": 0.1828 },
    { "name": "dataplane", "ready": false, "detail": "listening, no healthy node yet (0 of 1)", "degraded": false, "durationMs": 0.0586 }
  ]
}
```

Neither probe is written to request history unless `requestHistory.captureHealthChecks` is true, on this port or on
the REST data port.

`OPTIONS` on any path is a CORS preflight, answered `204` with the `Access-Control-*` headers for the origins in
`management.corsOrigins`. `GET /openapi.json` always answers `Access-Control-Allow-Origin: *` (the document is
public).

---

## Tokens

The six token routes answer on the management port and on the REST data port, with the same behaviour. Warden
answers them itself; they never reach a PepperX controller.

| Route | Who | Does |
|---|---|---|
| `POST /v1.0/token` | Anonymous | Issue a token |
| `GET /v1.0/token` | The token's holder | `200 {"valid": true}`, or `401` |
| `GET /v1.0/token/details` | The token's holder | The session, principal, tenant, and expiry |
| `POST /v1.0/token/refresh` | The token's holder | A new token for the same session; the old one stops working |
| `DELETE /v1.0/token` | The token's holder | Revoke the session (log out); `204` |
| `GET /v1.0/whoami` | Any authenticated caller, any scheme | The caller, its roles, and its effective permissions |

### `POST /v1.0/token`

Three ways in, all with headers and no body:

| Headers | Signs in |
|---|---|
| `x-email`, `x-password`, and `x-tenant-guid` (or a host matching the tenant's `restBaseDomain`) | A user of that tenant |
| `x-email`, `x-password`, no tenant hint | An administrator |
| `x-access-key`, `x-secret-key` | A credential in `SessionExchange` or `Hybrid` mode |

```bash
# An administrator (the bootstrap default; change its password in production)
curl -X POST http://127.0.0.1:9000/v1.0/token \
  -H "x-email: admin@pepperx" -H "x-password: password"
```

```json
{
  "token": "wt1.LtlAd2lw3K6Lgf2pLHY3NvZAwLT3h96s...",
  "expiresUtc": "2026-12-09T22:18:34.469658Z",
  "sessionId": "ses_mxgod8lh_s6EusoqgxEP",
  "principalType": "administrator"
}
```

```bash
# A user, on the REST data port
curl -X POST http://127.0.0.1:8000/v1.0/token \
  -H "x-tenant-guid: ten_mxgodfhy_CXurpQqrgZ9" -H "x-email: bob@acme.example" -H "x-password: $PASSWORD"
```

```json
{
  "token": "wt1.tqVP7P-uHZaGXLstsyv8Ti2CxAr_UUfS...",
  "expiresUtc": "2026-12-09T23:04:25.063144Z",
  "sessionId": "ses_mxgoebmv_BPAQyTFoZEL",
  "principalType": "user",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9"
}
```

Failures are `401 Authentication failed.` whatever went wrong, including an unknown `x-tenant-guid`. After
`auth.loginRateLimitAttempts` failures (10) in `auth.loginRateLimitWindowSeconds` (300) from one address, or ten
times as many for one email from all addresses, further attempts get `429 TooManyRequests` with `Retry-After`
(see [WARDEN.md](WARDEN.md#rate-limits)). Tokens that are
not Warden's are limited too, per address. A token that has expired or was revoked always gets `401`, and a valid one is
never limited. An IPv6 address counts with its whole /64 network.

### `GET /v1.0/whoami`

```bash
curl http://127.0.0.1:8000/v1.0/whoami -H "Authorization: Bearer $BOB_TOKEN"
```

```json
{
  "principalType": "user",
  "principalId": "usr_mxgodfkx_ZXPcHgxrtJm",
  "scheme": "bearerToken",
  "sessionId": "ses_mxgoebmv_BPAQyTFoZEL",
  "userId": "usr_mxgodfkx_ZXPcHgxrtJm",
  "email": "bob@acme.example",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "tenantName": "acme",
  "isAdmin": false,
  "isTenantAdmin": false,
  "expiresUtc": "2026-12-09T23:04:25.063144Z",
  "issuedUtc": "2026-12-09T22:04:25.063144Z",
  "fullAccess": false,
  "roles": [ "Editor", "Uploader" ],
  "permissions": [
    { "name": "Edit container contents: read the container", "type": "permit", "resourceTypes": [ "container" ], "operationTypes": [ "read" ], "scope": "tenant", "role": "Editor" },
    { "name": "Edit container contents", "type": "permit", "resourceTypes": [ "object", "searchIndex", "channel" ], "operationTypes": [ "read", "write", "delete" ], "scope": "tenant", "role": "Editor" }
  ]
}
```

`scheme` is `bearerToken`, `xToken`, `accessKeySecret`, `signedRequest`, or `adminApiKey`. `fullAccess` is true for
the three bypasses. `GET /v1.0/token/details` returns the same fields, including `fullAccess`, `roles`, and
`permissions`, but requires a session token.

### `POST /v1.0/token/refresh` and `DELETE /v1.0/token`

Refresh answers like `POST /v1.0/token`, with the same `sessionId`. The token you presented stops working at once,
so a client must switch to the new one before its next call. A session can be refreshed until
`auth.sessionLifetimeSeconds` (7 days) after it was created. `DELETE /v1.0/token` revokes the session; the token is
then refused with `401`.

---

## Accounts

System administrators only. An account is an optional parent of tenants and administrators; disabling one disables
what hangs under it. The first run creates `acc_default` ("Default"), which is protected.

| Route | Body | Answers |
|---|---|---|
| `GET /v1.0/accounts` | | `EnumerationResult<Account>` |
| `POST /v1.0/accounts/enumerate` | `EnumerationQuery` | `EnumerationResult<Account>` |
| `PUT /v1.0/accounts` | `AccountRequest` | `201` Account |
| `GET /v1.0/accounts/{accountGuid}` | | Account |
| `PUT /v1.0/accounts/{accountGuid}` | `AccountRequest` | Account |
| `DELETE /v1.0/accounts/{accountGuid}` | | `204`; `409 Protected` for a protected account |

`AccountRequest` is `{ "name": "Globex", "active": true }`.

```json
{ "id": "acc_mxgof472_nLd0ceymYsh", "name": "Globex", "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:05:02.078133Z", "lastUpdateUtc": "2026-12-09T22:05:02.078133Z" }
```

---

## Administrators

System administrators only. An administrator sits outside every tenant and passes every authorization check. The
first run creates `adm_default` with the email in `bootstrap.administratorEmail`; see
[WARDEN.md](WARDEN.md#first-run) for where its password comes from.

| Route | Body | Answers |
|---|---|---|
| `GET /v1.0/admins` | | `EnumerationResult<Administrator>` |
| `POST /v1.0/admins/enumerate` | `EnumerationQuery` | `EnumerationResult<Administrator>` |
| `PUT /v1.0/admins` | `AdministratorRequest` | `201` Administrator |
| `GET /v1.0/admins/{adminGuid}` | | Administrator |
| `PUT /v1.0/admins/{adminGuid}` | `AdministratorRequest` | Administrator |
| `DELETE /v1.0/admins/{adminGuid}` | | `204` |

`AdministratorRequest` has `accountId`, `firstName`, `lastName`, `email`, `password` (8 characters or more),
`telephone`, and `active`. The password is never returned. An email already used by another administrator is
`409 Conflict`. An administrator cannot delete itself (`403 Forbidden`), and a protected administrator cannot be
disabled or deleted (`409 Protected`).

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/admins -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"firstName":"Ops","lastName":"Two","email":"ops2@example.com","password":"another-long-pass"}'
```

```json
{ "id": "adm_mxgof47k_yQ0TOvgl4Ic", "firstName": "Ops", "lastName": "Two", "email": "ops2@example.com", "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:05:02.096226Z", "lastUpdateUtc": "2026-12-09T22:05:02.096226Z" }
```

---

## Tenants

| Route | Who | Answers |
|---|---|---|
| `GET /v1.0/tenants` | System administrators | `EnumerationResult<Tenant>` |
| `POST /v1.0/tenants/enumerate` | System administrators | `EnumerationResult<Tenant>` |
| `PUT /v1.0/tenants` | System administrators | `201` Tenant |
| `GET /v1.0/tenants/{tenantGuid}` | `Tenant:Read` in that tenant (`TenantMember`, `Auditor`, `SecurityAdmin`, and `TenantAdmin` grant it) | Tenant |
| `PUT /v1.0/tenants/{tenantGuid}` | `Tenant:Admin` in that tenant | Tenant |
| `DELETE /v1.0/tenants/{tenantGuid}` | System administrators | `204` |
| `DELETE /v1.0/tenants/{tenantGuid}/nuke` | System administrators | `TenantNukeResult` |

`TenantRequest` has `name` (1 to 256 characters, required on create), `accountId`, `parentId`, `region`,
`restBaseDomain`, `s3BaseDomain`, and `active`. A host matching `restBaseDomain` or `s3BaseDomain` is a tenant hint
on the data plane, and so is `{bucket}.{s3BaseDomain}`, a virtual-hosted S3 request. Only a system administrator may change `active` or `accountId`; a tenant administrator who tries
gets `403 Forbidden`. A protected tenant (the bootstrap `default`) cannot be disabled, deleted, or nuked.

Tenant names are unique, ignoring case: creating a tenant, or renaming one, to a name another tenant already has
(`Acme` when `acme` exists) is `409 Conflict`, "A tenant with that name already exists." A tenant may change the case
of its own name. Names are compared after trimming spaces. Tenants that already shared a name before this rule existed
are left as they are: at every start Warden logs a warning and writes a `ConfigurationWarning` audit record per
shared name, listing the tenant IDs, until all but one are renamed. Such a tenant can still be updated as long as it
keeps its name.

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/tenants -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"acme","region":"us-west-1"}'
```

```json
{ "id": "ten_mxgodfhy_CXurpQqrgZ9", "name": "acme", "region": "us-west-1", "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:03:43.414773Z", "lastUpdateUtc": "2026-12-09T22:03:43.414773Z" }
```

### Deleting a tenant

`DELETE /v1.0/tenants/{tenantGuid}` deletes the tenant and its identity records (users, credentials, sessions, roles,
permissions, assignments) in one transaction, but only when the tenant has no containers (decision D18). With
containers left it answers `409`:

```json
{
  "error": "TenantHasContainers",
  "message": "The tenant still has 2 container(s). Delete or release them first, or nuke the tenant.",
  "requestId": "d788de18-ee1d-4b54-bf14-d6fa9b23d28b",
  "details": { "containerCount": 2 }
}
```

The refusal is deliberate. A plain delete never touches PepperX data, so it cannot leave a tenant's containers
orphaned on the controllers. Delete the containers through the data plane, release them, or use the nuke.

With scripting enabled, the delete first disables the tenant, waits about two seconds until every Warden replica must have
noticed, and removes the tenant's scripts and function libraries from every controller. If a controller cannot do that, the answer is
`503 TenantScriptsRemain`, and the tenant stays and is enabled again if it was; send the request again when the controller is back.

### Nuking a tenant

`DELETE /v1.0/tenants/{tenantGuid}/nuke` deletes the tenant and everything it owns: its backend containers and the
data in them, container and RESP index mappings, users, credentials, sessions, roles, permissions, maps,
assignments, credential scopes, request history, and audit records. It is for system administrators only; a tenant
administrator gets `403` with `"reason": "system administrators only"`.

There is no undo, so the request must echo the tenant ID, either as `?confirm=<tenantGuid>` or as a body
`{"confirm": "<tenantGuid>"}`. Anything else is a `400`:

```json
{
  "error": "ConfirmationRequired",
  "message": "Confirm the nuke by passing the tenant ID as ?confirm=ten_mxgodfhy_CXurpQqrgZ9 or in the body as {\"confirm\": \"ten_mxgodfhy_CXurpQqrgZ9\"}.",
  "requestId": "6fac0289-41cc-4a67-8a0c-a3e7db52e9ec"
}
```

```bash
curl -X DELETE "http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/nuke?confirm=ten_mxgodfhy_CXurpQqrgZ9" \
  -H "Authorization: Bearer $TOKEN"
```

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "tenantName": "acme",
  "completed": true,
  "containersDeleted": 2,
  "remainingContainers": [],
  "scriptFailures": [],
  "respIndexesDeleted": 0,
  "usersDeleted": 1,
  "credentialsDeleted": 0,
  "sessionsDeleted": 1,
  "rolesDeleted": 2,
  "permissionsDeleted": 2,
  "rolePermissionMapsDeleted": 2,
  "userRoleAssignmentsDeleted": 0,
  "userRoleMapsDeleted": 0,
  "credentialScopeAssignmentsDeleted": 0,
  "requestHistoryDeleted": 93,
  "auditRecordsDeleted": 135,
  "auditRecordId": "aud_mxgofm50_FbC6w1ykRuL"
}
```

One record survives: a system audit record of type `tenantNuked` (`auditRecordId`), with no tenant, whose
`statusDescription` lists the counts. Its own request history entry is also written at system level, so nothing left
behind points at the deleted tenant. After a completed nuke the tenant ID answers `404`, and so does the nuke itself
if you send it again: the nuke is resumable (see below), not idempotent, so a repeat after success is `404 NotFound`
rather than `200`.

**When a nuke cannot finish.** Backend containers are deleted first, one by one, through the controllers. If one cannot be
deleted (a controller is down, or answers an error), Warden stops before removing any identity record, leaves the tenant in
place but disabled, so nobody in it can sign in or reach data, and answers `503` with the result in `details`:

```json
{
  "error": "TenantNukeIncomplete",
  "message": "2 backend container(s) could not be deleted. The tenant is disabled and kept; run the nuke again.",
  "requestId": "1b4390e8-d471-4d36-9a7e-2b5aab585543",
  "details": {
    "tenantId": "ten_mxgofr8w_KCuxOSHhlRq",
    "tenantName": "beta",
    "completed": false,
    "containersDeleted": 0,
    "remainingContainers": [
      { "containerId": "wct_mxgofrdc_PHWg1UjdK4d", "name": "images", "backendName": "wx-0mxgofrdcgfnhvp6tnbl", "state": "Deleting", "reason": "the node answered Unavailable" },
      { "containerId": "wct_mxgofrdh_oE5tfIFcY1p", "name": "logs", "backendName": "wx-0mxgofrdhhy5gizv3z0q", "state": "Deleting", "reason": "the node answered Unavailable" }
    ],
    "...": "the other counts, all 0"
  }
}
```

With scripting enabled, the tenant's scripts and function libraries have to be gone from every controller as well.
`scriptFailures` lists the controllers where that failed, and the answer is the same `503`. With scripting disabled they are
listed but do not stop the nuke.

A `tenantNukeIncomplete` system audit record is written. The remaining containers are left in the `Deleting` state.
Fix the cause and send the same request again: the nuke is resumable, and a backend container that is already gone
counts as deleted. In the run above, the second attempt after the controller came back answered `200` with
`"completed": true` and `"containersDeleted": 2`.

---

## Users

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/users` | `User:Read` | `EnumerationResult<User>` |
| `POST /v1.0/tenants/{tenantGuid}/users/enumerate` | `User:Read` | `EnumerationResult<User>` |
| `PUT /v1.0/tenants/{tenantGuid}/users` | `User:Admin` | `201` User |
| `GET /v1.0/tenants/{tenantGuid}/users/{userGuid}` | `User:Read`, or the user itself | User |
| `PUT /v1.0/tenants/{tenantGuid}/users/{userGuid}` | `User:Admin` | User |
| `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}` | `User:Admin` | `204` |
| `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/nuke` | `User:Admin`, and see below | `UserNukeResult` |
| `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/sessions` | `Session:Admin` | `204` |
| `GET /v1.0/tenants/{tenantGuid}/users/{userGuid}/permissions` | `Admin:Admin`, or the user itself | `EffectivePermissionsResponse` |

`UserRequest` has `firstName`, `lastName`, `email` (unique within the tenant), `password` (8 characters or more,
required on create), `isAdmin`, `isTenantAdmin`, and `active`. The [admin flag rules](#the-admin-flags) apply to
every write. Changing `password` on an update records a `passwordChanged` audit event; disabling a user or changing
its password revokes its sessions.

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/users \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"firstName":"Ana","lastName":"Lima","email":"ana@acme.example","password":"correct-horse-1","isTenantAdmin":true}'
```

```json
{
  "id": "usr_mxgodfiq_0RBmoxlnfur",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "firstName": "Ana",
  "lastName": "Lima",
  "email": "ana@acme.example",
  "isAdmin": false,
  "isTenantAdmin": true,
  "isProtected": false,
  "active": true,
  "createdUtc": "2026-12-09T22:03:43.442887Z",
  "lastUpdateUtc": "2026-12-09T22:03:43.442887Z"
}
```

| Failure | Answer |
|---|---|
| Email already used in the tenant | `409 Conflict` |
| Password under 8 characters | `400 BadRequest`, "The password must be at least 8 characters." |
| A flag change the caller may not make | `403 Forbidden` |
| Deleting yourself | `403 Forbidden`, "A user cannot delete itself." |

A user created with no role assignment can sign in and do nothing else: there is no access without an assignment
(decision D17). Assign a role with [user role assignments](#user-role-assignments).

### Nuking a user

`DELETE .../users/{userGuid}/nuke` deletes the user and everything it owns: its credentials and their scope grants,
its sessions, its role assignments and role maps, and its request history. Audit records are kept, and a
`userNuked` record is added. No confirmation parameter is needed; the scope is one user.

A system administrator may nuke any user. A tenant administrator may nuke users of its own tenant, never a user with
`isAdmin` (`403`, "Only a system administrator may change a system administrator's user record."). Nobody may nuke
themselves (`403`, "A caller cannot nuke itself."), and a protected user is a `409`. A second nuke of the same user is
a `404`.

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "userId": "usr_mxgodfkx_ZXPcHgxrtJm",
  "email": "bob@acme.example",
  "credentialsDeleted": 1,
  "credentialScopeAssignmentsDeleted": 2,
  "sessionsDeleted": 1,
  "userRoleAssignmentsDeleted": 1,
  "userRoleMapsDeleted": 1,
  "requestHistoryDeleted": 8,
  "auditRecordId": "aud_mxgofm39_Lyss84dlCEP"
}
```

A plain `DELETE` on the user also removes its credentials, sessions, and assignments; the nuke additionally purges its
request history and reports the counts.

### Effective permissions

`GET .../users/{userGuid}/permissions` shows what a user can do, computed the same way a request is authorized. A
user may read its own; anyone else needs `Admin:Admin` (a tenant administrator has it by bypass).

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "principalType": "user",
  "principalId": "usr_mxgodfkx_ZXPcHgxrtJm",
  "fullAccess": false,
  "roles": [ "Editor", "Uploader" ],
  "permissions": [
    { "name": "Edit container contents: read the container", "type": "permit", "resourceTypes": [ "container" ], "operationTypes": [ "read" ], "scope": "tenant", "role": "Editor" },
    { "name": "objects-write", "type": "permit", "resourceTypes": [ "object", "container" ], "operationTypes": [ "read", "write" ], "scope": "tenant", "role": "Uploader" }
  ]
}
```

For a user with `isAdmin` or `isTenantAdmin`, `bypass` names the flag and `fullAccess` is true.

### SMB passwords

The password a user's SMB clients sign in with, beside the user ID ([WARDEN_SMB.md](WARDEN_SMB.md#signing-in)).

| Route | Needs | Answers |
|---|---|---|
| `PUT /v1.0/tenants/{tenantGuid}/users/{userGuid}/smb-password` | `User:Admin` | User; the body is `{ "password": "..." }` |
| `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/smb-password` | `User:Admin` | `204`, also when there was none |

The password has 12 to 256 characters and must differ from the login password (`400 BadRequest`). It is never returned: the user
shows `smbPasswordSetUtc`. Changing or removing it ends the SMB sessions that used it. Audited as `SmbPasswordSet` and
`SmbPasswordRemoved`.

---

## Credentials

A credential is a non-interactive principal owned by a user: an access key and a secret key. It can never do more
than its owner (the owner ceiling), and it never inherits the owner's admin flags.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/credentials` | `Credential:Read` | `EnumerationResult<Credential>`; `?userId=` filters by owner |
| `POST /v1.0/tenants/{tenantGuid}/credentials/enumerate` | `Credential:Read` | `EnumerationResult<Credential>` |
| `PUT /v1.0/tenants/{tenantGuid}/credentials` | `Credential:Admin` | `201` `CredentialSecret` |
| `GET /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}` | `Credential:Read`, or the credential itself | Credential |
| `PUT /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}` | `Credential:Admin` | Credential |
| `DELETE /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}` | `Credential:Admin` | `204` |
| `POST /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/rotate` | `Credential:Admin` | `CredentialSecret` |
| `GET /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/permissions` | `Admin:Admin`, or the credential itself | `EffectivePermissionsResponse` |

`CredentialRequest` has `userId` (required on create, fixed afterwards), `name`, `authMode`, `expiresUtc`, and
`active`. `authMode` decides how the credential may authenticate:

| `authMode` | Accepted as |
|---|---|
| `DirectHeader` | `x-access-key` and `x-secret-key` on each request; RESP `AUTH <access key> <secret key>` |
| `SignedRequest` | Signed requests; S3 Signature Version 4 |
| `SessionExchange` | Only to get a token from `POST /v1.0/token` |
| `Hybrid` (default) | All of the above |

Create and rotate return the secret key once, in a `CredentialSecret`. Store it then: afterwards only its last four
characters are shown (`secretKeyLast4`).

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/credentials \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"userId":"usr_mxgodfkx_ZXPcHgxrtJm","name":"bob-ci","authMode":"Hybrid"}'
```

```json
{
  "credential": {
    "id": "crd_mxgodfnk_NFhLuIpqjM5",
    "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
    "userId": "usr_mxgodfkx_ZXPcHgxrtJm",
    "name": "bob-ci",
    "accessKey": "access_IixG8h23M36ZoY58pVW3TdsCUMBmutxV",
    "secretKeyLast4": "YbLH",
    "authMode": "hybrid",
    "isProtected": false,
    "active": true,
    "createdUtc": "2026-12-09T22:03:43.6166Z",
    "lastUpdateUtc": "2026-12-09T22:03:43.6166Z"
  },
  "secretKey": "secret_VQOMQou6Q6Yh...YbLH"
}
```

Rotation replaces the secret key, keeps the access key, and revokes the credential's sessions (their
`revocationReason` is "Secret rotated"). Disabling a credential revokes its sessions too. Only a system
administrator may create, change, rotate, or delete the credentials of a user with `isAdmin`.

Users and credentials also have `posixUid` and `posixGid`, the owner ids NFS shows. Warden allocates them per tenant from
`files.posixIdFirst` to `files.posixIdLast`; an administrator can set them, to a value no other holder in the tenant uses.

### Client certificates

An NFS client that presents a registered certificate acts as the credential ([WARDEN_NFS.md](WARDEN_NFS.md)).

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates` | `Credential:Read` | `EnumerationResult<ClientCertificate>` |
| `POST .../certificates/enumerate` | `Credential:Read` | `EnumerationResult<ClientCertificate>` |
| `PUT .../certificates` | `Credential:Admin` | `201` ClientCertificate |
| `GET .../certificates/{certificateGuid}` | `Credential:Read` | ClientCertificate |
| `PUT .../certificates/{certificateGuid}` | `Credential:Admin` | ClientCertificate; changes `name` and `active` |
| `DELETE .../certificates/{certificateGuid}` | `Credential:Admin` | `204` |

The request has `name`, `certificatePem`, and `active`. Send the certificate only: text holding a private key is
refused. The answer adds `thumbprint` (SHA-256), `subject`, `issuer`, `serialNumber`, `notBeforeUtc`, `notAfterUtc`, and
`lastUsedUtc`. A credential has at most 16 certificates.

| Failure | Answer |
|---|---|
| The certificate is registered already, in any tenant | `409 Conflict` |
| A private key, an expired certificate, or text that is not a PEM certificate | `400 BadRequest` |
| `certificatePem` on an update | `400 BadRequest`; register the new one and remove the old |

---

## File protocols

Whether the tenant offers NFS and SMB, and how their clients authenticate. Everything is off for a new tenant.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/file-protocols` | `Tenant:Read` | TenantFileProtocols |
| `PUT /v1.0/tenants/{tenantGuid}/file-protocols` | `Tenant:Admin` | TenantFileProtocols; fields left out keep their values |
| `GET /v1.0/tenants/{tenantGuid}/file-protocols/connect` | Any signed-in principal of the tenant | FileProtocolsConnect |

```json
{ "nfs": { "enabled": true, "tls": "allowed", "kerberos": "off", "kerberosMinimumFlavor": "krb5i" },
  "smb": { "enabled": true, "accessKey": true, "password": true, "kerberos": false, "encryption": "preferred" } }
```

`tls` and `kerberos` are `off`, `allowed`, or `required`. `kerberosMinimumFlavor` is `krb5`, `krb5i`, or `krb5p`. The answer's
`system` object shows the system's side: `nfsListening`, `allowedNfsMethods`, `nfsHostnames`, and `nfsPort`. Enabling NFS
with no method, or with one the system does not allow, is `400 BadRequest`, and so is a member the settings do not have.
The answer can be changed and sent back. Changes are audited as `FileProtocolsUpdated`.

For SMB, `accessKey`, `password`, and `kerberos` turn the sign-in methods on, and `encryption` is `off`, `preferred` (the default), or `required`, for
SMB 3 ([WARDEN_SMB.md](WARDEN_SMB.md#signing-and-encryption)). `system` adds `smbListening`, `allowedSmbMethods`,
`smbKerberosAvailable` (`true`), `smbHostnames`, `smbPort`, and `smbMinDialect`. Enabling SMB with no method, or with one the
system does not allow, is `400 BadRequest`.

`GET .../file-protocols/connect` tells anyone of the tenant, also without a role, what a client needs, and nothing else. The values
are those in force: a method the tenant turned on and the system no longer allows is off.

```json
{ "tenantId": "ten_...",
  "nfs": { "enabled": true, "listening": true, "tls": "allowed", "kerberos": "off", "kerberosFlavors": [],
           "hostnames": [ "nfs.example.com" ], "port": 2049 },
  "smb": { "enabled": true, "listening": true, "accessKey": true, "password": false, "kerberos": false, "encryption": "preferred",
           "hostnames": [ "files.example.com" ], "port": 445, "minDialect": "2.0.2" } }
```

A client can connect when both `enabled` (the tenant offers it) and `listening` (Warden serves it) are true. Without `hostnames`
use Warden's own. Whether one container is offered is in its [registry entry](#file-access).

### Open files and locks

What NFS and SMB clients have open and locked in the tenant's containers, and its release for a client that is gone.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/file-protocols/holds` | `Tenant:Admin` | `EnumerationResult<FileHold>`; `kind`, `protocol`, `clientId`, `nodeId`, `container`, paging |
| `POST .../holds/enumerate` | `Tenant:Admin` | The same with the query in the body |
| `POST .../holds/release` | `Tenant:Admin` | FileHoldReleaseResult; the body is `{ "id": "..." }` or `{ "clientId": "..." }`, with `containers` and `reason` |

The fields, the outcomes, and what the client sees are those of the
[nodes' routes](REST_API.md#open-files-and-locks), in camelCase, with the tenant's container names. A tenant sees and releases
only what is in its own containers, whoever holds it. An ID or a client of another tenant is a `404`. A release is audited as
`FileHoldsReleased` with the client, the files, the outcome, and the reason. `503` means that no node answered.

System administrators can use the nodes' routes, WebSocket operations, and MCP tools through Warden's data plane, for every tenant at
once. That is audited as `FileHoldsReleased` too, with the entry or client and the reason.

### Kerberos realms

Realms, keytabs, and mappings serve NFS and SMB. A keytab needs an `nfs/` principal for each host name clients mount, and a `cifs/`
principal for each one they connect to over SMB. [WARDEN_NFS.md](WARDEN_NFS.md#kerberos) has the steps for NFS.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/kerberos-realms`, `POST .../enumerate` | `Tenant:Read` | `EnumerationResult<KerberosRealm>` |
| `PUT .../kerberos-realms` | `Tenant:Admin` | `201` KerberosRealm |
| `GET .../kerberos-realms/{realmGuid}` | `Tenant:Read` | KerberosRealm |
| `PUT .../kerberos-realms/{realmGuid}` | `Tenant:Admin` | KerberosRealm; the name cannot change |
| `DELETE .../kerberos-realms/{realmGuid}` | `Tenant:Admin` | `204`; the keytab and mappings go with it |
| `PUT .../kerberos-realms/{realmGuid}/keytab` | `Tenant:Admin` | KerberosRealm; the body is `{ "keytabBase64": "..." }` |
| `DELETE .../kerberos-realms/{realmGuid}/keytab` | `Tenant:Admin` | `204` |
| `GET .../kerberos-realms/{realmGuid}/principals`, `POST .../enumerate` | `Tenant:Read` | `EnumerationResult<KerberosPrincipalMap>` |
| `PUT .../kerberos-realms/{realmGuid}/principals` | `Tenant:Admin` | `201` KerberosPrincipalMap; the body is `{ "principal": "alice", "userId": "usr_..." }` |
| `GET`, `DELETE .../principals/{mapGuid}` | `Tenant:Read`, `Tenant:Admin` | KerberosPrincipalMap, `204` |

A realm has `realm`, `kdcs`, `mappingRule`, `mappingDomain`, and `active`. A realm name belongs to one tenant in the whole
system. The keytab is encrypted at rest and never returned; the realm shows `hasKeytab` and `keytabEntries`. It must hold
an AES key of an `nfs/` principal (for NFS) or a `cifs/` principal (for SMB); one keytab may hold both.

| `mappingRule` | `alice@CORP.EXAMPLE` is |
|---|---|
| `explicit` (default) | Only the user of an explicit mapping |
| `principalAsEmail` | The user whose email is `alice@corp.example` |
| `nameAtDomain` | The user whose email is `alice@` followed by `mappingDomain` |

An explicit mapping wins over the rule.

---

## Sessions

A session is the server-side record of an issued token. Token values are never returned.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/sessions` | `Session:Read` | `EnumerationResult<AuthSession>` |
| `POST /v1.0/tenants/{tenantGuid}/sessions/enumerate` | `Session:Read` | `EnumerationResult<AuthSession>` |
| `DELETE /v1.0/tenants/{tenantGuid}/sessions/{sessionGuid}` | `Session:Admin` | `204`; `404` for an unknown session |
| `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/sessions` | `Session:Admin` | `204`: every session of the user and of its credentials |

```json
{
  "id": "ses_mxgodp50_qZsbXOjoThi",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "userId": "usr_mxgodfkx_ZXPcHgxrtJm",
  "credentialId": "crd_mxgodfnk_NFhLuIpqjM5",
  "principalType": "credential",
  "authScheme": "accessKeySecret",
  "sourceIp": "127.0.0.1",
  "userAgent": "Python-urllib/3.14",
  "expiresUtc": "2026-12-09T23:03:55.908551Z",
  "revokedUtc": "2026-12-09T22:04:11.018214Z",
  "revocationReason": "Secret rotated",
  "...": "isProtected, active, createdUtc, lastUpdateUtc, lastUsedUtc"
}
```

Revoked sessions stay in the list with `revokedUtc` set until they expire and are pruned. A revoked token is refused
at once, on every replica.

---

## Roles

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/roles` | `Role:Read` | `EnumerationResult<UserRole>`: the tenant's own roles |
| `POST /v1.0/tenants/{tenantGuid}/roles/enumerate` | `Role:Read` | `EnumerationResult<UserRole>` |
| `GET /v1.0/tenants/{tenantGuid}/roles/builtin` | `Role:Read` | An array of the built-in roles |
| `PUT /v1.0/tenants/{tenantGuid}/roles` | `Role:Admin` | `201` UserRole |
| `GET /v1.0/tenants/{tenantGuid}/roles/{roleGuid}` | `Role:Read` | UserRole; built-in IDs work too |
| `PUT /v1.0/tenants/{tenantGuid}/roles/{roleGuid}` | `Role:Admin` | UserRole |
| `DELETE /v1.0/tenants/{tenantGuid}/roles/{roleGuid}` | `Role:Admin` | `204` |
| `POST /v1.0/tenants/{tenantGuid}/roles/{roleGuid}/clone` | `Role:Admin` | `201` UserRole |

`RoleRequest` is `{ "name": "Uploader", "description": "Writes objects", "active": true }`. A role starts with no
permissions; add them with [role permission maps](#role-permission-maps).

The built-in roles (`TenantAdmin`, `SecurityAdmin`, `Auditor`, `ContainerAdmin`, `Editor`, `Viewer`,
`TenantMember`, `Custom`) have stable IDs, `rol_builtin_` plus the lowercase name, and are shared by every tenant.
What each grants is in [WARDEN.md](WARDEN.md#built-in-roles). They cannot be changed or deleted (`409 BuiltIn`).
Clone one to get an editable copy: the clone copies the role's permissions into new tenant permissions and maps
them to the new role.

```bash
curl -X POST http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/roles/rol_builtin_viewer/clone \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"ReportViewer","description":"Viewer, cloned"}'
```

```json
{ "id": "rol_mxgoe0p4_9CWGe7edA2K", "tenantId": "ten_mxgodfhy_CXurpQqrgZ9", "name": "ReportViewer", "description": "Viewer, cloned", "isBuiltIn": false, "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:04:10.888389Z", "lastUpdateUtc": "2026-12-09T22:04:10.888389Z" }
```

---

## Permissions

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/permissions` | `Permission:Read` | `EnumerationResult<Permission>` |
| `POST /v1.0/tenants/{tenantGuid}/permissions/enumerate` | `Permission:Read` | `EnumerationResult<Permission>` |
| `PUT /v1.0/tenants/{tenantGuid}/permissions` | `Permission:Admin` | `201` Permission |
| `GET /v1.0/tenants/{tenantGuid}/permissions/{permissionGuid}` | `Permission:Read` | Permission |
| `PUT /v1.0/tenants/{tenantGuid}/permissions/{permissionGuid}` | `Permission:Admin` | Permission |
| `DELETE /v1.0/tenants/{tenantGuid}/permissions/{permissionGuid}` | `Permission:Admin` | `204` |

`PermissionRequest`:

| Property | Values |
|---|---|
| `name` | Free text |
| `permissionType` | `Permit` or `Deny`. A matching deny wins over any permit. |
| `resourceTypes` | Any of `All`, `Account`, `Tenant`, `Admin`, `User`, `Credential`, `Session`, `Role`, `Permission`, `Assignment`, `Audit`, `Container`, `Object`, `SearchIndex`, `Channel`, `Script`, `Backup`, `Analytics`, `RequestHistory`, `Node`, `Proxy`, `Settings`, `ObjectVersion` (`Delete` permits permanently deleting an object version; held by `TenantAdmin` and `ContainerAdmin` only; see "Object versions" in `WARDEN.md` for the operations that need it), `Snapshot` (which snapshots a container has, taking, deleting, rollback, restore, and snapshot schedules; scopable to one container; `TenantAdmin` and `ContainerAdmin` hold all of it, `Editor` and `Viewer` hold `Read`), `SnapshotContent` (`Read`: what is inside a snapshot, and clones made from it; scopable to one container; held by `TenantAdmin` and `ContainerAdmin`; see "Snapshots and clones" in `WARDEN.md`) |
| `operationTypes` | Any of `All`, `Create`, `Read`, `Write` (Create, Update, and Delete), `Update`, `Delete`, `Execute`, `Admin` |
| `active` | `true` or `false` |

An unknown value is a `400` whose message comes from the JSON reader. Built-in permissions (those with no tenant)
cannot be changed (`409 BuiltIn`).

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/permissions \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"objects-write","permissionType":"Permit","resourceTypes":["Object","Container"],"operationTypes":["Read","Write"]}'
```

```json
{
  "id": "prm_mxgoe0ps_89Exs3Jfeqx",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "name": "objects-write",
  "permissionType": "permit",
  "isProtected": false,
  "active": true,
  "createdUtc": "2026-12-09T22:04:10.91207Z",
  "lastUpdateUtc": "2026-12-09T22:04:10.91207Z",
  "resourceTypes": [ "object", "container" ],
  "operationTypes": [ "read", "write" ]
}
```

---

## Role permission maps

A map puts one permission in one role. Routes are under `/v1.0/tenants/{tenantGuid}/rolepermissionmaps`, with the
standard six (list, enumerate, create, read, update, delete); reads need `Role:Read` and writes `Role:Admin`. The
`GET` list takes `?roleId=` and `?permissionId=`.

`RolePermissionMapRequest` is `{ "roleId": "rol_...", "permissionId": "prm_...", "active": true }`. Both IDs are
required on create and cannot change afterwards ("A map's pair cannot change; create a new map."); an update can
only change `active`.

```json
{ "id": "rpm_mxgoe0q6_n5qc61AjZ1J", "tenantId": "ten_mxgodfhy_CXurpQqrgZ9", "roleId": "rol_mxgoe0pf_Xz92N1nllpZ", "permissionId": "prm_mxgoe0ps_89Exs3Jfeqx", "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:04:10.926306Z", "lastUpdateUtc": "2026-12-09T22:04:10.926306Z" }
```

---

## User role assignments

The way to give a user a role. Routes are under `/v1.0/tenants/{tenantGuid}/userroleassignments`, with the standard
six; reads need `Assignment:Read` and writes `Assignment:Admin`. The `GET` list takes `?userId=`.

`UserRoleAssignmentRequest`:

| Property | Notes |
|---|---|
| `userId` | Required; cannot change after create |
| `roleId` or `roleName` | One of them; `roleName` works for built-in roles (`"Editor"`). Cannot change after create. |
| `resourceScope` | `Tenant` (every resource of the role's types in the tenant) or `Resource` (one container) |
| `resourceId` | The container's ID (`wct_...`) when `resourceScope` is `Resource`; required then |
| `inheritsToChildren` | Default `true` |
| `active` | Default `true` |

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/userroleassignments \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"userId":"usr_mxgodfkx_ZXPcHgxrtJm","roleName":"Editor","resourceScope":"Tenant"}'
```

```json
{ "id": "ura_mxgoe0qi_vI2i6HQn70p", "tenantId": "ten_mxgodfhy_CXurpQqrgZ9", "userId": "usr_mxgodfkx_ZXPcHgxrtJm", "roleName": "Editor", "resourceScope": "tenant", "inheritsToChildren": true, "isProtected": false, "active": true, "createdUtc": "2026-12-09T22:04:10.938744Z", "lastUpdateUtc": "2026-12-09T22:04:10.938744Z" }
```

`Resource` scope without a `resourceId` is `400`, "A resource-scoped grant needs a resource ID." Remember that
`Channel` grants count only at tenant scope: an `Editor` assigned to one container gets no pub/sub.

---

## User role maps

The older form of an assignment from `AUTHENTICATION.md`: a user and a role, with no scope of its own. Routes are
under `/v1.0/tenants/{tenantGuid}/userrolemaps`, with the standard six; reads need `Assignment:Read` and writes
`Assignment:Admin`. The `GET` list takes `?userId=`. `UserRoleMapRequest` is
`{ "userId": "usr_...", "roleId": "rol_...", "active": true }`; the pair cannot change after create. Prefer user
role assignments for new work.

---

## Credential scope assignments

A credential's grants. Routes are under `/v1.0/tenants/{tenantGuid}/credentialscopeassignments`, with the standard
six; reads need `Assignment:Read` and writes `Assignment:Admin`. The `GET` list takes `?credentialId=`.

A grant is either a role (`roleId` or `roleName`) or direct permissions (`resourceTypes` and `operationTypes`), at
`Tenant` or `Resource` scope like a user assignment. The credential, the role, and the direct permissions cannot
change after create; an update can change only `active`.

```bash
# A role
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/credentialscopeassignments \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"credentialId":"crd_mxgodfnk_NFhLuIpqjM5","roleName":"Viewer","resourceScope":"Tenant"}'

# Direct permissions
curl -X PUT http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/credentialscopeassignments \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"credentialId":"crd_mxgodfnk_NFhLuIpqjM5","resourceScope":"Tenant","resourceTypes":["Channel"],"operationTypes":["Read"]}'
```

The credential's effective permissions then show both, still capped by what its owner can do:

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "principalType": "credential",
  "principalId": "crd_mxgodfnk_NFhLuIpqjM5",
  "fullAccess": false,
  "roles": [ "Viewer" ],
  "permissions": [
    { "name": "Direct credential grant", "type": "permit", "resourceTypes": [ "channel" ], "operationTypes": [ "read" ], "scope": "tenant" },
    { "name": "View container contents", "type": "permit", "resourceTypes": [ "container", "object", "searchIndex", "channel" ], "operationTypes": [ "read" ], "scope": "tenant", "role": "Viewer" }
  ]
}
```

---

## Audit

Audit records answer "who did what to security": sign-ins and failures, rate limiting, tenant conflicts, every use of
an API key, every authorization bypass and denial, and every change made through this API (tenant, user, credential,
role, permission, assignment, container, settings, restart, nuke). They are written at the point of decision.

There are two sets of routes over the same store. The tenant routes see only that tenant's records; the system
routes see everything, including system records with no tenant, and are for system administrators only.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/audit` | `Audit:Read` | `EnumerationResult<AuditRecord>`, newest first |
| `POST /v1.0/tenants/{tenantGuid}/audit/enumerate` | `Audit:Read` | Same, with an `AuditQuery` body |
| `GET /v1.0/tenants/{tenantGuid}/audit/{auditGuid}` | `Audit:Read` | AuditRecord |
| `DELETE /v1.0/tenants/{tenantGuid}/audit/{auditGuid}` | `Audit:Admin` | `204` |
| `POST /v1.0/tenants/{tenantGuid}/audit/delete` | `Audit:Admin` | `{ "deletedCount": n }` for every match of the `AuditQuery` |
| `POST /v1.0/tenants/{tenantGuid}/audit/prune` | `Audit:Admin` | `{ "deletedCount": n }` for records created before `olderThanUtc` |
| `GET /v1.0/audit`, `POST /v1.0/audit/enumerate` | System administrators | Every record; `tenantId` narrows to one tenant |
| `GET /v1.0/audit/{auditGuid}`, `DELETE /v1.0/audit/{auditGuid}` | System administrators | One record |
| `POST /v1.0/audit/delete`, `POST /v1.0/audit/prune` | System administrators | `{ "deletedCount": n }` |

The `GET` lists take the paging parameters plus `tenantId` (system routes only), `eventType` (comma-separated for
several), `principalId`, `userId`, `credentialId`, `sessionId`, `resourceId`, `requestId`, `correlationId`,
`protocol` (`Management`, `Rest`, `S3`, `WebSocket`, `McpHttp`, `McpTcp`, `Resp`, `Nfs`, or `Smb`), `requestType`, `statusCode`,
`fromUtc`, and `toUtc`. `AuditQuery` has the same filters as properties, with `eventTypes` as an array, plus the
`EnumerationQuery` properties. `requestType` matches the record's request type exactly: the logical operation the
authorization decision named, shared by every protocol, so an S3 `PutObject` or `PostObject` is `ObjectWrite`,
`GetBucketAcl` is `ContainerAclRead`, and a version delete is `ObjectVersionDelete` (the S3 operations and their
request types are listed in `OperationScopeMap`, and in the dashboard's Audit filter). A `statusCode` that is not a
number, or an unknown `protocol`, is a `400`. `AuditPruneRequest` is `{ "olderThanUtc": "..." }`; without it the
prune is a `400`.

Event types: `AuthSuccess`, `AuthFailure`, `AdminApiKeyUsed`, `RateLimited`, `TenantConflict`, `SessionIssued`,
`SessionRefreshed`, `SessionRevoked`, `SessionExpired`, `Logout`, `CredentialCreated`, `CredentialRotated`,
`CredentialDisabled`, `CredentialEnabled`, `CredentialDeleted`, `CredentialUsed`, `UserCreated`, `UserUpdated`,
`UserDisabled`, `UserDeleted`, `PasswordChanged`, `AdministratorCreated`, `AdministratorUpdated`,
`AdministratorDeleted`, `TenantCreated`, `TenantUpdated`, `TenantDeleted`, `RoleCreated`, `RoleUpdated`,
`RoleDeleted`, `PermissionCreated`, `PermissionUpdated`, `PermissionDeleted`, `RolePermissionMapped`,
`RolePermissionUnmapped`, `RoleAssigned`, `RoleUnassigned`, `CredentialScopeGranted`, `CredentialScopeRevoked`,
`AuthorizationDenied`, `AuthorizationBypass`, `SettingsChanged`, `ConfigurationWarning`, `RestartRequested`,
`ContainerProvisioned`, `ContainerProvisionFailed`, `ContainerDeleted`, `ContainerAdopted`, `ContainerReleased`,
`ReconcileFinding`, `AuditPurged`, `AccountCreated`, `AccountUpdated`, `AccountDeleted`, `TenantNuked`,
`TenantNukeIncomplete`, `UserNuked`, `NodeDrained`, `NodeUndrained`, `ObjectVersionDeleted`, `ScriptManaged`,
`ContainerPolicyChanged`, `ProtectionPolicyPublished`, `StorageNodeStateChanged`, `SnapshotCreated`, `SnapshotDeleted`,
`SnapshotRolledBack`, `SnapshotRestored`, `ContainerCloned`, `FileProtocolsUpdated`, `FileHoldsReleased`. In a body, an unknown event type is a `400`; records return them in camelCase.

There is no event type for a successful object read or write: on every protocol (REST, WebSockets, RESP, MCP, and
S3, `PutObject`, `CopyObject`, `DeleteObject`, `DeleteObjects`, `CompleteMultipartUpload`, and POST uploads
included) a successful data-plane request is recorded in request history, not in audit. A denied one is audited as
`AuthorizationDenied` with its `requestType` (for example `ObjectWrite`), so filtering audit by `requestType` finds
denials only. A denied request without credentials is recorded without a tenant, with the one it named in `details`
(`claimed tenant: ten_...`). Container lifecycle (`ContainerProvisioned`, `ContainerDeleted`) and permanent version deletes
(`ObjectVersionDeleted`) are the data-plane successes that are audited, with changed container protection
(`ContainerPolicyChanged`), storage nodes and volumes that were drained, undrained, or retired
(`StorageNodeStateChanged`), snapshots taken, deleted, rolled back, and restored (`SnapshotCreated`,
`SnapshotDeleted`, `SnapshotRolledBack`, `SnapshotRestored`), clones (`ContainerCloned`), and changes to scripts and function
libraries (`ScriptManaged`: `statusDescription` names the SHA-1 or the library, and `details` holds the source of a
loaded library when `scripting.auditFunctionSource` is on). See [WARDEN.md](WARDEN.md#accounting).

Events written by authentication and at startup, rather than by a management route:

| Event | Written when | Notes |
|---|---|---|
| `AuthFailure` | Authentication fails for any reason not listed below | `denialReason` says why (never which part of a secret was wrong). `statusDescription` names the target: `user password; attempted email ana@acme.example` or `secret mismatch; attempted access key access_...`, cut to 128 characters with control characters replaced. The password, secret key, signature, token, or API key is never recorded. A failure on an access key, user, or session that exists is recorded in its tenant with `credentialId` and `userId`, so that tenant's administrators see attempts on them. These name the target, not the caller, whose `principalId` is empty. A failed sign-in as an existing administrator has the administrator as `resourceId`, with the `resourceType` `Administrator`. Other failures have no tenant |
| `RateLimited` | A request is refused with `429` (or S3 `SlowDown`) after too many failures | Names the attempted access key or email like `AuthFailure`, and the key or user when an attempt on it failed shortly before. The key is not looked up for this, so an attempt without an earlier failure has no tenant. A caller throttled after too many refusals ([WARDEN.md](WARDEN.md#accounting)) has one record per throttle instead of one per request, with `denialReason` `throttled` and `N requests refused unevaluated while throttled`, the first and last time, and the request types in `statusDescription` |
| `TenantConflict` | The request names a tenant other than the caller's | |
| `SessionExpired` | A session token is presented after the token or its session expired | Written instead of `AuthFailure`, with `sessionId`. When the session row is found and has expired, the record is in its tenant. When the token itself has expired, the record has no tenant and `details` is `claimed tenant: ten_...`; `authenticationResult` is `inactive` and `statusCode` 401 |
| `CredentialUsed` | A credential authenticates (access key and secret, signature, SigV4, or a session token it was exchanged for) | At most one per credential per `audit.credentialUsedIntervalSeconds` (300; 0 turns it off) on each replica, so a busy credential does not write a row per request. Every request is in request history. The credential's `lastUsedUtc` is updated at most once a minute |
| `AdminApiKeyUsed` | An administrator API key authenticates | Every use |
| `ConfigurationWarning` | At startup, once per settings warning: insecure keys allowed, `allowSecretsWithoutTls` with listeners that have no TLS, administrator API keys on a management port without TLS, `requireTenantHeaderForAdmins` off, certificate settings on a listener whose `ssl` is false; once per tenant name that several tenants share (ignoring case), naming them; and each warning the embedded Switchboard returns when configuration is applied | No tenant; `statusDescription` is the warning. Each replica writes its own on every start |

```bash
curl "http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/audit?eventType=UserCreated,TenantUpdated&maxResults=2" \
  -H "Authorization: Bearer $TOKEN"
```

A record, from the system list:

```json
{
  "id": "aud_mxgoh0f6_eAOfd4BnmWw",
  "eventType": "tenantNuked",
  "requestId": "bd4de5c0-a36e-4ffb-93ab-a13d167cc0f2",
  "correlationId": "bd4de5c0-a36e-4ffb-93ab-a13d167cc0f2",
  "protocol": "management",
  "authScheme": "adminApiKey",
  "principalType": "administrator",
  "resourceId": "ten_mxgogyvj_PrgqIqDco4d",
  "requestType": "TenantNuke",
  "httpMethod": "DELETE",
  "urlPath": "/v1.0/tenants/ten_mxgogyvj_PrgqIqDco4d/nuke",
  "sourceIp": "127.0.0.1",
  "authenticationResult": "success",
  "authorizationResult": "permitted",
  "bypassReason": "Administrator",
  "requiredPermission": "tenant:admin",
  "resourceType": "tenant",
  "statusCode": 200,
  "statusDescription": "tenant ten_mxgogyvj_PrgqIqDco4d (gamma) nuked: containers 1, remaining containers 0, resp indexes 0, users 1, credentials 0, sessions 1, roles 0, permissions 0, role permission maps 0, role assignments 0, role maps 0, credential scopes 0, request history 1",
  "active": true,
  "createdUtc": "2026-12-09T22:06:30.498585Z",
  "lastUpdateUtc": "2026-12-09T22:06:30.498585Z"
}
```

Records are kept `audit.retentionDays` (365) and pruned by the replica holding the `maintenance` lease.

---

## Request history

Every management request and every proxied HTTP request is recorded; a RESP or MCP over TCP connection is one entry
(method `SESSION`, with `sessionCommands` and `sessionDenials`), and so is an accepted WebSocket upgrade (status
`101`). A connection entry is written when the connection closes, and its `durationMs` is how long it was open,
not a request latency; filter by `protocol` or `method=SESSION` to look at them.
Health and readiness probes (`/v1.0/api/health` and `/v1.0/api/ready`, on this port and the REST data port) are
not recorded unless `requestHistory.captureHealthChecks` is true. Credentials are scrubbed before anything is
stored, and data-plane bodies are not captured unless `requestHistory.captureDataPlaneBodies` is true. Entries are
kept `requestHistory.retentionDays`: 30 by default, 60 in the Docker stack (`docker/warden/warden.json`).

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/api/request-history` | `RequestHistory:Read` | `EnumerationResult` of entries, newest first, without headers and bodies |
| `POST /v1.0/api/request-history/enumerate` | `RequestHistory:Read` | Same, with the filters and paging in the body |
| `GET /v1.0/api/request-history/summary` | `RequestHistory:Read` | Time-bucketed counts |
| `GET /v1.0/api/request-history/{id}` | `RequestHistory:Read` | One entry, with redacted headers and any captured bodies |
| `DELETE /v1.0/api/request-history/{id}` | `RequestHistory:Delete` | `204` |
| `DELETE /v1.0/api/request-history` | `RequestHistory:Delete` | `{ "deletedCount": n }` for every match of the filter |

Filters: `tenantId`, `userId`, `method`, `statusCode`, `pathContains` (case-insensitive), `protocol` (`Management`,
`Rest`, `S3`, `WebSocket`, `McpHttp`, `McpTcp`, `Resp`, `Nfs`, `Smb`), `fromUtc` (inclusive), `toUtc` (exclusive), plus
`maxResults`, `skip`, `continuationToken`, `search` (path or URL), and `ordering` (`CreatedDescending` or
`CreatedAscending`; a name ordering is a `400`) on the lists. `POST .../enumerate` takes the same filters and paging
as properties of its body. The summary needs `fromUtc`, `toUtc`, and `bucketMinutes`, and refuses a range of more
than 1000 buckets with `400` ("The range needs 1464 buckets of 60 minutes; at most 1000 are allowed."). A 60-day
range therefore needs `bucketMinutes` of at least 87; with 1440 it is 60 daily buckets. A list or summary while
`requestHistory.enabled` is false answers empty.

A tenant caller sees only its own tenant's entries. Naming another tenant with `tenantId` is a `403`:

```json
{ "error": "Forbidden", "message": "Only system administrators may name another tenant." }
```

These routes are not under `/v1.0/tenants/{tenantGuid}`, so the tenant comes from the caller. A system administrator
sees every tenant unless it passes `tenantId`.

```bash
curl "http://127.0.0.1:9000/v1.0/api/request-history?maxResults=1" -H "x-api-key: $ADMIN_API_KEY"
```

```json
{
  "success": true,
  "maxResults": 1,
  "skip": 0,
  "continuationToken": "req_mxgoike9_FhfPQOchd0S",
  "endOfResults": false,
  "totalRecords": 112,
  "recordsRemaining": 111,
  "totalMs": 2.2095,
  "objects": [
    {
      "id": "req_mxgoike9_FhfPQOchd0S",
      "protocol": "management",
      "method": "GET",
      "path": "/v1.0/audit",
      "url": "/v1.0/audit?maxResults=1&eventType=TenantNuked",
      "statusCode": 200,
      "durationMs": 3.6,
      "sourceIp": "127.0.0.1",
      "requestHeaders": {},
      "requestBodyBytes": 0,
      "requestBodyTruncated": false,
      "responseHeaders": {},
      "responseBodyBytes": 1141,
      "responseBodyTruncated": false,
      "createdUtc": "2026-12-09T22:07:43.03751Z",
      "completedUtc": "2026-12-09T22:07:43.041109Z"
    }
  ]
}
```

An entry made by a tenant principal also carries `tenantId`, `userId`, and `principalName`.
Reading one entry by ID fills `requestHeaders` and `responseHeaders`, with `Authorization` and the other credential
headers shown as `"[redacted]"`.

The summary:

```bash
curl "http://127.0.0.1:9000/v1.0/api/request-history/summary?bucketMinutes=60&fromUtc=2026-12-09T00:00:00Z&toUtc=2026-12-10T00:00:00Z" \
  -H "Authorization: Bearer $TOKEN"
```

```json
{
  "totalCount": 87,
  "totalSuccess": 58,
  "totalFailure": 29,
  "totalConnections": 4,
  "averageDurationMs": 8.40027011494253,
  "buckets": [
    { "bucketStartUtc": "2026-12-09T00:00:00Z", "bucketEndUtc": "2026-12-09T01:00:00Z", "successCount": 0, "failureCount": 0, "connectionCount": 0, "averageDurationMs": 0 }
  ]
}
```

Every bucket in the range is returned, empty ones as zeros. The example shows the first of 24.

| Field | Meaning |
|---|---|
| `totalCount` | Entries in the range, connection entries included |
| `totalSuccess`, `totalFailure` | Entries with a status below 400, and of 400 or above (an accepted WebSocket upgrade, `101`, is a success) |
| `totalConnections` | Connection entries in the range: RESP and MCP over TCP connections (`SESSION`) and accepted WebSocket upgrades (`101`) |
| `averageDurationMs` | Average request latency over the entries that are not connections; `0` when there are none |
| `buckets[].successCount`, `buckets[].failureCount` | The bucket's entries, connection entries included |
| `buckets[].connectionCount` | The bucket's connection entries |
| `buckets[].averageDurationMs` | The bucket's average request latency, connections left out; `0` when it has no requests |

Connection entries are left out of the averages because their duration is how long the connection stayed open: a
RESP client that holds a connection for an hour would otherwise add an hour to the average. A filter that matches
only connections (`protocol=Resp`, say) answers `averageDurationMs` of `0`. The time Warden spends on each command
of a connection, by stage, is the `warden_request_duration_seconds` histogram (see `docs/WARDEN.md`), not
request history.

---

## Containers

The registry of the tenant's frontend containers and their backend names. Creating and deleting containers happens
on the data plane (`PUT` and `DELETE /v1.0/containers/...` on the REST port, S3 `CreateBucket` and `DeleteBucket`,
or a RESP `SELECT` of an index or name the tenant has not used); these routes read the registry and do what only an operator should.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/tenants/{tenantGuid}/containers` | `Container:Read` on at least one container; rows the caller cannot read are dropped | `EnumerationResult<ContainerRegistryEntry>` |
| `POST /v1.0/tenants/{tenantGuid}/containers/enumerate` | Same | Same |
| `GET /v1.0/tenants/{tenantGuid}/containers/{containerGuid}` | `Container:Read` on it | ContainerRegistryEntry |
| `PUT /v1.0/tenants/{tenantGuid}/containers/{containerGuid}/resp-index` | `Container:Update` on it | ContainerRegistryEntry |
| `PUT /v1.0/tenants/{tenantGuid}/containers/{containerGuid}/file-access` | `Container:Update` on it | ContainerRegistryEntry |
| `POST /v1.0/tenants/{tenantGuid}/containers/adopt` | System administrators | `201` ContainerRegistryEntry |
| `POST /v1.0/tenants/{tenantGuid}/containers/{containerGuid}/release` | System administrators | `204` |
| `GET /v1.0/containers/findings` | System administrators | `EnumerationResult<ReconcileFinding>` |

```json
{
  "id": "wct_mxgoebo7_pT2m6xXcFPU",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "name": "reports",
  "backendName": "wx-0mxgoebo7shfoandq0fd",
  "createdBy": "usr_mxgodfiq_0RBmoxlnfur",
  "state": "active",
  "respIndex": 3,
  "fileAccess": { "nfs": true, "smb": true, "readOnly": false },
  "active": true,
  "createdUtc": "2026-12-09T22:04:25.111138Z",
  "lastUpdateUtc": "2026-12-09T22:04:25.112113Z"
}
```

`state` is `provisioning`, `active`, or `deleting`. `respIndex` appears when the container holds one of the
tenant's RESP database indexes. When paging the list as a caller without a bypass, `totalRecords` counts the
tenant's containers, not only those you can read; page by `continuationToken` and stop at `endOfResults`.

### RESP index

`PUT .../resp-index` with `{ "index": 3 }` maps the tenant's RESP database 3 to this container, so `SELECT 3`
reaches it; `{ "index": null }` clears the mapping. It changes only the tenant's mapping and never reaches a controller.
An index outside 0 to `namespace.respDatabasesPerTenant - 1` is `400 IndexOutOfRange`; an index another container
holds is `409 IndexInUse`. The REST data port's `PUT /v1.0/containers/{name}/resp-index` does the same by name.

### File access

`PUT .../file-access` says how NFS and SMB clients may use the container. The body has at least one of `nfs`, `smb`, and
`readOnly`; fields left out keep their values, and an unknown member is `400 BadRequest`. A new container is offered over both, to read and write by role.

```json
{ "smb": false, "readOnly": true }
```

With `nfs` or `smb` false the container is not offered over that protocol. With `readOnly` true every NFS and SMB client may only
read it, administrators included. Neither ever grants anything: the tenant's settings and the caller's role still decide. REST,
S3, and the other surfaces are not affected. Clients that are connected, on every Warden, follow within seconds
([NFS](WARDEN_NFS.md#containers), [SMB](WARDEN_SMB.md#shares-and-tenants)).

`TenantAdmin` can change it, and `ContainerAdmin` for its container; viewers and editors get `403`. A principal without
any role cannot, also when `rbac` lets such principals through elsewhere. Audited as `ContainerFileAccessUpdated`.
A clone or a restored backup is a new container and starts offered over both.

### Adopt and release

Adoption maps a PepperX container that existed before Warden (made through a plain stack, say) into a tenant under
a frontend name. The body is `ContainerAdoptRequest`:

```bash
curl -X POST http://127.0.0.1:9000/v1.0/tenants/ten_mxgodfhy_CXurpQqrgZ9/containers/adopt \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"backendName":"legacy-logs","name":"logs"}'
```

```json
{ "id": "wct_mxgoebra_nb95ooieR0v", "tenantId": "ten_mxgodfhy_CXurpQqrgZ9", "name": "logs", "backendName": "legacy-logs", "createdBy": "adm_default", "state": "active", "active": true, "createdUtc": "2026-12-09T22:04:25.222093Z", "lastUpdateUtc": "2026-12-09T22:04:25.222093Z" }
```

| Refusal | Answer |
|---|---|
| A frontend name that breaks PepperX's naming rules (3 to 63 lowercase letters, digits, or hyphens) | `400 InvalidName` |
| A reserved backend name (`wx-system-*`, or `namespace.reservedNames`) | `400 ReservedName` |
| No such backend container on the controllers | `404 BackendContainerNotFound` |
| A caller that is not a system administrator | `403 AuthorizationDenied`, with `details` like every other denial |

Release removes the container from the tenant and keeps the backend container and its data. A released `wx-`
container shows up in the findings as `orphaned`.

### Findings

The reconciler runs on the replica holding the `reconciler` lease every `namespace.reconcileIntervalSeconds` (60).
`GET /v1.0/containers/findings` returns what the last pass found; `?refresh=true` runs a pass first.

```json
{ "kind": "orphaned", "backendName": "wx-0mxgonq2tapoqqalcke7", "detectedUtc": "2026-12-09T22:11:43.702423Z" }
```

`kind` is one of `orphaned` (a `wx-` backend container with no mapping), `missingBackend` (a mapping whose backend
container is gone), `provisionCompleted`, `provisionRolledBack`, `deleteCompleted`, or `deleteRolledBack` (an
interrupted create or delete the reconciler finished or undid). The reconciler never deletes backend data.

---

## Protection policies

Protection policies belong to PepperX: copies or erasure coding, and how far apart the shards are (see
[STORAGE.md](STORAGE.md)). A system administrator creates them on the REST data port
(`/v1.0/admin/storage/policies`) and decides here which tenants may choose them. A new policy is published to nobody.

| Route | Needs | Answers |
|---|---|---|
| `GET /v1.0/protection-policies/{policyId}/publication` | System administrators | ProtectionPolicyPublicationResponse |
| `PUT /v1.0/protection-policies/{policyId}/publication` | System administrators | ProtectionPolicyPublicationResponse |
| `GET /v1.0/tenants/{tenantGuid}/protection-policies` | `Container:Read` on at least one container | `EnumerationResult<TenantProtectionPolicy>` |
| `POST /v1.0/tenants/{tenantGuid}/protection-policies/enumerate` | Same | Same |

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/protection-policies/pol_mz1kb03e_Jx6Vd9MqC1s/publication \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"scope":"tenants","tenantIds":["ten_mxgodfhy_CXurpQqrgZ9"]}'
```

```json
{ "policyId": "pol_mz1kb03e_Jx6Vd9MqC1s", "policyName": "archive", "scope": "tenants", "tenantIds": ["ten_mxgodfhy_CXurpQqrgZ9"] }
```

`scope` is `none`, `all` (every tenant, later ones included), or `tenants` with 1 to 1000 `tenantIds`. The `PUT` replaces
the publication and writes a `ProtectionPolicyPublished` audit record. Containers that follow a policy keep it when it is
no longer published. A tenant that does not exist, or `tenantIds` with another scope, is `400`; a policy PepperX does not
have is `404`; `503 BackendUnavailable` means PepperX did not answer.

A tenant sees what a policy does, and nothing about storage nodes, hosts, or other tenants:

```json
{ "id": "pol_mz1kb03e_Jx6Vd9MqC1s", "name": "archive", "scheme": "erasureCoding", "dataShards": 4, "parityShards": 2, "failureDomainLevel": "host", "storageOverhead": 1.5, "isDefault": false, "available": true }
```

The list is ordered by name; `search` matches a part of the name. `available` is `false` while the storage cannot hold the
policy. The choice itself is made on the data plane: see
[Protection of a tenant's containers](WARDEN.md#protection-of-a-tenants-containers).

---

## Settings and restart

System administrators only.

| Route | Answers |
|---|---|
| `GET /v1.0/settings` | The running settings, with secrets redacted, plus `overriddenFields` |
| `PUT /v1.0/settings` | `SettingsUpdateResult` |
| `POST /v1.0/restart` | `202`, then the process drains and exits with code 3 |

`GET` returns the same document as `warden.json`, with `auth.tokenEncryptionKey`, `auth.secretEncryptionKey`,
`auth.previousTokenEncryptionKeys`, `auth.adminApiKeys`, `database.password`, `bootstrap.administratorPassword`, and
every listener's `pfxCertificatePassword` (management and data plane) replaced by `"[redacted]"`, and
`overriddenFields` listing the fields set from environment variables.

`PUT` takes a partial document in the same shape: only the properties you send change. A `"[redacted]"` value keeps
the current value, so you can send back what `GET` returned. Validation happens before anything changes: one bad
field and nothing is applied.

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/settings -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"requestHistory":{"retentionDays":14},"backend":{"healthCheckIntervalMs":3000},"dataPlane":{"rest":{"port":18100}}}'
```

```json
{
  "settings": { "management": { "...": "..." }, "...": "the running settings, redacted" },
  "appliedLive": [ "RequestHistory.RetentionDays" ],
  "restartRequired": [ "DataPlane.Rest.Port", "Backend.HealthCheckIntervalMs" ],
  "warnings": [],
  "persisted": true
}
```

`appliedLive` lists the fields in effect now: `management.corsOrigins`, `requestHistory.retentionDays`,
`audit.retentionDays`, the `scripting` and `shutdown` sections, and data-plane fields the embedded Switchboard accepts without
reopening a listener, which include the whole `dataPlane.s3Protocol` section (`baseDomains`, `postObjectEnabled`,
`verifyChunkSignatures`, `regions`, and the rest), read by the S3 data plane on every request. Everything else is in `restartRequired`: it is saved to `warden.json` (`persisted: true`) and
takes effect at the next start, and `GET` keeps showing the running value until then. A field that an environment
variable overrides gets a warning, because the saved value is used only once the variable is removed.

A failed update is a `400` with one entry per bad field:

```json
{
  "error": "InvalidSettings",
  "message": "The settings were not changed: 1 field(s) are invalid.",
  "requestId": "221c5c3b-126b-4c8f-9a14-61c4c2d53134",
  "details": [ { "field": "RequestHistory.RetentionDays", "message": "RetentionDays must be between 1 and 3650." } ]
}
```

A new key that is not base64 of 32 bytes is refused the same way, with `field` set to `Auth`. A body that is not a
JSON object is a `400 BadRequest`. A field inside a nested section is named in full, for example
`DataPlane.S3Protocol.BaseDomains`.

An NFS or SMB port that another listener of Warden uses is refused too, naming both settings, because Warden would not start
with it. Of `dataPlane.nfs` and `dataPlane.smb`, only `serverHostnames` applies live.

### S3 data plane settings

`dataPlane.s3Protocol` holds the S3 data plane's settings, the same object as in `warden.json`
([WARDEN.md](WARDEN.md), [S3_API.md](S3_API.md#through-warden)). The dashboard edits it in the S3 card of System >
Settings.

| Field | Default | Meaning |
|---|---|---|
| `regions` | `["us-west-1"]` | Regions accepted in the SigV4 credential scope |
| `service` | `s3` | Service accepted in the credential scope |
| `clockSkewSeconds` | `900` | Allowed clock difference, 1 to 3600 |
| `maxPresignedExpirySeconds` | `604800` | Longest `X-Amz-Expires`, 1 to 604800 |
| `listBufferLimitBytes`, `errorBufferLimitBytes`, `deleteObjectsBodyLimitBytes` | 8 MiB, 64 KiB, 4 MiB | Response and request buffer limits |
| `baseDomains` | `[]` | Shared base domains for virtual-hosted requests (`{bucket}.{domain}`); normalized (lowercase, no leading `*.`, no trailing dot); an entry that is not a domain name is `400 InvalidSettings` with `field` `DataPlane.S3Protocol.BaseDomains`. `PEPPERX_WARDEN_S3_BASE_DOMAINS` overrides it |
| `postObjectEnabled` | `true` | Accept browser-based POST uploads; `false` refuses them with `403 AccessDenied`, audited. `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED` overrides it |
| `verifyChunkSignatures` | `true` | Verify the chunk and trailer signatures of a signed streaming upload (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, `-TRAILER`) as it is forwarded, each chunk held until it verifies; a bad signature is `403 SignatureDoesNotMatch`, audited, and nothing is stored. `false` checks only the seed signature. `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES` overrides it |

```bash
curl -X PUT http://127.0.0.1:9000/v1.0/settings -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"dataPlane":{"s3Protocol":{"baseDomains":["s3.example.com"],"postObjectEnabled":false}}}'
```

The whole section applies live on a running data plane (`appliedLive`).

The OpenAPI document describes the settings as the `WardenSettings` schema (every section, built from the settings
classes, plus `overriddenFields`), which `GET` answers and `PUT` takes in part; `dataPlane.s3Protocol` is the
`S3Options` schema, with a description on each field.

`POST /v1.0/restart` answers `202` with no body, records a `restartRequested` audit event, and a quarter of a second
later starts the same drain as `SIGTERM`: readiness goes to `503`, the replica waits `shutdown.readinessGraceMs`, and
the process exits with code 3. Something outside Warden (Docker's restart policy, systemd) must start it again; run
by hand, it simply stops.

---

## Proxy

The PepperX controllers behind Warden, as the embedded Switchboard sees them, and the Warden replicas that share the
database. System administrators only: a tenant administrator gets `403` with `"reason": "system administrators only"`,
like every other system route.

| Route | Answers |
|---|---|
| `GET /v1.0/proxy/nodes` | `EnumerationResult<ProxyNode>` |
| `GET /v1.0/proxy/instances` | `EnumerationResult<WardenInstance>` |
| `POST /v1.0/proxy/nodes/{nodeId}/drain` | ProxyNode, after the drain is recorded |
| `POST /v1.0/proxy/nodes/{nodeId}/undrain` | ProxyNode, after the drain is removed |

Both lists come back in the standard paged result and take `maxResults` and `skip`. The counts in them (requests in
flight, TCP sessions, WebSocket connections) belong to the replica that answered, which names itself in
`reportedBy`. Behind the edge, two calls in a row can land on two replicas and show two different sets of numbers.
To see every replica's view, ask each one on its own management port; `docker/warden/rolling-restart.sh` does that
with `docker exec`.

### Controllers

A controller is one address that `backend.nodeHostname` resolves to, or, with a static list (`backend.nodes`,
[WARDEN.md](WARDEN.md#a-static-controller-list)), one listed controller, whose `id` is its `name` and whose `hostname` is its
configured host. Each controller has an instance of every data-plane origin (`node-rest`, `node-s3`, `node-ws`,
`node-mcp-http`, `node-mcp-tcp`, `node-resp`; a listed controller's instances are `node-rest@{name}` and so on), and every
surface takes its health from REST, so a controller is healthy or not as a whole:

```bash
curl http://127.0.0.1:9000/v1.0/proxy/nodes -H "x-api-key: $ADMIN_API_KEY"
```

```json
{
  "success": true,
  "maxResults": 100,
  "skip": 0,
  "endOfResults": true,
  "totalRecords": 1,
  "recordsRemaining": 0,
  "totalMs": 0,
  "objects": [
    {
      "id": "127.0.0.1",
      "hostname": "127.0.0.1",
      "port": 18000,
      "present": true,
      "healthy": false,
      "draining": false,
      "drainRequested": false,
      "lastCheckUtc": "2026-12-10T01:38:24.566401Z",
      "lastError": "Connection refused (127.0.0.1:18000)",
      "inFlightRequests": 0,
      "tcpConnections": 0,
      "webSocketConnections": 0,
      "idle": true,
      "surfaces": [
        { "origin": "node-rest", "instance": "node-rest@127.0.0.1", "port": 18000, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 },
        { "origin": "node-s3", "instance": "node-s3@127.0.0.1", "port": 18001, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 },
        { "origin": "node-ws", "instance": "node-ws@127.0.0.1", "port": 18002, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 },
        { "origin": "node-mcp-http", "instance": "node-mcp-http@127.0.0.1", "port": 18003, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 },
        { "origin": "node-mcp-tcp", "instance": "node-mcp-tcp@127.0.0.1", "port": 18004, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 },
        { "origin": "node-resp", "instance": "node-resp@127.0.0.1", "port": 16379, "healthy": false, "draining": false, "inFlightRequests": 0, "tcpConnections": 0 }
      ],
      "reportedBy": "joels-mbp-dbad413f"
    }
  ]
}
```

That capture is from a replica whose controller was stopped, which is why `healthy` is false and `lastError` is set.
`port` is the controller's REST port. `present` is false for a controller that is drained in the database but no longer resolves (or, with `backend.nodes`, is no longer listed)
(its address changed after a restart, say); undrain it to remove the record. `draining` says the controller takes no new
work on this replica, whether drained through Warden or leaving the DNS answer; `drainRequested` says a drain is
recorded in the database. `idle` is true when nothing is in flight to the controller on this replica. `drainStartedUtc` and
`drainDeadlineUtc` appear while a drain is recorded. Without a running data plane the list is empty.

### Instances

Every replica renews a heartbeat lease every 10 seconds, and the list is read from those rows:

```json
{
  "id": "joels-mbp-dbad413f",
  "hostname": "joels-mbp",
  "version": "0.6.0",
  "self": true,
  "alive": true,
  "draining": false,
  "startedUtc": "2026-12-10T01:38:20.570203Z",
  "lastHeartbeatUtc": "2026-12-10T01:38:20.570203Z",
  "expiresUtc": "2026-12-10T01:38:50.570203Z",
  "leases": [ "maintenance", "reconciler" ]
}
```

`self` marks the replica that answered this request. Behind a load balancer, the controller list and this list can be
answered by different replicas, so a client that shows both should mark the replica named by a controller's `reportedBy`
rather than trust `self` (the Warden dashboard does). Every replica publishes its `version` with its heartbeat, so the
list carries every replica's version; it is null only for a replica running a build that does not publish it.

`alive` holds until the heartbeat expires, 30 seconds after the last renewal. A replica that stops without shutting
down (killed, or its container recreated, which gives it a new ID because the ID is the host name plus a random
suffix) stays listed with `alive` false for 60 more seconds and is then removed, with its version and shutdown rows;
one that shuts down gracefully leaves the list at once. `draining` means the replica is shutting down; a drain made on
the edge Switchboard is not visible to Warden. `leases` lists the singleton jobs the replica holds right now.

### Drain and undrain

`{nodeId}` is the controller's address (`10.0.0.7`) or any of its instance names (`node-rest@10.0.0.7`); with
`backend.nodes`, the controller's name (`node-1`) or any of its instance names (`node-rest@node-1`). Draining a controller
stops new requests and connections to it on every surface; requests in flight finish. The drain is stored in Warden's
database, so every replica applies it: the one that answered at once, the others at once when the shared state
container is reachable (they hear it on the `wx.proxy` channel), and otherwise on their next maintenance tick, within
10 seconds.

```bash
curl -X POST http://127.0.0.1:9000/v1.0/proxy/nodes/127.0.0.1/drain -H "x-api-key: $ADMIN_API_KEY"
```

The answer is the controller, now with `"draining": true`, `"drainRequested": true`, `drainStartedUtc`, and
`drainDeadlineUtc`, and every surface reporting `"draining": true`. The deadline is the drain start plus
`shutdown.drainTimeoutMs` (30 seconds by default). Each replica hands that one deadline to its embedded Switchboard,
which at the deadline closes the WebSockets to the controller with code `1001`, closes TCP sessions (RESP, MCP over TCP),
and moves MCP session pins; the clients reconnect to another controller. An undrain before the deadline cancels the closes.

Before stopping the controller, poll `GET /v1.0/proxy/nodes` on every replica until the controller shows `"idle": true`.
Undrain when it is back; the controller rejoins rotation once its health check passes. Both routes are audited
(`nodeDrained`, `nodeUndrained`).

| Refusal | Answer |
|---|---|
| A controller this replica does not know | `404 NotFound`, `"No node 10.9.9.9 is known to this replica."` |
| No data plane running on this replica | `503 DataPlaneUnavailable` |
| A caller that is not a system administrator | `403 AuthorizationDenied` |

---

## See also

- [`WARDEN.md`](WARDEN.md): what Warden is, identity, roles, authentication, accounting, and configuration
- [`REST_API.md`](REST_API.md#through-warden): PepperX's REST API through Warden's data port
- [`S3_API.md`](S3_API.md#through-warden) and [`RESP_API.md`](RESP_API.md#through-warden): S3 and RESP through Warden
- [`postman/PepperX.Warden.postman_collection.json`](../postman/PepperX.Warden.postman_collection.json): every route in this file, runnable with Newman
- [`archive/WARDEN_PLAN.md`](../archive/WARDEN_PLAN.md): decisions D1 to D18 and the work items
