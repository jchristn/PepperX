# PepperX Object Versioning

A versioned container keeps the earlier versions of its objects. An overwrite does not destroy the
previous value; it becomes a *noncurrent* version that can still be read, listed, and restored by its
version ID. A delete does not destroy anything either; it adds a *delete marker*, so the key reads as
missing while everything written before it stays recoverable. Removing a version for good is a
separate, explicit request.

The model is Amazon S3's, and on S3 PepperX follows it closely enough that the AWS CLI, the AWS SDKs,
and MinIO's `mc` work with their usual version commands. Because PepperX has one
namespace across protocols, the same model applies on REST, WebSockets, MCP, and RESP: an object
overwritten with a Redis `SET` and deleted with `DEL` can be brought back over S3 or REST.

Versioning is off by default and is turned on per container. It came in PepperX 0.3.0 and works in
both Durable and Memory mode.

---

## Contents

- [Why use it](#why-use-it)
- [Enabling and suspending](#enabling-and-suspending)
- [Version IDs](#version-ids)
- [The model](#the-model)
- [Every delete leaves a marker](#every-delete-leaves-a-marker)
- [Structured values keep every version](#structured-values-keep-every-version)
- [Reading without a version ID](#reading-without-a-version-id)
- [S3](#s3)
- [REST](#rest)
- [WebSockets](#websockets)
- [MCP](#mcp)
- [RESP](#resp)
- [Retention](#retention)
- [Capacity and Memory mode](#capacity-and-memory-mode)
- [Backups, restore, and rehydrate](#backups-restore-and-rehydrate)
- [Snapshots](#snapshots)
- [Through Warden](#through-warden)
- [Dashboards](#dashboards)
- [Limits and what is not supported](#limits-and-what-is-not-supported)
- [See also](#see-also)

---

## Why use it

Turn versioning on for data where a mistaken overwrite or delete would hurt: documents users edit,
configuration, anything a sync or backup tool manages. Typical uses:

- an "undo" in an application, by restoring the previous version of a key;
- recovering from a bad bulk update or a script that deleted the wrong prefix;
- tools that expect S3 versioning, such as backup software that writes into a versioned bucket, or
  `mc undo`.

The cost is storage. Every overwrite of a string keeps the old bytes until you remove them, and every
command that changes a hash, list, or other structured value keeps a copy of the whole value as it was
([below](#structured-values-keep-every-version)), so a versioned container grows with its write rate,
not just its data. [Retention](#retention) bounds that growth automatically. A cache, a counter that
changes every second, a queue, or a large hash or stream that changes constantly is a poor fit; leave
those containers unversioned.

Versioning is not a backup. Versions live on the same volume and in the same database as the current
objects, and deleting the container removes all of them (a container that holds only noncurrent
versions or delete markers is not empty: deleting it needs `force`). For recovery from a lost volume, see
[`BACKUPS.md`](BACKUPS.md) and [`OPERATIONS.md`](OPERATIONS.md#backups).

---

## Enabling and suspending

A container is in one of three states, the container's `VersioningState`:

| State | Writes | Deletes without a version ID |
|---|---|---|
| `Unversioned` (the default) | Replace the object; nothing is kept. Every object has version ID `null` | Remove the object |
| `Enabled` | Create a new version with its own ID; the previous version becomes noncurrent | Add a delete marker with its own ID; the previous version becomes noncurrent |
| `Suspended` | Create a version with ID `null`, replacing any earlier `null` version of the key; another current version becomes noncurrent | Add a delete marker with ID `null`, replacing any earlier `null` version |

The transitions are those of Amazon S3:

```
Unversioned ──enable──> Enabled <──enable / suspend──> Suspended
```

Once a container has been enabled it can be suspended and enabled again, but it can never go back to
`Unversioned`. A request for that is refused (`400 InvalidVersioningTransition` on REST, WebSockets,
and MCP; on S3, `400 MalformedXML` for a `Status` other than `Enabled` or `Suspended` and
`400 IllegalVersioningConfigurationException` for a configuration without a `Status`, as on Amazon
S3). Setting the state a container already has changes nothing.

Suspending stops new history without throwing away the old. Versions kept while the container was
enabled stay until you delete them or retention removes them. There is one way a suspended container
loses data: a write or delete replaces the key's `null` version, whether that version is current or
noncurrent. An object written while the container was unversioned or suspended is a `null` version,
so the next write or delete of its key in a suspended container destroys it. Versions with real IDs,
kept while the container was enabled, are never touched.

Change the state with any of:

```bash
# S3
aws --endpoint-url http://127.0.0.1:8001 s3api put-bucket-versioning --bucket docs \
  --versioning-configuration Status=Enabled

# REST
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/versioning' \
  -H 'Content-Type: application/json' -d '{"State":"Enabled"}'
```

or the WebSocket operation `ContainerVersioningUpdate`, the MCP tool
`pepperx_container_set_versioning`, or the Enable versioning button on the container in either
dashboard.

---

## Version IDs

A version ID is a 32-character string of digits and lowercase letters, such as
`00mxm3xt6i8nxj3kvpdnxsnibsgmflqz`. The first 10 characters are the write time in milliseconds, in base
36, and the other 22 are random. One controller never hands out an ID that sorts before its previous one,
but controllers' clocks differ, so IDs from different controllers sort only roughly by time. The controller that commits
a write generates its ID, and the 22 random characters keep IDs unique across every controller sharing a
database. Treat them as opaque: listings order a key's versions by a sequence number the engine
assigns (`VersionSequence`), not by parsing the ID.

The literal `null` is the ID of the null version: an object written while the container was
unversioned or suspended, or a delete marker added while suspended. In a container that was never
versioned, every object is the `null` version, so `versionId=null` simply names the current object.
Version listings show it as the string `"null"`.

A version ID is not the same thing as `x-pepperx-version`. That header (and the `Version` field on
WebSockets and MCP) is the per-key write counter PepperX has always kept for structured values, and it
means what it meant before. Version IDs travel as `VersionId` in JSON, `x-amz-version-id` on S3, and
`x-pepperx-version-id` on REST.

---

## The model

Every version of a key is one of three things:

| Kind | What it is | Readable by key | Readable by version ID |
|---|---|---|---|
| Current version | The object a plain read returns. At most one per key | Yes | Yes |
| Noncurrent version | A value that was overwritten, changed, or deleted: a string's bytes, or a copy of a structured value | No | Yes |
| Delete marker | A placeholder that records a delete. No content, size 0 | No (the key is missing) | No: `405`, it has no content |

The *latest* version of a key (`IsLatest: true` in a listing) is its newest version of any kind. When
the latest is a version with content, that is the current version. When the latest is a delete
marker, the key has no current version and reads as missing.

A walk through one key in an `Enabled` container:

1. `PUT report.txt` (first draft) creates version `A`, current and latest.
2. `PUT report.txt` (second draft) creates version `B`. `A` becomes noncurrent, with
   `NoncurrentSinceUtc` set to now.
3. `DELETE report.txt` adds delete marker `M`. `B` becomes noncurrent. A plain `GET` is now `404`, and
   the key is gone from listings, search, `SCAN`, and counts.
4. Any of these brings it back:
   - **Undelete**: permanently delete the marker `M` by its version ID. The next newest version, `B`,
     is promoted and becomes current again, exactly as it was.
   - **Restore**: copy `A` (or `B`) to a new current version `C`. The marker and the old versions stay
     in the history.
5. Permanently deleting `A` by its version ID removes it and its bytes for good. Deleting a version
   that is not the latest changes nothing a plain read sees.

Permanent deletion of the latest version promotes the next newest one. If that one is a version with
content, it becomes current (the object reappears); if it is a delete marker, the key stays missing.

Each version carries its own metadata: labels, tags, the metadata object, content type, and expiry.
Changing tags or metadata without a version ID changes the current version in place: it keeps its
version ID and no new version is created. The labels and tags of a noncurrent version can be changed
by naming its version ID; its metadata object, content type, and payload cannot. A delete marker has
no tags.

**Expiry** belongs to the current version. When a current version's TTL fires in a versioned container,
it is treated as a delete without a version ID: the version becomes noncurrent and a delete marker is
added. Noncurrent versions have no TTL of their own; [retention](#retention) removes them.

---

## Every delete leaves a marker

In a versioned container, every way of deleting a key without naming a version adds a delete marker
and keeps the previous version, string or structured, as noncurrent. There is no back door that
destroys a version silently:

| Protocol | Delete paths |
|---|---|
| S3 | `DeleteObject` and `DeleteObjects` entries without a version ID (`aws s3 rm`, `aws s3 sync --delete`) |
| REST | `DELETE .../object?key=K` |
| WebSockets, MCP | `ObjectDelete`, `pepperx_object_delete` without a version ID |
| RESP | `DEL`, `UNLINK`, `GETDEL`, the source key of `RENAME`, `RENAMENX`, and `MOVE`, `FLUSHDB` and `FLUSHALL` |
| Any | TTL expiry of the current version, by the sweeper or on a read that finds it expired |

`FLUSHDB` and `FLUSHALL` on a versioned container therefore add one marker per key and free no space:
the container reads as empty, and every value it held is still recoverable. They run in batches, so
flushing a large versioned container takes time proportional to its key count: in Durable mode about
700 to 1,000 keys a second, far slower than an unversioned one. In Durable mode the
batches run inside the command's one transaction, so a versioned `FLUSHDB` is atomic, as in Redis: it
either marks every key or changes nothing. To actually free the space, delete versions by ID, let
retention remove them, or delete the container.

`RENAME src dst` in a versioned container writes a new version at `dst` and a delete marker at `src`;
`COPY` writes a new version at the destination. Both keep whatever `dst` held before as a noncurrent
version. The source of a `RENAME` or `MOVE` is kept behind its marker, so in a versioned container these
commands copy the value instead of moving it: they take time proportional to the value's size, where
in an unversioned container they are constant time.

The only requests that remove a version for good are a delete that names a version ID, the retention
sweep, a Memory-mode eviction of a noncurrent version ([below](#capacity-and-memory-mode)), and deleting
the whole container.

---

## Structured values keep every version

Hashes, lists, sets, sorted sets, streams, JSON documents, the probabilistic types (Bloom and Cuckoo
filters, Count-min sketches, Top-K, t-digest), time series, and vector sets keep their history just as
strings do. Every command that changes a structured value keeps a copy of the whole value as it was
before the command, as a noncurrent version, and the value after the command gets a new version ID:

- **One version per command that changes the content.** `HSET user:42 name Ada` creates the hash as
  its first version. `HSET user:42 email ada@example.com` then keeps the one-field hash as a noncurrent
  version, and `HDEL user:42 name` keeps the two-field hash: three versions, one per command. Inside
  `MULTI`/`EXEC` each command is its own version, not the transaction as a whole.
- **A command that changes nothing makes no version.** The rule is the key's `Version` counter, the one
  `WATCH` watches: a command makes a version exactly when it moves that counter. `SADD` of a member the
  set already has makes none, nor does an `HDEL` or `SREM` that removes nothing. `HSET` of a field to
  the value it already has, `ZINCRBY` by 0, and `VADD` do move the counter (Redis treats them as
  writes), so each makes a version.
- **Replacing and deleting keep the value.** An envelope write over a structured value, a string written
  over it, `RESTORE ... REPLACE`, `COPY ... REPLACE`, a `*STORE` destination, and every delete path
  ([above](#every-delete-leaves-a-marker)) keep the prior value as a noncurrent version. A delete also
  adds a delete marker in front of it, so restoring or undeleting brings the value back. A command that
  empties a collection (the last `LPOP`, an `SREM` of the last member) removes the key as in Redis; the
  value as it was before that command is kept, followed by a delete marker.
- **Some changes are bookkeeping, not versions.** These change the current version in place and make no
  version: field and member TTL commands (`HEXPIRE`, `HPERSIST`, `HGETEX` with a TTL, and the
  set-member equivalents), fields and members expiring (including a TTL set in the past, which removes
  them at once), `EXPIRE` and `PERSIST` on the key, consumer-group commands (`XGROUP`, `XREADGROUP`,
  `XACK`, `XCLAIM`, `XAUTOCLAIM`), and changes to tags, labels, and the metadata object.
- **A version is the whole value.** It includes a stream's consumer groups and a time series'
  compaction rules, so restoring it brings them back. Compaction rules on a noncurrent time series
  never fire, and noncurrent versions are never indexed by [search](SEARCH.md).

A structured version is read, listed, restored, and deleted like any other. A read by version ID
returns the same JSON envelope, content type, and ETag a read of the current value returns: S3
`GetObject` and `HeadObject` with `versionId`, REST `GET` and `HEAD` with `versionId`, WebSocket
`ObjectRead` and MCP `pepperx_object_read` with a `VersionId`. S3 `CopyObject` takes a structured
version as its source, and REST, WebSocket, and MCP restore make it current again.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=user:42' \
  -H 'Content-Type: application/vnd.pepperx.value+json' \
  -d '{"Type":"Hash","Value":{"name":"Ada"}}'
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=user:42' \
  -H 'Content-Type: application/vnd.pepperx.value+json' \
  -d '{"Type":"Hash","Value":{"name":"Ada Lovelace"}}'

curl 'http://127.0.0.1:8000/v1.0/containers/docs/versions?prefix=user:42'
curl 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=user:42&versionId=<older VersionId>'
# the hash as it was: {"Type":"Hash","Encoding":"Utf8","Count":1,"Value":{"name":"Ada"}}
```

**What it costs.** A noncurrent structured version is a full copy of the value, not a difference. Every
command that changes a structured value in a versioned container copies the whole value first, so the
command takes time and space proportional to the value's size: one `HSET` on a hash of a million fields
copies a million fields. `RENAME` and `MOVE` copy instead of moving. In Memory mode a vector set is
especially expensive to copy, since its graph is rebuilt. Keep large or frequently changed structured
values (a big hash updated per request, a busy stream, a time series taking a sample a second) in an
unversioned container, or set [retention](#retention) so the copies do not pile up.

---

## Reading without a version ID

A read without a version ID reads the current version, on every protocol, exactly as it does in an
unversioned container. Nothing changes for an application that does not ask for versions.

A key whose latest version is a delete marker is absent everywhere:

| Surface | What a deleted key looks like |
|---|---|
| S3 `GetObject`, `HeadObject` | `404 NoSuchKey`, with `x-amz-delete-marker: true` and the marker's `x-amz-version-id` |
| REST `GET`, `HEAD` | `404` |
| WebSockets, MCP reads | Not found |
| RESP `GET`, `EXISTS`, `TYPE` | `nil`, `0`, `none` |
| Listings, search, `SCAN`, `KEYS`, `RANDOMKEY`, `DBSIZE` | Not listed, not counted |
| Container `ObjectCount` and `TotalBytes` | Not counted |

Noncurrent versions are invisible to all of these as well. Only the version APIs below show them.

---

## S3

The S3 surface follows Amazon S3: `GetBucketVersioning`, `PutBucketVersioning`, `ListObjectVersions`,
`versionId` on `GetObject`, `HeadObject`, `DeleteObject`, `DeleteObjects`, and the object tagging
operations, version sources in `CopyObject` and `UploadPartCopy`, and the lifecycle subset described
under [Retention](#retention). The reference, with every header and error, is the
[Versioning section of `S3_API.md`](S3_API.md#versioning).

With the AWS CLI:

```bash
alias s3api='aws --endpoint-url http://127.0.0.1:8001 s3api'

s3api create-bucket --bucket docs
s3api put-bucket-versioning --bucket docs --versioning-configuration Status=Enabled
s3api get-bucket-versioning --bucket docs
# { "Status": "Enabled" }

echo 'first draft'  > report.txt && s3api put-object --bucket docs --key report.txt --body report.txt
echo 'second draft' > report.txt && s3api put-object --bucket docs --key report.txt --body report.txt
# each answers { "ETag": "...", "VersionId": "..." }

s3api list-object-versions --bucket docs --prefix report.txt
# two Versions, the newest with "IsLatest": true

s3api get-object --bucket docs --key report.txt --version-id <first VersionId> old.txt

s3api delete-object --bucket docs --key report.txt
# { "DeleteMarker": true, "VersionId": "<marker id>" }
s3api head-object --bucket docs --key report.txt
# An error occurred (404) when calling the HeadObject operation: Not Found

# Undelete: remove the marker
s3api delete-object --bucket docs --key report.txt --version-id <marker id>

# Or restore an older version as a new current version
s3api copy-object --bucket docs --key report.txt --copy-source 'docs/report.txt?versionId=<first VersionId>'

# Remove one version for good
s3api delete-object --bucket docs --key report.txt --version-id <first VersionId>
```

`aws s3 rm` and `aws s3 sync --delete` add delete markers in a versioned bucket, as against Amazon S3.
`mc version enable`, `mc ls --versions`, and `mc undo` work the same way.

---

## REST

The REST routes are the [Versioning section of `REST_API.md`](REST_API.md#versioning): versioning
state, retention, version listing, `versionId` on object reads, metadata, and deletes, and a restore
route that does the "undo" in one call.

```bash
# Create the container and turn versioning on
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers' \
  -H 'Content-Type: application/json' -d '{"Name":"docs"}'
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/versioning' \
  -H 'Content-Type: application/json' -d '{"State":"Enabled"}'

# Write twice; each answer carries x-pepperx-version-id
curl -i -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt' \
  -H 'Content-Type: text/plain' --data-binary 'first draft'
curl -i -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt' \
  -H 'Content-Type: text/plain' --data-binary 'second draft'

# One key's history (versions of keys starting with the prefix, newest first within a key)
curl 'http://127.0.0.1:8000/v1.0/containers/docs/versions?prefix=report.txt'

# Read an older version
curl 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt&versionId=<VersionId>'

# Delete: answers 204 with x-pepperx-delete-marker: true and the marker's x-pepperx-version-id
curl -i -X DELETE 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt'

# Undo: copy an older version to a new current version
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/docs/object/restore?key=report.txt&versionId=<VersionId>'
# { "Key": "report.txt", "SourceVersionId": "...", "VersionId": "<new current version>" }

# Or undelete by removing the marker
curl -X DELETE 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt&versionId=<marker id>'

# Remove a version permanently
curl -X DELETE 'http://127.0.0.1:8000/v1.0/containers/docs/object?key=report.txt&versionId=<VersionId>'
```

Every container record carries `VersioningState`, the three retention settings, and the counters
described under [Capacity](#capacity-and-memory-mode). The SDKs wrap these routes; see
[`sdk/README.md`](../sdk/README.md).

---

## WebSockets

The WebSocket operations are the REST routes in envelope form, with the same JSON in `Result`:
`ContainerVersioningRead`, `ContainerVersioningUpdate`, `ContainerRetentionRead`,
`ContainerRetentionUpdate`, `ObjectVersionList`, and `ObjectVersionRestore`, plus `VersionId` on
`ObjectRead`, `ObjectReadMetadata`, and `ObjectDelete`. Connect to `ws://127.0.0.1:8002/` and send:

```json
{ "RequestId": "1", "Operation": "ContainerVersioningUpdate", "Container": "docs", "Body": { "State": "Enabled" } }
{ "RequestId": "2", "Operation": "ObjectVersionList", "Container": "docs", "Key": "report.txt" }
{ "RequestId": "3", "Operation": "ObjectRead", "Container": "docs", "Key": "report.txt", "VersionId": "00mxm3xt6i8nxj3kvpdnxsnibsgmflqz" }
{ "RequestId": "4", "Operation": "ObjectDelete", "Container": "docs", "Key": "report.txt" }
{ "RequestId": "5", "Operation": "ObjectVersionRestore", "Container": "docs", "Key": "report.txt", "VersionId": "00mxm3xt6i8nxj3kvpdnxsnibsgmflqz" }
```

`ObjectDelete` returns the delete result: `Deleted`, `VersionId`, `IsDeleteMarker`,
`DeleteMarkerCreated`, `DeleteMarkerVersionId`, and `PromotedVersionId` (the version that became current
when a permanent delete removed the latest one). Every write result carries `VersionId`. Delete markers
reach subscribers as ordinary `Deleted` notifications. Details:
[Versioning in `WEBSOCKETS_API.md`](WEBSOCKETS_API.md#versioning).

---

## MCP

Four tools cover versioning, and three existing tools take `versionId`:

| Tool | Use |
|---|---|
| `pepperx_container_set_versioning` | Enable or suspend (`state`) |
| `pepperx_container_set_retention` | Set the retention (`noncurrentVersionExpirationDays`, `newerNoncurrentVersions`, `expiredObjectDeleteMarkerCleanup`) |
| `pepperx_object_versions` | List versions and markers, for one `key` or a `prefix` |
| `pepperx_object_restore_version` | Copy a version to a new current version |
| `pepperx_object_read`, `pepperx_object_read_metadata`, `pepperx_object_delete` | With `versionId`: read, describe, or permanently delete one version |

`pepperx_container_read` returns the state, the retention settings, and the counters, and
`pepperx_backup_create` takes `includeVersions`. An agent asked to "undo the last change to
report.txt" can do it in two calls:

```json
{ "name": "pepperx_object_versions", "arguments": { "container": "docs", "key": "report.txt" } }
{ "name": "pepperx_object_restore_version", "arguments": { "container": "docs", "key": "report.txt", "versionId": "00mxm3xt6i8nxj3kvpdnxsnibsgmflqz" } }
```

Details: [Versioning in `MCP_API.md`](MCP_API.md#versioning).

---

## RESP

No Redis command addresses a version, and none was added. A Redis client sees a versioned container
exactly as it sees an unversioned one: `GET` returns the current value, a deleted key is `nil`, and
`SCAN`, `KEYS`, `DBSIZE`, `EXISTS`, and `RANDOMKEY` see current objects only. What changes is what
happens underneath:

- Every string write (`SET`, `MSET`, `SETEX`, `GETSET`, `SET ... GET`, and so on) keeps the value it
  replaced as a noncurrent version.
- Every delete path leaves a delete marker ([above](#every-delete-leaves-a-marker)), including
  `FLUSHDB` and `FLUSHALL`.
- Commands that change a string in place (`APPEND`, `SETRANGE`, `SETBIT`, `INCR`, `INCRBY`,
  `INCRBYFLOAT`, `DECR`) write a new string, so each one also keeps a noncurrent version. A counter
  incremented a million times in a versioned container leaves a million versions.
- Every command that changes a structured value (`HSET`, `RPUSH`, `SADD` of a new member, `XADD`,
  `JSON.SET`, `TS.ADD`, and the rest) keeps the value as it was before as a noncurrent version, one per
  command ([above](#structured-values-keep-every-version)). A command that leaves the key's `WATCH`
  counter alone makes no version. The counter warning applies to them too: a list used as a queue, a
  hash of counters, or a stream in a versioned container gains one full copy of the value per change.
  Keep such keys in an unversioned container, or set [retention](#retention).
- Keyspace notifications: a delete that adds a marker publishes `del`; a permanent delete of a
  noncurrent version (or of a marker that is not the latest) publishes nothing; a permanent delete that
  promotes an older version to current publishes `set` for the key; a permanent delete of the current
  version with nothing to promote behind it publishes `del`.

To see or recover what a Redis client overwrote or deleted, use S3, REST, WebSockets, MCP, or the
dashboard. See [`RESP_API.md`](RESP_API.md#versioned-containers).

---

## Retention

Retention removes old versions automatically. Each container has three settings, all off by default:

| Setting | Range | Effect |
|---|---|---|
| `NoncurrentVersionExpirationDays` | 1 to 36500, or `null` | A noncurrent version is removed this many days after it became noncurrent (`NoncurrentSinceUtc`), not after it was written. `null` keeps noncurrent versions until they are deleted by ID |
| `NewerNoncurrentVersions` | 1 to 100, or `null` | The newest this-many noncurrent versions of each key are kept whatever their age. On its own, without days, every older noncurrent version is removed on the next sweep; with days, a version is removed only when it is both beyond the newest this-many and older than the days |
| `ExpiredObjectDeleteMarkerCleanup` | `true` or `false` | Remove a delete marker once it is the only version its key has left |

With `NoncurrentVersionExpirationDays` 30 and `NewerNoncurrentVersions` 5, a key keeps its current
version, its five newest noncurrent versions, and any older noncurrent versions younger than 30 days.
Turning on marker cleanup as well means that once the last noncurrent version behind a delete marker is
gone, the marker goes too and the key disappears from version listings.

Retention can be set on an unversioned container; it takes effect once the container keeps versions.

### Setting it

There are two views of the same stored settings. On REST, WebSockets, MCP, and the dashboards they are
the three fields:

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/docs/retention' \
  -H 'Content-Type: application/json' \
  -d '{"NoncurrentVersionExpirationDays":30,"NewerNoncurrentVersions":5,"ExpiredObjectDeleteMarkerCleanup":true}'
```

On S3 they are a lifecycle configuration. PepperX accepts the part of S3 lifecycle that expresses
exactly these settings, plus the existing multipart expiry, for the whole bucket:

| Lifecycle element | Container setting |
|---|---|
| `NoncurrentVersionExpiration/NoncurrentDays` | `NoncurrentVersionExpirationDays` |
| `NoncurrentVersionExpiration/NewerNoncurrentVersions` | `NewerNoncurrentVersions` |
| `Expiration/ExpiredObjectDeleteMarker` | `ExpiredObjectDeleteMarkerCleanup` |
| `AbortIncompleteMultipartUpload/DaysAfterInitiation` | `MultipartUploadExpiryDays` |

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-bucket-lifecycle-configuration --bucket docs \
  --lifecycle-configuration '{"Rules":[{"ID":"retention","Filter":{},"Status":"Enabled",
    "NoncurrentVersionExpiration":{"NoncurrentDays":30,"NewerNoncurrentVersions":5},
    "Expiration":{"ExpiredObjectDeleteMarker":true}}]}'
aws --endpoint-url http://127.0.0.1:8001 s3api get-bucket-lifecycle-configuration --bucket docs
curl 'http://127.0.0.1:8000/v1.0/containers/docs/retention'
# the same three values
```

A lifecycle configuration replaces the previous one, and `DeleteBucketLifecycle` clears all four
settings. Any other rule (a prefix or tag filter, a transition, `Expiration` by days or date, a
disabled rule) is `501 NotImplemented` naming the element, and nothing is changed. The full rules are
in [Lifecycle configuration in `S3_API.md`](S3_API.md#lifecycle-configuration). Expiring current
objects by age is done with per-object expiry or a container's default TTL instead
([`S3_API.md`](S3_API.md#object-expiry)).

### The sweep

A schedule, `version-retention`, applies the settings. Every
`Storage.VersionRetentionSweepIntervalSeconds` (default 300, clamped to 10 to 86,400; environment
`PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS`) it walks the containers that have retention set,
permanently deletes the noncurrent versions and lone delete markers their settings expire, in batches,
and logs a debug line per pass. It runs in both modes. One controller runs each pass, as a `VersionRetention` job
([JOBS.md](JOBS.md)), another one finishes it if that controller dies, and a version is never claimed twice. Removal is
therefore not to the second: a version becomes eligible when its days are up and is removed on the
next pass after that.

Removing a version through retention is the same permanent delete as one by version ID: its file is
reclaimed, unless a backup references it, in which case it is kept as `Retained` until the backup goes.

---

## Capacity and Memory mode

`ObjectCount` and `TotalBytes` keep meaning current objects, so existing dashboards, alerts, and quotas
built on them do not change. Three counters per container report the rest:

| Field | Meaning |
|---|---|
| `NoncurrentVersionCount` | Noncurrent versions |
| `NoncurrentBytes` | Their bytes |
| `DeleteMarkerCount` | Delete markers (no bytes of their own) |

They appear on the container record (REST, WebSockets, MCP), in the `Containers` entries of
`GET /v1.0/admin/stats`, and on the dashboards' Containers and Capacity pages. On disk, a container uses
`TotalBytes + NoncurrentBytes`, plus any `Retained` extents kept for backups.

**Memory mode.** Noncurrent versions and delete markers count against `Storage.Memory.MaxMemoryBytes`
like any other entry: a noncurrent string by its payload size and per-entry overhead, a noncurrent
structured value as a full copy of the value (the same bytes the current value counts), and a marker by
the overhead alone (see [Memory accounting](MEMORY_MODE.md#memory-accounting)). When a write needs room,
eviction removes noncurrent versions first, oldest first, and only then evicts current keys by the
policy. Delete markers are never evicted. This applies under every eviction policy except `noeviction`,
where a write that does not fit fails as it always has, versions or not. Under `noeviction` the copy a
structured command keeps must fit as well, so a command that would fit in an unversioned container (an
`HSET` that adds one small field to a large hash) can be refused with the out-of-memory error because
the copy of the hash does not fit. Nothing is changed when that happens. An evicted noncurrent
version is gone for good, so in Memory mode, history is only as deep as the memory left over after the
current data; set retention, or size the limit with the history in mind.

A Memory-mode controller keeps nothing across a restart, versions included.

---

## Backups, restore, and rehydrate

Backups are a Durable-mode feature ([`BACKUPS.md`](BACKUPS.md)). For a versioned container:

- **By default a backup captures current objects only**, as it does for an unversioned container.
- **`IncludeVersions: true`** captures every version and delete marker as well, noncurrent structured
  versions included (each with its version ID):

  ```bash
  curl -X POST 'http://127.0.0.1:8000/v1.0/backups' \
    -H 'Content-Type: application/json' -d '{"Name":"docs-history","Container":"docs","IncludeVersions":true}'
  ```

  WebSockets take `IncludeVersions` in the `BackupCreate` body, MCP takes `includeVersions` on
  `pepperx_backup_create`, and the dashboard's backup dialog has an "Include all versions" box. Like
  every PepperX backup, this copies no bytes; it holds references to the version files.
- **The container's versioning state and retention settings** are part of the backup, so a container
  re-created by a restore comes back versioned, with its retention.
- **Restore** into a versioned container writes each restored object as a new current version, so what
  was there before the restore stays in the history. A restore of a backup taken with
  `IncludeVersions` into an empty container (a new one, or with `ClearTarget`) recreates each key's
  version chain, markers and noncurrent structured versions included, in its original order. In an
  enabled container the restored versions keep their version IDs (unless the key already has that ID);
  the restored delete markers get new IDs. Into an unversioned container the history is replayed, so the key ends as the backup's
  current version, or absent when its latest version was a delete marker.
- **`rehydrate`** reads the version ID from each extent file's header, so a repair or rebuild brings
  back the noncurrent versions whose rows are missing, with their version IDs. Files do not record the
  version order, so a key's rebuilt versions are ordered by their write times; the version the database
  still has as current stays current, and when the key has none, the newest file becomes current. Delete
  markers have no file, so a rebuild from files alone cannot recreate them; restore a backup taken with
  `IncludeVersions` (`rehydrate --from-backup`) to get them back.
- **Noncurrent structured versions and rehydrate.** A noncurrent structured version lives in the
  database, not in a file of its own, so a rebuild from files does not recover it either. For a key
  with no current version left in the database, the rebuild restores the newest structured snapshot file
  it finds for that key as the current value; the key's other noncurrent structured versions are not
  recovered, as delete markers are not. A backup taken with `IncludeVersions` is the protection for
  structured history.

---

## Snapshots

Versioning keeps each key's history as it is written; a [container snapshot](SNAPSHOTS.md) keeps the whole container
as it was at one instant. A snapshot of a versioned container always includes every noncurrent version and delete
marker, and its versions can be read by version ID in place (`versionId` on the REST snapshot object routes, on S3
with `x-pepperx-snapshot`, and on WebSockets and MCP). Rolling a versioned container back to a snapshot writes new current
versions and delete markers, so what the rollback replaced stays in the history. A clone of a versioned container is
versioned too and replays each key's history. Snapshots work in both modes. In Durable mode a snapshot holds each
noncurrent structured version in a snapshot file, and its manifest registers them again after a rebuild from storage,
so a snapshot keeps structured history that a rebuild from files alone does not recover.

---

## Through Warden

Behind PepperX.Warden, permanently removing a version is its own permission, so that people who can
write and delete objects cannot also erase history:

| What | Needs |
|---|---|
| Read the versioning state and retention, `GetBucketVersioning`, `GetBucketLifecycleConfiguration` | `Container:Read` |
| Change versioning, retention, or the S3 lifecycle configuration | `Container:Update` |
| List versions, read a version by ID | `Object:Read` |
| Restore a version as current | `Object:Update` |
| Delete without a version ID (adds a marker), on any protocol | `Object:Delete` |
| Delete a specific version or delete marker, including `versionId=null`, and an S3 `DeleteObjects` that names any version | `ObjectVersion:Delete` |

Of the built-in roles, `TenantAdmin` and `ContainerAdmin` hold `ObjectVersion:Delete`; an `Editor` can
overwrite and delete, leaving markers, but cannot remove a version. Accepted permanent deletes are
audited as `ObjectVersionDeleted` with the version IDs. The full mapping per protocol is in
[Object versions in `WARDEN.md`](WARDEN.md#object-versions).

---

## Dashboards

The PepperX dashboard and the Warden dashboard have the same versioning features. The Warden dashboard
hides or disables each one when the signed-in user lacks its permission.

- **Containers.** A container's detail has a Versioning section: the state, Enable versioning and
  Suspend versioning (enabling asks for confirmation, since it cannot be undone), the version retention
  form, and the noncurrent version, noncurrent byte, and delete marker counts.
- **Objects.** A "Show versions" toggle lists every version and delete marker, including deleted keys,
  which get an Undelete action. Each object's Versions drawer shows its history, newest first, with
  version ID, date, size, ETag, and whether it is the latest, noncurrent, or a delete marker, and offers
  View, Download, Restore as current, and Delete permanently. A structured version (a hash, a list, and
  so on) is shown and downloaded as its JSON envelope. Deleting an object in a versioned container
  says that it leaves a delete marker. The history of a key that is not valid UTF-8 is available over
  S3 and REST only.
- **Capacity.** Noncurrent versions, their bytes, and delete markers per container.
- **Backups.** The backup dialog's "Include all versions" box sets `IncludeVersions`.

---

## Limits and what is not supported

- **MFA delete.** `MfaDelete` `Enabled` and the `x-amz-mfa` header are `501 NotImplemented`. Use
  Warden's `ObjectVersion:Delete` to control who can remove versions.
- **Object lock, retention modes, and legal hold.** Not supported; any version can be deleted by
  someone with the permission to.
- **Lifecycle rules beyond the subset above.** No prefix, tag, or size filters (retention applies to
  the whole container), no transitions or storage classes, no `Expiration` by days or date.
- **Version access over RESP.** No command reads, lists, or deletes a specific version.
- **Cost of structured history.** Each command that changes a structured value copies the whole value
  (time and space proportional to its size), and `RENAME` and `MOVE` copy instead of moving
  ([above](#structured-values-keep-every-version)). There is no size cap; keep large or busy structured
  values in an unversioned container, or set retention.
- **Structured history after a rebuild from files.** `rehydrate` from files recovers at most the newest
  structured snapshot of a key with no current version; other noncurrent structured versions need a
  backup taken with `IncludeVersions` ([above](#backups-restore-and-rehydrate)).
- **Changing a noncurrent version.** Only its labels and tags can change; its metadata object,
  content type, and payload are fixed.
- **`versionId` on writes.** `PutObject` and the multipart operations take no `versionId`; S3 refuses
  one with `501`.
- **Pages** of a version listing hold at most 1,000 entries; page with the key and version ID markers.
- **Returning to unversioned.** Not possible, on any protocol.

---

## See also

- [`S3_API.md`](S3_API.md#versioning): S3 operations, headers, and errors
- [`REST_API.md`](REST_API.md#versioning): REST routes and shapes
- [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md#versioning) and [`MCP_API.md`](MCP_API.md#versioning)
- [`RESP_API.md`](RESP_API.md#versioned-containers): what Redis clients see
- [`DATA_TYPES.md`](DATA_TYPES.md#versioned-containers): structured values in a versioned container
- [`BACKUPS.md`](BACKUPS.md#versioned-containers): backups with versions
- [`SNAPSHOTS.md`](SNAPSHOTS.md): container snapshots, rollback, and clones
- [`MEMORY_MODE.md`](MEMORY_MODE.md#versioned-containers): accounting and eviction of versions
- [`WARDEN.md`](WARDEN.md#object-versions): permissions
