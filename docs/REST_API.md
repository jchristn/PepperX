# PepperX REST API

The native REST surface of PepperX 0.7.0 (alpha). It is the most complete of the five protocols: every
capability PepperX has is reachable here, and the other four expose subsets shaped by their own
conventions.

A running controller serves interactive documentation generated from the same route definitions:

- Swagger UI: `http://127.0.0.1:8000/swagger`
- OpenAPI document: `http://127.0.0.1:8000/openapi.json`

If this file and `/openapi.json` ever disagree, the OpenAPI document is authoritative: it is produced
by the server itself. Routes that deal with Redis data types carry the `Data Types` tag there.

Every route works in both server modes, Durable and Memory (see [`MEMORY_MODE.md`](MEMORY_MODE.md)),
unless its section says otherwise. What a structured value (a hash, list, sorted set, JSON document,
and so on) looks like when you read or write it is described once, in
[`DATA_TYPES.md`](DATA_TYPES.md); this file covers the routes.

---

## Contents

- [Conventions](#conventions)
- [Health](#health)
- [Containers](#containers)
- [Objects](#objects)
- [Structured values on the object routes](#structured-values-on-the-object-routes)
- [Metadata](#metadata)
- [Expiry](#expiry)
- [Versioning](#versioning)
- [Search and enumeration](#search-and-enumeration)
- [Command interface](#command-interface)
- [Search indexes](#search-indexes)
- [Backups](#backups)
- [Snapshots and clones](#snapshots-and-clones)
- [Admin](#admin)
- [Filesystem](#filesystem)
- [NFS exports](#nfs-exports)
- [Key renames](#key-renames)
- [SMB shares and accounts](#smb-shares-and-accounts)
- [Open files and locks](#open-files-and-locks)
- [Storage](#storage)
- [Jobs](#jobs)
- [Memory (Memory mode)](#memory-memory-mode)
- [Request history](#request-history)
- [Analytics](#analytics)
- [Errors](#errors)
- [Through Warden](#through-warden)

---

## Conventions

### No authentication

There is none. PepperX is backend infrastructure meant to sit behind a service that performs its own
access control. Every endpoint below is reachable by anyone who can reach the port, including the
destructive ones. Do not expose a controller to an untrusted network.

### Object keys travel as a query parameter

Object keys may contain slashes, spaces, and any other character, which makes them unsuitable for a
path segment: a key like `reports/2026/q1.pdf` would be indistinguishable from a nested route. Keys
are therefore passed as `?key=`, URL-encoded:

```
GET /v1.0/containers/telemetry/object?key=reports%2F2026%2Fq1.pdf
```

Container names, which are constrained to a safe character set, do travel in the path.

### Binary keys and the empty key

A key is a byte string, as in Redis. Nearly every key is valid UTF-8 text and travels as text
everywhere; the rules below matter only for keys that are not, and for the empty key `""`.

Since 0.7.0 every key must also be a file path (F15): a write to the empty key, a key with an empty, `.`, or
`..` part, a leading `/`, NUL, or a part over 255 bytes is refused with `400 InvalidKey` (see
[File-path errors](#file-path-errors)). Keys stored by 0.6.x that broke these rules were renamed by the
upgrade and are listed by `GET /v1.0/admin/key-renames`. The encoding rules below still apply to reads and
listings of every key.

**In JSON, `Key` or `KeyBase64`.** Every object that carries a key (metadata, listings, search
results, write and expiry responses, top keys, backups, events) has a `Key` string. For a text key,
`Key` is the key, including `""`, and `KeyBase64` is absent. For a key that is not valid UTF-8, `Key`
is `null` and `KeyBase64` holds the key bytes in standard base64:

```json
{ "Key": "user:42", "ValueType": "Hash", "Version": 3 }
{ "Key": "", "ValueType": "String", "Version": 1 }
{ "Key": null, "KeyBase64": "dXNlcjr/AA==", "ValueType": "String", "Version": 1 }
```

`Key` is `null` on purpose: a client that ignores `KeyBase64` fails visibly instead of acting on a
look-alike string that may name a different, real key. A request may name its key in several places
(`?key=`, `?keyBase64=`, a body's `Key` and `KeyBase64`, a WebSocket envelope's `Key` and `KeyBase64`);
`null` counts as absent, and every source given must name the same bytes, otherwise the request is
`400 BadRequest`. `KeyBase64` that is not valid base64 is `400` too. `""` in `KeyBase64` is the empty
key, since zero bytes encode to the empty string. The same convention applies to other key fields:
`SourceKey`/`SourceKeyBase64` and `DestinationKey`/`DestinationKeyBase64` in the time series envelope
(ignored on writes, like `SourceKey`), and `PrefixesBase64` alongside the prefixes of a search index.

**On the object routes, `?key=` or `?keyBase64=`.** `?keyBase64=` takes the key bytes in base64,
standard or URL-safe alphabet, with or without padding:

```
GET /v1.0/containers/telemetry/object?keyBase64=dXNlcjr_AA
```

`?key=` is percent-decoded to octets from the raw query string, so `?key=caf%C3%A9` is `café` as
before, and `?key=%FF` addresses the single byte 0xFF. A `+` in `?key=` is a space, as before (send
`%2B` for a plus sign); in `?keyBase64=` a `+` is the base64 character. Both parameters may be sent
only when they name the same bytes; otherwise the request is `400 BadRequest`. A `%` not followed by two
hexadecimal digits is `400`. Every object route takes either form: write, read, head, delete, metadata,
and expiry. REST multipart uploads (`multipart-uploads?key=`) take text keys only, because they share
S3's text object key: a key that is not valid UTF-8, contains NUL, or is empty is `400`.

**The empty key is not addressable on the object routes.** `?key=` or `?keyBase64=` with an empty
value returns:

```json
{
  "Error": "BadRequest",
  "Message": "Keys must be file paths, so the empty key is refused on every protocol.",
  "StatusCode": 400
}
```

Since 0.7.0 (F15) the empty key is refused on every protocol, RESP and the command interface included:
it cannot be a file path. The upgrade renamed an empty key stored by 0.6.x to `_` and recorded it in
`GET /v1.0/admin/key-renames`, so listings and searches no longer return it.

**Order.** Listings ordered by key (`KeyAscending`, `KeyDescending`) use unsigned byte order in both
modes, as Redis and PostgreSQL `bytea` do: uppercase sorts before lowercase, and `""` sorts first. The
`Prefix` and `Suffix` filters are text and match the key's UTF-8 bytes.

### JSON casing

Request and response bodies use `PascalCase` property names, matching the .NET types they serialize
from. Query parameters are `camelCase`. Many responses leave out a property whose value is null (a
container with no `RespDatabaseIndex`, for example), so treat a missing property and `null` alike.

### Text in JSON

Answers are UTF-8. Apostrophes and letters outside ASCII are sent as they are, not as `\u0027`. Emoji and other characters beyond U+FFFF are still
escaped. `<` and `&` are not escaped either, so escape the text yourself before you put it into HTML.

### Timestamps

All timestamps are UTC, ISO 8601, and named with a `Utc` suffix (`CreatedUtc`, `LastHeartbeatUtc`).
The server neither accepts nor emits local times.

### Content types

Request and response bodies are `application/json` unless stated otherwise. String payloads are
transferred as raw bytes with whatever content type the object was written with. Structured values
are read and written as a JSON value envelope with the content type
`application/vnd.pepperx.value+json`.

---

## Health

### `GET /`

Product identity, server mode, and uptime. This is what a client should call to confirm it is talking
to PepperX rather than some other service on the same port.

```json
{
  "Name": "PepperX",
  "Version": "0.4.0",
  "Mode": "Durable",
  "StartTimeUtc": "2026-12-06T09:27:45.895895Z",
  "UptimeMs": 29133.9071
}
```

`Mode` is `Durable` or `Memory`.

### `HEAD /`

Returns `200` when the process is running. No body.

### `GET /v1.0/api/health`

Health check for monitors and orchestrators.

```json
{ "Status": "Healthy", "Product": "PepperX", "Version": "0.4.0", "Mode": "Memory" }
```

This is the endpoint the Docker healthcheck uses. It reports process liveness. It does not probe the
database or storage, so a Durable controller can report healthy while PostgreSQL is down. Use
`GET /v1.0/admin/stats` if you need to know whether the controller's dependencies are reachable.

A controller records its health checks like any other request: they appear in
[request history](#request-history) and in [analytics](#analytics) (as the operation
`GET /v1.0/api/health`). A load balancer probing every few seconds adds a steady stream of them; leave
them out of analytics with `Analytics.ExcludePaths`. (Warden's own request history skips health and
readiness probes; see [Through Warden](#through-warden).)

---

## Containers

A container holds objects and maps one-to-one onto an S3 bucket and, through its RESP database index,
onto a Redis database. Names must be 3 to 63 characters of lowercase letters, digits, and hyphens,
starting and ending with a letter or digit. These are the S3 bucket naming rules, so a container
created over REST is addressable over S3.

### `PUT /v1.0/containers`

Create a container.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers \
  -H 'Content-Type: application/json' \
  -d '{"Name":"telemetry","Tags":{"team":"platform","env":"prod"}}'
```

| Field | Type | Required | Notes |
|---|---|---|---|
| `Name` | string | yes | Must satisfy the naming rules above |
| `Tags` | object | no | String-to-string map |
| `Cache` | object | no | Per-container [cache settings](#put-v10containerscontainercache). **When omitted, the container defaults to caching enabled (LRU).** Pass `{"Enabled":false}` to opt out. Ignored in Memory mode |
| `RespDatabaseIndex` | int | no | Claim a [RESP database index](#put-v10containerscontainerresp-index) for this container. Must be unique across containers; a conflict fails with `409` |
| `MultipartUploadExpiryDays` | int | no | Per-container [multipart-upload expiry](#put-v10containerscontainermultipart-expiry) in days, `1` to `365`. When omitted or `null`, the container inherits the system-wide `S3.MultipartUploadExpiryDays` default |
| `DefaultTtlSeconds` | long | no | [Default object time-to-live](#put-v10containerscontainerdefault-ttl) in seconds for writes that give no expiry of their own. Omitted or `null`: objects never expire unless a write says so |
| `ProtectionPolicyId` | string | no | Durable mode. The [protection policy](#protection-policies) for this container's objects. Omitted or `null`: the default policy. `404` when there is no such policy. [Change it later](#container-protection) |
| `Volatile` | bool | no | Durable mode. `true` accepts policies whose copies could all be in RAM, where a restart loses them. Default `false` |

`201` with the container on success. `400 BadRequest` if the name breaks the naming rules, `409 Conflict`
if the name is taken.

```json
{
  "Id": "ctr_mry4fbo6_4XrvQxXgOey",
  "Name": "telemetry",
  "Tags": { "team": "platform", "env": "prod" },
  "ObjectCount": 0,
  "TotalBytes": 0,
  "CreatedUtc": "2026-12-06T09:07:00.682678Z",
  "LastUpdateUtc": "2026-12-06T09:07:00.682678Z",
  "VersioningState": "Unversioned",
  "NoncurrentVersionExpirationDays": null,
  "NewerNoncurrentVersions": null,
  "ExpiredObjectDeleteMarkerCleanup": false,
  "NoncurrentVersionCount": 0,
  "NoncurrentBytes": 0,
  "DeleteMarkerCount": 0,
  "Cache": {
    "Enabled": true,
    "Policy": "LRU",
    "MaxObjects": 1000,
    "MaxMemoryBytes": 268435456,
    "EvictCount": 10,
    "MaxCacheableObjectBytes": 1048576,
    "MaxObjectsCeiling": 10000000
  }
}
```

`RespDatabaseIndex`, `MultipartUploadExpiryDays`, and `DefaultTtlSeconds` appear once they are set.
`MaxObjectsCeiling` is the upper bound `MaxObjects` is clamped to. The versioning fields are described under
[Versioning](#versioning).

The [command interface](#command-interface) creates a container on its first write, as RESP does. The
object routes below do not: writing an object to a missing container is a `404`.

### `GET /v1.0/containers`

List containers. Accepts the [enumeration query parameters](#via-query-string), including
`names=users,orders` (up to 1000 exact names; more is a `400`). `200` with an
[enumeration response](#response) whose `Objects` are containers.

```bash
curl 'http://127.0.0.1:8000/v1.0/containers?names=users,orders&ordering=KeyAscending'
```

### `POST /v1.0/containers/enumerate`

The same listing with the query in a JSON body, which is the form to use when filters get long enough
to strain a URL. See [search and enumeration](#search-and-enumeration).

To read a known set of containers in one call, pass `Names`, up to 1000 exact container names. Only
those containers come back, with paging, ordering, and the other filters applied as usual. A name that
matches no container is skipped, so `TotalRecords` counts the containers that exist. More than 1000
names is a `400`.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/enumerate' \
  -H 'Content-Type: application/json' \
  -d '{"Names":["users","orders","sessions"],"MaxResults":1000,"Ordering":"KeyAscending"}'
```

### `GET /v1.0/containers/{container}`

Read one container by name, including its live object count and byte total, and its
[versioning](#versioning) state, retention, and version counters. `404` if it does not exist.

### `HEAD /v1.0/containers/{container}`

`200` if it exists, `404` if not. No body.

### `PUT /v1.0/containers/{container}/tags`

Replace a container's tags. The body is the complete tag map. This is a replace, not a merge, so
sending `{}` clears them. `200` with the updated container; `404` if it does not exist.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers/telemetry/tags \
  -H 'Content-Type: application/json' \
  -d '{"team":"platform","env":"staging"}'
```

### `GET /v1.0/containers/{container}/cache`

Read a container's cache configuration together with this controller's live cache statistics. `404` if the
container does not exist.

```json
{
  "Enabled": true,
  "Applicable": true,
  "Policy": "LRU",
  "MaxObjects": 1000,
  "MaxMemoryBytes": 268435456,
  "EvictCount": 10,
  "MaxCacheableObjectBytes": 1048576,
  "HitCount": 42,
  "MissCount": 8,
  "HitRate": 0.84,
  "CurrentCount": 37,
  "CurrentMemoryBytes": 5242880,
  "EvictionCount": 3
}
```

Statistics are per controller: each controller maintains its own cache, so `HitCount`, `CurrentCount`, and the
rest reflect only the controller that answered the request.

`Applicable` says whether the cache does anything on this controller. In Durable mode it is `true`, and the
cache holds strings only: structured values bypass it, because their reads are member queries rather
than extent reads. In Memory mode it is `false`: no cache is built, and cache settings are accepted,
stored, and ignored. See [`CACHING.md`](CACHING.md).

### `PUT /v1.0/containers/{container}/cache`

Replace a container's cache settings and apply them to the live cache immediately.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers/telemetry/cache \
  -H 'Content-Type: application/json' \
  -d '{"Enabled":true,"Policy":"LRU","MaxObjects":1000,"MaxMemoryBytes":268435456,"EvictCount":10,"MaxCacheableObjectBytes":1048576}'
```

| Field | Type | Default | Notes |
|---|---|---|---|
| `Enabled` | bool | `false` | Whether to cache this container's objects. New containers default to `true` |
| `Policy` | string | `LRU` | `FIFO` or `LRU`; an unrecognized value falls back to `LRU` |
| `MaxObjects` | int | `1000` | Maximum resident objects; clamped to 1 to 10,000,000 |
| `MaxMemoryBytes` | long | `0` | Memory cap in bytes; `0` means no cap |
| `EvictCount` | int | `10` | Objects evicted on contention; clamped to at most `MaxObjects` |
| `MaxCacheableObjectBytes` | long | `1048576` | Per-object admission ceiling; objects larger than this are never cached. `0` means no ceiling |

Returns `200` with the same shape as the `GET` above. An invalid request, for example `EvictCount`
greater than `MaxObjects`, or a positive `MaxMemoryBytes` smaller than `MaxCacheableObjectBytes`, is
rejected with `400`; `404` if the container does not exist.

**Semantics.** Reads are cache-first. A hit is validated against the object's current active extent
and served from memory with no read lease, so it is cheaper than a miss. A miss (or a stale entry)
falls through to storage and, on a full read of a within-ceiling object, hydrates the cache. Writes
are write-through: the object lands in both storage and cache before the write is acknowledged.
Deletes evict from the cache first, then tombstone storage. Coherence across controllers is maintained by
the active-extent check, so a replace or delete on one controller is never served stale from another controller's
cache. Range reads slice a cached full payload, but a range miss streams straight through without
hydrating.

> **Rebuild caveat.** Cache settings live in the metadata database (and are mirrored into the
> container manifest so a normal rehydrate preserves them). A full `rehydrate --mode Rebuild`, which
> reconstructs the database from extent storage, resets a container's cache settings to the enabled
> default.

### `PUT /v1.0/containers/{container}/resp-index`

Assign or clear the container's RESP (Redis) database index. A Redis client that issues `SELECT n`
with the assigned index addresses this container instead of the default `resp{n}`. This is the one way
a numeric Redis `SELECT` can reach an arbitrarily named container.

```bash
# Claim index 5 for this container
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":5}'

# Clear the mapping
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":null}'
```

| Field | Type | Notes |
|---|---|---|
| `Index` | int or null | The RESP database index to claim, or `null` to clear. Must be non-negative |

Returns `200` with the updated container. The index is unique across containers (enforced by the
database): claiming one another container already holds returns `409 Conflict`. A negative index
returns `400`; a missing container returns `404`. To be selectable by a client the index must also be
within `Resp.DatabaseCount` (16 by default). The assignment is mirrored into the container manifest,
so a full `rehydrate --mode Rebuild` preserves it. See
[`RESP_API.md`](RESP_API.md#addressing-an-arbitrarily-named-container).

### `PUT /v1.0/containers/{container}/multipart-expiry`

Assign or clear the container's multipart-upload expiry: the number of days an initiated multipart
upload may sit incomplete before the `multipart-expiry` schedule reclaims it. At initiate time the server stamps each
upload's expiry using the container's value when set, otherwise the system-wide
`S3.MultipartUploadExpiryDays`.

```bash
# Expire this container's abandoned uploads after 3 days
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/multipart-expiry \
  -H 'Content-Type: application/json' -d '{"Days":3}'

# Clear the override (inherit the system default)
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/multipart-expiry \
  -H 'Content-Type: application/json' -d '{"Days":null}'
```

| Field | Type | Notes |
|---|---|---|
| `Days` | int or null | Days before an incomplete upload expires, `1` to `365`, or `null` to clear the override and inherit `S3.MultipartUploadExpiryDays` |

Returns `200` with the updated container; `404` if the container does not exist. Only uploads
initiated after the change take the new window, because the schedule purges by each upload's stamped
`ExpiresUtc`.

### `PUT /v1.0/containers/{container}/default-ttl`

Set or clear the container's default object time-to-live. An object written to the container
without an expiry of its own, over any protocol (a REST `PUT` without expiry headers, an S3 `PutObject`
without `pepperx-*` metadata, a Redis `SET` without `EX`/`PX`, the first write that creates a hash, and
so on), expires this many seconds after the write. See [Expiry](#expiry).

```bash
# Objects written to "sessions" expire after one hour unless the write says otherwise
curl -X PUT http://127.0.0.1:8000/v1.0/containers/sessions/default-ttl \
  -H 'Content-Type: application/json' -d '{"Seconds":3600}'

# Clear it: writes without an expiry never expire
curl -X PUT http://127.0.0.1:8000/v1.0/containers/sessions/default-ttl \
  -H 'Content-Type: application/json' -d '{"Seconds":null}'
```

| Field | Type | Notes |
|---|---|---|
| `Seconds` | long or null | Default TTL in seconds. `null` or `0` clears it. Values above `315360000` (ten years) are clamped |

Returns `200` with the updated container (`DefaultTtlSeconds`); `404` if the container does not exist.
The default is applied when an object is written, so changing it affects only later writes: existing
objects keep the expiry they were written with. The value is mirrored into the container manifest, so
a `Rebuild` rehydration restores it.

### Multipart uploads

Large objects can be uploaded in parts and assembled server-side into a single object. The full
lifecycle (initiate, upload parts, complete) is available over REST, and mirrored on the
[S3 protocol](S3_API.md#multipart-upload). Parts stage on shared storage and assemble into one
immutable object on completion, so a completed multipart object is indistinguishable from one written
in a single `PUT`, and any controller can complete an upload started on another. A multipart upload always
produces a string, never a structured value. Every part except the last must be at least
`S3.MultipartMinPartBytes` (default 5 MiB); an upload may have up to `S3.MultipartMaxParts` parts
(default 10000). An upload that is never completed or aborted is reclaimed after the container's
`MultipartUploadExpiryDays` when set, otherwise the system-wide `S3.MultipartUploadExpiryDays`
(default 7); a container can override the window via
[`PUT /v1.0/containers/{container}/multipart-expiry`](#put-v10containerscontainermultipart-expiry).

#### `POST /v1.0/containers/{container}/multipart-uploads?key={key}`

Initiate an upload; returns an `UploadId` for the subsequent calls.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `key` | string | (required) | Target object key |
| `contentType` | string | (none) | Content type for the completed object |

Tags for the completed object may be supplied via the `x-pepperx-tags` header (URL-encoded `k=v&k=v`).
The completed object's expiry may be supplied with the same headers as a single `PUT`
(`x-pepperx-ttl-seconds`, `x-pepperx-expires-utc`, or `x-pepperx-no-expiry`); a TTL is measured from
completion, not from initiate. Without them the container's default TTL applies at completion.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/telemetry/multipart-uploads?key=big/object.bin&contentType=application/octet-stream'
```
```json
{ "UploadId": "mpu_...", "Key": "big/object.bin" }
```
`201` on success; `404` if the container does not exist.

#### `PUT /v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}`

Upload one part. The raw request body is the part payload. The response `ETag` is the part's MD5; keep
it for the complete call.

```bash
curl -X PUT --data-binary @part1.bin \
  'http://127.0.0.1:8000/v1.0/containers/telemetry/multipart-uploads/mpu_.../parts/1'
```
```json
{ "PartNumber": 1, "ETag": "9e107d9d...", "SizeBytes": 5242880 }
```

To copy a part from an existing object instead of sending a body, omit the body and set
`x-pepperx-copy-source: {container}/{key}` (optionally `x-pepperx-copy-source-range: bytes=start-end`):

```bash
curl -X PUT -H 'x-pepperx-copy-source: telemetry/source.bin' \
  'http://127.0.0.1:8000/v1.0/containers/telemetry/multipart-uploads/mpu_.../parts/2'
```
`200` on success; `404 NotFound` if the upload or a copy source does not exist.

#### `POST /v1.0/containers/{container}/multipart-uploads/{uploadId}/complete`

Assemble the listed parts, in ascending order, into the object. Each part's `ETag` must match the
staged part, and every part except the last must meet the minimum part size.

```bash
curl -X POST -H 'Content-Type: application/json' \
  --data '{"Parts":[{"PartNumber":1,"ETag":"9e107d9d..."},{"PartNumber":2,"ETag":"a1b2c3..."}]}' \
  'http://127.0.0.1:8000/v1.0/containers/telemetry/multipart-uploads/mpu_.../complete'
```
```json
{ "ContainerName": "telemetry", "Key": "big/object.bin", "ETag": "e3b0c44...-2", "ExtentId": "ext_...", "SizeBytes": 5242886, "VersionId": "null" }
```
`200` on success, with the version the completion created in `VersionId` and the `x-pepperx-version-id` header. Errors: `400 BadRequest` for a missing or mismatched part, out-of-order parts, or a
too-small non-final part, with a message naming the part (these are S3's `InvalidPart`,
`InvalidPartOrder`, and `EntityTooSmall`); `404 NotFound` if the upload does not exist, including a
second, racing complete, since exactly one wins. In Memory mode a
completion that would exceed the memory limit fails with `507 InsufficientStorage` and the upload is
kept, so it can be completed again once memory is available.

The completed object gets the same default full-object CRC64NVME a raw `PUT` gets (`S3.DefaultChecksumAlgorithm`,
computed as the parts are assembled), reported as `ChecksumValue` in its metadata. Part checksums and composite
checksums are S3's ([`S3_API.md`](S3_API.md#multipart-checksums)).

#### `GET /v1.0/containers/{container}/multipart-uploads/{uploadId}/parts`

List an upload's staged parts, paginated ascending by part number.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `maxParts` | int | 1000 | Page size, 1 to 1000 |
| `partNumberMarker` | int | (none) | Resume after this part number |

```json
{
  "Parts": [
    { "PartNumber": 1, "ETag": "9e107d9d...", "Md5": "9e107d9d...", "Sha256": "b94d27b9...",
      "SizeBytes": 5242880, "CreatedUtc": "2026-12-06T12:00:01Z" }
  ],
  "IsTruncated": false,
  "NextPartNumberMarker": null
}
```

Each part carries both its `Md5` (also surfaced as `ETag`) and its `Sha256`. A part uploaded over S3 to an upload
started with `x-amz-checksum-algorithm` also carries `Checksum`, its flexible checksum (base64, in the upload's
`ChecksumAlgorithm`); it is omitted when the part has none.

#### `GET /v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}`

Read a single staged part's metadata (size, MD5/ETag, SHA-256, staged timestamp).

```json
{ "PartNumber": 1, "ETag": "9e107d9d...", "Md5": "9e107d9d...", "Sha256": "b94d27b9...", "SizeBytes": 5242880, "CreatedUtc": "2026-12-06T12:00:01Z" }
```
`200` on success; `404` if the upload or the part does not exist.

#### `DELETE /v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}`

Delete a single staged part, discarding its blob. `204` on success; `404` if the part does not exist.
Completing the upload while its part list still references the deleted part fails with `400` until the
part is re-uploaded.

#### `GET /v1.0/containers/{container}/multipart-uploads`

List the container's in-progress uploads, paginated.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `maxUploads` | int | 1000 | Page size, 1 to 1000 |
| `keyMarker` | string | (none) | Resume after this object key |
| `uploadIdMarker` | string | (none) | Resume after this upload id (paired with `keyMarker`) |

```json
{
  "Uploads": [
    { "UploadId": "mpu_...", "Key": "big/object.bin", "ContentType": "application/octet-stream",
      "InitiatedUtc": "2026-12-06T12:00:00Z", "ExpiresUtc": "2026-12-13T12:00:00Z" }
  ],
  "IsTruncated": false,
  "NextKeyMarker": null,
  "NextUploadIdMarker": null
}
```

An upload started over S3 with `x-amz-checksum-algorithm` also carries `ChecksumAlgorithm` (`Crc32`, `Crc32c`,
`Crc64Nvme`, `Sha1`, `Sha256`) and `ChecksumType` (`FullObject` or `Composite`); both are omitted for an upload
without one.

`200` with the page; `404` if the container does not exist.

#### `DELETE /v1.0/containers/{container}/multipart-uploads/{uploadId}`

Abort an in-progress multipart upload, discarding its staged parts. `204` on success; idempotent
(aborting an unknown upload also returns `204`). Force-deleting a container also purges any of its
in-progress uploads.

### `DELETE /v1.0/containers/{container}`

Delete a container. Refuses with `409 NotEmpty` if it still holds objects.

```bash
# Delete the container and everything in it. Not recoverable.
curl -X DELETE 'http://127.0.0.1:8000/v1.0/containers/telemetry?force=true'
```

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `force` | bool | `false` | Delete the container's objects along with it |

`204` on success; `404` if the container does not exist. In Durable mode, an extent that a [backup](BACKUPS.md) still references is kept
(state `Retained`) after its container is deleted, so the backup can still be restored.

---

## Objects

Every key holds one value. The value is either a string (a binary payload of any size, which is
what every PepperX object was before 0.2.0) or a structured value (a hash, list, set, sorted set,
stream, JSON document, Bloom or Cuckoo filter, Count-min sketch, Top-K, t-digest, time series, or
vector set). Every value, whatever its type, has a key, labels, tags, a metadata object, created and
updated times, and an optional expiry.

A string is stored as one immutable extent. Writing to a key that already exists does not modify the
existing extent: it writes a new one and atomically repoints the key, last writer winning. Readers
holding the old extent finish reading it safely. Structured values change in place under a key lock;
readers on any protocol get a consistent snapshot. The object routes below read and write both kinds.
[Structured values on the object routes](#structured-values-on-the-object-routes) summarizes what
differs for structured values, and [`DATA_TYPES.md`](DATA_TYPES.md) has the full rules.

### `PUT /v1.0/containers/{container}/object?key={key}`

Write an object with the payload as the raw request body. This is the form to use for anything large:
a string payload streams rather than being buffered into a JSON request.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/telemetry/object?key=metrics/cpu.json' \
  -H 'Content-Type: application/json' \
  -H 'x-pepperx-labels: metric,cpu' \
  -H 'x-pepperx-tags: resolution=1m&host=web-01' \
  -H "x-pepperx-object: $(echo -n '{"pipeline":"ingest"}' | base64)" \
  --data-binary @cpu.json
```

The `Content-Type` decides what is stored:

- `application/vnd.pepperx.value+json`: the body is a value envelope, and the key becomes the
  structured value of the type the envelope's `Type` names. See
  [writing a structured value](DATA_TYPES.md#writing-a-structured-value).
- Anything else, including plain `application/json`: the body is stored as a string, byte for byte.
  An application that stores its own JSON documents is unaffected.

Metadata travels in headers, for both kinds of value:

| Header | Format | Notes |
|---|---|---|
| `x-pepperx-labels` | Comma-separated | A flat list of strings |
| `x-pepperx-tags` | URL-encoded `k=v&k=v` | Both key and value must be percent-encoded |
| `x-pepperx-object` | Base64 of a JSON document | Freeform; arbitrary nesting |
| `x-pepperx-ttl-seconds` | Whole seconds, greater than zero | The object expires this long after the write. See [Expiry](#expiry) |
| `x-pepperx-expires-utc` | ISO 8601, for example `2026-12-31T23:59:59Z` | Absolute expiry; must be in the future |
| `x-pepperx-no-expiry` | `true` | Never expire, even if the container has a default TTL |

At most one of the three expiry headers may be sent; more than one, a malformed value, or a past
`x-pepperx-expires-utc` is a `400`. With none, the container's default TTL applies (if it has one).
Writing a key replaces its expiry along with its value: an overwrite without expiry headers gets the
container default, not the previous object's expiry.

A string also stores the standard content headers and user metadata, the per-object fields S3 calls
`Content-Disposition` and `x-amz-meta-*` ([one namespace](#object-attributes-user-metadata-and-content-headers)):

| Header | Notes |
|---|---|
| `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control` | Stored as sent and returned on `GET` and `HEAD`. The bytes are stored as sent: `Content-Encoding: gzip` labels a gzip body, it does not make PepperX decode it |
| `Expires` | Stored verbatim and returned on reads. It does not expire the object; that is `x-pepperx-ttl-seconds` or `x-pepperx-expires-utc` |
| `x-pepperx-user-<name>` | One user metadata entry, `<name>` to the header value: the entry S3 returns as `x-amz-meta-<name>`. A value that is wholly RFC 2047 encoded (`=?UTF-8?B?...?=` or `=?UTF-8?Q?...?=`) is stored decoded |

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/reports/object?key=2026/q4.pdf' \
  -H 'Content-Type: application/pdf' \
  -H 'Content-Disposition: attachment; filename="q4.pdf"' \
  -H 'Cache-Control: max-age=3600' \
  -H 'x-pepperx-user-mtime: 1765530000' \
  --data-binary @q4.pdf
```

A structured value takes none of them: an envelope write that carries `Content-Disposition`,
`Content-Encoding`, `Content-Language`, or an `x-pepperx-user-<name>` header is `400 BadRequest`
naming the header, and nothing is written. `Cache-Control` and `Expires` are the exception: HTTP
clients send them as request directives on their own (Postman, Newman, and browsers send
`Cache-Control: no-cache` on every request), so an envelope write ignores them, neither refusing nor
storing them. The JSON fields `CacheControl` and `ExpiresHeader` are not ambient and are still refused
for a structured value.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `key` | string | (none) | Required, URL-encoded |
| `nooverwrite` | bool | `false` | Return `409` instead of replacing an existing key |

Headers were chosen over a multipart body so a string payload stays a plain byte stream: a client can
`PUT` a file with no framing and no size ceiling beyond the configured limit. The tradeoff is that
`x-pepperx-object` is bounded by the server's header limit (`Rest.MetadataObjectHeaderLimitBytes`,
16 KiB by default); larger metadata objects need the JSON request form below.

`201` with the write result:

```json
{
  "ExtentId": "ext_mry4fbo6_9KpQm2wRxYz",
  "Key": "metrics/cpu.json",
  "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
  "SizeBytes": 4180,
  "Sha256": "a3f1...",
  "Md5": "9e107d9d...",
  "ContentType": "application/json",
  "Replaced": false,
  "ValueType": "String",
  "Version": 1,
  "ExpiresUtc": "2026-12-07T09:07:02.719Z",
  "MemberCount": 0,
  "Deleted": false,
  "VersionId": "null",
  "FileAttributes": { "ObjectId": 4711, "Kind": "File", "Mode": "0644", "Uid": 0, "Gid": 0, "LinkCount": 1, "ChangeCounter": 1 }
}
```

| Field | Notes |
|---|---|
| `Replaced` | `true` when the write replaced an existing value (of any type) |
| `ValueType` | `String`, or the structured type written |
| `Version` | The key's version after the write. Every write path on every protocol bumps it; use it with a transaction's `Watch` ([command interface](#command-interface)) |
| `MemberCount` | Members of a structured value; `0` for a string |
| `Deleted` | `true` when an envelope with no members deleted the key (Redis never keeps an empty hash, list, set, or sorted set). The status is then `200` |
| `ExpiresUtc` | Present only when the value has an expiry |
| `VersionId` | The [version](#versioning) the write created, also sent as `x-pepperx-version-id`; the string `null` in an unversioned container |
| `FileAttributes` | The object's [file attributes](#file-attributes) after the write; absent for a structured value. The answers of `PUT .../object/metadata` and of the WebSocket and MCP writes carry it too |

Other outcomes: `400 InvalidValueEnvelope` for a malformed envelope (the message names the problem
and the JSON path), `404` if the container does not exist, `409` with `nooverwrite` when the key
exists, `412 PreconditionFailed` or `409 Conflict` for a [conditional write](#conditional-writes), `413 TooLarge` for a string over the size limit, an envelope over
`Storage.MaxStructuredWriteBytes` (default 64 MiB), or user metadata over `Storage.MaxUserMetadataBytes`
(default 2048 bytes), `400 BadRequest` for a reserved or malformed user metadata name or value, and, in Memory mode, `507 InsufficientStorage`
when the write needs more memory than the limit allows and nothing can be evicted.

### `POST /v1.0/containers/{container}/object?key={key}`

Write an object using a JSON request. Use this when the metadata object is too large for a header,
when the client cannot set custom headers, or to send a structured value as part of a larger JSON
document.

```json
{
  "ContentType": "application/json",
  "DataBase64": "eyJjcHUiOiAwLjQyfQ==",
  "Labels": ["metric", "cpu"],
  "Tags": { "resolution": "1m" },
  "Object": { "pipeline": "ingest", "attempt": 1 },
  "NoOverwrite": false,
  "TtlSeconds": 86400
}
```

| Field | Type | Notes |
|---|---|---|
| `ContentType` | string | Content type of a string payload. `application/vnd.pepperx.value+json` makes `DataBase64` an envelope |
| `DataBase64` | string | Base64 of the payload (a string, or an envelope as above) |
| `Value` | any | A structured value: either a whole envelope, or, with `ValueType`, only the envelope's inner `Value`. Takes precedence over `DataBase64` |
| `ValueType` | string | The type of `Value` when `Value` is only the inner value (`Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, ...) |
| `Labels`, `Tags`, `Object` | | As the headers above |
| `NoOverwrite` | bool | As `nooverwrite` above |
| `TtlSeconds`, `ExpiresUtc`, `NoExpiry` | | The expiry: at most one; none means the container default |
| `UserMetadata` | object | Strings only: user metadata, name to value (S3 `x-amz-meta-*`) |
| `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl` | string | Strings only: the content headers returned on reads |
| `ExpiresHeader` | string | Strings only: the `Expires` header returned on reads, stored verbatim. Not the object's expiry (`ExpiresUtc`) |

The JSON form is the one to use for a user metadata value that is not US-ASCII: it travels as JSON
text, where a header value does not reliably survive every HTTP client.

Writing a hash with only its inner value:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/users/object?key=user:42' \
  -H 'Content-Type: application/json' \
  -d '{"ValueType":"Hash","Value":{"name":"Ada","visits":"42"},"Labels":["user"]}'
```

The response is the same write result as `PUT`. Base64 costs about a third in transfer size and forces
the whole payload into memory on both ends, so prefer `PUT` for large strings.

### Conditional writes

`PUT` and `POST` on `/object` take the `If-None-Match: *` and `If-Match` request headers with the results S3
`PutObject` gives ([S3 conditional writes](S3_API.md#conditional-writes)). The condition is checked against the
key's current value and again, atomically, when the write commits:

| Header | Writes when | Otherwise |
|---|---|---|
| `If-None-Match: *` | the key has no current value | `412 PreconditionFailed` |
| `If-Match: <etag>` | the current value's ETag is one of those listed (`*` matches any value) | `412 PreconditionFailed`, or `404 NotFound` when the key has no current value |

- **The ETag** is the one S3 reports: the MD5 of a string written in one part, quoted or not, the change-counter
  tag of content written in place, and the ETag of the JSON envelope for a structured value.
- **`409 Conflict`** answers a write whose condition held when it was checked but not when it committed, because
  another write or delete of the key committed in between; read again and retry.
- `If-None-Match` with an ETag rather than `*` is `501 NotImplemented`. With `nooverwrite` the headers are not
  evaluated (`nooverwrite` is already the create-only condition).

```bash
# Compare and swap over REST.
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/app/object?key=counter' \
  -H 'If-Match: "5d41402abc4b2a76b9719d911017c592"' --data-binary 6
```

### `GET /v1.0/containers/{container}/object?key={key}`

Read an object. A string returns its bytes, with its metadata in headers. A structured value returns
its JSON envelope (see [below](#structured-values-on-the-object-routes)).

```bash
curl -O -J 'http://127.0.0.1:8000/v1.0/containers/telemetry/object?key=metrics/cpu.json'
```

| Parameter | Type | Notes |
|---|---|---|
| `key` | string | Required |
| `offset` | long | Structured values only: members to skip, zero or greater. Ignored for strings |
| `count` | long | Structured values only: members to return, zero or greater. Ignored for strings |

Response headers for a string:

| Header | Notes |
|---|---|
| `Content-Type` | As written |
| `Content-Length` | Payload size in bytes |
| `x-pepperx-extent-id` | The extent actually served |
| `x-pepperx-object-id` | The object's ID, stable across overwrites and shared by every version. See [File attributes](#file-attributes) |
| `x-pepperx-file-mode`, `x-pepperx-file-uid`, `x-pepperx-file-gid`, `x-pepperx-file-mtime` | The object's permission bits (four octal digits), owner, group, and modification time (ISO 8601 UTC) |
| `x-pepperx-change-counter` | The object's change counter, which every change, attributes included, raises |
| `ETag` | The object's ETag, quoted: the value S3 reports (the content MD5; the `digest-N` ETag of a multipart object; the change-counter tag of content written in place; the SHA-256 of a legacy object with no MD5). See [Conditional reads](#conditional-reads) |
| `Last-Modified` | Time of the object's last write, as an HTTP date (whole seconds); the value S3 reports |
| `x-pepperx-sha256` | SHA-256 of the payload |
| `x-pepperx-md5` | MD5 of the payload (the S3 ETag is derived from this); absent on legacy objects |
| `x-pepperx-value-type` | `String` |
| `x-pepperx-version` | The key's version |
| `x-pepperx-object-available` | `true` when the object has a metadata object |
| `x-pepperx-expires-utc` | The object's expiry (ISO 8601 UTC, millisecond precision); absent when it never expires |
| `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, `Expires` | As stored by the write (or by S3), when set |
| `x-pepperx-user-<name>` | One per user metadata entry, names lowercase. A value that is not printable US-ASCII is RFC 2047 encoded (`=?UTF-8?B?...?=`) |

Labels, tags, and the metadata object are read with
[`GET .../object/metadata`](#get-v10containerscontainerobjectmetadatakeykey).

Supports `Range` for partial reads, answering `206 Partial Content`:

```bash
curl -H 'Range: bytes=0-1023' \
  'http://127.0.0.1:8000/v1.0/containers/telemetry/object?key=large.bin'
```

### Conditional reads

`GET` and `HEAD` of an object (the current value or a `versionId`, whole or with `Range`) evaluate `If-Match`,
`If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` exactly as S3 `GetObject` and `HeadObject` do (one
evaluator serves both protocols; the precedence table is in [`S3_API.md`](S3_API.md#conditional-reads)), against the
`ETag` and `Last-Modified` the read sends, before any byte of the body is sent and before a `Range` is applied:

| Step | Header | Fails when | Answer |
|---|---|---|---|
| 1 | `If-Match` | no listed ETag equals the object's (`*` matches any object) | `412 PreconditionFailed` |
| 2 | `If-Unmodified-Since`, only when `If-Match` is absent | the object was written after the date | `412 PreconditionFailed` |
| 3 | `If-None-Match` | a listed ETag equals the object's (`*` matches any object) | `304 Not Modified` |
| 4 | `If-Modified-Since`, only when `If-None-Match` is absent and the date is not later than the server's clock | the object was not written after the date | `304 Not Modified` |

- **`304 Not Modified`** carries `ETag`, `Last-Modified`, and `x-pepperx-version-id`, and no body.
- **`412`** is the usual JSON error body with `Error: PreconditionFailed`; the message names the header that failed.
  A `HEAD` gets the status with no body.
- **Comparison.** ETags compare with or without quotes, a `W/` prefix is ignored, and a comma-separated list matches
  when any entry does. Dates compare at whole seconds; an invalid date is ignored.
- **The values are S3's.** A string's `ETag` is the stored S3 ETag (multipart) or the content MD5, and its
  `Last-Modified` the time its bytes were last written (an update of its metadata, labels, or tags does not move it).
  Content written in place through the file data path (inline or a piece list) has a change-counter ETag instead,
  32 hex digits and `-0`, which every content change moves and a metadata, tag, or file attribute change or a
  compaction leaves ([S3_API.md, A note on ETags](S3_API.md#a-note-on-etags)).
  A structured value compares the ETag of the JSON body the read sends (the MD5 of the rendered envelope, what S3
  reports), so any change to the value changes it; `offset` and `count` change the body and so the ETag.
- **A missing key** is `404` (and a delete marker's version ID `405`) whatever the conditions.

```bash
# Revalidate a cached copy: 304 with no body while the object is unchanged.
curl -i -H 'If-None-Match: "5d41402abc4b2a76b9719d911017c592"' \
  'http://127.0.0.1:8000/v1.0/containers/telemetry/object?key=metrics/cpu.json'
```

In Durable mode a string read takes a lease for its duration. A concurrent delete waits for in-flight
reads to finish before destroying the payload, so a read that has started always completes; see
[delete](#delete-v10containerscontainerobjectkeykey). In Memory mode a string payload is an immutable
buffer the reader keeps until it finishes, so no lease is needed.

### `HEAD /v1.0/containers/{container}/object?key={key}`

Existence and metadata headers without the body. The cheapest way to check whether a key exists, what
type it holds, and how large it is. Every response carries `x-pepperx-extent-id`,
`x-pepperx-value-type`, `x-pepperx-version`, and `x-pepperx-expires-utc` when the value has an expiry.
A string adds `x-pepperx-sha256`, `x-pepperx-md5`, its `Content-Type`, and its stored content headers
and `x-pepperx-user-<name>` headers, as `GET` sends them. A structured value adds
`x-pepperx-member-count` and `Content-Type: application/vnd.pepperx.value+json`. `Content-Length` is
what a `GET` would send: the size of a string, or the length of a structured value's JSON envelope.
`ETag` and `Last-Modified` are those a `GET` sends (for a structured value the envelope's `ETag`, so a
`HEAD` renders the envelope), and the [conditional headers](#conditional-reads) are evaluated as on `GET`.

### `DELETE /v1.0/containers/{container}/object?key={key}`

Delete an object of any type. `204` on success. In a versioned container the delete leaves a delete
marker instead, and `versionId` removes one version permanently: see [Deleting](#deleting).

In Durable mode deletion of a string is not instantaneous by design. The extent is tombstoned first,
which makes it invisible to new reads; the controller then waits for any in-flight read leases across the
cluster to drain before the payload is destroyed. This is why a delete can take a moment under load,
and why a read issued before the delete still returns data rather than a truncated stream. If a
[backup](BACKUPS.md) references the extent, it is kept in state `Retained` instead of destroyed.

A read that begins after the tombstone gets `410 Deleting`, not `404`. The distinction tells a
client the key existed and is going away, rather than never having existed.

Deleting an object that has already expired returns `404`, as it would for any missing key.

---

## Structured values on the object routes

The object routes above read and write every type. For a structured value:

| | |
|---|---|
| Read | `GET` returns the JSON envelope with `Content-Type: application/vnd.pepperx.value+json`. Members are in a deterministic order, so two reads of an unchanged value return identical bytes and the same `ETag` |
| Read headers | `x-pepperx-value-type` (`Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, `BloomFilter`, `CuckooFilter`, `CountMinSketch`, `TopK`, `TDigest`, `TimeSeries`, `VectorSet`), `x-pepperx-member-count`, `x-pepperx-version`, `x-pepperx-extent-id`, `x-pepperx-expires-utc`. `Content-Length` and `ETag` describe the JSON body |
| Paging | `?offset=&count=` pages through members. Without `count`, at most `Storage.MaxRenderMembers` (default 100,000) members are rendered, and a longer value carries `"Truncated": true`. `Count` in the envelope is always the total |
| Range | A `Range` header applies to the JSON body: `206` with `Content-Range: bytes start-end/total`, or `416` when the start is past the end |
| Write | `PUT` with `Content-Type: application/vnd.pepperx.value+json`, or `POST` with `Value`. Replaces any existing value of any type, as Redis `SET` replaces a hash |
| Listing | Enumeration and search results carry `ValueType`, and `SizeBytes` of a structured value is its member byte total, not the JSON length |
| Over RESP | `GET` on a structured key replies `WRONGTYPE`, as in Redis |

A hash, read:

```bash
curl -i 'http://127.0.0.1:8000/v1.0/containers/users/object?key=user:42'
```
```
HTTP/1.1 200 OK
Content-Type: application/vnd.pepperx.value+json
x-pepperx-value-type: Hash
x-pepperx-member-count: 2
x-pepperx-version: 3
ETag: "5d41402abc4b2a76b9719d911017c592"

{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}
```

The second page of a long list:

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/jobs/object?key=queue&offset=100&count=100'
```

The envelope for every type, the encoding rules (`Utf8` or `Base64`), ordering, and what a write may and
may not contain are in [`DATA_TYPES.md`](DATA_TYPES.md#envelopes-by-type). A `400 InvalidValueEnvelope`
names the problem and the JSON path, for example `Duplicate set member. (at $.Value[3])`.

---

## Metadata

### `GET /v1.0/containers/{container}/object/metadata?key={key}`

Full metadata for one object of any type, without transferring the value.

```json
{
  "Key": "metrics/cpu.json",
  "ExtentId": "ext_mry4fbo6_9KpQm2wRxYz",
  "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
  "ContainerName": "telemetry",
  "SizeBytes": 4180,
  "Sha256": "a3f1...",
  "Md5": "9e107d9d...",
  "ContentType": "application/json",
  "Labels": ["metric", "cpu"],
  "Tags": { "resolution": "1m" },
  "Object": { "pipeline": "ingest", "attempt": 1 },
  "HasMetadataObject": true,
  "ExpiresUtc": null,
  "ValueType": "String",
  "Version": 1,
  "MemberCount": 0,
  "MemberBytes": 0,
  "EncodingHint": null,
  "VersionId": "null",
  "IsDeleteMarker": false,
  "IsLatest": true,
  "VersionSequence": 1,
  "CreatedUtc": "2026-12-06T09:07:02.719656Z",
  "ChecksumAlgorithm": "Crc64Nvme",
  "ChecksumValue": "WWOrlLQP1ks=",
  "ChecksumType": "FullObject"
}
```

`Md5` is the content MD5 (the value the S3 ETag is derived from); `Sha256` is PepperX's native content
hash. `Md5` is absent (null) on objects written before MD5 recording was added. A
multipart-assembled object also carries `Etag`, its S3 ETag in the `...-N` form (the one the
[S3 protocol](S3_API.md#multipart-upload) reports and the `ETag` header of a REST read); its `Md5` and
`Sha256` are still those of the whole content. `VersionId`, `IsLatest`, `IsDeleteMarker`, and
`VersionSequence` place the object among its key's [versions](#versioning).

For a structured value, `ValueType` names the type, `MemberCount` and `MemberBytes` give its size
(`SizeBytes` equals `MemberBytes`), and `EncodingHint` is `geo` for a sorted set last written by a
`GEO*` command or `hyperloglog` for a string holding a HyperLogLog. `MemberBytes` follows each mode's
own measure: payload bytes in Durable mode, accounted bytes in Memory mode. `Version` is the value a
transaction's `Watch` compares.

A string that has them also carries `UserMetadata`, `ContentDisposition`, `ContentEncoding`,
`ContentLanguage`, `CacheControl`, `ExpiresHeader`, `ChecksumAlgorithm`, `ChecksumValue`, and
`ChecksumType` (`FullObject` or `Composite`; every string written over REST, WebSockets, MCP, or S3
`PutObject` has a full-object CRC64NVME unless `S3.DefaultChecksumAlgorithm` is `None`), and, for an
object assembled from a multipart upload (over S3 or REST), `PartCount`. Each is omitted when unset. See
[Object attributes](#object-attributes-user-metadata-and-content-headers).

### `PUT /v1.0/containers/{container}/object/metadata?key={key}`

Update labels, tags, and the metadata object, preserving the value. Works on every type and never
changes the value itself.

```json
{
  "Labels": ["metric", "cpu", "verified"],
  "Tags": { "resolution": "1m", "reviewed": "true" },
  "Object": { "pipeline": "ingest", "attempt": 2 },
  "ClearObject": false
}
```

| Field | Type | Semantics |
|---|---|---|
| `Labels` | array or null | `null` leaves them unchanged; an array replaces them wholesale |
| `Tags` | object or null | Same: replace, not merge |
| `Object` | any or null | `null` leaves it unchanged |
| `ClearObject` | bool | Set `true` to remove the metadata object; needed because `null` means "unchanged" |
| `FileAttributes` | object or null | File attributes to change in place; see [File attributes](#file-attributes). Not with `versionId` |

String extents are immutable, so for a string this is implemented as a rewrite: a new extent is
written carrying the same payload and the new metadata, then the key is repointed. The extent ID
therefore changes: if you store an extent ID, remember that it identifies a version, not a key. A
metadata update keeps the object's expiry, user metadata, and content headers; it cannot change
them (as in Amazon S3, they change only with a new write).

### File attributes

Every string object has file attributes (they belong to the object, not to one version), shown as a `FileAttributes` block
in its metadata, in listings, and in search results. Structured values and delete markers have none.

```json
"FileAttributes": {
  "ObjectId": 4182, "Kind": "File", "Mode": "0644", "Uid": 1000, "Gid": 1000, "LinkCount": 1,
  "AccessedUtc": "2026-12-23T10:14:02.1183327Z", "ModifiedUtc": "2026-12-23T10:14:02.1183327Z",
  "ChangedUtc": "2026-12-23T10:14:02.1183327Z", "BirthUtc": "2026-12-22T08:00:11.0000000Z",
  "ChangeCounter": 43, "DosAttributes": ["Archive"]
}
```

A new object takes its container's `DefaultFileMode`, `DefaultUid`, and `DefaultGid`, else the `Files` settings (0644, owner and group
0). An overwrite keeps the object's attributes and its ID. To change them:

- `PUT .../object/metadata` with `FileAttributes` holding any of `Mode` (octal text, `"0640"`), `Uid`, `Gid` (0 to 4294967294),
  `AccessedUtc`, `ModifiedUtc`, and `DosAttributes` (`ReadOnly`, `Hidden`, `System`, `Archive`, `Temporary`, `Offline`,
  `NotContentIndexed`). Nothing is rewritten: the extent ID, ETag, and version ID stay, and the change time becomes now. The
  other fields are read-only, and `400` names the one sent. `FileAttributes` with `versionId` is `400`.
- A raw `PUT .../object` (and an S3 `PutObject`) with the `x-pepperx-file-mode`, `x-pepperx-file-uid`, `x-pepperx-file-gid`, and
  `x-pepperx-file-mtime` request headers. A bad value is `400` before the body is read. They are applied in the transaction that
  commits the write, so no reader ever sees the new version with other attributes, and the change counter moves once.
- The same headers on a multipart initiate (`POST .../uploads`, and S3 `CreateMultipartUpload`) set the attributes of the object
  the upload completes into.
- S3 `CopyObject` makes the destination with the source's mode and Windows attributes. The headers override them; owner and group
  come only from the headers, else a new key takes the destination container's defaults and an existing key keeps its own.
- `FileAttributes` sent to `PUT .../object/metadata` together with labels, tags, or a metadata object change in the same rewrite.

WebSocket `ObjectUpdateMetadata` takes `FileAttributes` in `Body`, and MCP `pepperx_object_update_metadata` takes `fileAttributes`.
RESP does not show attributes.

### Object attributes: user metadata and content headers

S3 clients attach user metadata (`x-amz-meta-*`) and content headers (`Content-Disposition`,
`Content-Encoding`, `Content-Language`, `Cache-Control`, `Expires`) to an object, and S3 uploads may
store a checksum and a part layout. These are separate from labels, tags, and the metadata object, and
they belong to the object, not to a protocol: the S3 surface reads and writes the same fields as
`x-amz-meta-<name>` and the content headers ([`S3_API.md`](S3_API.md)), and S3 `CopyObject` carries
them.

| Field | Raw `PUT` header | JSON field | Read back |
|---|---|---|---|
| User metadata | `x-pepperx-user-<name>` | `UserMetadata` | `x-pepperx-user-<name>` headers; `UserMetadata` in metadata |
| `Content-Disposition` and the other content headers | The header itself | `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl` | The header; the field in metadata |
| `Expires` | `Expires` | `ExpiresHeader` | `Expires`; `ExpiresHeader` in metadata |
| Checksum | Computed: a full-object CRC64NVME of the bytes written (`S3.DefaultChecksumAlgorithm`, `None` turns it off); a structured value has none | Computed, as for a raw `PUT` | `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType` in metadata; S3 `GetObject` and `HeadObject` with `x-amz-checksum-mode: ENABLED` |
| Part layout | Set by a multipart completion | Set by a multipart completion | `PartCount` in metadata |

Rules:

- **Strings only.** A structured value refuses them with `400 BadRequest`, except that a raw
  envelope `PUT` ignores the `Cache-Control` and `Expires` request headers (clients send them on
  their own); the `CacheControl` and `ExpiresHeader` JSON fields are refused.
- **Names.** User metadata names are stored lowercase and must be HTTP token characters; two names
  that differ only by case are `400`. Names starting `pepperx-` are reserved (PepperX's own S3 headers
  use them) and are `400`.
- **Size.** User metadata is at most `Storage.MaxUserMetadataBytes` (default 2048, Amazon S3's 2 KB)
  UTF-8 bytes of names and values together; over it is `413 TooLarge`. Each content header is at
  most 8 KB (8192 bytes); a longer one is `400 BadRequest`. An empty content header is the same as none. Values may not hold control characters
  other than tab.
- **Per version.** Each version keeps its own fields: a read, `HEAD`, or metadata read with
  `versionId` returns that version's, and a [restore](#post-v10containerscontainerobjectrestorekeykeyversionidversionid)
  carries them to the new current version.
- **A write replaces them.** Every write of a key sets them from that write alone, as S3 `PutObject`
  does; an overwrite without them leaves none. Metadata and expiry updates keep them. Over RESP,
  `SET` is a new value and starts with none; in-place changes (`APPEND`, `SETRANGE`, `INCR`, ...)
  keep the user metadata and content headers and drop the checksum and part layout; `RENAME`,
  `MOVE`, and `COPY` keep every field.
- **Values that are not US-ASCII.** HTTP header values carry ASCII. On `GET` and `HEAD`, a user metadata
  value or content header that is not printable US-ASCII is sent RFC 2047 encoded as UTF-8 base64
  (`=?UTF-8?B?...?=`), as the S3 API and Amazon S3 send it; a printable ASCII value is sent as stored. Decode
  such a value to read the text (the PepperX SDKs decode user metadata). A raw `PUT` can send a user metadata
  value RFC 2047 encoded (`B` or `Q`, in UTF-8, US-ASCII, or ISO-8859-1, one or more encoded words separated
  by spaces), as the AWS SDKs encode one: it is stored decoded, so the metadata route, WebSockets, MCP, and S3
  return the text. A value that is not wholly well-formed encoded words is stored as sent. Content headers are
  stored as sent. The JSON form and the metadata route carry any value as JSON text.
- **Browsers.** A read lists the `x-pepperx-user-*`, `Content-Disposition`, and `Content-Encoding`
  headers it sends in `Access-Control-Expose-Headers`, so browser code can read them.

---

## Expiry

Any object of any type may carry an absolute expiry (`ExpiresUtc`). Objects without one never expire,
which is what every object written before 0.1.3 has. Hash fields and set members can also expire
individually; that is set over RESP or the [command interface](#command-interface) (`HEXPIRE`,
`HSETEX`, `SEXPIRE`, and the rest), not by these routes.

- **Setting it.** On write, with the `x-pepperx-ttl-seconds` / `x-pepperx-expires-utc` /
  `x-pepperx-no-expiry` headers or the JSON request fields. Afterwards, with
  [`PUT .../object/expiry`](#put-v10containerscontainerobjectexpirykeykey). A container can supply a
  [default TTL](#put-v10containerscontainerdefault-ttl) for writes that give none. The other protocols
  set the same value: [S3](S3_API.md#object-expiry) user metadata, [RESP](RESP_API.md)
  `EXPIRE`/`SET EX`, [WebSockets](WEBSOCKETS_API.md#object-expiry), and [MCP](MCP_API.md).
- **Reading it.** `ExpiresUtc` in object metadata, enumeration results, and write responses, and the
  `x-pepperx-expires-utc` header on `GET` and `HEAD`.
- **When it passes.** The object is gone at once, on every protocol and every controller: `GET`, `HEAD`,
  metadata, and `DELETE` answer `404`, enumeration and search skip it, and the key is free for a new
  write (including one with `nooverwrite`). This does not wait for cleanup.
- **Clock.** In Durable mode expiry is evaluated against the PostgreSQL server's clock, which all
  controllers share, so controllers never disagree about it. In Memory mode it is evaluated against the controller's
  own UTC clock with millisecond precision.
- **Cleanup.** In Durable mode the `expiry-sweep` schedule runs a sweep pass as an `ExpirySweep` job once for
  the cluster every `Expiry.SweepIntervalSeconds` (default 10; `Expiry.SweepBatchSize`, default 500), and the pass
  deletes expired objects, expired hash fields and set members, and time-series samples past retention
  ([JOBS.md](JOBS.md#schedules)). Each batch claims its rows with `FOR UPDATE SKIP LOCKED`, so a pass that a crash
  interrupts is safe to run again. A read that was already streaming
  an object when it expired finishes normally. In Memory mode expired keys are removed lazily on
  access and by an active sampler every `Storage.Memory.ActiveExpiryIntervalMs` (default 100).
- **Counters.** In Durable mode a container's `ObjectCount` and `TotalBytes` still include expired
  objects until the sweeper removes them, typically within one sweep interval.
- **Rehydration** never brings an expired object back. Expiry is recorded in the extent header at
  write time, and later changes in a small sidecar file next to the extent (`<extent>.expiry`), so a
  `Rebuild` restores each live object's current expiry and skips extents whose expiry has passed
  (`ExpiredRemoved` in the report: not restored, file kept). A structured value's first snapshot
  carries its expiry.

There is no HTTP caching logic here: PepperX does not interpret or emit `Cache-Control`, `Expires`, or
`Vary`. Expiry is storage lifetime only.

### `PUT /v1.0/containers/{container}/object/expiry?key={key}`

Set, change, or clear an object's expiry in place, for any type. The value is not rewritten and the
extent ID does not change.

```bash
# Expire in ten minutes
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/sessions/object/expiry?key=user-42' \
  -H 'Content-Type: application/json' -d '{"TtlSeconds":600}'

# Extend only (Redis EXPIRE ... GT)
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/sessions/object/expiry?key=user-42' \
  -H 'Content-Type: application/json' -d '{"ExpiresUtc":"2026-12-31T00:00:00Z","Condition":"IfGreater"}'

# Never expire (Redis PERSIST)
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/sessions/object/expiry?key=user-42' \
  -H 'Content-Type: application/json' -d '{}'
```

| Field | Type | Notes |
|---|---|---|
| `TtlSeconds` | long or null | Expire this many seconds from now. Zero or negative expires the object immediately |
| `ExpiresUtc` | string or null | Absolute ISO 8601 time. A time in the past expires the object immediately |
| `Condition` | string | `Always` (default), `IfNoExpiry` (Redis `NX`), `IfHasExpiry` (`XX`), `IfGreater` (`GT`), `IfLess` (`LT`). An object with no expiry counts as never expiring, so `IfGreater` never applies to it and `IfLess` always does |

Send `TtlSeconds` or `ExpiresUtc`, not both (`400`). Send neither to clear the expiry.

```json
{
  "ContainerName": "sessions",
  "Key": "user-42",
  "ExtentId": "ext_mxap24rr_fMVV7karxbG",
  "Applied": true,
  "PreviousExpiresUtc": "2026-12-05T17:44:46.800197Z",
  "ExpiresUtc": "2026-12-05T17:54:46.800197Z"
}
```

`200` whether or not the condition was met (`Applied` says which). `404` if the object does not exist
or has already expired: an expired object cannot be revived by clearing its expiry, as in Redis.

---

## Versioning

A container can keep every version of its objects, as an Amazon S3 bucket does. This section is the
route reference; [`VERSIONING.md`](VERSIONING.md) explains the model, retention, capacity, backups, and
how the other protocols see versions. Versioning is a per-container state:

| State | Meaning |
|---|---|
| `Unversioned` | The default. An overwrite or a delete replaces the object; nothing is kept. Every object is version `null` |
| `Enabled` | Every write creates a new version with a generated version ID. An overwrite keeps the previous version (it becomes *noncurrent*), and a delete without a version ID leaves a *delete marker*, so the key reads as absent but its versions remain |
| `Suspended` | New writes get version `null` and replace any earlier `null` version; versions already kept stay. A container that has been versioned can be suspended but never returned to `Unversioned` |

Structured values keep every version too: each command that changes a hash, a list, or another
Redis type keeps a copy of the value as it was, and replacing or deleting one keeps it as well
([how](VERSIONING.md#structured-values-keep-every-version)). `GET` and `HEAD` with the `versionId` of
a structured version return its JSON envelope with the envelope content type and ETag, exactly as a
read of the current value does, and the restore route makes it current again.

A version ID is a 32-character string of digits and lowercase letters that sorts in write order, or the
literal `null` for the null version. It is distinct from `x-pepperx-version`, the per-key write
counter of a structured value. Reads without a version ID read the current version, exactly as in an
unversioned container; a key whose latest version is a delete marker is absent (`404`) from reads,
listings, and search.

Every object write (`PUT` and `POST` object, a metadata update) answers `x-pepperx-version-id`, and its
JSON body carries `VersionId`; so does a multipart completion. Every read and `HEAD` answers
`x-pepperx-version-id`. Object metadata carries `VersionId`, `IsLatest`, and `IsDeleteMarker`.

The container record (every route that returns a container) carries the state, the retention
settings, and three counters:

| Field | Meaning |
|---|---|
| `VersioningState` | `Unversioned`, `Enabled`, or `Suspended` |
| `NoncurrentVersionExpirationDays` | Retention: days after a version becomes noncurrent before it is removed, or `null` |
| `NewerNoncurrentVersions` | Retention: newest noncurrent versions of each key kept regardless of age, or `null` |
| `ExpiredObjectDeleteMarkerCleanup` | Retention: remove a delete marker that is the only version left of its key |
| `NoncurrentVersionCount`, `NoncurrentBytes` | Noncurrent versions and their bytes; not counted in `ObjectCount` and `TotalBytes` |
| `DeleteMarkerCount` | Delete markers |

### `GET` and `PUT /v1.0/containers/{container}/versioning`

Read or change the versioning state. The body of a `PUT`, and the answer of both, is
`{ "State": "Enabled" }`. `PUT` takes `Enabled` or `Suspended` (case-insensitive); setting the current
state again is a no-op. Asking for `Unversioned` after the container has been versioned is
`400 InvalidVersioningTransition`. `404` if the container does not exist.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/documents/versioning' \
  -H 'Content-Type: application/json' -d '{"State":"Enabled"}'
```
```json
{ "State": "Enabled" }
```

### `GET` and `PUT /v1.0/containers/{container}/retention`

Read or replace the version retention: how long noncurrent versions are kept. A `PUT` replaces all three
values and answers the stored values; `null` (or an absent number) clears it, and an absent boolean is
`false`. `NoncurrentVersionExpirationDays` is 1 to 36500 and `NewerNoncurrentVersions` 1 to 100; a value
outside is `400`. Retention may be set on an unversioned container and applies once it keeps versions.
The S3 lifecycle configuration of the bucket edits the same settings.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/documents/retention' \
  -H 'Content-Type: application/json' \
  -d '{"NoncurrentVersionExpirationDays":30,"NewerNoncurrentVersions":5,"ExpiredObjectDeleteMarkerCleanup":true}'
```
```json
{ "NoncurrentVersionExpirationDays": 30, "NewerNoncurrentVersions": 5, "ExpiredObjectDeleteMarkerCleanup": true }
```

### `GET /v1.0/containers/{container}/versions`

One page of the container's versions and delete markers (S3 `ListObjectVersions`), in key order (the
byte order of the UTF-8 key) and newest first within a key. Query: `prefix`, `delimiter` (keys are
rolled up to the first delimiter after the prefix into `CommonPrefixes`), `keyMarker` and
`versionIdMarker` (the previous page's `NextKeyMarker` and `NextVersionIdMarker`), and `maxResults` (1 to
1000, default 1000; versions and common prefixes together count toward it). `versionIdMarker` needs
`keyMarker`. An unversioned container lists each current object as its only version, `null`.

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/documents/versions?prefix=logs/&delimiter=/&maxResults=2'
```
```json
{
  "Prefix": "logs/", "Delimiter": "/", "KeyMarker": null, "VersionIdMarker": null,
  "NextKeyMarker": "logs/a.txt", "NextVersionIdMarker": "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1",
  "MaxResults": 2, "IsTruncated": true,
  "CommonPrefixes": ["logs/2026/"],
  "Versions": [
    { "Key": "logs/a.txt", "VersionId": "0mj2b6z5k1a1b2c3d4e5f6g7h8i9j0k1", "IsLatest": true, "IsDeleteMarker": false,
      "SizeBytes": 12, "Etag": "9e107d9d372bb6826bd81d3542a419d6", "Sha256": "...", "ContentType": "text/plain",
      "ValueType": "String", "VersionSequence": 41, "CreatedUtc": "2026-12-11T18:00:00.000Z", "NoncurrentSinceUtc": null }
  ]
}
```

| Field | Meaning |
|---|---|
| `Key`, `KeyBase64` | The key; `Key` is `null` and `KeyBase64` carries the bytes for a key that is not valid UTF-8 |
| `VersionId` | The version ID, or `null` (the string) for a null version |
| `IsLatest` | The newest version of its key (a delete marker can be the latest) |
| `IsDeleteMarker` | A delete marker: no content, `SizeBytes` 0, `Etag`, `Sha256`, and `ContentType` `null` |
| `Etag` | The payload's MD5, or `hex-N` for a multipart object |
| `CreatedUtc` | When the version was written |
| `NoncurrentSinceUtc` | When it stopped being current, or `null` |
| `ExpiresUtc` | The current version's expiry; absent when none |

### `POST /v1.0/containers/{container}/versions/enumerate`

The same listing with the query in a JSON body (`Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`,
`MaxResults`; all optional), for prefixes and markers too long for a URL.

### Reading a version

`GET`, `HEAD`, and `GET .../object/metadata` take `versionId`: a version ID from a listing or a write,
or `null` for the null version.

| Case | Answer |
|---|---|
| A version with content, current or noncurrent | `200` with that version's bytes (or headers, or metadata) and `x-pepperx-version-id`. A structured version answers its JSON envelope with `application/vnd.pepperx.value+json`, its ETag, and `?offset=&count=` paging, as a read of the current value does |
| A delete marker's version ID on `GET` or `HEAD` | `405 MethodNotAllowed` with `x-pepperx-delete-marker: true` and the marker's `x-pepperx-version-id` |
| A delete marker's version ID on `.../object/metadata` | `200` with the marker's metadata (`IsDeleteMarker: true`) and `x-pepperx-delete-marker: true` |
| A version the key does not have | `404 NoSuchVersion` |
| A value that is not `null` or a 32-character version ID | `400 BadRequest` |

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/documents/object?key=report.txt&versionId=0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1'
```

`PUT .../object/metadata` and its tags apply to the current version. With `versionId` they apply to that
version: the current version takes every change, and a noncurrent version takes `Labels` and `Tags` only, in place
(changing its `Object` is `400`). An unknown version is `404 NoSuchVersion` and a delete marker is `405`.

### Deleting

| Request | Unversioned container | Versioned container |
|---|---|---|
| `DELETE .../object?key=K` | Removes the object; `x-pepperx-version-id: null` | Leaves a delete marker; `x-pepperx-version-id` is the marker's and `x-pepperx-delete-marker: true`. The previous version becomes noncurrent |
| `DELETE .../object?key=K&versionId=V` | `V` must be `null`: removes the object | Removes version or marker `V` permanently; `x-pepperx-version-id: V`, and `x-pepperx-delete-marker: true` when it was a marker. When `V` was the latest, the next newest version becomes current; removing the latest delete marker undeletes the key |

Both answer `204`. An unknown `versionId` is `404 NoSuchVersion`.

### `POST /v1.0/containers/{container}/object/restore?key={key}&versionId={versionId}`

Copy version `versionId` of the key to a new current version: the undo of an overwrite or a delete. The
source version stays where it is. `200` with the result below and the new version's `x-pepperx-version-id`.
`versionId` is required (`400` without it); a delete marker has nothing to restore
(`405`), and an unknown version is `404 NoSuchVersion`.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/documents/object/restore?key=report.txt&versionId=0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1'
```
```json
{ "Key": "report.txt", "SourceVersionId": "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1", "VersionId": "0mj2b6z5k2a1b2c3d4e5f6g7h8i9j0k1" }
```

To undelete a key whose latest version is a delete marker, either restore an older version or delete the
marker by its version ID.

---

## Search and enumeration

Five endpoints share one query shape, three with it in a JSON body and two with a subset of it in the
query string:

| Endpoint | Scope |
|---|---|
| `POST /v1.0/containers/enumerate` | Containers |
| `GET /v1.0/containers` | Containers, [query string form](#via-query-string) |
| `POST /v1.0/containers/{container}/objects/enumerate` | Objects in one container. `404` if the container does not exist |
| `GET /v1.0/containers/{container}/objects` | Objects in one container, [query string form](#via-query-string). `404` if the container does not exist |
| `POST /v1.0/objects/enumerate` | Objects across every container |

These search PepperX object metadata (keys, labels, tags, value types). Full-text, numeric, tag,
geo, and vector search over the contents of hashes and JSON documents is the Query Engine; see
[`SEARCH.md`](SEARCH.md) and [Search indexes](#search-indexes).

### Query

```json
{
  "MaxResults": 100,
  "Skip": 0,
  "Ordering": "CreatedDescending",
  "Prefix": "metrics/",
  "Suffix": ".json",
  "Labels": ["metric", "cpu"],
  "Tags": { "resolution": "1m" },
  "ValueTypes": ["Hash", "SortedSet"],
  "Containers": ["telemetry", "backups"],
  "Names": ["telemetry", "backups"],
  "CreatedAfterUtc": "2026-07-01T00:00:00Z",
  "CreatedBeforeUtc": "2026-08-01T00:00:00Z",
  "CaseInsensitive": false,
  "ContinuationToken": null
}
```

| Field | Type | Default | Notes |
|---|---|---|---|
| `MaxResults` | int | 100 | Clamped to 1 to 1000 |
| `Skip` | int | 0 | Offset paging; prefer `ContinuationToken` for deep pages. Not with `ContinuationToken` (`400`) |
| `Ordering` | enum | `CreatedDescending` | `CreatedAscending`, `CreatedDescending`, `KeyAscending`, `KeyDescending` |
| `Prefix` / `Suffix` | string | null | Match on the key, as text against the key's UTF-8 bytes |
| `Labels` | array | null | **All** listed labels must be present |
| `Tags` | object | null | **All** listed pairs must match |
| `ValueTypes` | array | null | Keep only values of these types (`String`, `Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, `BloomFilter`, `CuckooFilter`, `CountMinSketch`, `TopK`, `TDigest`, `TimeSeries`, `VectorSet`). Any listed type matches |
| `Containers` | array | null | Cross-container search only; omit for all |
| `Names` | array | null | Container enumeration only: exact container names, at most 1000 (more is a `400`). Names that match no container are skipped. Omit, or pass an empty array, for every container |
| `CreatedAfterUtc` / `CreatedBeforeUtc` | timestamp | null | Half-open range; `CreatedAfterUtc` must be before `CreatedBeforeUtc` (`400` otherwise) |
| `CaseInsensitive` | bool | false | Applies to prefix, suffix, labels, and tags |
| `ContinuationToken` | string | null | From a previous response. Only with `CreatedAscending` or `CreatedDescending` ordering (`400` otherwise) |

Labels and tags are conjunctive: `["metric","cpu"]` finds objects carrying both, not either. There is
no disjunction; run separate queries and union the results if you need one.

### Response

```json
{
  "Success": true,
  "StartUtc": "2026-12-06T09:08:57.615707Z",
  "EndUtc": "2026-12-06T09:08:57.615709Z",
  "MaxResults": 100,
  "TotalRecords": 1420,
  "RecordsRemaining": 1320,
  "ContinuationToken": "eyJvIjoxMDB9",
  "EndOfResults": false,
  "Objects": [ ]
}
```

Each object in `Objects` has the [metadata](#get-v10containerscontainerobjectmetadatakeykey) shape,
including `ValueType`, `Version`, `MemberCount`, `MemberBytes`, and `EncodingHint`, and `Key` null
plus `KeyBase64` for a key that is not valid UTF-8 ([binary keys](#binary-keys-and-the-empty-key)).
`TotalRecords` counts everything matching the filter, not just this page. A file with several names
(hard links) is listed, and counted, under each of them, in every order. Page by following
`ContinuationToken` until `EndOfResults` is true; that is stable under concurrent writes in a way that
`Skip` is not.

### Via query string

`GET /v1.0/containers` and `GET /v1.0/containers/{container}/objects` accept the query as
parameters: `maxResults`, `skip`, `ordering`, `continuationToken`, `prefix`, `suffix`,
`createdAfterUtc`, `createdBeforeUtc`, and `caseInsensitive`; for containers, `names` (a
comma-separated list such as `names=users,orders`, at most 1000); and, for objects, `valueType` (a
comma-separated list such as `valueType=Hash,List`), `labels` (comma-separated, `labels=metric,cpu`),
and `tags` (comma-separated `key=value` pairs, `tags=resolution=1m,host=web-01`). A label or tag that
contains a comma needs the POST form. An invalid value (a non-numeric `maxResults`, an unknown
`ordering` or value type) is a `400`.

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/telemetry/objects?prefix=metrics/&labels=cpu&valueType=String&maxResults=50'
```

---

## Command interface

Two routes run Redis data-type commands directly, without a Redis client. They use the same parser
and engine as RESP, so a command behaves and replies exactly as it does there. The full rules,
including the reply-mapping table, are in [`DATA_TYPES.md`](DATA_TYPES.md#the-command-interface).

Both routes create the container if it does not exist, as RESP does. Both answer `501 NotImplemented`
on a controller without a data-type engine.

### `POST /v1.0/containers/{container}/command?key={key}`

Run one command against one key.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/users/command?key=user:42' \
  -H 'Content-Type: application/json' \
  -d '{"Command":"HINCRBY","Arguments":["visits",1]}'
```
```json
{ "Reply": 43 }
```

| Field | Type | Notes |
|---|---|---|
| `Command` | string | Command name, case-insensitive. A subcommand may be included (`"XGROUP CREATE"`) or sent as the first argument |
| `Arguments` | array | The command's remaining arguments after the key, as JSON strings or numbers. A number reaches the command as its JSON text (`1.5` is `"1.5"`) |
| `ArgumentEncoding` | string | `Utf8` (default) or `Base64`. With `Base64`, every string argument is base64 of the bytes to send, for binary members and values, and for extra keys of multi-key commands that are not text. Numbers are unaffected |
| `Key` | string | The key, as an alternative to `?key=`. `""` is the empty key; an absent or `null` `Key` means a keyless command |
| `KeyBase64` | string | The key bytes in base64 (standard or URL-safe alphabet, padding optional), for a key that is not valid UTF-8, as an alternative to `?keyBase64=`. `""` is the empty key |

Every key source given (`?key=`, `?keyBase64=`, `Key`, `KeyBase64`) must name the same bytes; `null` counts as
absent. Sources that differ, or `KeyBase64` that is not valid base64, are a `400 BadRequest`.

**Where the key goes.** The key is never in `Arguments`. The server inserts it where Redis expects
the command's first key: after the subcommand for `XGROUP`, `XINFO`, `OBJECT`, and `MEMORY`; after the
operation for `BITOP`; after `numkeys` for `LMPOP`, `ZMPOP`, `SINTERCARD`, `ZINTERCARD`, `ZUNION`,
`ZINTER`, `ZDIFF`, and `MSETEX`; after `STREAMS` for `XREAD` and `XREADGROUP`. Extra keys of
multi-key commands (`SMOVE`, `ZUNIONSTORE`, `LMOVE`, `RENAME`) are ordinary arguments, and must be in
the same container.

**Binary keys and the empty key.** A key that is not valid UTF-8 goes in `KeyBase64` or
`?keyBase64=`. The empty key is `"Key": ""` (or `"KeyBase64": ""`, or an empty `?keyBase64=`); since 0.7.0 (F15) a
command that writes it is refused with `400 InvalidKey`, as on every protocol, and a read finds nothing.
An empty `?key=` means no key, so it never names the empty key:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/users/command' \
  -H 'Content-Type: application/json' \
  -d '{"KeyBase64":"dXNlcjr/AA==","Command":"SET","Arguments":["v"]}'

curl -X POST 'http://127.0.0.1:8000/v1.0/containers/users/command' \
  -H 'Content-Type: application/json' \
  -d '{"Key":"","Command":"GET"}'
```

A reply that holds a key that is not valid UTF-8 (`KEYS`, `SCAN`, `RANDOMKEY`, `FT.SEARCH` document
ids, `TS.QUERYINDEX`) comes back with `"ReplyEncoding": "Base64"`, as any reply holding invalid
UTF-8 does.

**Keyless commands.** `FT.*`, `TS.MGET`, `TS.MRANGE`, `TS.MREVRANGE`, `TS.QUERYINDEX`, and the
container-wide `KEYS`, `SCAN`, `DBSIZE`, `RANDOMKEY`, and `FLUSHDB` take no key: omit `?key=`, and
`Arguments` is the whole argument list. Sending a key with one of them is a `400`.

**The empty key.** `"Key": ""` in the body names the empty key; an empty `?key=` means no key. Keys
must be file paths (F15), so the empty key is refused on every protocol: a command that writes it fails
with `400 InvalidKey` here and over RESP, and the object routes refuse `key=` with an empty value with
`400` `BadRequest` and "Keys must be file paths, so the empty key is refused on every protocol."

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/users/command' \
  -H 'Content-Type: application/json' \
  -d '{"Command":"FT.SEARCH","Arguments":["idx:users","@name:ada"]}'
```

**Single container.** Every key a command reaches must be in the URL's container. `COPY ... DB n` and
`MOVE` to another database are refused with `400 CommandNotAllowed`.

**Replies.** The response is `{ "Reply": ... }`. Strings become JSON strings, integers and doubles
numbers (`inf`, `-inf`, and `nan` as strings), nil `null`, arrays and sets arrays, maps objects (or
arrays of `[key, value]` pairs when a key is not a string or repeats), and booleans booleans. When any
string in the reply is not valid UTF-8, every string in it is base64 and the response adds
`"ReplyEncoding": "Base64"`. Replies use the RESP3 shapes. See the
[reply mapping](DATA_TYPES.md#reply-mapping).

**Errors.** A Redis error reply is `400` with `Error: CommandError` and the Redis text verbatim:

```json
{
  "Error": "CommandError",
  "Message": "WRONGTYPE Operation against a key holding the wrong kind of value",
  "StatusCode": 400
}
```

**Not allowed.** These are refused with `400 CommandNotAllowed`, whose message says why:

| Group | Commands |
|---|---|
| Connection | `PING`, `ECHO`, `HELLO`, `SELECT`, `QUIT`, `RESET`, `AUTH`, `CLIENT`, `COMMAND`, `READONLY`, `READWRITE` |
| Server | `CONFIG`, `INFO`, `TIME`, `LASTSAVE`, `FLUSHALL`, `SAVE`, `BGSAVE`, `BGREWRITEAOF`, `SHUTDOWN`, `DEBUG`, `MONITOR`, `SWAPDB`, `REPLICAOF`, `SLAVEOF`, `CLUSTER`, `FAILOVER`, `WAIT`, `WAITAOF`, `ACL`, `MODULE`, `SLOWLOG`, `LATENCY`, `LOLWUT`, `ROLE`, `SYNC`, `PSYNC`, `MIGRATE` |
| Transaction control | `MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH` (use [`/transaction`](#post-v10containerscontainertransaction)) |
| Pub/sub | `SUBSCRIBE`, `UNSUBSCRIBE`, `PSUBSCRIBE`, `PUNSUBSCRIBE`, `SSUBSCRIBE`, `SUNSUBSCRIBE`, `PUBLISH`, `SPUBLISH`, `PUBSUB` |
| Scripting | `SCRIPT` and `FUNCTION` always; `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `FCALL`, and `FCALL_RO` unless the controller allows them ([Lua scripts](#lua-scripts)) |
| Blocking | `BLPOP`, `BRPOP`, `BLMOVE`, `BRPOPLPUSH`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`, and `XREAD`/`XREADGROUP` with `BLOCK` (without `BLOCK` they are allowed) |

Every other command the server parses is allowed: strings, bits, HyperLogLog, keys, hashes and hash
field expiry, lists, sets and set-member expiry, sorted sets, geo, streams, JSON, the probabilistic
types, time series, vector sets, the Query Engine, `DUMP`, and `RESTORE`.

Other statuses: `400 BadRequest` for a missing body, invalid JSON, a property given twice (also in another
letter case), or an empty `Command`; `507
InsufficientStorage` in Memory mode when a write needs memory the limit does not allow.

### `POST /v1.0/containers/{container}/transaction`

Run several commands atomically and isolated, the equivalent of `MULTI`/`EXEC`, optionally guarded by
watched key versions (`WATCH`).

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/shop/transaction' \
  -H 'Content-Type: application/json' \
  -d '{
    "Watch": [ { "Key": "stock:42", "Version": 17 } ],
    "Commands": [
      { "Key": "stock:42", "Command": "DECRBY", "Arguments": [ 1 ] },
      { "Key": "orders",   "Command": "RPUSH",  "Arguments": [ "order-981" ] } ] }'
```
```json
{ "Executed": true, "Replies": [ 6, 12 ] }
```

| Field | Type | Notes |
|---|---|---|
| `Commands` | array | Required, at least one and at most `Resp.MaxTransactionCommands` (default 10,000). Each entry has the [`/command` fields](#post-v10containerscontainercommandkeykey) with the key in `Key` (omitted for keyless commands) |
| `Watch` | array | Optional. Each entry is `{ "Key": ..., "Version": ... }`, or `KeyBase64` in place of `Key` for a key that is not valid UTF-8. `"Key": ""` watches the empty key. `Version` comes from `x-pepperx-version` on a read or head, `Version` in metadata, or `Version` in a write result. `0` means the key did not exist, so the transaction runs only if it still does not |

Outcomes:

- **Executed.** `200 { "Executed": true, "Replies": [...] }`, one reply per command in order. A
  command that fails at run time (for example `WRONGTYPE`) puts `{ "Error": "<Redis text>" }` in its
  place, and later commands still run. There is no rollback, as in Redis.
- **A watched key changed.** `200 { "Executed": false, "Replies": null }`. Nothing ran. Every write
  path on every protocol bumps a key's version, so a change made over RESP, S3, WebSockets, or MCP is
  noticed, as are expiry and eviction.
- **A command does not parse.** `400 CommandError` whose message starts with
  `EXECABORT Transaction discarded because of previous errors:` and names the entry, for example
  `Commands[1] (RPUSH): ERR wrong number of arguments for 'rpush' command`. Nothing ran.
- **A command is not allowed.** `400 CommandNotAllowed`. Nothing ran.
- **Malformed request.** `400 BadRequest` for no commands, too many commands, or a watch without a
  key.

In Memory mode the transaction holds the lock stripes of every key it touches; in Durable mode it runs
in one PostgreSQL transaction holding every key's advisory lock, so it is atomic across controllers. See
[`DATA_TYPES.md`](DATA_TYPES.md#transactions).

### Lua scripts

`/command` and `/transaction` run `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `FCALL`, and `FCALL_RO` when
`Resp.Scripting.AllowOnCommandInterface` is `true`. It is `false` by default, and the commands are then refused with
`400 CommandNotAllowed`. The WebSocket `Command` and `Transaction` operations follow the same setting. MCP has its own,
`Resp.Scripting.AllowOnMcp`.

A script request has no `Key`. `Arguments` holds the script (or its SHA-1, or the function name), the number of keys, the
keys, and the other arguments, as in Redis:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/shop/command' \
  -H 'Content-Type: application/json' \
  -d '{"Command":"EVAL","Arguments":["return redis.call(\"incrby\", KEYS[1], ARGV[1])",1,"visits",5]}'
```
```json
{ "Reply": 5 }
```

- Replies, errors, and [limits](RESP_API.md#settings-and-limits) are those of the same script over RESP. An unknown SHA-1 is
  `400 CommandError` with `NOSCRIPT No matching script. Please use EVAL.`
- Scripts and libraries are shared with RESP: `EVALSHA` finds a script that a RESP client loaded, and the reverse. `SCRIPT`
  and `FUNCTION` run only over RESP, so libraries are loaded there.
- A script reaches only the container of its request. `SELECT`, `MOVE`, `FLUSHALL`, and `COPY` to another database fail inside it.
- In a transaction, a script that fails puts `{ "Error": "..." }` in its place. In Durable mode a script that exceeds a limit
  undoes the whole transaction, and the answer is `400 CommandError` starting with `EXECABORT`.
- When the client closes the connection, its script stops. A Memory-mode script that has already written runs to its end.
- Scripts need the RESP listener (`Resp.Enabled`), although the request does not use it.
- Through PepperX.Warden, scripts over REST and WebSockets also need Warden's own setting and the caller's permissions
  ([WARDEN.md](WARDEN.md#scripts-over-rest-and-websockets)). Warden refuses them over MCP.

Turning the setting on lets everyone who can reach the REST or WebSocket port run Lua on the controller, within the limits. To turn it on
while the controller runs, send `{"ScriptingAllowOnCommandInterface":true}` to [`PUT /v1.0/admin/settings`](#put-v10adminsettings). With
several controllers, restart the others so that they read the file again. [SCRIPTING.md](SCRIPTING.md) is a guide to scripts for
application developers.

#### Rules from a proxy (`ScriptContext`)

A proxy that authorizes commands sees `EVAL` in the body but not the commands the script calls. It can send the rules for
the script with the request, as PepperX.Warden does. The request then needs both of these:

- `ScriptContext` in the body, next to `Command` or `Commands`: the JSON document of
  [`PEPPERX.SCRIPTCONTEXT`](RESP_API.md#rules-for-the-scripts-of-a-connection-pepperxscriptcontext), as a string. Its
  `Containers` must list the container of the request.
- `PEPPERX.SCRIPTCONTEXT` and a space before the name of every script command.

```json
{
  "Command": "PEPPERX.SCRIPTCONTEXT EVAL",
  "Arguments": ["return redis.call('get', KEYS[1])", 1, "visits"],
  "ScriptContext": "{\"Scope\":\"tenant-1\",\"Containers\":[{\"Name\":\"shop\",\"Commands\":0}],\"CommandSets\":[[\"get\"]]}"
}
```

A controller that does not know these rules answers that the command is unknown, so no script runs without them. A controller that
does know them refuses the prefix without the property, the property without the prefix, and the property inside an entry
of `Commands`. The rules come on top of the limits above: the script still reaches only the container of its request.

The response has the header `x-pepperx-script-denials` with the commands that the rules refused, as a JSON array. It is
`[]` when nothing was refused, also present on errors, and missing only when the controller did not accept the rules:

```
x-pepperx-script-denials: [{"Command":"del","Script":"a42059b3...","Count":2}]
```

Over WebSockets the same array is the `ScriptDenials` property of the response. MCP does not accept `ScriptContext`.

The controller trusts whoever sends the rules, so a proxy has to remove or refuse `ScriptContext` and `PEPPERX.*` commands from
its own clients.

---

## Search indexes

Query Engine indexes (`FT.CREATE`) are not keys and have no envelope. These two routes expose them
read-only; indexes are created, changed, queried, and dropped with `FT.*` over RESP or the
[command interface](#command-interface). See [`SEARCH.md`](SEARCH.md).

### `GET /v1.0/containers/{container}/indexes`

The container's indexes, as `FT._LIST` returns them.

```json
{ "Indexes": [ "idx:users", "idx:products" ] }
```

### `GET /v1.0/containers/{container}/indexes/{name}`

One index or alias: the `FT.INFO` reply (RESP3 shape) as a JSON object, with Redis's field names
(`index_name`, `index_options`, `index_definition`, `attributes`, `num_docs`, `indexing`,
`percent_indexed`, and the rest). Abbreviated:

```json
{
  "index_name": "idx:users",
  "index_definition": { "key_type": "HASH", "prefixes": [ "user:" ], "default_score": "1" },
  "attributes": [ { "identifier": "name", "attribute": "name", "type": "TEXT", "WEIGHT": "1" } ],
  "num_docs": 1200,
  "indexing": 0,
  "percent_indexed": 1
}
```

A prefix that is not valid UTF-8 is `null` in `index_definition.prefixes`, and the response gains a
top-level `PrefixesBase64`, a list parallel to the prefixes holding the base64 of every prefix that is
not text (`null` for the text ones). `PrefixesBase64` is present only when at least one prefix is not
text.

`404 NotFound` when no index or alias has that name. Indexes are per container, which is the RESP
database the container maps to.

---

## Backups

Durable mode only. A backup records which extents every object in a container (or in all containers)
uses at one moment; no payload is copied, and an extent a backup references is never destroyed until
the backup is deleted. In Memory mode every backup route answers `409 NotSupportedInMode`. The model,
retention, the extent states, and the `rehydrate --from-backup` command are described in
[`BACKUPS.md`](BACKUPS.md).

| Route | Purpose |
|---|---|
| `POST /v1.0/backups` | Take a backup. Body (all optional): `Name`, `Container` (omit for all containers), `RetentionDays`, `IncludeVersions` (`true` keeps every version and delete marker of a versioned container; by default only current objects). `201` with the completed record, or with `?async=true`, `202` at once with the record in state `Creating`. `404` if the container does not exist |
| `GET /v1.0/backups` | List backups, newest first. Query: `maxResults` (1 to 1000, default 100), `continuationToken`, `container`, `containers` (names, comma-separated, at most 1000: only backups of those containers) |
| `POST /v1.0/backups/enumerate` | The same list with the query in a JSON body: `MaxResults`, `ContinuationToken`, `Container`, `Containers` (an array of at most 1000 names). Use it when the container list is too long for a URL |
| `GET /v1.0/backups/{id}` | Read one backup, with its state (`Creating`, `Completed`, `Failed`) and progress (`PlannedObjects`, `ProcessedObjects`). `404` if unknown |
| `DELETE /v1.0/backups/{id}` | Delete a backup and release its references; extents nothing else uses are reclaimed. `204`; `409` while it is still being taken |
| `POST /v1.0/backups/{id}/restore` | Restore it. Body (all optional): `TargetContainer` (created when missing; omit to restore into the original containers), `SourceContainer` (one container of a backup of all containers), `ClearTarget`. Restored objects share the backup's extents. `200` with the restore result; `409` if the backup is not completed |

Every container backup records the container's id and name (`ContainerId`, `ContainerName`); a backup
of all containers has neither. `container` and `containers` match on the name, and when both are given both
apply. A name with no backups matches nothing. More than 1000 names is a `400`.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/backups' \
  -H 'Content-Type: application/json' -d '{"Name":"before-migration","Container":"users"}'

curl -X POST 'http://127.0.0.1:8000/v1.0/backups/enumerate' \
  -H 'Content-Type: application/json' -d '{"Containers":["users","orders"],"MaxResults":100}'

curl -X POST 'http://127.0.0.1:8000/v1.0/backups/bkp_mxb0f1x2_Q8sLr2PzV1a/restore' \
  -H 'Content-Type: application/json' -d '{"TargetContainer":"users-restored"}'
```

---

## Snapshots and clones

A snapshot is a read-only view of one container at one instant: every current object, noncurrent version, and
delete marker. In Durable mode it holds them by reference, so no payload is copied, and writers to the container
wait at most `Snapshots.MaxCaptureStallMs` while the instant is fixed. In Memory mode the capture holds the
container for its whole length, structured values are copied, and every copied byte counts against
`MaxMemoryBytes`: a snapshot that does not fit is `507 InsufficientStorage` and nothing is evicted. A Memory-mode
snapshot is lost when the node restarts. A snapshot can be read in place, rolled back to, restored from in part,
or cloned into a new container. A clone is an independent full copy: writes to the clone never change the
source, and the reverse. With `Snapshots.Enabled` false, taking a snapshot or a clone is `409 SnapshotsDisabled`
(existing snapshots can still be read and deleted).

A snapshot also keeps the container's search catalog: every Query Engine index definition (its `FT.CREATE` and
each `FT.ALTER`), aliases, synonym groups, and dictionaries, read just before the objects are captured (an index
created, altered, or dropped in that moment may be missed). A clone, and a restore into a container the restore
creates, recreates them over the copied objects, so `FT.SEARCH` there answers as it did on the source at the
snapshot's instant; vector sets are copied as objects and `VSIM` answers the same way. Rollback, and restore into a
container that exists, leave that container's definitions as they are. See [Search](SEARCH.md#snapshots-clones-and-restores).

A snapshot is addressed by its name or its `snp_` identifier under the container it was taken of. It outlives
its container: after the container is deleted, the container-scoped routes still find the snapshot by the name
the container had, and `GET /v1.0/snapshots` still lists it.

| Route | Purpose |
|---|---|
| `POST /v1.0/containers/{container}/snapshots` | Take a snapshot. Body (all optional): `Name`, `Description`, and `RetentionDays` (0 to 36500; 0 keeps it until deleted) or `ExpiresUtc` (not both). `201` with the ready snapshot |
| `GET /v1.0/containers/{container}/snapshots` | List the container's snapshots, newest first, including those of a deleted container that had this name. Query: `maxResults`, `continuationToken`, `skip`, `kind` |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}` | Read a snapshot by name or identifier |
| `DELETE /v1.0/containers/{container}/snapshots/{snapshot}` | Delete a snapshot. Payloads only it held are reclaimed. `204`. A name means the live container's snapshot; one of an earlier container of that name is deleted by its identifier (`404` by name). When the container is deleted, a name that several containers of that name used is refused with `409 Conflict` |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}/objects` | List the snapshot's objects in key order. Query: `maxResults`, `continuationToken`, `skip`, `prefix`, `includeVersions` |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}/object?key={key}` | Read an object as the snapshot holds it |
| `HEAD /v1.0/containers/{container}/snapshots/{snapshot}/object?key={key}` | The headers that GET would send, with no body; an error is its status with no body (`404` for a missing snapshot or key, `409` for a snapshot that is not ready) |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}/object/metadata?key={key}` | Read the record of an object in the snapshot, without its payload |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}/fs/entry`, `/fs/entries`, `/fs/data` | Read a file's attributes, a folder by page, or bytes as the snapshot holds them, by `path` or `node`. See [FILESYSTEM_API.md](FILESYSTEM_API.md#snapshots) |
| `GET /v1.0/containers/{container}/fs/objects/{id}/snapshots` | The snapshots that hold a live folder, newest first, with its path in each |
| `POST /v1.0/containers/{container}/snapshots/{snapshot}/rollback` | Make the container match the snapshot |
| `POST /v1.0/containers/{container}/snapshots/{snapshot}/rollback/preview` | What a rollback would restore and delete, changing nothing |
| `POST /v1.0/containers/{container}/snapshots/{snapshot}/restore` | Restore some or all of the snapshot's current objects, into the container or another one |
| `POST /v1.0/containers/{container}/snapshots/{snapshot}/clone` | Create a new container as a full copy of the snapshot |
| `POST /v1.0/containers/{container}/clone` | Create a new container as a full copy of this container now |
| `GET /v1.0/containers/{container}/clone` | Read the clone record of a container made by a clone |
| `GET /v1.0/containers/{container}/lineage` | What the container was cloned from, and the clones made from it |
| `GET /v1.0/containers/{container}/snapshot-space` | How the container's space divides between live data and its snapshots |
| `GET /v1.0/containers/{container}/snapshot-schedules` | List the container's schedules by name. Query: `maxResults`, `continuationToken`, `skip` |
| `PUT /v1.0/containers/{container}/snapshot-schedules/{schedule}` | Create (`201`) or replace (`200`) a schedule |
| `GET /v1.0/containers/{container}/snapshot-schedules/{schedule}` | Read a schedule by name or `sch_` identifier |
| `DELETE /v1.0/containers/{container}/snapshot-schedules/{schedule}` | Delete a schedule. `204` |
| `POST /v1.0/containers/{container}/snapshot-schedules/{schedule}/preview` | What the next run would keep and delete if the schedule were saved with this body |
| `GET /v1.0/snapshots` | List every container's snapshots, newest first. Query: `maxResults`, `continuationToken`, `skip`, `kind`, `container`, `containers` |
| `GET /v1.0/snapshots/{id}` | Read a snapshot by identifier |
| `DELETE /v1.0/snapshots/{id}` | Delete a snapshot by identifier. `204` |

### Paging snapshot lists

The four lists (snapshots of a container, every snapshot, a snapshot's objects, and schedules) return the
usual page (`Success`, `MaxResults`, `TotalRecords`, `RecordsRemaining`, `EndOfResults`, `ContinuationToken`,
`Objects`). `maxResults` defaults to 100; more than 1000 is read as 1000, and less than 1, or a value that is not
an integer, is `400 BadRequest`. `skip` (0 or more) skips records, after the token when both are given. Pass the
page's `ContinuationToken` back as `continuationToken` for the next page; a page with `EndOfResults: true` has no
token, and a token the list did not return is `400`. Expired objects and snapshots are left out by the query itself,
so a page is full unless it is the last; still, stop on `EndOfResults`, not on an empty page. Snapshots are listed newest first, objects in key order
(newest version first within a key), and schedules by name; each list has that one order.

Each list also has a `POST .../enumerate` form that takes the same query as a JSON body (`MaxResults`,
`ContinuationToken`, `Skip`, and the list's filters) and returns the same pages:

| Route | Body |
|---|---|
| `POST /v1.0/containers/{container}/snapshots/enumerate` | `MaxResults`, `ContinuationToken`, `Skip`, `Kind` |
| `POST /v1.0/snapshots/enumerate` | As above, plus `Container` and `Containers` (at most 1000 names); the form to use when the list of names is too long for a URL |
| `POST /v1.0/containers/{container}/snapshots/{snapshot}/objects/enumerate` | `MaxResults`, `ContinuationToken`, `Skip`, `Prefix`, `IncludeVersions` |
| `POST /v1.0/containers/{container}/snapshot-schedules/enumerate` | `MaxResults`, `ContinuationToken`, `Skip` |

`kind` is `Manual`, `Scheduled`, `Implicit` (taken by a clone of a live container), or `Safety` (taken before a
rollback); any other value is `400`. On `GET /v1.0/snapshots`, `container` keeps the snapshots of containers
with that name, and `containers` takes names, comma-separated, at most 1000 (more is a `400`).

### The snapshot record

```json
{
  "Id": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "ContainerName": "reports",
  "Name": "before-migration",
  "Description": "Before the schema migration",
  "State": "Ready",
  "Kind": "Manual",
  "NodeId": "nod_mz1k0a1b_We2Rt3Yu4Io",
  "AsOfUtc": "2026-12-01T11:10:00.123456Z",
  "CompletedUtc": "2026-12-01T11:10:00.212000Z",
  "ExpiresUtc": "2026-12-08T11:10:00.100000Z",
  "ObjectCount": 201,
  "VersionCount": 12,
  "TotalBytes": 1048576,
  "ExclusiveBytes": 4096,
  "ExclusiveBytesUtc": "2026-12-01T11:15:00.000000Z",
  "CaptureStallMs": 1.25,
  "CreatedUtc": "2026-12-01T11:10:00.100000Z",
  "LastUpdateUtc": "2026-12-01T11:15:00.000000Z"
}
```

| Field | Notes |
|---|---|
| `State` | `Capturing`, `Ready`, `Failed`, or `Deleting`. Only a `Ready` snapshot can be read, rolled back to, restored, or cloned; any other state is `409 SnapshotNotReady` |
| `Kind` | `Manual`, `Scheduled`, `Implicit`, or `Safety`. `Snapshots.MaxPerContainer` counts manual and scheduled snapshots only |
| `AsOfUtc` | The instant the snapshot shows |
| `ObjectCount`, `VersionCount`, `TotalBytes` | Current objects, noncurrent versions and delete markers, and the bytes they hold |
| `ExclusiveBytes` | What deleting this snapshot would free, refreshed every `Snapshots.ExclusiveBytesIntervalSeconds`; `null` until first computed |
| `CaptureStallMs` | How long writers waited while the instant was fixed |
| `ScheduleId` | The schedule that took it, for a scheduled snapshot |
| `ExpiresUtc` | When maintenance deletes it; `null` keeps it until deleted |

### `POST /v1.0/containers/{container}/snapshots`

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots' \
  -H 'Content-Type: application/json' \
  -d '{"Name":"before-migration","Description":"Before the schema migration","RetentionDays":7}'
```

| Field | Type | Notes |
|---|---|---|
| `Name` | string | 1 to 128 letters, digits, `.`, `_`, or `-`, starting with a letter or digit; unique in the container and case-sensitive. Default `snap-<yyyyMMdd-HHmmss-fff>` |
| `Description` | string | Free text |
| `RetentionDays` | int | 1 to 36500 days from now; `0` (or leaving it out) keeps the snapshot until it is deleted, as for backups |
| `ExpiresUtc` | timestamp | An absolute expiry in the future. Not with `RetentionDays` |

Returns `201` with the snapshot record once it is `Ready`. A snapshot in state `Failed` (left by an earlier attempt)
gives its name up: it is deleted and the new capture takes the name, so retrying with the same `Name` works.
Errors: `400 BadRequest` (bad name, past expiry, or both expiry fields), `404 NotFound` (no such container),
`409 Conflict` (a snapshot that is not `Failed` has the name; the message says whether it is still being taken),
`409 SnapshotLimitReached`, `409 SnapshotsDisabled`, `409 ClusterUpgradeRequired` (a live node runs an older
PepperX), and `503 CaptureTimeout` with `Retry-After` (writers did not pause within `Snapshots.MaxCaptureStallMs`
in any of `Snapshots.CaptureAttempts` tries; retry, or raise the setting).

### Reading a snapshot's objects

`GET .../snapshots/{snapshot}/objects` returns object records:

```json
{
  "Success": true,
  "MaxResults": 100,
  "TotalRecords": 2,
  "RecordsRemaining": 0,
  "EndOfResults": true,
  "ContinuationToken": null,
  "Objects": [
    {
      "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
      "ContainerName": "reports",
      "Key": "2026/a.txt",
      "ValueType": "String",
      "SizeBytes": 5,
      "Sha256": "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
      "Md5": "5d41402abc4b2a76b9719d911017c592",
      "ContentType": "text/plain",
      "Labels": [],
      "Tags": {},
      "CreatedUtc": "2026-12-01T11:02:00.123456Z",
      "ExpiresUtc": null,
      "Version": 3,
      "VersionId": "null",
      "State": "Active",
      "IsDeleteMarker": false
    }
  ]
}
```

The records have the same fields as the records of a [backup](BACKUPS.md) export, including internal ones such as
`ExtentId` and `StorageLocation`. `includeVersions=true` lists noncurrent versions (`State: Noncurrent`) and delete
markers (`IsDeleteMarker: true`) too. Objects whose absolute expiry has passed by now are left out, of the page and
of `TotalRecords` and `RecordsRemaining` alike. A continuation token that this listing did not return is `400`.

`GET .../snapshots/{snapshot}/object?key={key}` reads an object as the snapshot holds it. The key travels as
`key` or `keyBase64`, as on the live [object routes](#objects). `versionId` reads one version the snapshot holds.
A string returns its bytes with the headers of a live read (`Content-Type`, `ETag`, `Last-Modified`,
`x-pepperx-sha256`, `x-pepperx-md5`, `x-pepperx-version`, `x-pepperx-version-id`, `x-pepperx-expires-utc`, and the
object's attributes), plus `x-pepperx-snapshot` with the snapshot's identifier. `Range`, `If-Match`,
`If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` work as on a live read. A structured value returns
its JSON envelope (`application/vnd.pepperx.value+json`), paged by `offset` and `count` as in
[Structured values on the object routes](#structured-values-on-the-object-routes). A key the snapshot does not
hold is `404 NotFound`; a `versionId` that names a delete marker is `405 MethodNotAllowed` with
`x-pepperx-delete-marker: true`.

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots/before-migration/object?key=2026/a.txt'
curl 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots/before-migration/object/metadata?key=2026/a.txt'
```

`GET .../object/metadata` returns the one record, as in the listing.

Snapshots can also be read over [S3](S3_API.md#snapshots), [RESP](RESP_API.md#reading-a-snapshot-pepperxsnapshotselect),
[WebSockets](WEBSOCKETS_API.md#snapshots), and [MCP](MCP_API.md#snapshots-1).

### `POST /v1.0/containers/{container}/snapshots/{snapshot}/rollback`

Make the container match the snapshot: keys it holds get its value, keys it does not hold (or holds expired) are
deleted, and unchanged keys are left alone. Writes made while it runs are not held back.

| Field | Type | Notes |
|---|---|---|
| `PreserveCurrent` | bool | Default `true`: take a `Safety` snapshot of the container first, so the rollback can be undone by rolling back to it |
| `SafetySnapshotName` | string | Name of the safety snapshot. Default `pre-rollback-<time>` |

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots/before-migration/rollback' \
  -H 'Content-Type: application/json' -d '{"SafetySnapshotName":"pre-rollback"}'
```

```json
{
  "ContainerName": "reports",
  "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "SafetySnapshotId": "snp_mz1m2e6f_Sa1Fe2Ty3Zz",
  "SafetySnapshotName": "pre-rollback",
  "KeysRestored": 12,
  "KeysDeleted": 3,
  "KeysUnchanged": 186,
  "ExpiredSkipped": 0,
  "Failed": 0,
  "Succeeded": true,
  "Warnings": [],
  "DurationMs": 412.5
}
```

The rollback runs as a `SnapshotRollback` [job](#jobs), and the answer comes when the job ends. A client that gives up does not stop
it, and when the controller stops, another one finishes it. In both cases ask again: while the job is open, the same rollback waits for
it and answers with its result, and takes no second safety snapshot (`PreserveCurrent` and `SafetySnapshotName` are then ignored).
`404 NotFound` when the container is deleted meanwhile.

The answer is `200` even when some keys failed: check `Succeeded` (true when `Failed` is 0). `Warnings` holds up
to 100 messages about keys that failed. To undo a rollback, roll back to its safety snapshot without taking another:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots/pre-rollback/rollback' \
  -H 'Content-Type: application/json' -d '{"PreserveCurrent":false}'
```

 A rollback changes objects only: the container's search
index definitions, aliases, synonyms, and dictionaries stay as they are now, and its indexes follow the rolled-back
objects. Errors: `400 BadRequest` when the snapshot was taken
of an earlier container with this name (restore it instead), `404` for an unknown container or snapshot,
`409 SnapshotNotReady`, `409 SnapshotsDisabled`, `409 Conflict` (the `SafetySnapshotName` is taken),
`409 ClusterUpgradeRequired`, and `503 CaptureTimeout` (the safety snapshot could not pause writers; retry).

### `POST /v1.0/containers/{container}/snapshots/{snapshot}/rollback/preview`

What a rollback to the snapshot would do now. It ignores any body, changes nothing, takes no safety snapshot, and publishes no
event. The answer has the fields of a rollback's, with `DryRun` true, and `Changes` lists up to 1000 of the keys that would
change:

```json
{
  "KeysRestored": 1, "KeysDeleted": 1, "KeysUnchanged": 186, "DryRun": true, "ChangesTruncated": false,
  "Changes": [ { "Key": "2026/a.txt", "Change": "Restore" }, { "Key": "2026/new.txt", "Change": "Delete" } ]
}
```

`Restore` writes the snapshot's value over a live one that differs, or brings a missing key back; `Delete` removes a key the
snapshot does not hold. A key that is not valid UTF-8 has a null `Key` and its bytes in `KeyBase64`. `ChangesTruncated` is
true when there were more. Writers go on, so a rollback made later can differ. Errors are the rollback's, but for those of
its safety snapshot.

### `POST /v1.0/containers/{container}/snapshots/{snapshot}/restore`

Restore the snapshot's current objects without touching anything else.

| Field | Type | Notes |
|---|---|---|
| `Keys` | array | Only these keys, at most 1000 per call (more is a `400`) |
| `KeysBase64` | array | Only these keys, base64-encoded, for keys that are not UTF-8. Counted with `Keys` toward the 1000 |
| `Prefix` | string | Only keys with this prefix (not empty). Ignored when `Keys` or `KeysBase64` is given |
| `All` | bool | `true` restores every current object. Required when none of `Keys`, `KeysBase64`, and `Prefix` is given |
| `TargetContainer` | string | Restore into this container, created when missing. Default: the container in the path |
| `Overwrite` | bool | Default `true`. `false` skips keys that exist in the target |

A restore must name `Keys`, `KeysBase64`, or `Prefix`, or set `All` to `true`; a body with none of them is
`400 BadRequest` ("Name Keys, KeysBase64, or Prefix, or set All to restore every object; to make the container match
the snapshot, roll back instead."), so an empty request never overwrites a whole container by accident. A restore
leaves keys the snapshot does not hold alone; rollback deletes them. When restoring into the container the
snapshot was taken of, a key that is unchanged since the snapshot is skipped.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/reports/snapshots/before-migration/restore' \
  -H 'Content-Type: application/json' \
  -d '{"Keys":["2026/a.txt","2026/b.txt"],"TargetContainer":"reports-restored","Overwrite":false}'
```

```json
{
  "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "TargetContainer": "reports-restored",
  "KeysRestored": 2,
  "BytesRestored": 10,
  "NotFound": 0,
  "Skipped": 0,
  "ExpiredSkipped": 0,
  "Failed": 0,
  "Succeeded": true,
  "Warnings": [],
  "DurationMs": 18.2
}
```

The restore runs as a `SnapshotRestore` [job](#jobs), which goes on when the client gives up or the controller stops. Each request is a
job of its own; cancelling the job stops the restore after the batch in hand, and the request that waits for it fails.

As with rollback, the answer is `200` even when some keys failed: check `Succeeded`. `NotFound` counts named keys
the snapshot does not hold. When the restore creates `TargetContainer`, the snapshot's
search index definitions, aliases, synonyms, and dictionaries are recreated in it after the objects are restored;
a definition that cannot be recreated is listed in `Warnings` and the rest go on. A target that existed keeps its
own definitions. Errors: `400 BadRequest` (no selector, more than 1000 keys, or `KeysBase64` that is not base64),
`404 SnapshotNotFound`, `409 SnapshotNotReady`, `409 SnapshotsDisabled`.

### Clones

`POST /v1.0/containers/{container}/snapshots/{snapshot}/clone` copies a snapshot; `POST
/v1.0/containers/{container}/clone` copies the container now, through an implicit snapshot that is deleted when
the copy finishes unless `KeepSnapshot` is `true`. Either way the new container exists at once and fills while
the copy runs; keys written to it meanwhile are kept, not overwritten. A clone of a versioned container replays
each key's history. Once the objects are copied, the snapshot's search index definitions, aliases, synonyms, and
dictionaries are recreated in the clone and its indexes built from the copied objects, before the clone is
`Ready`; a definition that cannot be recreated is skipped and logged on the node. A snapshot taken before a node
kept search catalogs (0.6.0 development builds) has none, and clones of it get no indexes.

| Field | Type | Notes |
|---|---|---|
| `Name` | string | Required. The new container; a container with that name must not exist |
| `KeepSnapshot` | bool | Live clones only: keep the implicit snapshot. Default `false`. Ignored for a clone of a named snapshot, which the clone never deletes |
| `Wait` | bool | Default `false`: return `202` at once with the record in state `Copying`. `true`: return `201` once the copy is `Ready`, or `409 CloneFailed` when it failed |

The main path is to answer at once and poll `GET /v1.0/containers/{name}/clone` until `State` is `Ready` or
`Failed`; each SDK has a helper that does it (`WaitForCloneAsync`, `waitForClone`, `wait_for_clone`). `Wait: true`
is bounded by the client's timeout: when the client gives up, the copy goes on, and retrying the clone answers
`409 Conflict` because the container exists, so poll instead. With `Wait: true` a copy that ends `Failed` answers
`409 CloneFailed`; the message says what failed and that the partly filled container should be deleted, and
`Context.Clone` holds the clone record.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/reports/clone' \
  -H 'Content-Type: application/json' -d '{"Name":"reports-dev"}'

curl 'http://127.0.0.1:8000/v1.0/containers/reports-dev/clone'
```

```json
{
  "ContainerId": "ctr_mz1m3a1b_Cl1On2Ee3Rr",
  "ContainerName": "reports-dev",
  "SourceContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "SourceContainerName": "reports",
  "SourceSnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "SourceSnapshotName": "clone-20261201-111000-123-4f9c2e",
  "ImplicitSnapshot": true,
  "KeepSnapshot": false,
  "State": "Copying",
  "TotalObjects": 201,
  "CopiedObjects": 80,
  "CopiedBytes": 40960,
  "FailedObjects": 0,
  "NodeId": "nod_mz1k0a1b_We2Rt3Yu4Io",
  "CreatedUtc": "2026-12-01T11:10:00.123456Z",
  "LastUpdateUtc": "2026-12-01T11:10:01.000000Z",
  "PercentComplete": 39.8
}
```

`State` is `Copying`, `Ready`, or `Failed`. While a clone copies from a snapshot, deleting that snapshot is
`409 CloneInProgress`. A failed clone's `Error` names up to five keys that could not be copied; delete the
container and clone again. Errors: `400 BadRequest` (no `Name`, or an invalid container name, checked before
any implicit snapshot is taken), `404 NotFound` (no source container), `404 SnapshotNotFound`, `409 Conflict` (the
name is taken), `409 SnapshotNotReady`, `409 SnapshotsDisabled`, `409 CloneFailed` (with `Wait`),
`409 ClusterUpgradeRequired` and `503 CaptureTimeout` (live clones, from the implicit snapshot).

`GET /v1.0/containers/{container}/clone` returns the clone record of a container made by a clone, or
`404 NotFound` when the container is not a clone. `GET /v1.0/containers/{container}/lineage` returns
`{ ContainerName, ClonedFrom, Clones }`: the container's own clone record (or `null`) and the clones made from
it, newest first, at most 1000.

### `GET /v1.0/containers/{container}/snapshot-space`

```json
{
  "ContainerName": "reports",
  "LiveBytes": 1048576,
  "SnapshotExclusiveBytes": 65536,
  "SharedBytes": 983040,
  "SnapshotCount": 4
}
```

`SnapshotExclusiveBytes` is what deleting every snapshot of the container would free; `SharedBytes` is what its
snapshots share with live data. `404` if the container does not exist.

### Snapshot schedules

`PUT /v1.0/containers/{container}/snapshot-schedules/{schedule}` creates (`201`) or replaces (`200`) a schedule. The name comes
from the path; a `Name` in the body must match it or be left out. A schedule name is 1 to 64 letters, digits, `.`,
`_`, or `-`, starting with a letter or digit.

| Field | Type | Notes |
|---|---|---|
| `Cron` | string | Required. Five UTC fields (minute hour day-of-month month day-of-week) or `@hourly`, `@daily`, `@weekly`, `@monthly` |
| `KeepLast` | int | Keep the newest N scheduled snapshots |
| `KeepHourly`, `KeepDaily`, `KeepWeekly` | int | Keep the newest snapshot of each of the last N hours, days, and ISO weeks |
| `Enabled` | bool | Default `true` |
| `CreateOnly` | bool | Default `false`. `true` answers `409 Conflict` when the schedule exists, instead of replacing it |

The keep rules take 1 to 10000 and combine: a snapshot any rule keeps is kept. With no keep rule, every snapshot
the schedule takes stays until its own expiry; leave the rules out to keep everything (`0` is refused, because it
would keep nothing). An invalid cron or keep rule is `400 BadRequest`. A scheduled snapshot is named
`{schedule}-yyyyMMdd-HHmmss`.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/reports/snapshot-schedules/nightly' \
  -H 'Content-Type: application/json' -d '{"Cron":"0 2 * * *","KeepDaily":7,"KeepWeekly":4}'
```

`POST .../snapshot-schedules/{schedule}/preview` takes the same body, saves nothing, and answers what the next run would do
with those rules: `{"Kept":7,"Deleted":1,"FreedBytes":1048576,"Snapshots":[...]}`. `Kept` counts the snapshot that run
takes, and `Snapshots` holds the ones it would delete, newest first. `FreedBytes` is the least that frees: it adds the
`ExclusiveBytes` last measured, so bytes that several of the deleted snapshots share are left out. The schedule need not
exist yet.

```json
{
  "Id": "sch_mz1m2c4d_Lp8Vb3NzQ5e",
  "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "ContainerName": "reports",
  "Name": "nightly",
  "Cron": "0 2 * * *",
  "KeepLast": null,
  "KeepHourly": null,
  "KeepDaily": 7,
  "KeepWeekly": 4,
  "Enabled": true,
  "NextRunUtc": "2026-12-02T02:00:00.000000Z",
  "LastRunUtc": null,
  "LastSnapshotId": null,
  "LastError": null,
  "CreatedUtc": "2026-12-01T11:20:00.123456Z",
  "LastUpdateUtc": "2026-12-01T11:20:00.123456Z"
}
```

`GET` reads a schedule by name or `sch_` identifier, with its next and last run and the last error; `DELETE`
removes it (`204`). The snapshots a schedule took stay until they expire or are deleted. An unknown schedule is
`404 NotFound`.

### Snapshot errors

| `Error` | HTTP | Meaning |
|---|---|---|
| `SnapshotNotFound` | 404 | The container has no snapshot with that name or identifier, or no snapshot has that identifier |
| `SnapshotNotReady` | 409 | The snapshot is not `Ready`. The message says what to do: wait for a capture, or delete a `Failed` snapshot (its error is quoted) and take another |
| `SnapshotLimitReached` | 409 | The container already keeps `Snapshots.MaxPerContainer` manual and scheduled snapshots. Delete one, or raise the setting |
| `SnapshotsDisabled` | 409 | `Snapshots.Enabled` is false. Turn it on with `PUT /v1.0/admin/settings` and `SnapshotsEnabled: true` |
| `CloneInProgress` | 409 | A clone is still copying from the snapshot being deleted |
| `CloneFailed` | 409 | A clone with `Wait: true` ended `Failed`. `Context.Clone` holds the record; delete the partial container and clone again |
| `ClusterUpgradeRequired` | 409 | A live node runs an older PepperX that cannot take part; upgrade every node, then retry |
| `CaptureTimeout` | 503 | Writers did not pause within `Snapshots.MaxCaptureStallMs` in any of `Snapshots.CaptureAttempts` tries. Retryable: the answer carries `Retry-After`; raising the setting helps too |
| `Conflict` | 409 | A snapshot name (or safety snapshot name) is taken by a snapshot that is not `Failed` |
| `NotFound` | 404 | A key the snapshot does not hold (`Snapshot 'x' of container 'c' does not hold key 'k' (or it has expired).`), or a container that is not a clone |

---

## Admin

### `GET /v1.0/admin/stats`

Aggregate statistics: the server mode, container and object counts, bytes stored, keys by type,
per-container rollups, volume capacity, metadata database size, controllers, and the memory,
snapshot, and backup sections.

```json
{
  "Mode": "Durable",
  "Memory": null,
  "KeysByType": { "String": 6, "Hash": 1, "SortedSet": 1 },
  "Snapshots": {
    "Applicable": true,
    "DelaySeconds": 5,
    "Dirty": 0,
    "LagSeconds": 0,
    "MaxLagSeconds": 0,
    "Stale": 0,
    "Written": 14,
    "Skipped": 0,
    "Superseded": 2,
    "Failed": 0
  },
  "Backups": {
    "Applicable": true,
    "BackupCount": 1,
    "CompletedBackups": 1,
    "LastBackupUtc": "2026-12-06T08:00:00.000Z",
    "ReferencedExtents": 8,
    "RetainedExtents": 1,
    "RetainedBytes": 4180,
    "PendingExtents": 0,
    "SnapshotExtents": 2,
    "UnreferencedFiles": 0,
    "UnreferencedBytes": 0
  },
  "ContainerCount": 4,
  "ObjectCount": 8,
  "TotalBytes": 18642,
  "Containers": [ { "Id": "ctr_...", "Name": "telemetry", "ObjectCount": 3, "TotalBytes": 4812, "NoncurrentVersionCount": 0, "NoncurrentBytes": 0, "DeleteMarkerCount": 0 } ],
  "StorageTotalBytes": 1081101176832,
  "StorageFreeBytes": 577659994112,
  "StorageRawTotalBytes": 3243303530496,
  "StorageRawFreeBytes": 1732979982336,
  "DatabaseSizeBytes": 8912896,
  "Nodes": [ ]
}
```

| Section | Notes |
|---|---|
| `Mode` | `Durable` or `Memory` |
| `Containers` | Per container: `ObjectCount` and `TotalBytes` (current objects), and the [versioning](#versioning) counters `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount` |
| `KeysByType` | Live keys by value type, both modes; types with no keys are absent |
| `Memory` | Memory mode: the same report as [`GET /v1.0/admin/memory`](#get-v10adminmemory). `null` in Durable mode |
| `Snapshots` | Not container snapshots: this section is the structured-value snapshot writer's (the typed copy of each hash, list, set, and so on that Durable mode writes after a change). Durable mode: structured-value snapshot lag (D7). `DelaySeconds` is `Storage.StructuredSnapshotDelaySeconds`; `Dirty` values await a snapshot; `Stale` values have a snapshot older than their last change. `Applicable: false` in Memory mode |
| `Backups` | Durable mode: backup count, referenced, `Retained`, `Pending`, and snapshot extents, and the unreferenced files last counted. `Applicable: false` in Memory mode. See [`BACKUPS.md`](BACKUPS.md) |
| `ContainerSnapshots` | Container [snapshots](#snapshots-and-clones) (the feature whose settings are the `Snapshots` section of the settings file): `SnapshotCount`, `ReadySnapshots`, `ExclusiveBytes`, `ReferencedExtents`, `ClonesCopying`, and `EnabledSchedules`. `Applicable: false` when `Snapshots.Enabled` is false. In Memory mode `ExclusiveBytes` is every byte the snapshots hold, since each copy is charged against `MaxMemoryBytes` |

### `GET /v1.0/admin/nodes`

Membership and liveness of the controllers. [`GET /v1.0/admin/cluster`](#cluster) lists them together with the storage nodes. A Memory-mode controller lists only itself.

```json
[
  {
    "Id": "nod_mry563mx_8Dnwa5RlgVv",
    "Hostname": "7156e7a34234",
    "StartedUtc": "2026-12-06T09:27:46.090239Z",
    "LastHeartbeatUtc": "2026-12-06T09:28:31.087030Z",
    "HeartbeatAgeSeconds": 3.73,
    "IsAlive": true
  }
]
```

A controller is considered dead after `Cluster.NodeDeadAfterSeconds` without a heartbeat (60 by default).
Dead controllers stay listed until the `cluster-cleanup` schedule removes them, which is deliberate: a controller that vanished is
something an operator should see, not something that should silently disappear.

### `GET /v1.0/admin/settings`

A non-secret view of the controller's configuration: protocol listeners, storage driver and directory,
database location, controller identity, mode, request-history retention, and the 0.2.0 blocks.
In `Protocols`, `Port` is the port a listener binds and `PublicPort` the one clients connect to: the value in `PublicPorts`
([OPERATIONS.md](OPERATIONS.md)), or `Port` when none is set. `Running` says whether the controller started with the listener: it
differs from `Enabled` after a change, until the controller restarts.

```json
{
  "Protocols": [ { "Name": "REST", "Enabled": true, "Running": true, "Hostname": "*", "Port": 8000, "PublicPort": 8000, "Scheme": "http" } ],
  "StorageDriver": "Memory",
  "DatabaseType": "Memory",
  "MaxKeyBytes": 1024,
  "NodeId": "nod_...",
  "Mode": "Memory",
  "MemoryMaxMemoryBytes": 0,
  "MemoryEvictionPolicy": "noeviction",
  "Memory": {
    "MaxMemoryBytes": 0,
    "EvictionPolicy": "noeviction",
    "EvictionSampleSize": 5,
    "MaxObjectBytes": 536870912,
    "ActiveExpiryIntervalMs": 100,
    "ActiveExpirySampleSize": 20,
    "LockStripes": 4096
  },
  "Distributed": {
    "Seeds": [ "storage-1", "storage-2", "storage-3" ],
    "ClusterKeySet": true,
    "CaCertificateFile": null,
    "WriteTimeoutMs": 30000,
    "HedgeAfterMs": 0,
    "StorageNodeHealthIntervalSeconds": 5,
    "StorageNodeSuspectAfterSeconds": 15,
    "StorageNodeDownAfterSeconds": 60,
    "RepairDelaySeconds": 600,
    "RepairConcurrency": 4,
    "RepairBytesPerSecond": 104857600,
    "OrphanGraceSeconds": 86400,
    "RebalanceTolerancePercent": 10,
    "VolumeErrorLimit": 10,
    "RunBackgroundJobs": true,
    "InProcessVolumes": [ "./data/storage" ],
    "InProcessFailureDomain": { "Zone": "default", "Rack": "default", "Host": "pepperx-1" },
    "ScrubIntervalHours": 168,
    "ScrubBytesPerSecond": 52428800
  },
  "StructuredValues": {
    "StructuredSnapshotDelaySeconds": 5,
    "MaxStructuredWriteBytes": 67108864,
    "MaxRenderMembers": 100000,
    "MaxJsonDocumentBytes": 67108864,
    "VectorExactScanThreshold": 1000
  },
  "RespDataTypes": {
    "NotifyKeyspaceEvents": "",
    "MaxTransactionCommands": 10000,
    "MaxSubscriptionsPerConnection": 10000,
    "PubSubOutputBufferBytes": 33554432,
    "StreamNodeMaxEntries": 100,
    "StreamNodeMaxBytes": 4096
  },
  "Scripting": {
    "Enabled": true,
    "BusyReplyThresholdMs": 5000,
    "MaxDurationMs": 30000,
    "MaxMemoryBytes": 67108864,
    "MaxTotalMemoryBytes": 536870912,
    "MaxConcurrent": 0,
    "MaxCommandsPerScript": 100000,
    "MaxScriptBytes": 1048576,
    "MaxReplyDepth": 128,
    "MaxCachedScripts": 500,
    "MaxCacheBytes": 67108864,
    "AllowOnCommandInterface": false,
    "AllowOnMcp": false,
    "SharedPathEnabled": false,
    "FunctionDirectory": ""
  },
  "S3": {
    "Region": "us-west-1",
    "AllowAnonymous": true,
    "BaseDomains": [],
    "CorsOrigins": [],
    "DefaultChecksumAlgorithm": "Crc64Nvme",
    "VerifyChunkSignatures": true,
    "AttestEncryptionAtRest": false,
    "MaxUserMetadataBytes": 2048
  },
  "Snapshots": {
    "Enabled": true,
    "MaxPerContainer": 256,
    "MaxCaptureStallMs": 200,
    "CaptureAttempts": 3,
    "CloneCopyBatchSize": 500,
    "ExclusiveBytesIntervalSeconds": 3600,
    "StaleJobSeconds": 900
  },
  "RequestHistoryMemoryMaxEntries": 10000,
  "AppliedLive": [],
  "RestartRequired": [],
  "Warnings": []
}
```

`MaxKeyBytes` is `Storage.MaxKeyBytes` (default 1024, clamped to 1..2048), the longest key in bytes.
Object writes check it in both modes; in Durable mode every command that creates or renames a key
checks it too, and a longer key fails with `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in
Durable mode`. It is set in the settings file and applies after a restart.

`S3` carries the S3 settings the dashboard shows and its Connect snippets read: `S3.Region`, `S3.AllowAnonymous`,
`S3.BaseDomains` (normalized), `S3.CorsOrigins`, `S3.DefaultChecksumAlgorithm`, `S3.VerifyChunkSignatures`,
`S3.AttestEncryptionAtRest`, and the user metadata limit `Storage.MaxUserMetadataBytes`.

`Scripting` is `Resp.Scripting`, explained in [RESP_API.md](RESP_API.md#settings-and-limits). `FunctionDirectory` can only be set in
the settings file or the environment.

The example omits the fields that predate 0.2.0. The database password and the S3 static keys are
deliberately absent. This endpoint is unauthenticated like everything else, and serving credentials
from it would turn a configuration display into a credential leak.

### `PUT /v1.0/admin/settings`

Apply a partial settings update and save it to the controller's settings file. Every field is optional;
only the ones supplied change. A name that is neither below nor in the answer of `GET` is refused with `400`, so a misspelled
setting is not taken for a success.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/admin/settings \
  -H 'Content-Type: application/json' \
  -d '{"MemoryEvictionPolicy":"allkeys-lru","RespNotifyKeyspaceEvents":"KEA","RequestHistoryRetentionDays":14}'
```

| Field | Setting | Range | Applies |
|---|---|---|---|
| `LogMinimumSeverity` | `Logging.MinimumSeverity` | Debug, Info, Warn, Error, Alert, Critical, Emergency | Live |
| `VerifyChecksumOnRead` | `Storage.VerifyChecksumOnRead` | bool | Restart |
| `DeleteCoordinationMode` | `Cluster.DeleteCoordinationMode` | `Cluster` or `Local` | Restart |
| `RequestHistoryEnabled` | `RequestHistory.Enabled` | bool | Live |
| `RequestHistoryRetentionDays` | `RequestHistory.RetentionDays` | int | Restart |
| `RequestHistoryMaxRequestBodyBytes` | `RequestHistory.MaxRequestBodyBytes` | int | Restart |
| `RequestHistoryMaxResponseBodyBytes` | `RequestHistory.MaxResponseBodyBytes` | int | Restart |
| `RequestHistoryMemoryMaxEntries` | `RequestHistory.MemoryMaxEntries` | 0 to 1,000,000; `0` disables capture | Live in Memory mode |
| `Mode` | `Storage.Driver` and `Database.Type` together | `Durable` or `Memory` | Restart, with a data-loss warning |
| `MemoryMaxMemoryBytes` | `Storage.Memory.MaxMemoryBytes` | `0` (75% of available memory), or 16 MiB to 1 TiB | Live in Memory mode |
| `MemoryEvictionPolicy` | `Storage.Memory.EvictionPolicy` | `noeviction`, `allkeys-lru`, `allkeys-lfu`, `allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl` (case-insensitive; PascalCase accepted) | Live in Memory mode |
| `MemoryEvictionSampleSize` | `Storage.Memory.EvictionSampleSize` | 1 to 64 | Live in Memory mode |
| `MemoryActiveExpiryIntervalMs` | `Storage.Memory.ActiveExpiryIntervalMs` | 10 to 10,000 | Live in Memory mode |
| `MemoryActiveExpirySampleSize` | `Storage.Memory.ActiveExpirySampleSize` | 1 to 1,000 | Live in Memory mode |
| `MemoryMaxObjectBytes` | `Storage.Memory.MaxObjectBytes` | 1 KiB to 1 TiB | Live in Memory mode |
| `MemoryLockStripes` | `Storage.Memory.LockStripes` | 64 to 65,536, rounded up to a power of two | Restart |
| `StructuredSnapshotDelaySeconds` | `Storage.StructuredSnapshotDelaySeconds` | 0 to 3,600; `0` writes the snapshot before the command returns | Live in Durable mode |
| `MaxStructuredWriteBytes` | `Storage.MaxStructuredWriteBytes` | 1 KiB to 1 GiB | Live |
| `MaxRenderMembers` | `Storage.MaxRenderMembers` | 1 to 10,000,000 | Live |
| `MaxJsonDocumentBytes` | `Storage.MaxJsonDocumentBytes` | 1 KiB to 1 GiB | Live |
| `VectorExactScanThreshold` | `Storage.VectorExactScanThreshold` | 0 to 1,000,000 | Live in Durable mode |
| `RespNotifyKeyspaceEvents` | `Resp.NotifyKeyspaceEvents` | Redis `notify-keyspace-events` flags; empty turns notifications off | Live |
| `RespMaxTransactionCommands` | `Resp.MaxTransactionCommands` | 1 to 1,000,000 | Live |
| `RespMaxSubscriptionsPerConnection` | `Resp.MaxSubscriptionsPerConnection` | 1 to 1,000,000 | Restart |
| `RespPubSubOutputBufferBytes` | `Resp.PubSubOutputBufferBytes` | 1 MiB to 1 GiB | Restart |
| `RespStreamNodeMaxEntries` | `Resp.StreamNodeMaxEntries` | 0 to 1,000,000 (0: no entry limit per node) | Live |
| `RespStreamNodeMaxBytes` | `Resp.StreamNodeMaxBytes` | 0 or more (0: no byte limit per node); `stream-node-max-bytes` | Live |
| `ScriptingEnabled` | `Resp.Scripting.Enabled` | bool | Restart |
| `ScriptingBusyReplyThresholdMs` | `Resp.Scripting.BusyReplyThresholdMs` | 0 (never) to 2,147,483,647 | Live |
| `ScriptingMaxDurationMs` | `Resp.Scripting.MaxDurationMs` | 0 (no limit) to 86,400,000 | Live |
| `ScriptingMaxMemoryBytes` | `Resp.Scripting.MaxMemoryBytes` | 1 MiB to 16 GiB, at most `MaxTotalMemoryBytes` | Live |
| `ScriptingMaxTotalMemoryBytes` | `Resp.Scripting.MaxTotalMemoryBytes` | 1 MiB to 1 TiB | Restart |
| `ScriptingMaxConcurrent` | `Resp.Scripting.MaxConcurrent` | 0 (processor count) to 4,096 | Live |
| `ScriptingMaxCommandsPerScript` | `Resp.Scripting.MaxCommandsPerScript` | 1 to 2,147,483,647 | Live |
| `ScriptingMaxScriptBytes` | `Resp.Scripting.MaxScriptBytes` | 1 KiB to 64 MiB, at most `MaxCacheBytes` | Live |
| `ScriptingMaxReplyDepth` | `Resp.Scripting.MaxReplyDepth` | 1 to 512 | Live |
| `ScriptingMaxCachedScripts` | `Resp.Scripting.MaxCachedScripts` | 1 to 100,000 | Live |
| `ScriptingMaxCacheBytes` | `Resp.Scripting.MaxCacheBytes` | 1 MiB to 16 GiB | Live |
| `ScriptingAllowOnCommandInterface` | `Resp.Scripting.AllowOnCommandInterface` | bool | Live |
| `ScriptingAllowOnMcp` | `Resp.Scripting.AllowOnMcp` | bool | Live |
| `ScriptingSharedPathEnabled` | `Resp.Scripting.SharedPathEnabled` | bool; Memory mode | Live |
| `DistributedSeeds` | `Storage.Distributed.Seeds` | List of `host`, `host:port`, or URLs of storage nodes | Live between two lists that are not empty; otherwise restart |
| `DistributedWriteTimeoutMs` | `Storage.Distributed.WriteTimeoutMs` | 1,000 to 600,000 | Live |
| `DistributedHedgeAfterMs` | `Storage.Distributed.HedgeAfterMs` | 0 to 10,000 | Live |
| `DistributedStorageNodeHealthIntervalSeconds` | `Storage.Distributed.StorageNodeHealthIntervalSeconds` | 1 to 60 | Live |
| `DistributedStorageNodeSuspectAfterSeconds` | `Storage.Distributed.StorageNodeSuspectAfterSeconds` | 5 to 600 | Live |
| `DistributedStorageNodeDownAfterSeconds` | `Storage.Distributed.StorageNodeDownAfterSeconds` | 10 to 3,600 | Live |
| `DistributedRepairDelaySeconds` | `Storage.Distributed.RepairDelaySeconds` | 0 to 86,400 | Live |
| `DistributedRepairConcurrency` | `Storage.Distributed.RepairConcurrency` | 1 to 256 | Live |
| `DistributedRepairBytesPerSecond` | `Storage.Distributed.RepairBytesPerSecond` | 1,048,576 to 10,737,418,240 | Live |
| `DistributedOrphanGraceSeconds` | `Storage.Distributed.OrphanGraceSeconds` | 3,600 to 2,592,000 | Live |
| `DistributedRebalanceTolerancePercent` | `Storage.Distributed.RebalanceTolerancePercent` | 1 to 50 | Live |
| `DistributedVolumeErrorLimit` | `Storage.Distributed.VolumeErrorLimit` | 1 to 10,000 | Live |
| `DistributedRunBackgroundJobs` | `Storage.Distributed.RunBackgroundJobs` | bool | Live |
| `DistributedScrubIntervalHours` | `Storage.Distributed.InProcessStorageNode.Scrub.IntervalHours` | 1 to 8,760 | Live; only with an in-process storage node |
| `DistributedScrubBytesPerSecond` | `Storage.Distributed.InProcessStorageNode.Scrub.BytesPerSecond` | 1,048,576 to 10,737,418,240 | Live; only with an in-process storage node |
| `S3BaseDomains` | `S3.BaseDomains` | List of domain names (no scheme, port, path, or IP address), replacing the current list; `[]` turns virtual-hosted-style addressing off | Restart |
| `S3DefaultChecksumAlgorithm` | `S3.DefaultChecksumAlgorithm` | `Crc64Nvme` or `None` | Live |
| `S3VerifyChunkSignatures` | `S3.VerifyChunkSignatures` | bool | Live |
| `S3AttestEncryptionAtRest` | `S3.AttestEncryptionAtRest` | bool; set it only when the volume is encrypted | Live |
| `MaxUserMetadataBytes` | `Storage.MaxUserMetadataBytes` | 0 to 8,192 | Live |
| `SnapshotsEnabled` | `Snapshots.Enabled` | bool; `false` refuses new snapshots, clones, and rollbacks with `409 SnapshotsDisabled`, and existing snapshots stay readable | Live |
| `SnapshotsMaxPerContainer` | `Snapshots.MaxPerContainer` | 1 to 10,000 | Live |
| `SnapshotsMaxCaptureStallMs` | `Snapshots.MaxCaptureStallMs` | 10 to 10,000 | Live |
| `SnapshotsCaptureAttempts` | `Snapshots.CaptureAttempts` | 1 to 10 | Live |
| `SnapshotsCloneCopyBatchSize` | `Snapshots.CloneCopyBatchSize` | 10 to 10,000 | Live |
| `SnapshotsExclusiveBytesIntervalSeconds` | `Snapshots.ExclusiveBytesIntervalSeconds` | 60 to 86,400 | Live |
| `NfsHostname` | `Nfs.Hostname` | `*`, an IP address, or a host name | Restart |
| `NfsProxyProtocolHeaderTimeoutMs` | `Nfs.ProxyProtocol.HeaderTimeoutMs` | 100 to 60,000 | Restart |
| Other `Nfs...`, `Smb...` | `Nfs`, `Smb` | [NFS.md](NFS.md#settings), [SMB.md](SMB.md) | |
| `SnapshotsStaleJobSeconds` | `Snapshots.StaleJobSeconds` | 60 to 86,400; a capture or clone whose node stopped is marked failed after this long | Live |

A value out of range is refused with `400` naming the field, for example
`MemoryEvictionSampleSize: 99 is out of range; use 1 to 64.` An invalid keyspace-event flag gets the
same message Redis's `CONFIG SET` gives. The fields marked live also change through RESP
`CONFIG SET`, and `CONFIG GET` reflects them.

The response is the updated [`GET /v1.0/admin/settings`](#get-v10adminsettings) view with three lists
filled in:

| Field | Notes |
|---|---|
| `AppliedLive` | Settings, by their file path (`Storage.Memory.EvictionPolicy`), that took effect at once |
| `RestartRequired` | Settings that were saved and apply at the next start |
| `Warnings` | Data-loss notices only. A `Mode` change in either direction adds one: Memory to Durable discards every key the controller holds in memory, and Durable to Memory starts the controller empty and persists nothing |

```json
{
  "Mode": "Memory",
  "AppliedLive": [ "Storage.Memory.EvictionPolicy", "Resp.NotifyKeyspaceEvents" ],
  "RestartRequired": [ "RequestHistory.RetentionDays" ],
  "Warnings": []
}
```

#### For every controller: `?scope=cluster`

Without `scope`, or with `scope=controller`, the change is for the controller that answers. With `scope=cluster` the settings get
one value for the whole cluster:

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/settings?scope=cluster' \
  -H 'Content-Type: application/json' \
  -d '{"DistributedRepairConcurrency":8,"RequestHistoryRetentionDays":14}'
```

- The database keeps the values. Every running controller uses them within moments, and one that starts, returns, or joins later
  uses them from its start, in place of those in its settings file and environment. Each also saves them to its settings file.
- The answer waits up to 5 seconds for the controllers, and `Cluster` in it says what became of the change on each, as
  [`GET /v1.0/admin/settings/cluster`](#get-v10adminsettingscluster) does. `AppliedLive` and `RestartRequired` are those of the controller that answers.
- From then on, one controller alone cannot give these settings another value. `PUT` without `scope=cluster`, `PUT /v1.0/admin/settings/raw`, and
  RESP `CONFIG SET` answer with an error (`409 Conflict` over REST) that names the setting. `SetForCluster` in the answer of `GET` and `PUT` lists the names.
- [Release](#delete-v10adminsettingsclustername) a setting to let controllers have their own value again.
- `DistributedScrubIntervalHours` and `DistributedScrubBytesPerSecond` also reach separate storage nodes, which no controller's own settings do.
- `Mode` cannot be set this way (`400`). Memory mode answers `409 NotSupportedInMode`, because such a server works alone.

The editable surface is narrow: ports, hostnames, and database details are not here, because a wrong
value would leave the controller unable to start after the restart that applies it. Settings with no field
here (for example `Storage.PendingExtentTimeoutSeconds`, `Backups.RetentionDays`,
`Backups.MaxBackups`, `Backups.StaleCreatingSeconds`) are changed in the settings file; see
[`BACKUPS.md`](BACKUPS.md) and [`MEMORY_MODE.md`](MEMORY_MODE.md#configuration).

### `GET /v1.0/admin/functions`

The function libraries that `FCALL` finds, sorted by name. Read-only: libraries are loaded and deleted over RESP with
`FUNCTION`. `?withCode=true` adds the source of each library as `Code`.

```json
{
  "Enabled": true,
  "Libraries": [
    { "Name": "counters", "Engine": "LUA", "SizeBytes": 148,
      "Functions": [ { "Name": "bump", "Description": "Add to a counter", "Flags": [] } ] }
  ]
}
```

`Enabled` is `false`, with no libraries, on a controller that runs no scripts.

### `GET /v1.0/admin/settings/cluster`

The settings that have one value for the whole cluster, and who uses them.

```json
{
  "Revision": 2,
  "Settings": { "DistributedRepairConcurrency": 8, "RequestHistoryRetentionDays": 14 },
  "UpdatedUtc": "2026-12-19T10:15:00Z",
  "UpdatedBy": "node_1",
  "Controllers": [
    { "NodeId": "node_1", "Hostname": "controller-1", "State": "Applied", "RestartRequired": [ "RequestHistory.RetentionDays" ], "Error": null },
    { "NodeId": "node_2", "Hostname": "controller-2", "State": "Offline", "RestartRequired": [], "Error": null }
  ],
  "StorageNodes": []
}
```

| Field | Notes |
|---|---|
| `Revision` | Grows by one with every change. `0` when nothing was ever set |
| `Settings` | Values by their name in `PUT /v1.0/admin/settings` |
| `Controllers[].State` | `Applied`, `Pending` (it does not use the latest revision yet), `Failed` (`Error` says why; it keeps its own values and tries again every 10 seconds), or `Offline` (it gets them when it starts) |
| `Controllers[].RestartRequired` | Settings that this controller uses only after its next start |
| `StorageNodes` | Separate storage nodes with the same states, when the interval or the speed of scrubbing is set. Those are the only settings that they get |

### `DELETE /v1.0/admin/settings/cluster/{name}`

Release one setting. Every controller keeps the value that it has, and can be given its own from then on. Storage nodes keep theirs until they start
again. Answers what the cluster still has, as the `GET` above, and `404` when the setting is not set for the cluster.
`{name}` is spelled as in `PUT /v1.0/admin/settings`, and upper and lower case matter. Memory mode answers this and the `GET` with `409 NotSupportedInMode`.

### `GET /v1.0/admin/settings/raw`

The complete settings file, every field, for full editing. This includes the database password and
the S3 keys: there is no authentication on the controller, and full editability was the requirement.
Request history never captures this body.

### `PUT /v1.0/admin/settings/raw`

Replace the entire settings file with the body, which must be a complete settings document. A body
that does not parse is refused with `400` before anything is written. Returns `{ "Saved": true }`.
Changes take effect after a restart. Request history never captures this body. It changes one controller: a file that gives a setting of the
[whole cluster](#for-every-controller-scopecluster) another value is refused with `409`.

### `POST /v1.0/admin/restart`

Exit the process so a container restart policy (`restart: unless-stopped` or `always`) brings it back
up on the current settings file. Returns `202` with `{ "Restarting": true }`; the connection drops as
the controller exits.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/restart

# Memory mode: a restart discards every key, so it must be confirmed
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/restart?confirmDataLoss=true'
```

| Parameter | Type | Notes |
|---|---|---|
| `confirmDataLoss` | bool | Memory mode: required. Without it the controller answers `409 DataLossConfirmationRequired`, naming how many keys and bytes it would discard, and does not restart. Ignored in Durable mode |

This has no effect when the controller is not run under a restart policy: a bare `dotnet run` stops.
Paired with `PUT /v1.0/admin/settings`, it is how the dashboard applies a settings change: save, then
restart.

### `POST /v1.0/admin/rehydrate`

Durable mode. Reconcile the metadata database against raw extent storage, or restore a backup.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/rehydrate \
  -H 'Content-Type: application/json' -d '{"Mode":"Verify"}'
```

| Field | Type | Notes |
|---|---|---|
| `Mode` | string | `Verify` (default), `Repair`, or `Rebuild`. Ignored with `FromBackup` |
| `FromBackup` | string | A backup id: restore that backup instead, registering it from its export when the database has never seen it. Returns the restore result. See [`BACKUPS.md`](BACKUPS.md) |
| `ClearTarget` | bool | With `FromBackup`: clear the target containers before restoring |

| Mode | Effect |
|---|---|
| `Verify` | Reports drift, structured values whose snapshot is older than their last change, and extent files that no database row references. Changes nothing |
| `Repair` | Adds rows for extents found in storage, removes rows for extents that are gone |
| `Rebuild` | As `Repair`. Run on an empty database, it reconstructs the metadata from storage, including structured values as of their last snapshot. It does not empty the database first. When storage still holds a replaced value next to the one that replaced it, the newer is restored and the older file is kept and reported |

This works because extents are self-describing: every shard file on a storage node carries the key, labels, tags,
metadata object, value type, and checksum of its extent, and a structured value's
snapshot carries its members. Strings are restored exactly; a structured value is restored as of its
last snapshot, which is at most `Storage.StructuredSnapshotDelaySeconds` behind its last change.

```json
{
  "Mode": "Verify",
  "Success": true,
  "ContainersDiscovered": 4,
  "ExtentsDiscovered": 8,
  "RowsAdded": 0,
  "RowsRemoved": 0,
  "Drift": [],
  "DurationMs": 41.2
}
```

The body also counts what the object manifests brought back: `ManifestSegmentsRead`, `ManifestVersionsRestored`,
`ManifestRenamesApplied`, `HardLinksRestored` (names given back to hard-linked files, beside the first name of each), and
`ObjectIdsRepaired` ([STORAGE.md](STORAGE.md)).

Three counters are about [container snapshots](SNAPSHOTS.md#rebuilding-from-storage): `SnapshotsRestored`;
`SnapshotObjectsMissing`, the objects and versions that snapshots could not get back; and `SnapshotObjectsAdded`, those that this run
added to snapshots an earlier run had registered without them. `Drift` has a line for each missing one, up to 1000, with the
snapshot, the container, the key, and the reason.

Run `Verify` first. `Rebuild` on a large deployment reads every extent header on disk. A storage-only
`Rebuild` does not recover `Retained` objects; restore those with `FromBackup`.

In Memory mode this route answers `409 NotSupportedInMode`: a Memory-mode controller has no extent files or
database to rebuild from.

---

## Filesystem

[FILES.md](FILES.md) introduces files, NFS, and SMB as a whole.

Every container is also a folder tree, and `/v1.0/containers/{container}/fs` addresses it by path and by object ID:
resolve a path, read and change attributes, list a folder by page, create, remove, rename, and link names, read and write
bytes at an offset, and commit buffered writes. [FILESYSTEM_API.md](FILESYSTEM_API.md) is the full reference.

| Method | Path | Does |
|---|---|---|
| `GET` | `/v1.0/containers/{container}/fs/resolve?path=` | Resolve a path to its entry and object |
| `GET`, `PATCH` | `/v1.0/containers/{container}/fs/objects/{id}` | Read or change an object's attributes; truncate |
| `GET` | `/v1.0/containers/{container}/fs/objects/{id}/entries` | List a folder by page, in name byte order |
| `POST` | `/v1.0/containers/{container}/fs/objects/{id}/entries/enumerate` | The same, with the query in the body |
| `POST` | `/v1.0/containers/{container}/fs/objects/{id}/entries` | Create a file, folder, link, FIFO, device, or socket |
| `DELETE` | `/v1.0/containers/{container}/fs/objects/{id}/entries?name=` | Remove a name |
| `POST` | `/v1.0/containers/{container}/fs/delete` | Delete files and folders with everything in them |
| `GET`, `DELETE` | `/v1.0/containers/{container}/fs/delete/{jobId}` | How far a delete is, or stop it |
| `POST` | `/v1.0/containers/{container}/fs/zip` | Download files and folders as one zip archive |
| `POST` | `/v1.0/containers/{container}/fs/rename` | Rename or move a name |
| `POST` | `/v1.0/containers/{container}/fs/link` | Give a file another name |
| `GET`, `PUT` | `/v1.0/containers/{container}/fs/objects/{id}/data` | Read or write bytes by range |
| `POST` | `/v1.0/containers/{container}/fs/objects/{id}/commit` | Commit buffered writes |

`{id}` is an object ID or `root`.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/shop/fs/objects/root/entries' \
  -H 'Content-Type: application/json' -d '{"Path":"reports/2026","Kind":"Directory","CreateParents":true}'
curl 'http://127.0.0.1:8000/v1.0/containers/shop/fs/objects/root/entries?maxResults=100&includeAttributes=true'
```

---

## NFS exports

An NFS export serves one folder of a container to the NFS clients in a list of networks; clients mount it as
`host:/{Name}`. The routes need nothing from NFS itself, so exports can be prepared before `Nfs.Enabled` is turned on.
See [NFS.md](NFS.md) for mounting, squash, mode bits, and the settings.

| Method and path | What it does |
|---|---|
| `GET /v1.0/admin/nfs/exports` | List exports. Parameters: `container` (name), `prefix` (export name), `maxResults`, `skip`, `continuationToken` |
| `POST /v1.0/admin/nfs/exports/enumerate` | The same list with the query as a JSON body (`ContainerName`, `Prefix`, `MaxResults`, `Skip`, `ContinuationToken`) |
| `POST /v1.0/admin/nfs/exports` | Create an export: `201` |
| `GET /v1.0/admin/nfs/exports/{id}` | Read an export |
| `PUT /v1.0/admin/nfs/exports/{id}` | Replace an export (every field; omitted ones take their defaults): `200` |
| `DELETE /v1.0/admin/nfs/exports/{id}` | Delete an export: `204` |

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/nfs/exports -H 'Content-Type: application/json' \
  -d '{"Name":"team/docs","ContainerName":"shop","Path":"docs","ClientNetworks":["10.0.0.0/8"]}'
```

```json
{
  "Id": "nfx_mz9b1c2d_Ab3Cd5Ef7Gh",
  "Name": "team/docs",
  "ContainerName": "shop",
  "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
  "Path": "docs",
  "ObjectId": 5130,
  "ClientNetworks": [ "10.0.0.0/8" ],
  "ReadOnly": false,
  "Squash": "Root",
  "AnonymousUid": 65534,
  "AnonymousGid": 65534,
  "RequireTls": false,
  "CreatedUtc": "2026-12-25T10:00:00.0000000Z",
  "LastUpdateUtc": "2026-12-25T10:00:00.0000000Z",
  "Warnings": []
}
```

| Field | Meaning |
|---|---|
| `Id` | Identifier, prefixed `nfx_` |
| `Name` | What clients mount: 1 to 64 of letters, digits, `.`, `_`, `-`, with single `/` between parts. Unique ignoring case, and not a parent or child of another export's name |
| `ContainerName`, `ContainerId` | The container |
| `Path` | The folder's current path, empty for the root. In a request, the folder to export. The export follows the folder by `ObjectId` when it is renamed |
| `ObjectId` | The folder's object ID (0 for the root) |
| `ClientNetworks` | 1 to 64 CIDR ranges, IPv4 or IPv6; a bare address is stored as one host (`/32`, `/128`) |
| `ReadOnly` | Clients may read but change nothing |
| `Squash` | `Root` (default): uid 0 acts as the anonymous ids. `All`: everyone does. `None`: ids as sent |
| `AnonymousUid`, `AnonymousGid` | Who squashed and AUTH_NONE callers act as: 0 to 4294967294, default 65534 |
| `RequireTls` | Refuse clients without RPC-with-TLS; needs an `Nfs.Tls` certificate |
| `LastClientAddress`, `LastClientUtc` | The last client that mounted it, and when; left out until one has |
| `Warnings` | On create and replace only: an export open to any address, `Squash` `None`, or NFS off on the answering node |

Errors: `400 BadRequest` for a malformed field (with `Context.Field`), `404` for a missing export, container, or folder,
`409 NotADirectory` when `Path` is a file, and `409 Conflict` for a name taken or nesting with another export's, or
`RequireTls` without a certificate. Under Warden every route is system-only.

---

## SMB shares and accounts

Shares offer a container, or a folder in it, to SMB clients; accounts are the user names and passwords they sign in with.
The routes work whether or not `Smb.Enabled` is set. Fields, rules, examples, and behaviour are in [SMB.md](SMB.md#rest-routes).

| Route | |
|---|---|
| `GET /v1.0/admin/smb/shares` | List shares by name, ignoring case (`container`, `prefix`, `maxResults`, `skip`, `continuationToken`) |
| `POST /v1.0/admin/smb/shares/enumerate` | The same with the query in the body |
| `POST /v1.0/admin/smb/shares` | Create a share (`201`); `Warnings` says when clients cannot connect yet |
| `GET /v1.0/admin/smb/shares/{id}` | Read a share, with its folder's current path and the last client |
| `PUT /v1.0/admin/smb/shares/{id}` | Replace a share |
| `DELETE /v1.0/admin/smb/shares/{id}` | Delete a share (`204`); the files stay |
| `GET /v1.0/admin/smb/accounts` | List accounts by name (`source` Api or Settings, `prefix`, paging) |
| `POST /v1.0/admin/smb/accounts/enumerate` | The same with the query in the body |
| `POST /v1.0/admin/smb/accounts` | Create an account (`201`) |
| `GET /v1.0/admin/smb/accounts/{name}` | Read an account (no password or hash is ever returned) |
| `PUT /v1.0/admin/smb/accounts/{name}` | Replace an account's `Uid`, `Gid`, and `Groups` |
| `DELETE /v1.0/admin/smb/accounts/{name}` | Delete an account (`204`) |
| `PUT /v1.0/admin/smb/accounts/{name}/password` | `{ "Password": "..." }`, or `{ "Generate": true }` to get one back once |

Accounts from `Smb.Accounts` answer `409 Conflict` to a change. A field error is `400 BadRequest` with `Context.Field`.

## Open files and locks

Which files NFS and SMB clients have open and which byte ranges they have locked, on every node and every Warden of the
cluster, and a way to release them for a client that is gone ([NFS](NFS.md#a-client-that-vanished),
[SMB](SMB.md#a-client-that-vanished)).

| Route | |
|---|---|
| `GET /v1.0/admin/files/holds` | List, the oldest first. Parameters: `kind` (`Open`, `Lock`), `protocol` (`Nfs`, `Smb`), `clientId`, `nodeId`, `container` (name), `maxResults`, `skip`, `continuationToken` |
| `POST /v1.0/admin/files/holds/enumerate` | The same with the query in the body (`Kind`, `Protocol`, `ClientId`, `NodeId`, `Containers`, `MaxResults`, `Skip`, `ContinuationToken`) |
| `POST /v1.0/admin/files/holds/release` | Release one entry (`Id`), or everything a client holds (`ClientId`) |

```json
{
  "Id": "6f1c0d6c3b1e4f0f9a7d2f5e8c4b1a90", "Kind": "Lock", "Protocol": "Nfs", "ClientProtocol": "nfs3",
  "ClientId": "node-a|build-7", "ClientName": "build-7", "Owner": "7",
  "Container": "shop", "Path": "reports/q1.csv", "ObjectId": 5121,
  "Access": "None", "Deny": "None", "Ranges": [ { "Offset": 0, "Length": 100, "Exclusive": true } ],
  "InstanceId": "node-a", "NodeId": "node-a", "InstanceLive": true,
  "SinceUtc": "2026-12-25T09:12:44Z", "AgeSeconds": 8125, "Detached": false
}
```

- An entry is one open, or all ranges one lock owner has in one file. Its `Id` stays the same while the client holds it.
- `ClientName` is what the client calls itself: the host name for NFSv3, the owner string for NFSv4, the user and address for SMB.
  It proves nothing.
- `SinceUtc` is when the file was opened, or when the owner last changed its ranges.
- Fields without a value are left out: `Path` when the file was deleted while open, `Container` when the container is gone.
- `LastSeenUtc` and `ExpiresUtc` are there for NFSv4 only, whose clients renew a lease. For NFSv3 and SMB nothing says that a client
  is still there.
- `InstanceId` is the server that serves the client: a node, a node's SMB server (`smb-...`), or a Warden (`warden-...`).
- Delegations, oplocks, leases, and what waits for reclaim in a grace period are not listed.

**Release.** The body has either `Id` or `ClientId`, optionally `Containers` (release only what is in these) and `Reason` (up to 256
characters, for the log).

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/files/holds/release' \
  -H 'Content-Type: application/json' -d '{"ClientId":"node-a|build-7","Reason":"build-7 was scrapped"}'
```

```json
{ "Released": 2, "Pending": 0, "Failed": 0, "Items": [ { "Hold": { "Id": "6f1c0d6c3b1e4f0f9a7d2f5e8c4b1a90" }, "Outcome": "Released" } ] }
```

**Nothing checks that the client is gone.** One that is still there loses its lock without being asked, and another client can
change the file under it. Look at the client first.

| Client | What it sees after a release |
|---|---|
| NFSv3 | Nothing. It believes that it holds the lock until it unlocks, which succeeds. Another client may hold the lock by then |
| NFSv4.0 | `NFS4ERR_BAD_STATEID` at its next use of the open or the lock |
| NFSv4.1, 4.2 | `NFS4ERR_ADMIN_REVOKED` at its next use of the open or the lock. It can open the file again in the same session |
| SMB, an open | `STATUS_FILE_CLOSED` at its next use. What it had written is kept. A lost connection's open cannot be taken back |
| SMB, a lock | Nothing until it unlocks (`STATUS_RANGE_NOT_LOCKED`) or meets another client's lock |

On Linux a program that has the file open over NFSv4 gets `EIO` for every read and write on that file descriptor, whether the open or
the lock was released. Unlocking and closing succeed, and opening the file again works.

Releasing an open also releases the locks taken through it.

- The server that serves the client does the release, so that its memory lets go as well. The answer waits up to 10 seconds for it.
  `Pending` means that it has not answered: list again. A server older than this release never answers.
- When a server's lease has ended, what its clients held is released without it.
- `404` means that nobody holds that any more, `400` that the request names both or neither. SMB clients older than SMB 2.1 share a
  client ID of zeros, which is refused with `400`: release what they hold one by one.
- Each release is logged as a warning with the file, the client, and the reason, and counted in `pepperx.files.releases`.

Like every admin route these have no authorization of their own on a node. Warden gives the routes above to system administrators, and
the administrators of a tenant [their own](WARDEN_REST_API.md#open-files-and-locks).

---

## Key renames

From 0.7.0 every key must also be a file path, so that NFS and SMB can show it. The 0.7.0 migration renames the keys that
cannot be, and records each rename. These routes list the records, ordered by container then old key. Before upgrading,
`check-keys` prints what the migration would rename and changes nothing
([Upgrading to 0.7.0](OPERATIONS.md#upgrading-to-070-keys-that-cannot-be-file-paths)).

| Rule | Key before | Key after |
|---|---|---|
| `EmptySegment` | an empty part between two slashes: `logs//2026/a.txt` | `logs/_/2026/a.txt` |
| `LeadingSlash` | a leading `/`: `/a` | `_/a` |
| `DotSegment` | a `.` or `..` part: `a/../b` | `a/%2E%2E/b` |
| `NulByte` | a NUL byte | the byte as `%00`: `cfg%00/x` |
| `LongComponent` | a part over 255 bytes | the part cut, with a hash of the whole part added |
| `FileDirectoryClash` | a key that other keys use as a folder: `a` beside `a/b` | `a.file` |
| `TargetTaken` | the renamed key already existed | `~` and the first 8 hex digits of the old key's SHA-256 before the extension: `a/_~3f2a9c1b/b` |

The rule recorded is the first that applied. A key whose only fault is a trailing `/` with no content becomes a folder and is
not recorded.

### `GET /v1.0/admin/key-renames`

| Parameter | Meaning |
|---|---|
| `container` | Only renames in this container (name) |
| `rule` | Only renames by this rule (see the table above) |
| `createdAfterUtc`, `createdBeforeUtc` | Only renames made in that time |
| `maxResults`, `skip`, `continuationToken` | Paging, as in [Listing and paging](#listing-and-paging) |

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/key-renames?container=shop&maxResults=100'
```

```json
{
  "Success": true,
  "MaxResults": 100,
  "EndOfResults": true,
  "TotalRecords": 2,
  "RecordsRemaining": 0,
  "Objects": [
    {
      "Id": "kre_mz8a0b1c_Pw3Er5Ty7Ui",
      "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
      "ContainerName": "shop",
      "ObjectId": 5120,
      "OldKey": "logs//2026/a.txt",
      "OldKeyBase64": null,
      "NewKey": "logs/_/2026/a.txt",
      "Rule": "EmptySegment",
      "RenamedUtc": "2026-12-21T04:00:12.0000000Z"
    },
    {
      "Id": "kre_mz8a0b1d_Qx4Fr6Uy8Vi",
      "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
      "ContainerName": "shop",
      "ObjectId": 5121,
      "OldKey": null,
      "OldKeyBase64": "Y2ZnAC94",
      "NewKey": "cfg%00/x",
      "Rule": "NulByte",
      "RenamedUtc": "2026-12-21T04:00:12.0000000Z"
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `Id` | Identifier, prefixed `kre_` |
| `ContainerId`, `ContainerName` | The container; `ContainerName` is empty when the container is gone |
| `ObjectId` | The object the key named, or null when it was not known |
| `OldKey`, `OldKeyBase64` | The old key. `OldKey` is null and `OldKeyBase64` has its bytes when it is not valid UTF-8 or holds a NUL byte |
| `NewKey` | The key the object has now |
| `Rule` | The rule that renamed it |
| `RenamedUtc` | When the migration renamed it |

With `Accept: text/csv` the same route answers every matching rename as CSV, unpaged, header row first. Fields with a comma, a
quote, or a line break are quoted. The filters apply; `maxResults`, `skip`, and `continuationToken` do not.

```bash
curl -H 'Accept: text/csv' 'http://127.0.0.1:8000/v1.0/admin/key-renames?container=shop'
```

```text
container,old_key,old_key_base64,new_key,rule,renamed_utc
shop,logs//2026/a.txt,,logs/_/2026/a.txt,EmptySegment,2026-12-21T04:00:12.0000000Z
shop,,Y2ZnAC94,cfg%00/x,NulByte,2026-12-21T04:00:12.0000000Z
```

### `POST /v1.0/admin/key-renames/enumerate`

The same list with the query in the body: `Container`, `Rule`, `CreatedAfterUtc`, `CreatedBeforeUtc`, `MaxResults`, `Skip`,
`ContinuationToken`. Every field is optional; a field the query does not have is `400`.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/key-renames/enumerate \
  -H 'Content-Type: application/json' -d '{"Container":"shop","Rule":"NulByte","MaxResults":100}'
```

A malformed filter is `400 BadRequest`. A Memory-mode controller has nothing to migrate and answers an empty page.

---

## Storage

These routes answer whether stored data is safe, and manage where it lives: the controllers and storage nodes of the
cluster, their volumes, the protection policies, the background jobs, and rebalance plans. Controllers serve clients.
Storage nodes hold the bytes of objects, as shards: copies, or the data and parity pieces of erasure coding. A controller
without separate storage nodes runs one inside its own process.

In Memory mode every read below works and describes the one in-process storage node. Every change is `409 NotSupportedInMode`.

Members and query parameters that these routes do not know are refused with `400`, and the message names the ones there are.

| Route | Answers |
|---|---|
| `GET /v1.0/admin/cluster`, `POST .../enumerate` | [Cluster members](#cluster) |
| `GET /v1.0/admin/storage/health` | [Storage health](#storage-health) |
| `GET /v1.0/admin/storage/nodes`, `POST .../enumerate` | [Storage nodes](#storage-nodes-and-volumes) |
| `GET /v1.0/admin/storage/nodes/{id}` | One storage node |
| `POST /v1.0/admin/storage/nodes/{id}/drain` | `202` with the job that empties it |
| `POST /v1.0/admin/storage/nodes/{id}/undrain`, `/retire` | The storage node |
| `GET /v1.0/admin/storage/volumes`, `POST .../enumerate` | [Volumes](#storage-nodes-and-volumes) |
| `GET /v1.0/admin/storage/volumes/{id}` | One volume |
| `POST /v1.0/admin/storage/volumes/{id}/drain` | `202` with the job that empties it |
| `POST /v1.0/admin/storage/volumes/{id}/undrain`, `/retire` | The volume |
| `GET /v1.0/admin/storage/policies`, `POST .../enumerate` | [Protection policies](#protection-policies) |
| `POST /v1.0/admin/storage/policies` | `201` with the policy |
| `GET`, `PUT`, `DELETE /v1.0/admin/storage/policies/{id}` | The policy; `204` for `DELETE` |
| `GET`, `PUT /v1.0/containers/{container}/protection` | [The protection of a container](#container-protection) |
| `GET /v1.0/admin/storage/jobs`, `POST .../enumerate` | [Storage jobs](#storage-jobs) |
| `GET /v1.0/admin/storage/jobs/{id}` | One job |
| `POST /v1.0/admin/storage/jobs/{id}/retry`, `/cancel` | `202`, `200`; the job |
| `GET /v1.0/admin/jobs`, `POST .../enumerate` | [Jobs of every kind](#jobs), the storage jobs included |
| `GET /v1.0/admin/storage/unreadable`, `POST .../enumerate` | [Objects that cannot be read](#unreadable-objects) |
| `GET /v1.0/admin/storage/orphans`, `POST .../enumerate` | [Files without a database row](#orphan-shards) |
| `POST /v1.0/admin/storage/orphans/purge` | `202` with the job that deletes them |
| `GET /v1.0/admin/storage/rebalance/plans`, `POST .../enumerate` | [Rebalance plans](#rebalancing) |
| `POST /v1.0/admin/storage/rebalance/plans` | `202` with the plan |
| `GET /v1.0/admin/storage/rebalance/plans/{id}` | One plan |
| `POST /v1.0/admin/storage/rebalance/plans/{id}/execute`, `/pause`, `/resume`, `/cancel`, `/retry` | The plan; `202` for `execute`, `resume`, and `retry`, otherwise `200` |
| `GET /v1.0/admin/storage/rebalance/plans/{id}/moves`, `POST .../moves/enumerate` | The moves of a plan |

An unknown ID is `404 NotFound`. Work that takes time answers `202` with a record to poll. Asking again for a drain that is
running returns the same job. The C#, Python, and JavaScript clients have a method for each route, plus helpers that wait for a job and
that read every page ([`sdk/README.md`](../sdk/README.md)).

### Listing and paging

Each collection has a `GET` with query parameters and a `POST .../enumerate` that takes the same names in PascalCase as a JSON
body. Both return the [enumeration response](#response).

| Parameter | Meaning |
|---|---|
| `maxResults` | Records on a page, clamped to 1 to 1000. Default 100 |
| `skip` | Records to skip. Not together with `continuationToken` |
| `continuationToken` | The token of the page before. Only with the creation orderings |
| `ordering` | `CreatedDescending` (default), `CreatedAscending`, `KeyAscending`, `KeyDescending`. The `Key` orderings sort by `Hostname` for cluster members and storage nodes, `Path` for volumes, and `Name` for policies. The other collections have no name and refuse them |
| `createdAfterUtc`, `createdBeforeUtc` | Only records created in that time |
| `prefix`, `suffix` | Match the name that the `Key` orderings sort by; refused where there is none |

| Collection | Filters |
|---|---|
| `cluster` | `role`: `Controller`, `StorageNode` |
| `storage/nodes` | `state`, `zone`. Retired ones are left out unless `state=Retired` |
| `storage/volumes` | `storageNodeId`, `state`, `health`, `minFillPercent` (0 to 100), and `fullestFirst` (bool), which replaces `ordering`. Retired ones are left out unless `state=Retired` |
| `storage/policies` | `scheme`, `isDefault` |
| `storage/jobs` | `kind`, `state`, `storageNodeId`, `container`, `parentJobId` |
| `jobs` ([Jobs](#jobs)) | `kind`, `state`, `container` (name), `tenantId`, `parentJobId`, `scheduleId` |
| `storage/unreadable` | `container`, `isLost` |
| `storage/orphans` | `storageNodeId`, `volumeId`, `extentId`. The creation filters and orderings apply to `LastWriteUtc` |
| `storage/rebalance/plans` | `state` |
| `storage/rebalance/plans/{id}/moves` | `state` |

To read every page, repeat the request with the `ContinuationToken` of the answer until `EndOfResults` is true. With a `Key`
ordering, or with `fullestFirst`, there is no token: add the records you have to `skip` instead. The filters for objects (`labels`,
`tags`, `containers`, `names`, `valueTypes`) are `400` here, not ignored.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/volumes?fullestFirst=true&minFillPercent=80&maxResults=10'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/jobs/enumerate' -H 'Content-Type: application/json' \
  -d '{"Kind":"Repair","State":"Running","MaxResults":100}'
```

### Cluster

`GET /v1.0/admin/cluster` lists controllers and storage nodes together. [`GET /v1.0/admin/nodes`](#get-v10adminnodes) lists
controllers only.

```json
{
  "Id": "nod_mz1k4b8x_8Dnwa5RlgVv",
  "Role": "Controller",
  "Hostname": "pepperx-node-1",
  "Version": "0.4.0",
  "IsHealthy": true,
  "LastSeenUtc": "2026-12-19T15:04:02.000000Z",
  "CreatedUtc": "2026-12-19T09:00:00.000000Z",
  "Controller": {
    "StartedUtc": "2026-12-19T09:00:00.000000Z",
    "HeartbeatAgeSeconds": 3.1,
    "RunBackgroundJobs": true,
    "Protocols": ["REST", "S3", "RESP", "WebSockets", "MCP"]
  }
}
```

`Controller.StorageSettings` has the settings for storage nodes and repair that the controller uses, by name, such as
`RepairDelaySeconds`. Each controller has its own copy of them; where two controllers differ, set them to the same value. A controller
that runs its own storage node has `Controller.InProcessStorageNodeId`. A member with `Role` `StorageNode` has
`StorageNode` in place of `Controller`: the [complete record](#storage-nodes-and-volumes). `IsHealthy` says whether the member
was heard of lately, so a storage node that is being drained is healthy.

### Storage health

`GET /v1.0/admin/storage/health` answers "is my data safe" in two fields, `Status` and `Summary`, and gives the numbers behind
them. A controller computes it at most once per `Storage.Distributed.StorageNodeHealthIntervalSeconds`; `ComputedUtc` says when.

```json
{
  "Status": "Degraded",
  "Summary": "All data is readable. 1 of 6 storage nodes is down, and 48211 extents are missing a shard. Repair starts at 2026-12-19T15:14:05Z.",
  "Mode": "Durable",
  "ComputedUtc": "2026-12-19T15:04:05.000000Z",
  "StorageNodes": { "Total": 6, "Healthy": 5, "Suspect": 0, "Down": 1, "Draining": 0 },
  "Extents": {
    "Total": 1042133,
    "FullyProtected": 993922,
    "Degraded": 48211,
    "AtRisk": 0,
    "Unavailable": 0,
    "SingleCopy": 0,
    "OlderLayout": 0,
    "DegradedBytes": 50589597696,
    "AtRiskBytes": 0,
    "UnavailableBytes": 0,
    "Lost": 0,
    "LostBytes": 0,
    "PendingShardDeletes": 312,
    "CorruptShards": 0
  },
  "Repair": {
    "StartsUtc": "2026-12-19T15:14:05.000000Z",
    "ActiveJobs": 0,
    "ExtentsRemaining": 48211,
    "BytesRemaining": 50589597696,
    "BytesPerSecond": 0
  },
  "Scrub": {
    "OldestCompletedUtc": "2026-12-14T02:11:40.000000Z",
    "BytesVerified": 1099511627776,
    "BytesTotal": 3298534883328,
    "UnresolvedFindings": 0
  },
  "OrphanShards": 0,
  "OrphanBytes": 0,
  "Capacity": {
    "RawTotalBytes": 6597069766656,
    "RawFreeBytes": 3298534883328,
    "UsableTotalBytes": 2199023255552,
    "UsableFreeBytes": 1099511627776
  }
}
```

`Status` is the first row that holds:

| `Status` | When |
|---|---|
| `Unavailable` | An extent has too few readable shards to be read |
| `AtRisk` | An extent whose policy tolerates a loss can lose no more shards |
| `Degraded` | An extent misses a shard but can still lose one, or a storage node is `Suspect` or `Down`, or a volume is `Failed` |
| `Healthy` | None of the above |

- `FullyProtected`, `Degraded`, `AtRisk`, and `Unavailable` do not overlap and add up to `Total`.
- `SingleCopy` counts extents that a one-copy policy keeps once. They do not change the status, because the policy asks for it,
  but losing their disk loses them.
- `OlderLayout` counts extents written with another policy, or another version of it, than their container has now.
- `Repair.PausedReason` is set while nothing is rebuilt automatically, because more than half of the storage nodes are down.
- `Repair.BlockedReason` says why extents that miss a shard cannot be repaired now, as a code: `PolicyUnsatisfiable`,
  `InsufficientStorage`, `SourceUnavailable`, or the last error. With `PolicyUnsatisfiable`, `Repair.BlockedContext` has
  `PolicyName`, `FailureDomainLevel`, `RequiredDomains`, and `AvailableDomains`.
- `Capacity.Usable...` is the room for data under the default policy.

### Storage nodes and volumes

A storage node:

```json
{
  "Id": "stn_mz1k4c2a_Qh7Tn2LxV9d",
  "Hostname": "storage-1",
  "Address": "http://172.18.0.11:8010",
  "IsInProcess": false,
  "Backend": "Disk",
  "Version": "0.4.0",
  "ProtocolVersion": "1.0",
  "FailureDomain": { "Zone": "a", "Rack": "default", "Host": "storage-1" },
  "State": "Healthy",
  "ClusterKeyMatch": "Current",
  "LastSeenUtc": "2026-12-19T15:04:03.000000Z",
  "VolumeCount": 2,
  "ShardCount": 521066,
  "TotalBytes": 1099511627776,
  "UsedBytes": 549755813888,
  "FreeBytes": 549755813888,
  "ErrorCount": 0,
  "CreatedUtc": "2026-12-19T09:00:04.000000Z",
  "LastUpdateUtc": "2026-12-19T15:04:03.000000Z"
}
```

| Field | Notes |
|---|---|
| `State` | `Healthy`, `Suspect` (has not answered for a short time), `Down`, `Draining`, `Drained`, `Retired` |
| `RepairStartsUtc`, `RepairStartedUtc` | While `Down`: when its shards start to be rebuilt elsewhere, and when that started |
| `LastError`, `LastErrorCode` | Why it does not answer or is not used, as text and as a code |
| `DrainJobId` | The job that empties it |
| `ClusterKeyMatch` | `Previous` while it still uses the cluster key that is being replaced |

A volume:

```json
{
  "Id": "vol_mz1k4c7m_Wb3Kp8RtZ5f",
  "StorageNodeId": "stn_mz1k4c2a_Qh7Tn2LxV9d",
  "Path": "/data/volume1",
  "State": "Active",
  "DrainedByErrors": false,
  "Health": "Healthy",
  "ShardCount": 260533,
  "TotalBytes": 549755813888,
  "UsedBytes": 274877906944,
  "FreeBytes": 273804165120,
  "ReservedBytes": 1073741824,
  "FillPercent": 50,
  "ErrorCount": 0,
  "LastScrubCompletedUtc": "2026-12-14T02:11:40.000000Z",
  "ScrubBytesVerified": 91625968981,
  "ScrubBytesTotal": 274877906944,
  "CreatedUtc": "2026-12-19T09:00:04.000000Z",
  "LastUpdateUtc": "2026-12-19T15:04:03.000000Z"
}
```

`State` is what an operator wants (`Active`, `Draining`, `Drained`, `Retired`), and `Health` is what the storage node measured
(`Healthy`, `ReadOnly` after a failed write, `Failed`). `DrainedByErrors` is true when PepperX drained the volume itself because it had
too many errors. `LastError` and `DrainJobId` appear when they are set. `UsedBytes` is what the shards take, while `FillPercent` is the share
of the disk that is in use by anything, shards or not.

The same three actions work on a storage node and on a volume:

| Action | Effect |
|---|---|
| `drain` | Places nothing new on it and moves its shards to others. When the job completes, `State` is `Drained`. `409 PolicyUnsatisfiable` when the others could not hold the policies in use |
| `undrain` | Takes it back into use and cancels the drain. Shards that moved stay where they are |
| `retire` | Removes it for good. It must be `Drained`, or lost: a storage node that is `Down`, or a volume that is `Failed`. When shards on it are not rebuilt elsewhere, the answer is `409 DataLossConfirmationRequired`, with `UnrebuiltShards`, `LostExtents`, and `LostBytes` in `Context`, until the call is repeated with `?confirmDataLoss=true` |

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/nodes/stn_mz1k4c2a_Qh7Tn2LxV9d/drain'
curl 'http://127.0.0.1:8000/v1.0/admin/storage/jobs/job_mz1k9x0b_R4tYw8NcJ2s'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/nodes/stn_mz1k4c2a_Qh7Tn2LxV9d/retire'
```

The ID of a retired storage node is never accepted again. To reuse the machine, empty its volumes, so that it makes a new one.

### Protection policies

A policy says how the extents of a container are kept safe: as whole copies, or as data and parity shards.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/policies' -H 'Content-Type: application/json' \
  -d '{"Name":"archive","Scheme":"ErasureCoding","DataShards":4,"ParityShards":2,"FailureDomainLevel":"Host"}'
```

```json
{
  "Id": "pol_mz1kb03e_Jx6Vd9MqC1s",
  "Name": "archive",
  "Scheme": "ErasureCoding",
  "DataShards": 4,
  "ParityShards": 2,
  "MinWriteShards": 5,
  "FailureDomainLevel": "Host",
  "ChunkBytes": 1048576,
  "SmallObjectReplicationBelowBytes": 1048576,
  "IsDefault": false,
  "IsSatisfiable": true,
  "StorageOverhead": 1.5,
  "ContainerCount": 0,
  "ExtentCount": 0,
  "ExtentBytes": 0,
  "OutdatedExtentCount": 0,
  "CreatedUtc": "2026-12-19T15:10:00.000000Z",
  "LastUpdateUtc": "2026-12-19T15:10:00.000000Z"
}
```

| Request field | Range | Default on create |
|---|---|---|
| `Name` | 1 to 64 characters, unique | required |
| `Scheme` | `Replication`, `ErasureCoding` | `Replication` |
| `Copies` | 1 to 8; `Replication` only | 3 |
| `DataShards` | 2 to 16; `ErasureCoding` only | required there |
| `ParityShards` | 1 to 4; `ErasureCoding` only: how many shards may be lost | required there |
| `MinWriteShards` | Shards that must be safe before a write succeeds. Replication: 2 to `Copies`, and 1 only when `Copies` is 1. Erasure coding: `DataShards + 1` to `DataShards + ParityShards` | Replication: `Copies / 2 + 1`, rounded down. Erasure coding: `DataShards + 1` |
| `FailureDomainLevel` | `Zone`, `Rack`, `Host`: what two shards of an extent never share | `Host` |
| `ChunkBytes` | 65536 to 16777216: bytes with a checksum of their own | 1048576 |
| `SmallObjectReplicationBelowBytes` | 0 (off) to 1073741824; `ErasureCoding` only. Smaller objects are kept as copies | 1048576 |
| `IsDefault` | `true` makes it the policy of every container without one of its own | `false` |
| `Reprotect` | Update only: also rewrite the extents that should follow the policy | `false` |

`PUT` changes only the fields it is given. New writes follow the change at once. Existing extents keep the protection they were written with
unless `Reprotect` is true; then `ReprotectJobId` in the answer names the job that rewrites them. `OutdatedExtentCount` counts the
extents that should follow the policy and are still stored another way. `IsSatisfiable` says whether the storage nodes there are
now can hold all its shards.

Exactly one policy is the default; `pol_default` exists from the start. To move the default, set `IsDefault` to true on another policy.
`DELETE` is `409 Conflict` for the default and for a policy that a container or an extent still uses. A policy that needs more failure
domains than there are is `409 PolicyUnsatisfiable`.

### Container protection

```bash
curl 'http://127.0.0.1:8000/v1.0/containers/reports/protection'
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/reports/protection' -H 'Content-Type: application/json' \
  -d '{"PolicyId":"pol_mz1kb03e_Jx6Vd9MqC1s","Reprotect":true}'
```

```json
{
  "PolicyId": "pol_mz1kb03e_Jx6Vd9MqC1s",
  "PolicyName": "archive",
  "IsInherited": false,
  "Volatile": false,
  "ReprotectJobId": "job_mz1kb9qp_Ue4Hn7YwB2k",
  "ExtentCount": 1204,
  "ExtentBytes": 5368709120,
  "OutdatedExtentCount": 1204
}
```

`PUT` replaces what was set. Without a `PolicyId` the container follows the default policy (`IsInherited` true). `Volatile` (default
`false`) accepts policies whose copies could all be in RAM, where a restart loses them. `Reprotect` (default `false`) also rewrites the
objects that are there. `ReprotectJobId` is present while such a job runs. [`PUT /v1.0/containers`](#put-v10containers) takes
`ProtectionPolicyId` and `Volatile` when it creates a container.

### Storage jobs

```json
{
  "Id": "job_mz1k9x0b_R4tYw8NcJ2s",
  "Kind": "Repair",
  "Reason": "StorageNodeDown",
  "State": "Running",
  "Priority": 1,
  "StorageNodeId": "stn_mz1k4c2a_Qh7Tn2LxV9d",
  "NodeId": "nod_mz1k4b8x_8Dnwa5RlgVv",
  "TotalExtents": 48211,
  "CompletedExtents": 12050,
  "FailedExtents": 0,
  "TotalBytes": 50589597696,
  "CompletedBytes": 12644777984,
  "Progress": 24.9,
  "Attempts": 1,
  "CreatedUtc": "2026-12-19T15:14:05.000000Z",
  "StartedUtc": "2026-12-19T15:14:06.000000Z",
  "LastUpdateUtc": "2026-12-19T15:16:11.000000Z"
}
```

| Field | Values |
|---|---|
| `Kind` | `Repair`, `Drain`, `Reprotect`, `Rebalance`, `OrphanPurge` |
| `Reason` | `StorageNodeDown`, `DegradedWrite`, `CorruptShard`, `MissingShard`, `OperatorRequest` |
| `State` | `Queued`, `Running`, `Completed`, `Failed`, `Cancelled` |
| `StorageNodeId`, `VolumeId`, `ContainerName`, `PolicyId`, `RebalancePlanId`, `ExtentId` | What the job is about, when it applies |
| `NodeId` | The controller that works on it, or last did |
| `Progress` | 0 to 100 |
| `Error`, `ErrorCode`, `ErrorContext` | Why it failed or waits: as text, as a code (`PolicyUnsatisfiable`, `InsufficientStorage`, `SourceUnavailable`, `ExtentCorrupt`, `ExtentLost`, `InternalError`, or the error that a storage node gave), and the numbers that belong to `PolicyUnsatisfiable` |
| `NextAttemptUtc` | When it is tried again |

A list without `parentJobId` gives jobs that belong to no other one: one per lost storage node, drain, re-protection, purge, or
rebalance. Their single extents are jobs too, listed with `parentJobId`.

`retry` queues what a `Failed` or `Cancelled` job did not finish. `cancel` stops a `Reprotect` or `OrphanPurge` job. A drain is
stopped with `undrain`, a rebalance through its plan, and a repair cannot be cancelled; those are `409 Conflict`.

The [jobs routes](#jobs) list and read these jobs too, beside the other kinds, and pass their cancel and retry here.

### Unreadable objects

`GET /v1.0/admin/storage/unreadable` names the data behind `Extents.Unavailable` and `Extents.Lost` of the
[storage health](#storage-health). It reads the rows of all extents with a missing shard, so on a large cluster with a storage node
down it takes a while.

```json
{
  "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
  "Kind": "Object",
  "Container": "photos",
  "Key": "2026/12/a.jpg",
  "VersionId": "null",
  "IsCurrent": true,
  "SizeBytes": 48213,
  "IsLost": true,
  "ReadableShards": 1,
  "NeededShards": 4,
  "CreatedUtc": "2026-12-17T08:12:44.000000Z"
}
```

| Field | Meaning |
|---|---|
| `Kind` | `Object`, or what PepperX keeps for itself: `Part` of a multipart upload, `BackupExport`, `ContainerManifest`, `FunctionManifest`, `ExpiryRecord`. Those have `Name` in place of `Container`, `Key`, and `VersionId` |
| `Key`, `KeyBase64` | The key; `Key` is null and `KeyBase64` has its bytes when it is not valid UTF-8 |
| `IsCurrent` | False for an older version |
| `IsLost` | False: it can be read again when storage that holds it returns. True: it cannot, because too few shards are left on storage nodes and volumes that are not retired. Restore the object from a copy, or delete it |
| `ReadableShards`, `NeededShards` | Shards that can be read now, and how many reading takes |

A controller that has such an object in its read cache still serves it. Repair of an extent that is lost ends as `Failed` with `ErrorCode` `ExtentLost`, and is not started again.

### Orphan shards

An orphan is a shard file on a storage node that no database row names. PepperX does not delete one by itself: after the database is
restored from a backup, such files may be the only copies of newer objects. A file younger than
`Storage.Distributed.OrphanGraceSeconds` is not listed.

```json
{
  "StorageNodeId": "stn_mz1k4c2a_Qh7Tn2LxV9d",
  "VolumeId": "vol_mz1k4c7m_Wb3Kp8RtZ5f",
  "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
  "ShardIndex": 0,
  "Generation": 1,
  "SizeBytes": 1263,
  "LastWriteUtc": "2026-12-17T08:12:44.000000Z"
}
```

**After a database restore, run [`POST /v1.0/admin/rehydrate`](#post-v10adminrehydrate) with Mode `Repair` before you purge.** It
brings back the objects that these files belong to. A purge cannot be undone.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/orphans/purge' -H 'Content-Type: application/json' \
  -d '{"StorageNodeId":"stn_mz1k4c2a_Qh7Tn2LxV9d","OlderThanHours":48,"Confirm":true}'
```

| Request field | Meaning |
|---|---|
| `StorageNodeId` | Only this storage node; all of them when absent |
| `OlderThanHours` | Required. Only files last written longer ago. At least `OrphanGraceSeconds`, rounded up to hours (24 by default), and at most 87600 |
| `Confirm` | Must be `true`. Otherwise the answer is `409 DataLossConfirmationRequired`, with `Files` and `Bytes` in `Context`, and nothing is deleted |

One purge runs at a time; a second is `409 Conflict`.

### Rebalancing

A plan works out which shards to move so that the volumes are about equally full. Creating one moves nothing: the answer is a
plan in state `Planning`. Read it until it is `Ready`, look at `FillAfter...` and `TotalBytes`, and execute it. The body is optional;
`TolerancePercent` (1 to 50) defaults to `Storage.Distributed.RebalanceTolerancePercent`. While a plan with the same tolerance is being
worked out, the same plan is returned.

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans' -H 'Content-Type: application/json' -d '{"TolerancePercent":5}'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans/rbp_mz1kc5ta_Gm2Xs6FvE8h/execute'
curl 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans/rbp_mz1kc5ta_Gm2Xs6FvE8h/moves?state=Failed'
```

```json
{
  "Id": "rbp_mz1kc5ta_Gm2Xs6FvE8h",
  "State": "Ready",
  "TolerancePercent": 5,
  "FillBeforeMinPercent": 2,
  "FillBeforeMaxPercent": 61.4,
  "FillAfterMinPercent": 38.8,
  "FillAfterMaxPercent": 42.9,
  "TotalMoves": 18804,
  "CompletedMoves": 0,
  "FailedMoves": 0,
  "TotalBytes": 19717423104,
  "CompletedBytes": 0,
  "Progress": 0,
  "CreatedUtc": "2026-12-19T16:00:00.000000Z",
  "LastUpdateUtc": "2026-12-19T16:00:09.000000Z"
}
```

| Action | From | To |
|---|---|---|
| `execute` | `Ready` | `Running`; `JobId` names the job |
| `pause` | `Running` | `Paused`; moves in progress finish |
| `resume` | `Paused` | `Running` |
| `cancel` | `Planning`, `Ready`, `Running`, `Paused` | `Cancelled`; completed moves stay |
| `retry` | `Completed` or `Failed` with failed moves | `Running`, for those moves only |

Only one plan may be `Running` or `Paused` at a time. A move has `Id`, `PlanId`, `ExtentId`, `ShardIndex`, `SourceVolumeId`,
`DestinationVolumeId`, `SizeBytes`, `State` (`Pending`, `Running`, `Completed`, `Failed`, `Skipped`), and after a failure `Error`,
`ErrorCode`, and `ErrorContext`, as a job has.

---

## Jobs

Background work that outlives a request runs as a **job**: a row in the metadata database that any controller may claim, work on in
batches, and hand over. These routes list the jobs of every kind, show the summary and the registry of kinds, cancel and retry jobs,
manage the schedules that enqueue recurring jobs, and report the liveness of each controller's hosted loops that are not jobs.

| Kind | Unit | Cancellable | What it does |
|---|---|:---:|---|
| `Rename` | `keys` | no | Rewrites the stored keys under a renamed folder. Every folder rename with names under it shows as a `Rename` job ([STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs)) |
| `FileDelete` | `names` | yes | Deletes files and folders with everything in them ([FILESYSTEM_API.md](FILESYSTEM_API.md#deleting-folders-and-many-files)). What a cancelled one deleted stays deleted |
| `DeferredDelete` | `objects` | no | Frees an object whose last name went while a file client held it open, once no live handle holds it |
| `ExpirySweep` | `objects` | yes | One pass of the expiry sweep, enqueued by the `expiry-sweep` schedule. A cancelled pass is picked up by the next run |
| `Backup` | `objects` | yes | Takes a backup. [BACKUPS.md](BACKUPS.md) |
| `Restore` | `objects` | yes | Restores a backup's objects into containers |
| `BackupDelete` | `extents` | no | Frees the export and the extents of a deleted backup |
| `Clone` | `objects` | yes | Copies a snapshot into a new container. Not retried: delete the container and clone again. [SNAPSHOTS.md](SNAPSHOTS.md) |
| `SnapshotRollback` | `keys` | no | Makes a container match one of its snapshots. Not retried: ask for the rollback again. [SNAPSHOTS.md](SNAPSHOTS.md#rollback) |
| `SnapshotRestore` | `objects` | yes | Restores a snapshot's objects into a container. Not retried: ask for the restore again. [SNAPSHOTS.md](SNAPSHOTS.md#selective-restore) |
| `SnapshotDelete` | `extents` | no | Frees the manifest and the extents of a deleted snapshot |
| `ContainerDelete` | `objects` | yes | Deletes a container's objects, versions, and uploads, then the container |
| `TombstoneSweep` | `extents` | no | Destroys deleted extents: after `FLUSHDB` and `FLUSHALL`, and what a stopped controller left |
| `ShardDelete` | `shards` | no | Deletes the shards of destroyed extents from their storage nodes |
| `Compaction` | `files` | yes | Rewrites a file's many small pieces as few large ones. [STORAGE.md](STORAGE.md) |
| `StorageHealth` | `reads` | yes | Reads whether every extent is safe, once for the cluster |
| `ClusterCleanup` | `records` | yes | Clears what stopped controllers leave: read leases, their own records, file protocol state |
| `HistoryPrune` | `records` | yes | Deletes request history past `RequestHistory.RetentionDays` |
| `MultipartExpiry` | `uploads` | yes | Deletes multipart uploads nobody completed, and staged parts without an upload |
| `ExtentCleanup` | `extents` | yes | Destroys the content of writes that never committed, and retained content nothing refers to |
| `UnreferencedFiles` | `files` | yes | Counts extents without a database row. Deletes nothing |
| `BackupRetention` | `backups` | yes | Deletes expired backups |
| `SnapshotSchedule` | `snapshots` | yes | Takes the snapshot a snapshot schedule asks for and applies its keep rules |
| `SnapshotMaintenance` | `snapshots` | yes | Starts due snapshot schedules, deletes expired snapshots, and measures `ExclusiveBytes` |
| `SnapshotManifests` | `snapshots` | yes | Writes the manifest of each snapshot that has none in the current format, once |
| `VersionRetention` | `versions` | yes | Deletes the versions that containers' retention settings no longer keep. [VERSIONING.md](VERSIONING.md) |
| `ManifestPass` | `records` | yes | Writes queued manifest records to storage |
| `StructuredSnapshotPickup` | `values` | yes | Writes the storage copies of structured values that a stopped controller did not write |
| `AnalyticsRetention` | `records` | yes | Deletes analytics data past its retention |
| `Repair` | `extents` | no | Restores the shards an extent lost |
| `Drain`, `Reprotect`, `Rebalance`, `OrphanPurge` | `extents` | yes | The other [storage jobs](#storage-jobs) |

The storage kinds (`Repair` to `OrphanPurge`) are the data protection jobs. They are listed and read here beside the others, and keep
their own routes under `/v1.0/admin/storage/jobs` with their own fields. Their cancel and retry here are passed to the storage job
service, so the rules of [Storage jobs](#storage-jobs) apply.

Every route below is for system administrators (through Warden, global administrators only). They work in Durable and Memory mode. A
Memory-mode controller keeps its jobs and schedules in memory, gone when it stops, and renames folders synchronously, so it has no
`Rename` jobs.

| Route | Answers |
|---|---|
| `GET /v1.0/admin/jobs`, `POST .../enumerate` | A page of jobs of every kind, newest first |
| `GET /v1.0/admin/jobs/summary` | [Open jobs by kind](#job-summary), the lag, and this controller's rates |
| `GET /v1.0/admin/jobs/kinds` | The [registry of kinds](#job-kinds), an array |
| `GET /v1.0/admin/jobs/{id}` | One job |
| `POST /v1.0/admin/jobs/{id}/cancel` | `200`; the job |
| `POST /v1.0/admin/jobs/{id}/retry` | `202`; the job, `Queued` again |
| `GET /v1.0/admin/jobs/schedules` | Every [schedule](#job-schedules), an array, by name |
| `GET /v1.0/admin/jobs/schedules/{idOrName}` | One schedule, by its `jsc_` identifier or its name |
| `PUT /v1.0/admin/jobs/schedules/{idOrName}` | Change a schedule; the schedule |
| `POST /v1.0/admin/jobs/schedules/{idOrName}/run` | `202`; the job the schedule enqueued |
| `GET /v1.0/admin/jobs/liveness` | This controller's [hosted loops](#liveness), an array |

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/jobs?kind=Rename&state=Failed'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/jobs/enumerate' -H 'Content-Type: application/json' \
  -d '{"Container":"reports","State":"Running","MaxResults":100}'
curl 'http://127.0.0.1:8000/v1.0/admin/jobs/summary'
curl 'http://127.0.0.1:8000/v1.0/admin/jobs/job_mxw2b7q1_Hc0uT4mZp2s'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/jobs/job_mxw2b7q1_Hc0uT4mZp2s/retry'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/jobs/job_mz3c8d1e_Lp6Ws2Xa4Qb/cancel'
```

### The job record

A `Rename` job that is running:

```json
{
  "Id": "job_mxw2b7q1_Hc0uT4mZp2s",
  "Kind": "Rename",
  "State": "Running",
  "Priority": 0,
  "ParentJobId": null,
  "ScheduleId": null,
  "PurposeKey": null,
  "TenantId": null,
  "ContainerId": "ctr_mxw29d0a_Q1kLr8vN3fe",
  "ContainerName": "reports",
  "ObjectId": 4211,
  "NodeId": null,
  "Payload": {
    "OldPrefixBase64": "MjAyNi9kcmFmdHMv",
    "NewPrefixBase64": "MjAyNi9maW5hbC8=",
    "Moves": 1,
    "Rewritten": 41250,
    "Batches": 41
  },
  "Cursor": "cTMvc3VtbWFyeS5wZGY=",
  "Unit": "keys",
  "UnitsDone": 41000,
  "UnitsTotal": 0,
  "BytesDone": 0,
  "BytesTotal": 0,
  "Progress": 0,
  "OwnerNodeId": "nod_mz1k4b8x_8Dnwa5RlgVv",
  "LeaseExpiresUtc": "2026-12-25T10:02:41.000000Z",
  "LeaseEpoch": 1,
  "Attempts": 0,
  "NextAttemptUtc": "2026-12-25T10:02:04.000000Z",
  "Error": null,
  "ErrorCode": null,
  "CancelRequested": false,
  "Cancellable": false,
  "CreatedUtc": "2026-12-25T10:02:04.000000Z",
  "StartedUtc": "2026-12-25T10:02:04.000000Z",
  "LastUpdateUtc": "2026-12-25T10:02:11.000000Z",
  "CompletedUtc": null
}
```

| Field | Meaning |
|---|---|
| `Id` | Identifier, prefix `job_` |
| `Kind` | One of the kinds above |
| `State` | `Queued`, `Running`, `Completed`, `Failed`, or `Cancelled` |
| `Priority` | Higher runs first among the due jobs of a kind |
| `ParentJobId` | The job this one belongs to (a storage job's single extents), or null |
| `ScheduleId` | The `jsc_` identifier of the schedule whose run this is, or null |
| `PurposeKey` | What the job is for, unique among the open jobs of its kind: a second request for the same purpose gets the open job back. Null when the kind does not deduplicate |
| `TenantId` | Always null today |
| `ContainerId`, `ContainerName` | The container the job is about, if any; `ContainerName` while the container exists |
| `ObjectId` | The object the job is about, if any: for `Rename` the moved folder, for `DeferredDelete` the unlinked object |
| `NodeId` | The node the job is about, if any: for a storage job, the storage node |
| `Payload` | The kind's own parameters and results (below) |
| `Cursor` | Where the job resumes, base64, opaque. Saved after each batch, so a controller that takes the job over goes on from the last committed batch |
| `Unit` | What the units count, as in the table of kinds |
| `UnitsDone`, `UnitsTotal` | Units done, and in all (0 when the kind does not know in advance) |
| `BytesDone`, `BytesTotal` | Bytes done, and in all (0 when the kind does not count bytes or does not know in advance) |
| `Progress` | Fraction done, 0 to 1, from the units (or bytes) done and in all; 0 when the total is not known, 1 once `Completed` |
| `OwnerNodeId`, `LeaseExpiresUtc` | The controller that holds the job, and when its lease lapses unless renewed (`Jobs.LeaseSeconds`, default 30); another controller takes the job over after that |
| `LeaseEpoch` | Incremented on every claim. A controller's writes carry the epoch it claimed, so one whose lease was taken over cannot write over its successor's progress |
| `Attempts` | Failed attempts since the job was created or last retried. At `Jobs.MaxAttempts` (default 10) the job is `Failed` |
| `NextAttemptUtc` | When the job may run next: after a failed attempt, the backoff (from `Jobs.BackoffBaseSeconds`, doubling, up to `Jobs.BackoffMaxSeconds`) |
| `Error`, `ErrorCode` | The last failure, as text and as a code |
| `CancelRequested` | A cancel was asked for while the job ran; its controller stops it after the batch in hand |
| `Cancellable` | Whether a cancel would be accepted now: the kind can be cancelled and the job is not `Completed` or `Cancelled` |
| `CreatedUtc`, `StartedUtc`, `LastUpdateUtc`, `CompletedUtc` | When it was created, first claimed, last changed, and finished |

| Kind | `Payload` |
|---|---|
| `Rename` | `OldPrefixBase64`, `NewPrefixBase64` (the folder's path before and after its latest move, base64, each ending in `/`), `Moves` (how many times the folder moved while the job was open; each move restarts the job with the newest prefixes), `Rewritten` (stored keys rewritten: current rows, versions, and delete markers, so it can exceed `UnitsDone`), `Batches` |
| `FileDelete` | `Entries` (what was asked for), `Failed` and `Failures` (names that were left) |
| `DeferredDelete` | `KeyBase64` (the object's last name), `SizeBytes` |
| `ExpirySweep` | `Expired` (objects the pass reclaimed) |
| `Backup`, `BackupDelete` | `BackupId`, `Name`; for `Backup` also `IncludeVersions` |
| `Restore` | `BackupId`, `Request`, `Targets`, `Result` (the counts so far) |
| `Clone` | `SourceContainer`, `SnapshotId`, `Snapshot`, `DropSnapshot`, `Failed` |
| `SnapshotRollback`, `SnapshotRestore` | `Container`, `SnapshotId`, `Snapshot`, `Result` (the counts and warnings so far), `NotLinked` (base64 names of hard-linked files that were passed over); for a restore also `Overwrite`, `TargetCreated`, and `KeysBase64` or `PrefixBase64` |
| `SnapshotDelete` | `SnapshotId`, `Name`, `Expired` |
| `ContainerDelete` | `Container`, `Force` |
| `SnapshotSchedule` | `Schedule`, `Name` (of the snapshot), and `Error` when the run was refused |
| `StorageHealth` | `Health` (the storage health), `Seconds` |
| `UnreferencedFiles` | `Files`, `Bytes` |
| Storage kinds | `Reason`, `FailedExtents`, and when they apply `VolumeId`, `PolicyId`, `RebalancePlanId`, `ExtentId` ([Storage jobs](#storage-jobs) has the values) |

The list takes the [usual parameters](#listing-and-paging) and the filters `kind`, `state`, `container` (name), `tenantId`,
`parentJobId`, and `scheduleId`. It has no name to sort by, so the `Key` orderings, `prefix`, and `suffix` are `400`, as is a member
the query does not have. A `container` that does not exist answers an empty page. `POST .../enumerate` takes the same names in
PascalCase: `Kind`, `State`, `Container`, `TenantId`, `ParentJobId`, `ScheduleId`, `MaxResults`, `Skip`, `ContinuationToken`,
`Ordering`, `CreatedAfterUtc`, `CreatedBeforeUtc`.

Open jobs (`Queued`, `Running`, `Failed`) stay listed until they finish. A `Completed` or `Cancelled` job stays listed for
`Jobs.RetentionHours` (default 168) and is then removed; reading it afterwards is `404 NotFound`. A schedule's run that found nothing
to do is removed after an hour.

`cancel` answers the job. A queued or failed job is `Cancelled` at once; a running one gets `CancelRequested` and its controller stops
it after the batch in hand. A kind that cannot be cancelled (`Rename` or `BackupDelete`, for example: each would leave its work half
done) and a job that is already `Completed` or `Cancelled` are `409 Conflict`. `retry` queues a `Failed` job again from its last
committed batch, with `Attempts` back at 0, and answers `202` with the job. A job that is not `Failed` is `409 Conflict` ("only a
Failed job is retried. A Queued or Running job goes on by itself."). A storage job follows the storage rules instead: `retry` also
takes a `Cancelled` one, and a drain, rebalance, or repair is `409 Conflict` to `cancel`.

### Job summary

`GET /v1.0/admin/jobs/summary` counts the cluster's open jobs by kind. It lists every kind this controller has a handler for, with
zeros when it has no open jobs, and any other kind that has open jobs:

```json
{
  "Pending": 3,
  "Failed": 1,
  "LagSeconds": 7.4,
  "Kinds": [
    { "Kind": "DeferredDelete", "Queued": 1, "Running": 0, "Failed": 0, "LagSeconds": 2.1, "UnitsPerSecond": 0 },
    { "Kind": "ExpirySweep", "Queued": 0, "Running": 0, "Failed": 0, "LagSeconds": 0, "UnitsPerSecond": 0 },
    { "Kind": "Rename", "Queued": 0, "Running": 1, "Failed": 1, "LagSeconds": 7.4, "UnitsPerSecond": 5860.2 }
  ],
  "TimestampUtc": "2026-12-25T10:02:11.000000Z"
}
```

| Field | Meaning |
|---|---|
| `Pending` | Open jobs of every kind: `Queued`, `Running`, and `Failed` |
| `Failed` | Jobs that gave up and wait for a retry |
| `LagSeconds` | Age of the oldest open job of any kind, in seconds; 0 when there is none |
| `Kinds` | Per kind, in kind order: `Queued`, `Running`, `Failed`, `LagSeconds` (age of its oldest open job), and `UnitsPerSecond` (a moving average of the units this controller's workers did; other controllers report their own) |
| `TimestampUtc` | When it was read |

For `Rename` jobs, `LagSeconds` is how far stored keys lag behind names. Names are correct on every protocol while a job runs, so an
open job is not a fault; a lag that grows while no batch completes is ([STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs)).

### Job kinds

`GET /v1.0/admin/jobs/kinds` is the registry: one entry for each kind, the storage kinds included.

```json
[
  {
    "Kind": "Rename",
    "Description": "Rewrites the stored keys under a renamed folder, so that readers of stored keys need no catch-up (F25).",
    "Unit": "keys",
    "Cancellable": false,
    "Retryable": true,
    "Concurrency": 2,
    "Storage": false
  },
  {
    "Kind": "Drain",
    "Description": "Moves every shard off a storage node or volume that is being retired.",
    "Unit": "extents",
    "Cancellable": true,
    "Retryable": true,
    "Concurrency": 0,
    "Storage": true
  }
]
```

| Field | Meaning |
|---|---|
| `Kind`, `Description`, `Unit` | The kind, what its jobs do, and what its units count |
| `Cancellable` | Whether its jobs may be cancelled |
| `Retryable` | Whether a failed job of the kind may be retried |
| `Concurrency` | How many jobs of the kind this controller runs at once, from the kind's own setting (for `Rename`, `Files.RenameWorkers`). 0: none here. The storage kinds report 0 and run on their own workers |
| `Storage` | A data protection kind, which also has its routes under `/v1.0/admin/storage/jobs` |

### Job schedules

A schedule enqueues an ordinary job of its kind every interval, or at each time its cron expression names, once for the whole cluster
(whichever controller looks first; each looks every `Jobs.SchedulerIntervalMs`). A schedule that is due while its last run is still open
does not enqueue a second one and counts the miss in `Skipped`. If that run is `Failed`, it is queued again. Schedules come from
the kinds and their settings: [JOBS.md](JOBS.md#schedules) lists them. For example, `expiry-sweep` runs a pass of the expiry sweep every
`Expiry.SweepIntervalSeconds` while `Expiry.SweeperEnabled` is on.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules'
curl 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep/run'
```

```json
{
  "Id": "jsc_mz0a1b2c_Ek5Rt7Yu9Io",
  "Name": "expiry-sweep",
  "Kind": "ExpirySweep",
  "Description": "Runs a pass of the expiry sweep every Expiry.SweepIntervalSeconds, once for the cluster.",
  "Enabled": true,
  "IntervalSeconds": 10,
  "Cron": null,
  "Overridden": false,
  "Payload": null,
  "NextRunUtc": "2026-12-25T10:02:10.000000Z",
  "LastRunUtc": "2026-12-25T10:02:00.000000Z",
  "LastJobId": "job_mz3c8d1e_Lp6Ws2Xa4Qb",
  "LastResult": "Completed",
  "LastError": null,
  "LastCompletedUtc": "2026-12-25T10:02:01.000000Z",
  "Runs": 8640,
  "Failures": 0,
  "Skipped": 0,
  "CreatedUtc": "2026-12-24T10:00:00.000000Z",
  "LastUpdateUtc": "2026-12-25T10:02:01.000000Z"
}
```

| Field | Meaning |
|---|---|
| `Id`, `Name` | Identifier (prefix `jsc_`) and unique name. Either one names the schedule in the routes |
| `Kind`, `Description` | The kind of job each run is, and what the schedule does |
| `Enabled` | Whether it fires |
| `IntervalSeconds`, `Cron` | Seconds between runs (measured from when the last run was enqueued), or a five-field cron expression in UTC. A schedule has one or the other; the other is null |
| `Overridden` | An operator changed the interval, cron expression, or enabled flag from the defaults its settings give. A changed schedule keeps the operator's values across restarts |
| `Payload` | The payload each run gets |
| `NextRunUtc`, `LastRunUtc` | When it fires next, and when it last fired |
| `LastJobId` | The job its last firing enqueued |
| `LastResult`, `LastError`, `LastCompletedUtc` | How its last finished run ended (`Completed`, `Failed`, or `Cancelled`; null when none has finished), the error of its last run that failed, and when its last run finished |
| `Runs`, `Failures`, `Skipped` | Times it fired, runs that failed, and times it was due while its last run was still open |
| `CreatedUtc`, `LastUpdateUtc` | Created, last changed |

`PUT /v1.0/admin/jobs/schedules/{idOrName}` changes a schedule. Every field is optional, but give at least one:

| Field | Meaning |
|---|---|
| `Enabled` | Whether it fires |
| `IntervalSeconds` | Seconds between runs, 1 to 2592000 (30 days). Replaces a cron expression |
| `Cron` | A five-field cron expression in UTC: minute (0 to 59), hour (0 to 23), day of month (1 to 31), month (1 to 12), day of week (0 to 7, 0 and 7 both Sunday). Each field is `*`, a number, a range `a-b`, any of those with a step `/n`, or a comma-separated list of them. When both day fields are restricted, a day matching either matches. Replaces an interval |
| `Reset` | `true` returns the schedule to the defaults its settings give (`Overridden` becomes false). Alone: with any other field it is `400` |

`IntervalSeconds` and `Cron` together are `400`, as are an interval out of range, a cron expression that does not parse (the message
says why), and a body with none of the fields. The next run is computed again from now, and the answer is the schedule afterwards.

```bash
# Sweep every five minutes
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep' -H 'Content-Type: application/json' \
  -d '{"IntervalSeconds":300}'

# Sweep at 02:30 UTC every day
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep' -H 'Content-Type: application/json' \
  -d '{"Cron":"30 2 * * *"}'

# Stop it
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep' -H 'Content-Type: application/json' \
  -d '{"Enabled":false}'

# Back to the settings
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/jobs/schedules/expiry-sweep' -H 'Content-Type: application/json' \
  -d '{"Reset":true}'
```

`POST .../run` fires the schedule now and answers `202` with the job it enqueued, whose `ScheduleId` names the schedule. Its next run
stays as it was. When a run is still open, that run is returned instead of a new one.

### Liveness

`GET /v1.0/admin/jobs/liveness` lists this controller's hosted loops that are not jobs (the job scheduler and monitor, the file
protocols' handle lease renewal, and [others](JOBS.md#liveness-loops)), each as it last reported itself. Each controller answers for its own loops only.

```json
[
  {
    "Name": "files.handle-lease",
    "Description": "Renews this controller's file handle lease and removes handles whose lease lapsed (F26).",
    "State": "Healthy",
    "ExpectedIntervalMs": 30000,
    "RegisteredUtc": "2026-12-25T08:00:00.000000Z",
    "LastTickUtc": "2026-12-25T10:02:08.000000Z",
    "SecondsSinceTick": 3.1,
    "Ticks": 870,
    "Failures": 0,
    "LastError": null
  },
  {
    "Name": "jobs.scheduler",
    "Description": "Fires due job schedules (once for the cluster).",
    "State": "Healthy",
    "ExpectedIntervalMs": 1000,
    "RegisteredUtc": "2026-12-25T08:00:00.000000Z",
    "LastTickUtc": "2026-12-25T10:02:11.000000Z",
    "SecondsSinceTick": 0.2,
    "Ticks": 7571,
    "Failures": 0,
    "LastError": null
  }
]
```

| Field | Meaning |
|---|---|
| `Name`, `Description` | The loop, unique on the controller (`jobs.scheduler`, `jobs.monitor`, `files.handle-lease`, ...), and what it does |
| `State` | `Healthy` (ticked within its expected interval, and its last tick did not fail), `Degraded` (its last tick failed, or it has not ticked for more than two expected intervals), `Stalled` (no tick for three expected intervals or more), or `Stopped` (its service was disposed) |
| `ExpectedIntervalMs` | Milliseconds between ticks the loop expects. 0 for a loop that waits for events: it is `Healthy` however long nothing comes |
| `RegisteredUtc`, `LastTickUtc` | When it registered, and when it last ticked (null if never) |
| `SecondsSinceTick` | Seconds since its last tick, or since it registered when it never ticked. Also the gauge `pepperx.liveness.seconds_since_tick` |
| `Ticks`, `Failures`, `LastError` | Ticks since it registered, ticks that failed, and the last failure's message (cleared by a tick that succeeds) |

An unknown job ID or schedule is `404 NotFound`. A malformed filter, a bad cron expression, or an interval out of range is
`400 BadRequest`.

---

## Memory (Memory mode)

These routes report and tune a Memory-mode controller. On a Durable controller the two `GET` routes answer `200`
with `"Applicable": false` (Durable mode has no memory limit), and `PUT` answers
`409 NotSupportedInMode`. See [`MEMORY_MODE.md`](MEMORY_MODE.md).

### `GET /v1.0/admin/memory`

```json
{
  "Applicable": true,
  "Mode": "Memory",
  "MaxMemoryBytes": 12884901888,
  "UsedBytes": 734003200,
  "EntryBytes": 733970432,
  "StagedBytes": 32768,
  "UsedMemoryRssBytes": 1048576000,
  "BytesByType": { "String": 520093696, "Hash": 213876736 },
  "EvictionPolicy": "allkeys-lru",
  "EvictionSampleSize": 5,
  "MaxObjectBytes": 536870912,
  "ActiveExpiryIntervalMs": 100,
  "ActiveExpirySampleSize": 20,
  "LockStripes": 4096,
  "KeysByType": { "String": 120000, "Hash": 4000 },
  "Containers": [
    { "Name": "resp0", "RespDatabaseIndex": 0, "Keys": 124000, "AccountedBytes": 733970432,
      "KeysByType": { "String": 120000, "Hash": 4000 } }
  ],
  "RequestHistoryEntries": 812,
  "RequestHistoryCapacity": 10000,
  "EvictionPasses": 0,
  "ActiveExpiryPasses": 18230,
  "Keys": 124000,
  "ExpiringKeys": 3000,
  "EvictedKeys": 0,
  "EvictedBytes": 0,
  "ExpiredKeys": 1500,
  "ExpiredFields": 0,
  "OomRejections": 0,
  "KeyspaceHits": 98000,
  "KeyspaceMisses": 2100
}
```

`UsedBytes` is the accounted size that the limit is enforced against (Redis `used_memory`);
`UsedMemoryRssBytes` is the process's real working set (`used_memory_rss`). Request history is held in
a ring buffer and never counted against the limit.

### `PUT /v1.0/admin/memory`

Change the memory limit, eviction policy, sampling, or active expiry at once, as `CONFIG SET` does, and
save the change to the settings file. Every field is optional.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/admin/memory \
  -H 'Content-Type: application/json' \
  -d '{"MaxMemoryBytes":8589934592,"EvictionPolicy":"allkeys-lfu"}'
```

| Field | Range |
|---|---|
| `MaxMemoryBytes` | `0` (75% of available memory), or 16 MiB to 1 TiB |
| `EvictionPolicy` | One of the eight Redis policy names; see [`MEMORY_MODE.md`](MEMORY_MODE.md#eviction-policies) |
| `EvictionSampleSize` | 1 to 64 |
| `ActiveExpiryIntervalMs` | 10 to 10,000 |
| `ActiveExpirySampleSize` | 1 to 1,000 |

Returns the updated memory report. Lowering the limit below current usage evicts in the background
or, under `noeviction`, refuses growth until usage falls. An out-of-range value is a `400` naming the
field.

### `GET /v1.0/admin/memory/top-keys`

The largest keys by accounted bytes (what `MEMORY USAGE` reports), largest first. Scans every key
once.

| Parameter | Type | Notes |
|---|---|---|
| `count` | int | Keys to return, 1 to 1000 (default 20) |
| `container` | string | Only keys of this container |
| `valueType` | string | Only keys of this type (`String`, `Hash`, `Json`, ...) |

```json
{
  "Applicable": true,
  "Mode": "Memory",
  "KeysScanned": 124000,
  "Keys": [
    { "Container": "resp0", "Key": "leaderboard", "ValueType": "SortedSet", "AccountedBytes": 18874368,
      "MemberCount": 120000, "ExpiresUtc": null, "IdleSeconds": 4 }
  ]
}
```

---

## Request history

Every REST request the controller serves is captured, subject to `RequestHistory` settings. This is what
backs the dashboard's Request History view. The command, transaction, index, backup, and memory routes
are captured like any other. In Memory mode history is kept in a ring buffer of
`RequestHistory.MemoryMaxEntries` entries (default 10,000) that is lost on restart.

### `GET /v1.0/api/request-history`

Paged list. Bodies are omitted from list results: they can be large, and a page of fifty of them
would be unusable.

| Parameter | Type | Notes |
|---|---|---|
| `method` | string | Exact match, for example `PUT` |
| `statusCode` | int | Exact match |
| `outcome` | string | `failure` (status 400 or above) or `success` (below 400), the split `TotalSuccess` / `TotalFailure` use in the summary |
| `pathContains` | string | Substring match on the path |
| `fromUtc` / `toUtc` | timestamp | Half-open range |
| `pageNumber` | int | 1-based |
| `pageSize` | int | Default 25 |

```json
{
  "PageNumber": 1,
  "PageSize": 25,
  "TotalCount": 1942,
  "Entries": [
    { "Id": "req_mxhv4tk7_orMf45xlHb8", "Method": "GET", "Path": "/v1.0/containers/users",
      "Url": "/v1.0/containers/users", "StatusCode": 200, "Success": true, "DurationMs": 0.73,
      "SourceIp": "203.0.113.7", "RequestBodyBytes": 0, "ResponseBodyBytes": 352,
      "CreatedUtc": "2026-12-10T18:00:45.223082Z", "CompletedUtc": "2026-12-10T18:00:45.223812Z" }
  ]
}
```

`SourceIp` is the request's peer address. Behind a reverse proxy or load balancer that is the proxy's
address unless the proxy is listed in `Rest.TrustedProxies` (environment `PEPPERX_REST_TRUSTED_PROXIES`,
a comma-separated list of addresses or CIDR ranges; empty by default). From a listed peer, the controller
takes the client address from `X-Forwarded-For` instead, reading it right to left and skipping entries
that are themselves trusted proxies; from any other peer the header is ignored, so a client cannot claim
another address. The same address is the `Client` of an analytics slow request (the analytics `client`
grouping is by user agent, not address). See [`HIGH_AVAILABILITY.md`](HIGH_AVAILABILITY.md#forwarded-client-addresses-on-http).

### `GET /v1.0/api/request-history/{id}`

One record in full, including request and response headers and bodies.

Bodies are truncated at `RequestHistory.MaxRequestBodyBytes` / `MaxResponseBodyBytes` (64 KiB each by
default), with `RequestBodyTruncated` / `ResponseBodyTruncated` flagging it. Paths matching
`RequestHistory.ExcludeBodyPaths` have their bodies dropped entirely. Object payload routes are
excluded by default, since capturing them would double every write. Bodies of `/v1.0/admin/settings/raw` and
`/v1.0/admin/smb/accounts` are never stored, because they hold credentials.

A script in a `/command` or `/transaction` body is not stored. Its entry keeps the command, the number of arguments, the
SHA-1 and size of the source (or the SHA-1 or function name that was sent), and no keys or arguments:
`{"Command":"EVAL","ArgumentCount":4,"ScriptSha1":"a42059b3...","ScriptBytes":26}`. The response body is stored like any other.

### `GET /v1.0/api/request-history/summary`

Time-bucketed counts, for charting.

| Parameter | Required | Notes |
|---|---|---|
| `fromUtc`, `toUtc` | yes | Window bounds |
| `bucketMinutes` | yes | Bucket width |
| `method`, `statusCode`, `outcome`, `pathContains` | no | Same filters as the list |

```json
{
  "TotalCount": 1942,
  "TotalSuccess": 1851,
  "TotalFailure": 91,
  "AverageDurationMs": 3.1,
  "Buckets": [
    {
      "BucketStartUtc": "2026-12-06T08:00:00Z",
      "BucketEndUtc": "2026-12-06T08:15:00Z",
      "SuccessCount": 240,
      "FailureCount": 12,
      "AverageDurationMs": 2.9
    }
  ]
}
```

Empty buckets are returned as zeros rather than omitted, so a client can plot the series without
filling gaps itself.

### `DELETE /v1.0/api/request-history/{id}`

Delete one record.

### `DELETE /v1.0/api/request-history`

Bulk delete everything matching a filter, using the same parameters as the list. Returns the number
deleted. With no filter, this deletes all retained history.

---

## Analytics

Request counts, errors, throughput, latency (time to first byte and total), payload sizes, gauges
(connections, multipart uploads, capacity), and hot spots, for every protocol, from rollups the controller
keeps itself. The full reference, including what time to first byte means on each protocol, tiers and
retention, percentile accuracy, privacy, and cluster aggregation, is [`ANALYTICS.md`](ANALYTICS.md).
This section lists the routes.

| Route | Returns |
|---|---|
| `GET /v1.0/admin/analytics/series` | Requests, errors, latency, or throughput per bucket (`metric`) |
| `GET /v1.0/admin/analytics/breakdown` | Totals per group (`groupBy`, `orderBy`, `limit`) |
| `GET /v1.0/admin/analytics/histogram` | The distribution of `ttfb`, `total`, `requestBytes`, or `responseBytes` (`measure`) |
| `GET /v1.0/admin/analytics/gauges` | Sampled gauges over time (`metric` is a comma-separated list of gauge names) |
| `GET /v1.0/admin/analytics/live` | Connections, RESP clients, WebSocket subscriptions, multipart uploads, and capacity, read now (`maxUploads`) |
| `GET /v1.0/admin/analytics/slow-requests` | Requests over `Analytics.SlowRequestThresholdMs`, newest first (`limit`) |
| `GET /v1.0/admin/analytics/top-keys` | The most requested keys (`container`, `limit`); `Applicable: false` with `CaptureKeys` off |
| `GET /v1.0/admin/analytics/catalog` | Whether recording is on, what was seen, tiers, stored bytes, and the settings |
| `DELETE /v1.0/admin/analytics?confirm=true` | Clears analytics; returns `{ "DeletedRows": n }`. Without `confirm=true`: `400` |

Common parameters: `range` (`hour`, `day`, `week`, `month`; default `day`) or `fromUtc` and `toUtc`
(not both), `bucketMinutes` (1, 15, 60, 360), `protocol` (`Rest`, `S3`, `Resp`, `Websocket`,
`McpHttp`, `McpTcp`, `Nfs`, `Smb`, comma-separated), `operation`, `container`, `containers` (up to 1000 names,
comma-separated: only those containers), `node`, `statusClass`,
`excludeStatus` (status codes to leave out, for example `404`), `groupBy`, `top` (default 8, the rest
as `(other)`), `latency` (`ttfb` or `total`), and `excludeBlocking` (default `true`). A window that
would return more than 1,000 points is refused with `400`. The gauges route takes only the `container`,
`containers`, and `node` filters; `live` takes only `maxUploads` (1 to 100, default 20) and
`containers` (which narrows the upload list); `catalog` takes `range`, `node`, and `containers` (to
list only those containers).

Container filters, in short (the full rules, and what each view does with the list, are in
[`ANALYTICS.md`](ANALYTICS.md#restricting-to-a-set-of-containers)):

- More than 1000 `containers` is a `400`. A name that matches no container is skipped.
- A `containers` list that matches no existing container answers `200` with an empty view, whatever
  the grouping, measure, or other filters. This is what a gateway scoping a tenant with no containers
  sends.
- Otherwise the per-container rollups keep counts per protocol only, so `containers` with the
  `operation` filter (except on `slow-requests`), `excludeStatus`, a `groupBy` of `operation`,
  `commandFamily`, `statusClass`, `statusCode`, `client`, `errorKind`, or `scriptCommand`, or a histogram `measure`
  other than `total` is a `400`. `breakdown` with `containers` therefore needs `groupBy` of
  `protocol`, `container`, or `node`.
- The single `container` filter refuses the same `operation` filter, groupings, and histogram measures
  with a `400`; `groupBy` of `statusCode`, `client`, `errorKind`, or `scriptCommand` with it is a `400` rather than an
  answer counted across the whole controller. A `container` that does not exist is a `400` ("The container
  'name' does not exist.").
- Status codes, error kinds, clients, RESP command families, and request and response sizes are
  therefore controller-wide only: ask for them without a container filter.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/series?metric=latency&range=day&latency=ttfb&groupBy=protocol'
```

Each windowed response carries `Mode`, `FromUtc`, `ToUtc`, `BucketSeconds` (and the same width as
`BucketMinutes`), `Resolution` (`Minute`, `QuarterHour`, `Hour`, `SixHour`), `Partial`, and `Nodes`
(`Id`, `Name`, `Live`, `LastFlushUtc`); `live` carries `Mode`, `Nodes`, and `AsOfUtc`. Keys in top
keys, slow requests, and the live upload list follow the binary key rule: `Key`, or `Key: null` with
`KeyBase64`.

### Analytics settings

`GET /v1.0/admin/settings` returns an `Analytics` block (`Enabled`, `FlushIntervalSeconds`,
`SampleIntervalSeconds`, `MinuteRetentionHours`, `QuarterHourRetentionDays`, `HourRetentionDays`,
`SixHourRetentionDays`, `MemoryMaxBytes`, `MaxSeries`, `MaxContainers`, `RecorderStripes`,
`ExcludePaths`, `SlowRequestThresholdMs`, `SlowRequestMaxPerMinute`, `SlowRequestRetentionDays`,
`CaptureKeys`, `KeySampleRate`, `TopKeysPerContainer`, `CaptureClients`). `PUT /v1.0/admin/settings`
takes the same values as flat fields prefixed with `Analytics` (`AnalyticsEnabled`,
`AnalyticsCaptureKeys`, ...), and reports them as `Analytics.CaptureKeys` and so on in `AppliedLive`
and `RestartRequired`. Only `RecorderStripes` needs a restart. Defaults and ranges are in
[`ANALYTICS.md`](ANALYTICS.md#settings).

On a Memory controller, `GET /v1.0/admin/memory` also reports `AnalyticsBytes` and `AnalyticsMaxBytes`.
Analytics memory is bounded by `Analytics.MemoryMaxBytes` and is not counted against
`MaxMemoryBytes`.

---

## Errors

Failures return a typed JSON body:

```json
{
  "Error": "NotFound",
  "Message": "The specified container does not exist.",
  "StatusCode": 404
}
```

Some errors also have `Context`, an object with the values behind the message.

| `Error` | HTTP | Meaning |
|---|---|---|
| `BadRequest` | 400 | Malformed request or failed validation, including a [job](#jobs) filter, cron expression, or schedule interval that is not valid, key sources that name different keys, invalid base64, and the empty key on an object route ("Keys must be file paths, so the empty key is refused on every protocol.") |
| `InvalidValueEnvelope` | 400 | A structured-value envelope is malformed: bad JSON, an unknown `Type`, duplicate hash fields or set members, decreasing stream ids, bad base64, a non-numeric score. The message names the problem and the JSON path |
| `CommandError` | 400 | A command on the command interface returned a Redis error; the message is the Redis text verbatim (`WRONGTYPE ...`, `ERR syntax error`, `EXECABORT ...`) |
| `CommandNotAllowed` | 400 | The command does not run on the command interface (blocking, pub/sub, connection, server, or transaction control, or scripting that the controller does not allow) |
| `InvalidVersioningTransition` | 400 | A container that has been versioned was asked to return to `Unversioned` |
| `InvalidKey` | 400 | The key cannot be a file path: an empty part between two slashes, a leading `/`, a `.` or `..` part, a NUL byte, a part over 255 bytes, a folder that is a file (or the reverse), or content under a key ending in `/`. Every protocol refuses such a key at write. `Context` has `Key`, `Reason`, and `Part`; see [File-path errors](#file-path-errors) |
| `NotFound` | 404 | No such container, object, index, backup, or record (including a [job](#jobs) or job schedule that does not exist, or a finished job removed after `Jobs.RetentionHours`), or no such route |
| `SnapshotNotFound` | 404 | No such [snapshot](#snapshots-and-clones) of the container, or no snapshot with that identifier |
| `NoSuchVersion` | 404 | The key has no version with the `versionId` given |
| `MethodNotAllowed` | 405 | `versionId` names a delete marker, which has no content to read or restore (`x-pepperx-delete-marker: true`) |
| `Conflict` | 409 | Already exists, or a concurrent modification conflict (including a [conditional write](#conditional-writes) whose key changed before it committed), or a job that is not in a state the action applies to (a storage job retry or cancel, a cancel of a [job](#jobs) whose kind cannot be cancelled or that is already `Completed` or `Cancelled`, a retry of a job that is not `Failed`) |
| `NotEmpty` | 409 | Container still holds objects and `force` was not set |
| `AlreadyExists` | 409 | The name already exists in its folder. Choose another name, or rename with `Replace` |
| `NotADirectory` | 409 | A path goes through a file as if it were a folder |
| `IsADirectory` | 409 | The path is a folder where a file was expected |
| `NotAFile` | 409 | The path is a structured value or a link where a file was expected |
| `RenameCycle` | 409 | A folder cannot move into itself or one of its descendants |
| `NameCaseConflict` | 409 | A case-insensitive container already holds a name that differs only in case |
| `NotSupportedInMode` | 409 | Not available in this server mode: rehydrate, backups, and every [storage](#storage) change in Memory mode, `PUT /v1.0/admin/memory` in Durable mode |
| `DataLossConfirmationRequired` | 409 | Restarting a Memory-mode controller, or retiring a storage node or volume whose shards are not rebuilt, without `?confirmDataLoss=true`; or purging [orphan shards](#orphan-shards) without `Confirm`. For storage, `Context` has the numbers |
| `SnapshotNotReady`, `SnapshotLimitReached`, `SnapshotsDisabled`, `CloneInProgress`, `CloneFailed`, `ClusterUpgradeRequired` | 409 | See [Snapshot errors](#snapshot-errors) |
| `CaptureTimeout` | 503 | See [Snapshot errors](#snapshot-errors); sent with `Retry-After` |
| `PolicyUnsatisfiable` | 409 | A [protection policy](#protection-policies) needs more failure domains than there are. `Context` has `PolicyName`, `FailureDomainLevel`, `RequiredDomains`, and `AvailableDomains` |
| `Deleting` | 410 | The extent is being deleted and is no longer readable |
| `PreconditionFailed` | 412 | A read's `If-Match` or `If-Unmodified-Since` did not hold ([Conditional reads](#conditional-reads)), or a write's `If-None-Match: *` or `If-Match` did not hold for the key's current object, and nothing was written ([Conditional writes](#conditional-writes)) |
| `TooLarge` | 413 | Payload, envelope, or user metadata exceeded a configured limit (`Storage.MaxObjectBytes`, `Storage.Memory.MaxObjectBytes`, `Storage.MaxStructuredWriteBytes`, `Storage.MaxUserMetadataBytes`) |
| `InternalError` | 500 | Unexpected server-side failure |
| `NotImplemented` | 501 | Not available on this protocol surface, the controller has no data-type engine, or a write sent `If-None-Match` with an ETag rather than `*` |
| `StorageUnavailable` | 503 | Too few storage nodes could be reached to read the data, or to write it safely. Nothing was committed. For a read, the message names the object: `Cannot read object 'a.jpg' in container 'photos': ...`. The response has `Retry-After: 5` |
| `InsufficientStorage` | 507 | No volume has room for the write; or, in Memory mode, the write needs more memory than `Storage.Memory.MaxMemoryBytes` allows and nothing can be evicted (always the case under `noeviction`) |

A method and path the controller does not serve (an unknown route, or a known path with a method it does not
take, such as `POST /v1.0/containers`) is `404` with
`{"Error":"NotFound","Message":"No matching route.","StatusCode":404}`. A request cancelled by the
client while it is being handled is recorded with status `499`.

Clients should branch on `Error` rather than the status code where the two are not one-to-one.
`Conflict`, `NotEmpty`, `NotSupportedInMode`, `DataLossConfirmationRequired`, `PolicyUnsatisfiable`, and the file-path
errors all return 409 but call for different handling, and `Deleting` (410) is retryable in a way `NotFound` (404) is not.

### File-path errors

`InvalidKey`, `AlreadyExists`, `NotADirectory`, `IsADirectory`, `NotAFile`, `RenameCycle`, and `NameCaseConflict` come with
0.7.0, when every key must also be a file path. Every protocol refuses a key that cannot be one at write, with `InvalidKey`, and
a name that differs only in case from one in the same folder of a case-insensitive container, with `NameCaseConflict`. The other
five are for the file operations (create, rename, link, and reading a path as a file or a folder). Messages say what to do:

| `Error` | HTTP | Message |
|---|---|---|
| `InvalidKey` | 400 | `Key '{key}' cannot be a file path: {reason}.` `{reason}` is one of: `it is empty; name the object`; `it has an empty part between two slashes; write 'a/b' or name the part`; `it starts with '/'; keys are relative, write 'a/b'`; `a part is '.' or '..'`; `it contains a NUL byte`; `part '{part}' is {n} bytes, over the 255-byte limit`; `'{path}' is a file, so nothing can be inside it`; `'{path}' is a folder, so it cannot also be a file` (or the reverse); `'{path}' is a link; write the file it points to`; `a key ending in '/' is a folder and cannot hold content` |
| `NameCaseConflict` | 409 | `'{key}' differs only in case from a name that exists in its folder. The container treats them as the same name. Use the spelling that is there, or another name.` |
| `AlreadyExists` | 409 | The name exists in its folder; choose another name, or rename with `Replace` |
| `NotADirectory` | 409 | A path goes through a file |
| `IsADirectory` | 409 | The path is a folder where a file was expected |
| `NotAFile` | 409 | The path is a structured value or a link where a file was expected |
| `RenameCycle` | 409 | A folder would move into itself or one of its descendants |

The `Context` of `InvalidKey` names the key, why it was refused, and the part at fault (empty for an empty part):

```json
{
  "Error": "InvalidKey",
  "Message": "Key 'logs//a.txt' cannot be a file path: it has an empty part between two slashes; write 'a/b' or name the part.",
  "StatusCode": 400,
  "Context": { "Key": "logs//a.txt", "Reason": "EmptyPart", "Part": "" }
}
```

`Reason` is one of `EmptyPart`, `LeadingSlash`, `DotPart`, `NulByte`, `LongPart`, `ParentIsFile`, `IsFolder`, `IsFile`,
`IsLink`, and `FolderContent`.

The same errors on the other protocols:

| Error | S3 | RESP | WebSockets, MCP |
|---|---|---|---|
| `InvalidKey` | `400 InvalidObjectName`, with the same message | `ERR invalid key '{key}': {reason}` | The same `Error` and message; MCP returns it as the tool error text |
| `NameCaseConflict` | `409 OperationAborted`, with the message | `ERR {message}` | The same `Error` and message |
| `ShareModeConflict` | `409 OperationAborted`, with the message | `ERR {message}` | The same `Error` and message |

`409 ShareModeConflict` answers a read, write, or delete of an object that an NFS or SMB client has open without sharing that access;
`Context.Holder` names the client. The header `x-pepperx-fs-client` on an object or command route names a client whose own opens do not
count. See [Share modes](FILESYSTEM_API.md#reading-and-writing-bytes).

The SDKs throw a type of their own for each: `InvalidKeyException` (with `Key`, `Reason`, and `Part`),
`AlreadyExistsException`, `NotADirectoryException`, `IsADirectoryException`, `NotAFileException`, `RenameCycleException`, and
`NameCaseConflictException` in C#, and the same names ending in `Error` in Python and JavaScript.

---

## Through Warden

PepperX.Warden ([`WARDEN.md`](WARDEN.md)) serves this API on its REST data port, in front of the PepperX controllers,
for many tenants at once. The routes, bodies, and responses are the ones in this file. What changes:

**Every request is authenticated.** Send a session token (`Authorization: Bearer ...` or `x-token`, from
`POST /v1.0/token` on the same port), or a credential's `x-access-key` with `x-secret-key` (TLS only unless
`security.allowSecretsWithoutTls` is set) or a signed request (`x-signature`, `x-date`, `x-nonce`,
`x-content-sha256`). Only `GET /`, `HEAD /`, `GET /v1.0/api/health`, `GET /v1.0/api/ready`, `/openapi.json`,
`/swagger`, and `POST /v1.0/token` are anonymous; the other token routes and `GET /v1.0/whoami` take the session
token. Credential headers are removed before the request reaches a controller. A request without credentials to any
other path, known or not, is `401` with `error` `NotAuthorized`.

On a first run Warden creates the administrator `admin@pepperx` with the password `password` (public development
defaults: change the password before anyone else can reach the server), the tenant `default`, and in it a container
`example` holding `hello.txt`. A system administrator names the tenant with `x-tenant-guid`:

```bash
TOKEN=$(curl -s -X POST http://127.0.0.1:8000/v1.0/token -H "x-email: admin@pepperx" -H "x-password: password" | jq -r .token)
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" http://127.0.0.1:8000/v1.0/containers
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" "http://127.0.0.1:8000/v1.0/containers/example/object?key=hello.txt"
```

See [First run](WARDEN.md#first-run).

`GET /v1.0/api/health` and `GET /v1.0/api/ready` on the data port are Warden's own (camelCase bodies, `"product":
"PepperX.Warden"`), not the controller's, and Warden's request history skips them unless
`requestHistory.captureHealthChecks` is true. `GET /` and `HEAD /` are forwarded to a controller.

**Container names are your tenant's own.** Tenant A's `images` and tenant B's `images` are different containers;
neither tenant can name, list, search, copy from, back up, or see analytics for the other's. Names are rewritten in
both directions, in paths, query strings, JSON bodies, `x-pepperx-copy-source`, response headers, and error
messages. Container `Id` values, and the `ContainerId` of object records (an object write's reply included), are
Warden's (`wct_...`), never the controller's `ctr_...`, and `RespDatabaseIndex` is your tenant's own index.

**Every operation is authorized.** Each route needs a permission on the container it names (the OpenAPI document
lists it as `x-warden-permission`, for example `object:read`). `/command` and `/transaction` are classified from the
body, command by command, with PepperX's command catalog: `GET` needs `object:read`, `SET` needs `object:update`,
`DEL` needs `object:delete`. A command Warden does not know is refused. A denial is `403` with an audit record; a
container your tenant does not have is `404` (audited too). A method and path PepperX does not serve (an unknown
route, or for example `PUT /v1.0/containers/{name}`) is `404 NotFound` ("No route matches PUT ...") for an
authenticated caller, audited and never forwarded. Every route PepperX serves is mapped, so a `403` always means the
caller lacks the permission, never that Warden does not know the route.

**Lists are filtered.** `GET /v1.0/containers` and `POST /v1.0/containers/enumerate` are answered by Warden from
its own records, showing only the containers you can read (counts and sizes come from the controller); `names=` and
`Names` select among them by your own names, up to 1000 (more is `400`). Cross-container search
(`POST /v1.0/objects/enumerate`) searches only the containers you can read: an empty `Containers` means all of
them, and naming none you can read is `403`. Analytics views take `container` and `containers` the same way:
without either, Warden sends the controller every container you can read analytics for (`analytics:read`, granted by
`TenantAdmin` and `ContainerAdmin`, not `Viewer`), so another tenant's traffic is never counted or shown; a
`container` your tenant does not have is `404`, and a `containers` list is narrowed to your own names (none left is
`403`). A tenant with no containers yet gets the controller's empty answer (`200`) on every view and grouping, never
`403`, as long as the caller may read the tenant's analytics; Warden still sends the controller a container filter (one
that matches nothing), so the controller never answers unscoped. Because the controller always receives `containers`, a tenant
that has containers gets the controller's `400` for what its per-container rollups do not keep (`groupBy` of `operation`,
`statusClass`, `statusCode`, `commandFamily`, `client`, `errorKind`, or `scriptCommand`, the `operation` filter, `excludeStatus`, and
a histogram `measure` other than `total`); see [Analytics](#analytics) and
[Restricting to a set of containers](ANALYTICS.md#restricting-to-a-set-of-containers). Those figures are controller-wide
only. A system administrator who sends `x-tenant-guid` sees that tenant's containers on these views, as its
principals do; the controller-wide views below are the whole controller. Backup lists (`GET /v1.0/backups`, including
`container` and `containers=`, and `POST /v1.0/backups/enumerate`) show only the backups of containers you can read
backups for.

**Routes Warden answers itself.** Container create, delete, list, and `PUT .../resp-index` go through Warden's
container namespace and never reach a controller as-is: a create picks a fresh backend name, and a RESP index changes
only your tenant's mapping. A `/command` write to a container that does not exist creates it, as on PepperX; a read
answers `404`. `OPTIONS` is answered by Warden for CORS preflight. Warden applies the management port's
CORS policy (`management.corsOrigins`) to the preflight and to every answer it builds itself (container routes,
token and health routes, and every refusal). On a response forwarded from a controller, the controller's own CORS headers are
replaced by Warden's, so a browser sees one set; the headers the controller exposes (`ETag`, `x-pepperx-*`, and the
rest) stay exposed.

**System administrators only.** The `/v1.0/admin/*` routes (stats, nodes, cluster, storage, jobs, settings, functions, memory, restart, rehydrate,
controller-wide analytics: `gauges`, `live`, `catalog`, and clearing analytics), request history
(`/v1.0/api/request-history`), and a backup without a `Container` are for Warden's system administrators; they are
forwarded unchanged and show backend names. The per-container analytics views (`series`, `breakdown`, `histogram`,
`slow-requests`, `top-keys`) are open to tenants with `Analytics:Read`. A system administrator calling a tenant
route sends `x-tenant-guid` (or gets `400 TenantRequired`).

**Protection.** A tenant may create a container with a `ProtectionPolicyId` that is published to it, and change it later
with `PUT /v1.0/containers/{name}/protection`. `Volatile` and `Reprotect` are for system administrators. See
[Protection of a tenant's containers](WARDEN.md#protection-of-a-tenants-containers).

**Limits.** Bodies Warden inspects (container create, protection, enumerations, commands, transactions, backups) are limited to
`dataPlane.restProtocol.decisionBodyLimitBytes` (1 MiB by default; over it is `413`) and must carry a
`Content-Length` (`411` otherwise). Object uploads and downloads stream through without a limit. A list page is at
most `maxListResults` (1000) rows.

**Errors** that Warden raises itself use Warden's error body (`error`, `message`, `requestId`, `traceId`, and on a
denial `details`) rather than PepperX's; errors from a controller keep PepperX's shape with names rewritten.

```json
{ "error": "NotFound", "message": "No route matches GET /v1.0/nope.", "requestId": "f3c596f3-...", "traceId": "4c2fc9ff..." }
```

---

## See also

- [`DATA_TYPES.md`](DATA_TYPES.md): envelopes, the command interface, and reply mapping
- [`SEARCH.md`](SEARCH.md): the Query Engine
- [`MEMORY_MODE.md`](MEMORY_MODE.md): Memory mode, eviction, and sizing
- [`ANALYTICS.md`](ANALYTICS.md): built-in analytics
- [`BACKUPS.md`](BACKUPS.md): backups and restore
- [`S3_API.md`](S3_API.md): S3-compatible surface
- [`RESP_API.md`](RESP_API.md): Redis wire protocol
- [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md): WebSocket request/response protocol
- [`MCP_API.md`](MCP_API.md): Model Context Protocol tools
- [`sdk/README.md`](../sdk/README.md): C#, Python, and JavaScript clients
