# Postman collection

687 requests covering the PepperX REST API (545, in the **REST** folder) and its S3 surface (142, in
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
3. Run **REST > Health > Server info** first. It confirms the endpoint is a PepperX controller and records
   the controller's mode (`Durable` or `Memory`) in `serverMode`, which later requests use to pick their
   expectations.

## Variables

| Variable | Default | Notes |
|---|---|---|
| `baseUrl` | `http://127.0.0.1:8000` | REST endpoint of the controller under test (Durable or Memory mode) |
| `memoryBaseUrl` | `http://127.0.0.1:8100` | REST endpoint of a Memory-mode controller (`docker/compose.memory.yaml` publishes it on 8100). Used by the **Memory mode** folder, the backup refusal, and the Memory-mode snapshot list. Empty: use `baseUrl` when it is a Memory controller, otherwise skip those requests. |
| `s3BaseUrl` | `http://127.0.0.1:8001` | S3 endpoint of the controller under test |
| `s3AccessKey`, `s3SecretKey`, `s3Region` | `pepperx`, `pepperx`, `us-west-1` | The controller's `S3.StaticAccessKey`, `S3.StaticSecretKey`, and `S3.Region` defaults, in the collection and the environment. Any pair works while `S3.AllowAnonymous` is `true` (the default); with `false` the controller verifies every signature (header, presigned URL, and POST policy), so they must match its static credentials |
| `s3AllowAnonymous`, `s3BaseDomain`, `s3CorsOrigin` | *(captured)* | Captured by **S3 > Buckets > Read the node's S3 settings** from `GET /v1.0/admin/settings`: `S3.AllowAnonymous`, the first `S3.BaseDomains` entry, and an origin `S3.CorsOrigins` allows. Requests whose answer depends on them read them, and the virtual-hosted and preflight requests skip themselves when the controller has no base domain or no CORS origin. Do not set them in an environment: an environment value hides the captured one |
| `s3ChecksumSha256`, `s3ContentMd5` | *(set)* | The base64 SHA-256 and MD5 of the bodies the flexible checksum and `Content-MD5` requests send |
| `container` | `telemetry` | Container used throughout. Use a throwaway name: the run deletes it. |
| `objectKey` | `metrics/cpu.json` | Object key. URL-encode reserved characters. |
| `serverMode` | *(set by Server info)* | `Durable` or `Memory`. Set it yourself to force the expectations. |
| `allowRestart` | `false` | `true` lets **Memory mode > Restart with confirmation** end the Memory controller process |
| `allowStorageChanges` | `false` | `true` runs the **Storage** requests that drain, undrain, and retire a storage node or volume, or execute a rebalance plan. Use a test cluster |
| `allowOrphanPurge` | `false` | `true` runs **Storage > Orphan shards > Purge orphan shards**, which deletes files for good |
| `schedule` | `postman-nightly` | Snapshot schedule name used by the **Snapshots** folder |
| `requestId` | *(captured)* | A request-history record id, captured by **Request history > List requests** |
| `analyticsFrom`, `analyticsTo`, `analyticsMonthAgo` | *(set)* | Window bounds the Analytics custom-window and too-many-points requests set before they run |
| `analyticsCaptureKeys` | *(captured)* | `Analytics.CaptureKeys`, captured by **Analytics > Catalog** for the top-keys check |
| `smbAccountName` | *(set by File sharing)* | The SMB account **File sharing** creates and deletes: `{{container}}-smb` (its last 32 characters) unless the environment sets it |
| `smbShareId` | *(captured)* | The SMB share ID (`shr_...`), captured by **File sharing > Create an SMB share** |
| `fileHoldObjectId`, `fileHoldId` | *(captured)* | The file **File sharing > Create a file to hold** creates, and the ID of the open on it from **List open files and locks** |
| `analyticsCapacityGauge` | *(set)* | `MemoryUsedBytes` or `DatabaseBytes`, set from `serverMode` by **Analytics > Gauges: capacity** |
| `nfsExportId` | *(captured)* | The NFS export **File sharing > Create NFS export** creates; the later requests in that folder read, replace, and delete it. In the environment as well as the collection; the create request sets both |

Upload ids (`partsUploadId` for the two-part upload), part ETags, the conditional-write ETag (`s3CasEtag`),
the `ListBuckets` continuation token (`s3BucketsToken`), backup ids, snapshot names, ids, and tokens (`snapshot`,
`snapshotId`, `snapshotToken`, `safetySnapshotId`, `snapshotObjectKey`), key versions, object version IDs (`versionId1`, `versionId2`,
`deleteMarkerVersionId`, `restoredVersionId`), and sketch envelopes are captured into collection
variables by the requests that produce them, so nothing needs pasting by hand.

## Folders

**REST** runs in this order: Health, Containers, Objects, Search, Data types, Redis 8 types and
search, Backups, Snapshots, Admin, Storage, Request history, Analytics, Multipart, Binary and empty keys, Versioning,
Memory mode, Files, File sharing, Cleanup. The destructive deletes live in **Cleanup** at the end (which also empties the container
with `FLUSHDB` through the command interface), so running straight through does not delete what
later folders depend on.

- **Data types**: write and read the JSON envelope of each core type (hash, list, set, sorted set,
  stream, and a geo key), member paging with `offset` and `count`, enumeration and search by value
  type, the empty-envelope delete, malformed envelopes (`400 InvalidValueEnvelope`), `/command` for
  every family (strings, bits, HyperLogLog, keys, hashes with field expiry, lists, sets, sorted sets,
  geo, streams with consumer groups), command errors (`CommandError`, `CommandNotAllowed`), and
  `/transaction` committing, aborted by a watched version, and discarded with `EXECABORT`. Its folder **Lua scripts** shows that
  `EVAL` is refused by default, turns `Resp.Scripting.AllowOnCommandInterface` on, runs `EVAL`, `EVALSHA`, and a script in a
  transaction, lists the function libraries, and puts the setting back. If you stop it halfway, set that setting yourself.
- **Redis 8 types and search**: JSON, Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and
  vector sets, each written and read as an envelope (the opaque sketches are created with commands,
  read, and written back to a copy that must answer the same way); keyless commands (`JSON.MGET`,
  `TS.MGET`, `FT.*`) without `?key=`; `FT.CREATE`, `FT.SEARCH`, `FT.AGGREGATE`, `GET /indexes`,
  `GET /indexes/{name}`, and `FT.DROPINDEX`. Search indexes live in RESP database 0, as in Redis, and
  the main container claims RESP index 5, so the search requests run in their own container,
  `{{container}}-search` (created and deleted by the folder); one request shows `FT.CREATE` refused
  in the main container with Redis's `Cannot create index on db != 0`.
- **Backups**: create (sync and async), list, read, restore into a new container, delete, and the
  `409 NotSupportedInMode` refusal on a Memory controller. On a Memory `baseUrl` the requests that need a
  backup id are skipped.
- **Snapshots**: take two snapshots of `{{container}}`, page through them with `maxResults=1` by token and by
  `skip`, filter by `kind`, show `maxResults=0` refused with `400` and `maxResults=1001` read as 1000, page each
  list through its `POST .../enumerate` form, list every container's snapshots with
  `container` and `containers`, list and read the snapshot's objects (with `x-pepperx-snapshot`), read the
  space split, roll back (taking a safety snapshot), restore a key into `{{container}}-snaprestore`, clone the
  snapshot (`Wait`) and the live container, read clone status and lineage, put, list, read, and delete a
  schedule, preview a rollback and a schedule, and delete what it made. The last request lists the snapshots of `memoryBaseUrl`.
  It works in both modes, and needs the Containers and Objects folders to have run.
- **Binary and empty keys**: a key that is not valid UTF-8 through the command interface
  (`KeyBase64` in the body, `?keyBase64=`, a `KEYS` reply with `"ReplyEncoding": "Base64"`), `Key`
  and `KeyBase64` naming different bytes and invalid base64 refused with `400` (the same bytes in both
  are accepted), the empty key with `"Key": ""` and a null `Key` running keyless, a transaction watching a binary key (committed and aborted), object
  write, read, and metadata with `?keyBase64=` (standard and URL-safe) and with `?key=` octets
  (`bo%2F%FF`), the object routes refusing the empty key with `400` ("Keys must be file paths, so the empty
  key is refused on every protocol."), and a listing showing `Key` null plus `KeyBase64` and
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
  top keys filtered by container and value type, the same routes on a Durable controller (`200` with
  `Applicable: false`, and `409 NotSupportedInMode` for `PUT /admin/memory`), a live eviction policy
  and limit change through settings (`AppliedLive`) and a sampling change through
  `PUT /admin/memory` (the folder restores the values it read), a `507 InsufficientStorage` write
  over a 16 MiB limit, cache `Applicable: false`, rehydrate refused, and restart without and (last,
  only with `allowRestart`) with `confirmDataLoss`. It runs against `memoryBaseUrl`; it changes that
  controller's settings file.
- **Admin**: statistics with `KeysByType`, `Snapshots`, and `Backups`; settings with the `Memory`,
  `StructuredValues`, `RespDataTypes`, and `Scripting` blocks; a partial update that writes back the values it
  read and reports `AppliedLive` and `RestartRequired`; an out-of-range update refused with `400`. Then settings for the
  whole cluster: one set with `?scope=cluster` to the value that it has, the settings of the cluster and the state of each
  controller, the same setting refused on one controller (`409 Conflict`), its release, and a second release (`404`). If you
  stop it halfway, run **Release a setting of the cluster**. A setting that the cluster had before stays set. On a Memory
  controller the first two are `409 NotSupportedInMode` and the others are skipped. Last, the keys the 0.7.0 migration
  renamed because they could not be file paths ([REST_API.md](../docs/REST_API.md#key-renames)): the GET list, the same
  list as CSV (`Accept: text/csv`), and the POST enumerate form. A Memory controller lists none.
- **Storage**: storage administration ([REST_API.md](../docs/REST_API.md#storage)): health and cluster members, storage nodes, volumes,
  protection policies, the protection of a container, storage jobs, unreadable objects, orphan shards, and rebalance plans. Every list has a request for the first page, one
  for the next page (with the captured `ContinuationToken`, skipped when there is none), and the `POST .../enumerate` form;
  volumes also page with `skip`, fullest first. It shows `409 PolicyUnsatisfiable` with its `Context`, a purge and a delete of the default
  policy refused, and queries that are `400`. It works in its own container, `{{container}}-storage`, and deletes it and its policy
  again. On a Memory controller the reads run, and the changes are `409 NotSupportedInMode` or skipped.
- **Jobs**: background jobs of every kind under `/v1.0/admin/jobs` ([REST_API.md](../docs/REST_API.md#jobs)): the GET list
  (with the filters `kind`, `state`, `container`, `tenantId`, `parentJobId`, `scheduleId`, and the dates as disabled query
  parameters) and its next page, the `POST .../enumerate` form and an unknown member refused with `400`, the summary, the kind
  registry, a job read (skipped when there is none) and an unknown one (`404`), the schedules (list and read of
  `{{jobSchedule}}`, default `expiry-sweep`), a change of its interval, a reset to its defaults, a change with both an interval and
  a cron expression refused with `400`, a run of the schedule (`202`), a cancel of that run (`200`, or `409` when it already
  ended), a retry of it (`409` unless it failed), and the liveness loops. It works in Durable and Memory mode.

- **Analytics**: the built-in analytics routes under `/v1.0/admin/analytics` (see
  [ANALYTICS.md](../docs/ANALYTICS.md)): the catalog, a series for each metric over each preset range
  (requests over the last hour, errors over the day, latency with time to first byte over the week,
  throughput over the month), a custom `fromUtc`/`toUtc` window, breakdowns by operation and by
  status code, the latency histogram, connection and capacity gauges (the capacity gauge is
  `MemoryUsedBytes` or `DatabaseBytes` by mode), the live view, slow requests, top keys (checked
  against the catalog's `CaptureKeys`), the `400` cases (range together with a window, more than
  1,000 points, an unknown metric), and reset without and then with `confirm=true`. The reset is
  last in the folder because it clears what the other requests read. Every request has a saved
  example written from the M25 contract; until a controller serves these routes they answer `404`.
- **File sharing**: NFS exports first ([docs/NFS.md](../docs/NFS.md)): in `{{container}}-sharing`, create, list, enumerate,
  read, replace, an invalid CIDR (`400`), delete, and read the deleted export (`404`); captures `nfsExportId`. Then SMB shares
  and accounts ([docs/SMB.md](../docs/SMB.md)). Reads the `Smb` settings block and the `SMB`
  protocol entry, then in its own container, `{{container}}-smb`, creates an account, lists and enumerates accounts, reads,
  replaces, sets a password, and generates one (the only answer that carries a password); creates a share on a folder, lists
  and enumerates shares by container, reads, replaces (leaving `Accounts` out lets every account in), and deletes it twice
  (`204`, then `404`); deletes the account and reads it (`404`). The refusals are provoked on purpose: a taken name ignoring case
  (`409 Conflict`), a short password and an update that carries one (`400 BadRequest`, `Context.Field`), a missing folder
  (`404`), a file as the folder (`409 NotADirectory`), and no client networks (`400`). Shares and accounts work whether or not
  `Smb.Enabled` is set, in either mode; `Warnings` on a created or replaced share says why clients cannot connect yet. No
  SMB client connects. Captures `smbShareId`. Last, the open files and locks of NFS and SMB clients: opens a file through the
  internal state routes, lists it, releases it by ID and again (`404`), releases everything a client holds, and the `400`
  answers for a release without `Id` and `ClientId` and for the client ID of 32 zeros. Captures `fileHoldObjectId` and
  `fileHoldId`.

The **S3** folder mirrors the S3-compatible surface (`{{s3BaseUrl}}`): Buckets, Objects, Multipart,
Versioning, then its own Cleanup. Requests are signed with Postman's `awsv4` auth; presigned URLs and POST policies are
signed with Signature Version 4 in their pre-request scripts, the way an SDK's presigner does it.

- **Buckets** starts with **Read the node's S3 settings** (REST), which records `S3.AllowAnonymous`, `S3.BaseDomains`,
  and `S3.CorsOrigins` for the requests that depend on them. Then `CreateBucket`, `ListBuckets` paged with
  `max-buckets` and `prefix` over two buckets (the first page's `ContinuationToken` sent back as
  `continuation-token`, and a token the controller did not issue, `400`), `HeadBucket`, location, `ListObjectsV2`, tagging,
  and the ACL and ownership probes: `GetBucketAcl` (the owner's `FULL_CONTROL`), `PutBucketAcl` `private` (accepted)
  and `public-read` (`400 AccessControlListNotSupported`), `GetBucketOwnershipControls` (`BucketOwnerEnforced`),
  `ObjectWriter` refused (`400`), `DeleteBucketOwnershipControls` and `?cors` (`501`).
- **Objects**: put, get, and head; conditional reads (`304`, `412`); `partNumber` on a single-part object; copy; the
  unsigned browser form upload (refused with `403` when the controller verifies signatures) and a signed one, plus a key
  outside the policy (`403`); tagging; user metadata and the five content headers round trip (`x-amz-meta-*` names
  come back lowercase); `response-content-disposition` and `response-content-type`; a `CopyObject` with
  `REPLACE`; a reserved `pepperx-` metadata name and too much metadata (`400`); conditional writes (`If-None-Match: *`
  twice, `If-Match` stale and current, `If-None-Match` with an ETag `501`, and `DeleteObject` with `If-Match`: `412`,
  `204`, and `404` on a missing key); `Content-MD5` right, wrong (`400 BadDigest`, nothing stored), and malformed
  (`400 InvalidDigest`); the default CRC64NVME read with checksum mode, `x-amz-checksum-sha256` returned by
  `PutObject` and by `HeadObject` with checksum mode (and not without it), a wrong CRC32 (`400 BadDigest`) and a
  malformed one (`400`); refused headers (SSE-C on a write and a read and SSE-KMS `501`, `GLACIER`
  `400 InvalidStorageClass`, a `public-read` ACL `400`, nothing stored); `GetObjectAcl`; a foreign
  `x-amz-expected-bucket-owner` (`403`); presigned `GET`, `GET` with `response-content-disposition`, and `PUT`, and a
  tampered and an expired URL (`403` when the controller verifies signatures, `200` when `S3.AllowAnonymous` is `true`);
  virtual-hosted `PutObject`, `GetObject`, and `ListObjectsV2` (`Host: {{container}}.{{s3BaseDomain}}`); and CORS: a
  preflight from an allowed origin, a `PATCH` preflight (`403 AccessForbidden`), and a `GetObject` with `Origin`
  (`Access-Control-Expose-Headers` names the object's `x-amz-meta-*` headers; no CORS headers when `S3.CorsOrigins`
  is empty).
- **Multipart**: the upload sequence (create, a part, a copied part, list, complete, abort), the CRC32 multipart
  checksums (create, a part with its checksum, list parts, complete with part checksums, part 1 with checksum mode),
  and a two-part upload (5 MiB and a short last part, with user metadata) read back by part: `HeadObject` part 1
  (`x-amz-mp-parts-count: 2`), part 2's bytes and metadata, part 3 (`416 InvalidPartNumber`), and `partNumber` with
  `Range` (`400`).
- **Versioning** uses its own bucket, `{{container}}-s3versions`:
  `PutBucketVersioning` and `GetBucketVersioning`, two `PutObject` versions, `ListObjectVersions`,
  `GetObject` by version ID, a hash envelope put twice whose older version `GetObject` returns by ID as
  its envelope (both hash versions are then removed), a `DeleteObject` that adds a delete marker (`x-amz-delete-marker`),
  `HeadObject` answering `404` with the marker header, the marker read by ID (`405`), the undelete,
  `DeleteObjects` with a `VersionId`, the lifecycle subset put, read (and read back over REST as
  retention), refused (`501` for a `Transition` rule), and deleted, a versioning configuration without
  a `Status` (`400`), suspend, and the bucket deleted.
- **Cleanup** deletes the objects (the same key twice, `204` both times, and a version the key does not have, `204`),
  the bucket, and the paging bucket.

The virtual-hosted and CORS requests need a controller started with a base domain and a CORS origin, for example
`PEPPERX_S3_BASE_DOMAINS=s3.localhost` and `PEPPERX_S3_CORS_ORIGINS=https://app.example.com` (`*.localhost`
resolves to the loopback address); against a controller without them those requests are skipped. The run is green with
`S3.AllowAnonymous` either way.

Data types and Redis 8 types and search each start with **Create container (when missing)**, so
they also run on their own. Backups reads values Data types wrote, so run Data types first.

## Newman

`tests/newman.sh` (and `tests\newman.bat` on Windows) runs the collection against controllers that are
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

# The Warden collection alone, and both collections in one run (a node, and a Warden in front of another node)
tests/newman.sh --warden http://127.0.0.1:9000 --warden-api-key "$WARDEN_ADMIN_API_KEY"
tests/newman.sh http://127.0.0.1:18000 --warden http://127.0.0.1:9000 --warden-password "$WARDEN_ADMIN_PASSWORD"
```

The script derives the S3 endpoint from the REST port (+1) unless `--s3-endpoint` is given, and
creates a throwaway container named `newman-<time>-<pid>` unless `--container` is given. With `--warden` it also
runs the Warden collection with its environment file; Warden's REST and S3 data ports default to the management port
less 1000 and 999 (9000 gives 8000 and 8001), or take `--warden-rest-endpoint` and `--warden-s3-endpoint`. Anything
after `--` goes to Newman unchanged, for example `-- --reporters cli,json`.

## A warning worth repeating

PepperX has no authentication outside the S3 listener's optional static key pair (`S3.AllowAnonymous` false). Every
request in this collection works against any controller you can reach, including the ones marked DESTRUCTIVE. There is no
confirmation step and no undo.

## Staying current

The live contract is `{{baseUrl}}/openapi.json`, with Swagger UI at `{{baseUrl}}/swagger`. If this
collection and the OpenAPI document disagree, the document is authoritative: the server generates it
from the same route definitions it serves.

## PepperX storage node collection

`PepperX.StorageNode.postman_collection.json` (18 requests) covers the internal API of a storage node
(`PepperX.StorageNode`, port 8010), which only controllers use. Its pre-request script signs each request with HMAC-SHA256, the
way the controllers do.

1. Import it with `PepperX.StorageNode.postman_environment.json`.
2. Set `storageNodeUrl`, and `clusterKey` to the storage node's cluster key (`PEPPERX_STORAGE_NODE_CLUSTER_KEY`).
3. Run **Identity > Status**. It fills in `storageNodeId`, which every other request signs.
4. Run **Shards** from the top: it writes one shard, reads it whole, in part, and in frames, verifies it, lists it, and deletes it.

Use a test cluster. These requests go around the controllers and their database.

```bash
npx newman@6 run postman/PepperX.StorageNode.postman_collection.json \
  -e postman/PepperX.StorageNode.postman_environment.json \
  --env-var storageNodeUrl=http://127.0.0.1:8010 --env-var "clusterKey=$KEY"
```

Write query values URL-encoded: the script signs the query exactly as it is written.

## PepperX.Warden collection

`PepperX.Warden.postman_collection.json` (335 requests in 27 folders) and
`PepperX.Warden.postman_environment.json` cover the
Warden management API ([docs/WARDEN_REST_API.md](../docs/WARDEN_REST_API.md)), the token routes on
both ports, controller status and drain refusals, and one container create through Warden's REST data
port, followed by object versioning on that container: the `ObjectVersion:Delete` permission
(granted and denied in **Permissions**, absent from an `Editor`'s effective permissions), and an
`Editor` refused a permanent version delete (`403`) that the tenant administrator then makes, and the S3 data port
(**S3 through Warden**, below). Unlike the controller, Warden authenticates everything, so the collection uses a bearer token at the
collection level. Its pre-request script signs in as `adminEmail` and `adminPassword` when `token`
is empty and refreshes the token when under a minute is left (administrator tokens live 15 minutes).
Requests that show what another caller may do (a tenant administrator, a credential, the API key)
set their own auth.

| Variable | Default | Notes |
|---|---|---|
| `baseUrl` | `http://127.0.0.1:9000` | Warden's management port |
| `restUrl` | `http://127.0.0.1:8000` | Warden's REST data port |
| `s3Url` | `http://127.0.0.1:8001` | Warden's S3 data port |
| `s3Region` | `us-west-1` | Region in the Signature Version 4 credential scope; one of `dataPlane.s3Protocol.regions` |
| `s3TestBaseDomain` | `s3.localhost` | Base domain **S3 through Warden** adds to `dataPlane.s3Protocol.baseDomains` for its virtual-hosted requests, and removes again |
| `s3TestOrigin` | `https://app.example.com` | Origin it adds to `management.corsOrigins` for its CORS requests, and removes again |
| `adminEmail` | `admin@pepperx` | The bootstrap administrator (Warden's default) |
| `adminPassword` | `password` | Warden's default bootstrap password; change it to match a server where it was changed or set with `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` |
| `adminApiKey` | *(empty)* | One of `auth.adminApiKeys`; the API key requests need it |
| `allowRestart` | `false` | `true` lets **Nuke and cleanup > Restart Warden** run; otherwise it is skipped |

Every other variable is captured as the run goes: a `runId` suffix for names, the IDs of what the
run creates, the tenant administrator's and user's tokens, and the S3 credential's keys (`s3AccessKey`,
`s3SecretKey`) that the S3 requests sign with.

The folders run in this order: Health and OpenAPI, Tokens, Accounts, Administrators, Tenants, Users,
Credentials, Sessions, Roles, Permissions, Role permission maps, User role assignments, User role
maps, Credential scope assignments, Effective permissions, Containers, Snapshots, Audit, Request history,
Settings, S3 through Warden, Proxy, and Nuke and cleanup. A run creates an account, an administrator, and a tenant with two
users, a credential, roles, permissions, grants, and one container, then deletes them; the tenant
nuke at the end deletes the container's data on the controllers. Settings changes are put back.

**Snapshots** works on the container **Containers** made, through Warden's REST data port as the tenant administrator:
the tenant-wide list (`GET /v1.0/snapshots`), take two snapshots (`RetentionDays`, `ExpiresUtc`), the container's list paged
one per page and filtered by kind, read, the snapshot's objects, one object's payload and record, the space split,
rollback with a safety snapshot (the changed object reads back as the snapshot held it), restore of a prefix into a new
container, clone of the snapshot (`Wait`) and of the container now, the clone record and lineage, a disabled schedule
created, listed, read, and deleted, the tenant-wide list narrowed with `containers` and paged with `container`, read and
delete by ID, and a deleted container's snapshot: still listed by the container's old name, its rollback refused, and
then deleted. It works in both modes.

**Settings** also reads `dataPlane.s3Protocol`, changes `baseDomains`, `postObjectEnabled`, and
`verifyChunkSignatures` live (`appliedLive`), shows a base domain that is not a domain name refused with the field
named, and puts the three back.

**S3 through Warden** signs S3 requests with a tenant credential (Postman's `awsv4` auth from `s3AccessKey` and
`s3SecretKey`). **Setup** creates a user with `TenantAdmin` and a `SignedRequest` credential with a `TenantAdmin`
grant, and adds `s3TestBaseDomain` and `s3TestOrigin` to the live settings. Then the flows the PepperX collection's S3
folder covers, through Warden: an unsigned request (`403`), `CreateBucket` and the same name again (`409`),
`ListBuckets` paged over two buckets (owner and `BucketRegion` from Warden), the ACL (owner the tenant), ownership,
versioning, and `?cors` (`501`) probes; user metadata and content headers, `response-content-disposition`,
conditional reads (`304`, `412`) and writes, a wrong `Content-MD5`, `x-amz-checksum-sha256` with checksum mode, SSE-C
(`501`) and `GLACIER` (`400`), `ListObjectVersions`, and an idempotent `DeleteObject`; a two-part upload with CRC32
part checksums (the composite checksum) read back by part; presigned `GET` and `PUT`, a tampered and an expired URL
(`403`); a signed POST upload, a key outside its policy, and `postObjectEnabled` turned off (`403`) and back on;
virtual-hosted requests and CORS; a `Viewer` credential reading (`200`) and refused a write (`403`); a second tenant
whose credential does not see the bucket (`404 NoSuchBucket`), creates its own bucket of the same name, and lists only
that one, and an `x-tenant-guid` naming the other tenant (`400`); and the audit filters (`protocol=S3`,
`requestType=ObjectWrite`, `statusCode=403` find the `Viewer`'s denial; `501` finds the refused requests; an unknown
protocol or a non-numeric status code is `400`) and request history by protocol. **Cleanup** deletes the folder's
buckets, credential, and user and restores the settings.

Run it against one Warden. Settings apply to the Warden that answers, so behind a load balancer with two (`compose.warden.yaml`) the requests
after a change of settings can reach the other one, and six assertions on POST uploads and virtual-hosted addressing fail.

The POST upload through Warden needs the controller behind it to list Warden in `S3.TrustedProxies`
(`PEPPERX_S3_TRUSTED_PROXIES`), since the controller honors Warden's `x-pepperx-post-policy-verified` only from a trusted
address.

The run needs a Warden in front of at least one healthy PepperX controller (the container create goes
through to a controller), and, because the credential requests send `x-secret-key` over plain HTTP,
`security.allowSecretsWithoutTls` set to `true` unless the listeners use TLS. The request with a
wrong password counts toward the failed-login limit (10 in 300 seconds per address), so many runs in
a row from one address can hit `429`.

```bash
npx newman@6 run postman/PepperX.Warden.postman_collection.json \
  -e postman/PepperX.Warden.postman_environment.json \
  --env-var adminPassword="$WARDEN_ADMIN_PASSWORD" --env-var adminApiKey="$WARDEN_ADMIN_API_KEY"

# The same through the runner
tests/newman.sh --warden http://127.0.0.1:9000 --warden-password "$WARDEN_ADMIN_PASSWORD" --warden-api-key "$WARDEN_ADMIN_API_KEY"
```
