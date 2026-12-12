# Postman collection

338 requests covering the PepperX REST API (280, in the **REST** folder) and its S3 surface (58, in
**S3**), grouped by concern.
Every request has `pm.test` assertions, so the whole collection runs clean in
[Newman](https://github.com/postmanlabs/newman), and every request carries a description of the
behavior it shows: why object keys are a query parameter, why deletes wait, why `null` and
`ClearObject` mean different things, how a structured value differs from a string.

## Import

1. Postman, **Import**, then select both files:
   - `PepperX.postman_collection.json`
   - `PepperX.postman_environment.json`
2. Select the **PepperX (local)** environment.
3. Run **REST > Health > Server info** first. It confirms the endpoint is a PepperX node and records
   the node's mode (`Durable` or `Memory`) in `serverMode`, which later requests use to pick their
   expectations.

## Variables

| Variable | Default | Notes |
|---|---|---|
| `baseUrl` | `http://127.0.0.1:8000` | REST endpoint of the node under test (Durable or Memory mode) |
| `memoryBaseUrl` | `http://127.0.0.1:8100` | REST endpoint of a Memory-mode node (`docker/compose.memory.yaml` publishes it on 8100). Used by the **Memory mode** folder and the backup refusal. Empty: use `baseUrl` when it is a Memory node, otherwise skip those requests. |
| `s3BaseUrl` | `http://127.0.0.1:8001` | S3 endpoint of the node under test |
| `s3AccessKey`, `s3SecretKey`, `s3Region` | `pepperx`, `pepperx`, `us-west-1` | Collection variables: the node's `S3.StaticAccessKey`, `S3.StaticSecretKey`, and `S3.Region` defaults. Any pair works while `S3.AllowAnonymous` is `true` (the default); with `false` the node verifies every signature, so they must match its static credentials |
| `container` | `telemetry` | Container used throughout. Use a throwaway name: the run deletes it. |
| `objectKey` | `metrics/cpu.json` | Object key. URL-encode reserved characters. |
| `serverMode` | *(set by Server info)* | `Durable` or `Memory`. Set it yourself to force the expectations. |
| `allowRestart` | `false` | `true` lets **Memory mode > Restart with confirmation** end the Memory node process |
| `requestId` | *(captured)* | A request-history record id, captured by **Request history > List requests** |
| `analyticsFrom`, `analyticsTo`, `analyticsMonthAgo` | *(set)* | Window bounds the Analytics custom-window and too-many-points requests set before they run |
| `analyticsCaptureKeys` | *(captured)* | `Analytics.CaptureKeys`, captured by **Analytics > Catalog** for the top-keys check |
| `analyticsCapacityGauge` | *(set)* | `MemoryUsedBytes` or `DatabaseBytes`, set from `serverMode` by **Analytics > Gauges: capacity** |

Upload ids, part ETags, backup ids, key versions, object version IDs (`versionId1`, `versionId2`,
`deleteMarkerVersionId`, `restoredVersionId`), and sketch envelopes are captured into collection
variables by the requests that produce them, so nothing needs pasting by hand.

## Folders

**REST** runs in this order: Health, Containers, Objects, Search, Data types, Redis 8 types and
search, Backups, Admin, Request history, Analytics, Multipart, Binary and empty keys, Versioning,
Memory mode, Cleanup. The destructive deletes live in **Cleanup** at the end (which also empties the container
with `FLUSHDB` through the command interface), so running straight through does not delete what
later folders depend on.

- **Data types**: write and read the JSON envelope of each core type (hash, list, set, sorted set,
  stream, and a geo key), member paging with `offset` and `count`, enumeration and search by value
  type, the empty-envelope delete, malformed envelopes (`400 InvalidValueEnvelope`), `/command` for
  every family (strings, bits, HyperLogLog, keys, hashes with field expiry, lists, sets, sorted sets,
  geo, streams with consumer groups), command errors (`CommandError`, `CommandNotAllowed`), and
  `/transaction` committing, aborted by a watched version, and discarded with `EXECABORT`.
- **Redis 8 types and search**: JSON, Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and
  vector sets, each written and read as an envelope (the opaque sketches are created with commands,
  read, and written back to a copy that must answer the same way); keyless commands (`JSON.MGET`,
  `TS.MGET`, `FT.*`) without `?key=`; `FT.CREATE`, `FT.SEARCH`, `FT.AGGREGATE`, `GET /indexes`,
  `GET /indexes/{name}`, and `FT.DROPINDEX`. Search indexes live in RESP database 0, as in Redis, and
  the main container claims RESP index 5, so the search requests run in their own container,
  `{{container}}-search` (created and deleted by the folder); one request shows `FT.CREATE` refused
  in the main container with Redis's `Cannot create index on db != 0`.
- **Backups**: create (sync and async), list, read, restore into a new container, delete, and the
  `409 NotSupportedInMode` refusal on a Memory node. On a Memory `baseUrl` the requests that need a
  backup id are skipped.
- **Binary and empty keys**: a key that is not valid UTF-8 through the command interface
  (`KeyBase64` in the body, `?keyBase64=`, a `KEYS` reply with `"ReplyEncoding": "Base64"`), `Key`
  and `KeyBase64` naming different bytes and invalid base64 refused with `400` (the same bytes in both
  are accepted), the empty key with `"Key": ""` and a null `Key` running keyless, a transaction watching a binary key (committed and aborted), object
  write, read, and metadata with `?keyBase64=` (standard and URL-safe) and with `?key=` octets
  (`bo%2F%FF`), the object routes refusing the empty key with `400` ("The empty key is reachable only
  over RESP and the command interface."), and a listing showing `Key` null plus `KeyBase64` and
  `"Key": ""`. The folder deletes the keys it writes. It needs a server with binary key support
  (0.2.0, Phase M24); an older build fails these requests.
- **Versioning**: object versioning in its own container, `{{container}}-versions` (see
  [VERSIONING.md](../docs/VERSIONING.md)): the versioning state read and enabled, two writes whose
  `x-pepperx-version-id` is captured into `versionId1` and `versionId2`, the container's version
  counters, `GET /versions` and `POST /versions/enumerate` (a truncated page with its next markers),
  a version read by ID (`GET`, `HEAD`, and metadata), an invalid version ID (`400`), a delete that
  leaves a marker (`x-pepperx-delete-marker`, captured into `deleteMarkerVersionId`), the deleted key
  (`404`), the marker read by ID (`405`) and its metadata, the undelete by deleting the marker,
  `POST /object/restore` of version 1 as a new current version, a permanent delete of version 2 and
  its `404 NoSuchVersion`, a hash written twice whose older version (captured from the listing into
  `structuredVersionId1`) reads by ID as its JSON envelope, retention read, set, refused out of range (`400`), and cleared, suspend, a
  `null` version written while suspended, the refused return to `Unversioned`
  (`400 InvalidVersioningTransition`), and the container deleted with `force=true`. It runs on its
  own and in either mode.
- **Memory mode**: health and stats mode, memory statistics (keys by type, per-container usage) and
  top keys filtered by container and value type, the same routes on a Durable node (`200` with
  `Applicable: false`, and `409 NotSupportedInMode` for `PUT /admin/memory`), a live eviction policy
  and limit change through settings (`AppliedLive`) and a sampling change through
  `PUT /admin/memory` (the folder restores the values it read), a `507 InsufficientStorage` write
  over a 16 MiB limit, cache `Applicable: false`, rehydrate refused, and restart without and (last,
  only with `allowRestart`) with `confirmDataLoss`. It runs against `memoryBaseUrl`; it changes that
  node's settings file.
- **Admin**: statistics with `KeysByType`, `Snapshots`, and `Backups`; settings with the `Memory`,
  `StructuredValues`, and `RespDataTypes` blocks; a partial update that writes back the values it
  read and reports `AppliedLive` and `RestartRequired`; an out-of-range update refused with `400`.

- **Analytics**: the built-in analytics routes under `/v1.0/admin/analytics` (see
  [ANALYTICS.md](../docs/ANALYTICS.md)): the catalog, a series for each metric over each preset range
  (requests over the last hour, errors over the day, latency with time to first byte over the week,
  throughput over the month), a custom `fromUtc`/`toUtc` window, breakdowns by operation and by
  status code, the latency histogram, connection and capacity gauges (the capacity gauge is
  `MemoryUsedBytes` or `DatabaseBytes` by mode), the live view, slow requests, top keys (checked
  against the catalog's `CaptureKeys`), the `400` cases (range together with a window, more than
  1,000 points, an unknown metric), and reset without and then with `confirm=true`. The reset is
  last in the folder because it clears what the other requests read. Every request has a saved
  example written from the M25 contract; until a node serves these routes they answer `404`.

The **S3** folder mirrors the S3-compatible surface (`{{s3BaseUrl}}`): Buckets, Objects, Multipart,
Versioning, then its own Cleanup. **Versioning** uses its own bucket, `{{container}}-s3versions`:
`PutBucketVersioning` and `GetBucketVersioning`, two `PutObject` versions, `ListObjectVersions`,
`GetObject` by version ID, a hash envelope put twice whose older version `GetObject` returns by ID as
its envelope (both hash versions are then removed), a `DeleteObject` that adds a delete marker (`x-amz-delete-marker`),
`HeadObject` answering `404` with the marker header, the marker read by ID (`405`), the undelete,
`DeleteObjects` with a `VersionId`, the lifecycle subset put, read (and read back over REST as
retention), refused (`501` for a `Transition` rule), and deleted, a versioning configuration without
a `Status` (`400`), suspend, and the bucket deleted.

Data types and Redis 8 types and search each start with **Create container (when missing)**, so
they also run on their own. Backups reads values Data types wrote, so run Data types first.

## Newman

`tests/newman.sh` (and `tests\newman.bat` on Windows) runs the collection against nodes that are
already running and exits non-zero on any failure. It uses `newman` from `PATH`, or `npx newman@6`.

```bash
# A Durable node, plus a Memory node for the Memory mode folder
tests/newman.sh http://127.0.0.1:8000 --memory-endpoint http://127.0.0.1:8100

# A Memory node alone: Durable-only requests are skipped, the Memory mode folder runs against it
tests/newman.sh http://127.0.0.1:8100

# One folder
tests/newman.sh http://127.0.0.1:8000 --folder "Data types"

# The Analytics folder alone (T-PST-07), and against a Memory node (T-PST-08)
tests/newman.sh http://127.0.0.1:8000 --folder "Analytics"
tests/newman.sh http://127.0.0.1:8100 --folder "Analytics"
```

The script derives the S3 endpoint from the REST port (+1) unless `--s3-endpoint` is given, and
creates a throwaway container named `newman-<time>-<pid>` unless `--container` is given. Anything
after `--` goes to Newman unchanged, for example `-- --reporters cli,json`.

## A warning worth repeating

PepperX has no authentication. Every request in this collection works against any node you can
reach, including the ones marked DESTRUCTIVE. There is no confirmation step and no undo.

## Staying current

The live contract is `{{baseUrl}}/openapi.json`, with Swagger UI at `{{baseUrl}}/swagger`. If this
collection and the OpenAPI document disagree, the document is authoritative: the server generates it
from the same route definitions it serves.

## PepperX.Warden collection

`PepperX.Warden.postman_collection.json` (162 requests in 21 folders) and
`PepperX.Warden.postman_environment.json` cover the
Warden management API ([docs/WARDEN_REST_API.md](../docs/WARDEN_REST_API.md)), the token routes on
both ports, node status and drain refusals, and one container create through Warden's REST data
port, followed by object versioning on that container: the `ObjectVersion:Delete` permission
(granted and denied in **Permissions**, absent from an `Editor`'s effective permissions), and an
`Editor` refused a permanent version delete (`403`) that the tenant administrator then makes. Unlike the node, Warden authenticates everything, so the collection uses a bearer token at the
collection level. Its pre-request script signs in as `adminEmail` and `adminPassword` when `token`
is empty and refreshes the token when under a minute is left (administrator tokens live 15 minutes).
Requests that show what another caller may do (a tenant administrator, a credential, the API key)
set their own auth.

| Variable | Default | Notes |
|---|---|---|
| `baseUrl` | `http://127.0.0.1:9000` | Warden's management port |
| `restUrl` | `http://127.0.0.1:8000` | Warden's REST data port |
| `adminEmail` | `admin@pepperx` | The bootstrap administrator (Warden's default) |
| `adminPassword` | `password` | Warden's default bootstrap password; change it to match a server where it was changed or set with `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` |
| `adminApiKey` | *(empty)* | One of `auth.adminApiKeys`; the API key requests need it |
| `allowRestart` | `false` | `true` lets **Nuke and cleanup > Restart Warden** run; otherwise it is skipped |

Every other variable is captured as the run goes: a `runId` suffix for names, the IDs of what the
run creates, and the tenant administrator's and user's tokens.

The folders run in this order: Health and OpenAPI, Tokens, Accounts, Administrators, Tenants, Users,
Credentials, Sessions, Roles, Permissions, Role permission maps, User role assignments, User role
maps, Credential scope assignments, Effective permissions, Containers, Audit, Request history,
Settings, Proxy, and Nuke and cleanup. A run creates an account, an administrator, and a tenant with two
users, a credential, roles, permissions, grants, and one container, then deletes them; the tenant
nuke at the end deletes the container's data on the nodes. Settings changes are put back.

The run needs a Warden in front of at least one healthy PepperX node (the container create goes
through to a node), and, because the credential requests send `x-secret-key` over plain HTTP,
`security.allowSecretsWithoutTls` set to `true` unless the listeners use TLS. The request with a
wrong password counts toward the failed-login limit (10 in 300 seconds per address), so many runs in
a row from one address can hit `429`.

```bash
npx newman@6 run postman/PepperX.Warden.postman_collection.json \
  -e postman/PepperX.Warden.postman_environment.json \
  --env-var adminPassword="$WARDEN_ADMIN_PASSWORD" --env-var adminApiKey="$WARDEN_ADMIN_API_KEY"
```
