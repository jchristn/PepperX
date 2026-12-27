# PepperX Python SDK

Typed Python client for [PepperX](../../README.md). Three clients ship in the package:

- **`PepperXClient`**: synchronous REST client.
- **`AsyncPepperXClient`**: the same surface, `async`/`await`.
- **`AsyncPepperXWebsocketClient`**: operations over one persistent connection, many in flight at once,
  plus pushed change notifications.

Every method returns a dataclass rather than a raw dict. Server errors raise `PepperXError` (or one
of its subclasses), which carries the server's `ApiError` classification and HTTP status code, so you
branch on values rather than parsing message text.

Besides strings with labels, tags, and metadata, the clients cover PepperX's native data types: typed value
envelopes for every Redis type, the command interface with typed replies and wrappers, transactions,
backups, and [snapshots and clones](#snapshots-and-clones). See [Data types](#data-types).

PepperX is unauthenticated by design. It is backend infrastructure, and access control belongs to
the application in front of it. Against a bare controller there are no credentials to configure; to reach
PepperX through PepperX.Warden, see [Authenticating through Warden](#authenticating-through-warden).

## Install

```bash
pip install pepperx
```

Requires Python 3.9 or newer.

## Quickstart

```python
from pepperx import PepperXClient

with PepperXClient("http://127.0.0.1:8000") as client:
    client.create_container("photos")

    written = client.write_object(
        "photos",
        "2026/07/cat.jpg",                    # keys may contain slashes
        open("cat.jpg", "rb").read(),
        content_type="image/jpeg",
        labels=["animal", "cute"],
        tags={"team": "mammals"},
        metadata_object={"camera": "X100V", "iso": 400},   # freeform JSON metadata
    )

    read = client.read_object("photos", "2026/07/cat.jpg")
    print(len(read.data), "bytes, sha256", read.sha256)
    print(read.etag, read.last_modified_utc)        # the validators S3 reports too
```

A REST read also returns the object's `etag` (quoted, the value S3 reports) and `last_modified_utc`, which the
[conditional writes and reads](#conditional-writes-and-reads) compare against.

### Searching by labels and tags

Both filters use AND semantics: every label listed must be present, and every tag key must be
present with the given value.

```python
from pepperx import EnumerationQuery

found = client.enumerate_objects(
    "photos",
    EnumerationQuery(labels=["animal"], tags={"team": "mammals"}, max_results=50),
)

print(found.total_records, "matches,", found.records_remaining, "remaining")
for item in found.objects:
    print(item.key, item.size_bytes, item.labels)
```

`client.search(...)` runs the same query across every container; set
`EnumerationQuery.containers` to narrow it.

### Streaming uploads

Pass an iterator of byte chunks to stream a payload you do not want to hold in memory:

```python
def chunks(path, size=1024 * 1024):
    with open(path, "rb") as handle:
        while block := handle.read(size):
            yield block

client.write_object_stream("backups", "archive.tar", chunks("archive.tar"))
```

An iterator sends `Transfer-Encoding: chunked`, which the server materializes before storing (still
subject to the configured object-size limit). Sending `bytes` instead declares a length and streams
straight through to storage. The one case that buffers: user metadata or a content header that is not US-ASCII
(see [below](#user-metadata-and-content-headers)).

### Handling errors

```python
from pepperx import ApiError, PepperXError

try:
    client.create_container("photos")
except PepperXError as exc:
    if exc.error_type is ApiError.CONFLICT:
        pass  # already exists
    else:
        raise
```

Through PepperX.Warden, a refusal carries one of Warden's codes instead of PepperX's, and `error_type` classifies it:
`AuthenticationFailed` is `NOT_AUTHORIZED`, `AuthorizationDenied` is `FORBIDDEN` (`NOT_AUTHORIZED` at status 401),
`TenantRequired` is `BAD_REQUEST`, and so on (`WARDEN_ERROR_TYPES`). A code the SDK does not know is classified by the
HTTP status (`error_type_for_status`); `classify_error(code, status)` does both.

Reads of missing resources return `None` rather than raising: `read_container`, `read_object`,
`read_object_metadata`, and `update_expiry`.

### Object expiry (TTL)

An object may carry an absolute UTC expiry. Expired objects are invisible at once (reads, exists,
listings, and search treat them as missing) and are removed later by a background sweeper. Writes
accept at most one of `ttl_seconds`, `expires_utc` (a `datetime`, naive meaning UTC, or an ISO-8601
string), and `no_expiry`. Overwriting an object replaces its expiry; metadata updates keep it.

```python
from datetime import datetime, timezone
from pepperx import ExpiryCondition

written = client.write_object("sessions", "s-42", b"...", ttl_seconds=600)
print(written.expires_utc)                       # also on read_object(...) and read_object_metadata(...)

client.write_object("reports", "q4.pdf", data, expires_utc=datetime(2027, 1, 1, tzinfo=timezone.utc))

# Change the expiry of an existing object. Returns None when the object is missing or already expired.
result = client.update_expiry("sessions", "s-42", ttl_seconds=3600, condition=ExpiryCondition.IF_GREATER)
print(result.applied, result.previous_expires_utc, result.expires_utc)

client.update_expiry("sessions", "s-42")                 # neither argument: clear it, never expire
client.update_expiry("sessions", "s-42", ttl_seconds=0)  # expire now
```

`ExpiryCondition` mirrors Redis: `ALWAYS` (default), `IF_NO_EXPIRY` (NX), `IF_HAS_EXPIRY` (XX),
`IF_GREATER` (GT), and `IF_LESS` (LT). An object without an expiry counts as expiring at infinity.
`result.applied` is `False` when the condition was not met.

A container can apply a default TTL to every write that does not specify its own expiry:

```python
client.create_container("sessions", default_ttl_seconds=1800)
client.set_container_default_ttl("sessions", 3600)   # None or 0 clears it
client.write_object("sessions", "pinned", b"...", no_expiry=True)  # opt out of the default
```

### User metadata and content headers

A string carries the per-object attributes S3 calls `x-amz-meta-*` and the content headers. They belong to the
object, not to a protocol: what boto3 writes through S3 reads back here, and the other way round.

```python
client.write_object(
    "reports", "2026/q4.pdf", data,
    content_type="application/pdf",
    user_metadata={"owner": "ada", "mtime": "1765530000"},     # names are stored lowercase
    content_disposition='attachment; filename="q4.pdf"',
    content_language="en-US",
    cache_control="max-age=3600",
    expires_header="Thu, 31 Dec 2026 23:59:59 GMT",           # the Expires header text, not the object's expiry
)

read = client.read_object("reports", "2026/q4.pdf")
print(read.user_metadata, read.content_disposition, read.cache_control, read.expires_header)

meta = client.read_object_metadata("reports", "2026/q4.pdf")
print(meta.user_metadata, meta.content_language)
print(meta.checksum_algorithm, meta.checksum_value, meta.checksum_type)   # ChecksumAlgorithm.CRC64NVME by default
print(meta.part_count, meta.etag)                                         # S3 multipart objects only
```

| Field | On `write_object` / `write_object_stream` | On `ObjectReadResult` and `ObjectMetadata` |
|---|---|---|
| User metadata | `user_metadata` (name to value) | `user_metadata` |
| Content headers | `content_disposition`, `content_encoding`, `content_language`, `cache_control` | the same names |
| `Expires` header | `expires_header` (stored verbatim; it does not expire the object, `expires_utc` does) | `expires_header` |
| Checksum | computed by the server (full-object CRC64NVME), or the one an S3 upload sent | `ObjectMetadata.checksum_algorithm` (`ChecksumAlgorithm`), `checksum_value` (base64; a composite one ends `-N`), `checksum_type` (`ChecksumType.FULL_OBJECT` or `COMPOSITE`) |
| Part layout | (S3 multipart uploads) | `ObjectMetadata.part_count` |

- **Headers or JSON.** A write is a raw `PUT` with the attributes as headers (`x-pepperx-user-<name>`,
  `Content-Disposition`, and so on). A header value must be printable US-ASCII, so when a name or value is not
  (for example `{"note": "café"}`), the client sends that write as a JSON `POST /object` with the payload in
  base64 instead, and the value survives. `write_object_stream` reads the stream into memory for that case.
- **Reading non-ASCII values.** REST `GET` returns user metadata as `x-pepperx-user-<name>` headers, and the server
  sends a value that is not printable US-ASCII RFC 2047 encoded (`=?UTF-8?B?...?=`); the client decodes it, so
  `read_object(...).user_metadata` is exact, as `read_object_metadata` and the WebSocket client are. A content header
  that is not US-ASCII arrives encoded the same way and is returned as sent.
- **Bytes as stored.** `content_encoding` only labels the bytes. `read_object` and `read_value` return the stored
  bytes untouched: a body labelled `gzip` comes back compressed, exactly as written (httpx would otherwise decompress
  it, or fail on a body that is not really gzip, so the client reads the raw response).
- **A write replaces them.** Every write sets them from that write alone; an overwrite without them leaves none.
  Metadata and expiry updates keep them. Each version keeps its own (`read_object(..., version_id=...)`), and
  `restore_version` carries them to the new current version.
- **Strings only.** A structured value has none; the server refuses them on a value write (`400`).

### Conditional writes and reads

REST writes take `if_none_match="*"` (create only: a lock) and `if_match` (compare and swap; an ETag quoted or not,
or `"*"` for any current value), with S3 `PutObject`'s results:

```python
from pepperx import ConditionalWriteConflictError, PepperXError, PreconditionFailedError

try:
    client.write_object("app", "lock", b"worker-1", if_none_match="*")
except PreconditionFailedError:
    print("someone else holds the lock")                    # 412

current = client.read_object("app", "counter")
try:
    client.write_object("app", "counter", b"6", if_match=current.etag)
except PreconditionFailedError:
    pass                                                     # 412: the value changed since the read
except ConditionalWriteConflictError:
    pass                                                     # 409: another write committed first; read again and retry
```

- `PreconditionFailedError` (412) and `ConditionalWriteConflictError` (409) are `PepperXError` subclasses with
  `error_type` `PRECONDITION_FAILED` and `CONFLICT`. A 409 on a write without a condition (`no_overwrite=True`)
  stays a plain `PepperXError` with `CONFLICT`.
- `if_match` on a key with no current value raises `PepperXError` with `NOT_FOUND` (404); the write did not happen.
- The client refuses before sending (`ValueError`): `if_none_match` other than `"*"` (the server can never accept an
  ETag there, it would answer `501`), and a condition together with `no_overwrite` (which the server would ignore).

REST reads take `if_none_match`, `if_modified_since`, `if_match`, and `if_unmodified_since` (keyword arguments of
`read_object`, next to `version_id`; dates are sent as HTTP dates, a naive `datetime` meaning UTC):

```python
cached = client.read_object("app", "config.json")
fresh = client.read_object("app", "config.json", if_none_match=cached.etag)
if fresh.not_modified:              # 304: no data; etag, last_modified_utc, and version_id are filled
    data = cached.data
else:
    data = fresh.data

client.read_object("app", "config.json", if_match='"0123..."')    # raises PreconditionFailedError when it differs
```

A `304` is a normal `ObjectReadResult` with `not_modified` True, never `None` and never an exception; every other
read has it False. A missing key is still `None`, whatever the conditions. `AsyncPepperXClient` takes the same
arguments. The WebSocket client takes no conditions (the server has none there).

### Async and WebSockets

```python
import asyncio
from pepperx import AsyncPepperXClient, AsyncPepperXWebsocketClient

async def main():
    async with AsyncPepperXClient("http://127.0.0.1:8000") as client:
        await client.create_container("events")
        await client.write_object("events", "e-1", b"payload")

    async with AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/") as ws:
        # Concurrent calls on one connection are correlated by request id.
        results = await asyncio.gather(*[ws.health() for _ in range(16)])

asyncio.run(main())
```

The WebSocket client also offers `update_expiry`, `read_object_result` (payload plus `extent_id`,
`sha256`, `expires_utc`, `user_metadata`, and the content headers), and the expiry options on `write_object` and
`create_container`. Its `write_object` takes `user_metadata` and the content headers too; they travel as JSON, so
any value survives. WebSockets take no write conditions: `if_match` or `if_none_match` raises `ValueError` before
anything is sent.

`update_object_metadata` changes labels, tags, the metadata object (or clears it with `clear_object=True`), and file
attributes through the `ObjectUpdateMetadata` operation, with the same arguments and `ObjectWriteResult` as the REST
clients; the payload is kept. The key may be `str` or `bytes` (bytes that are not valid UTF-8 travel as
`KeyBase64`), and `version_id` addresses one version: a noncurrent version takes labels and tags only, and
`file_attributes` cannot be combined with `version_id`.

```python
updated = await ws.update_object_metadata("events", "e-1", labels=["processed"], tags={"stage": "done"})
```

### Change notifications

A WebSocket connection can subscribe to object events across the whole cluster: `Written`,
`MetadataUpdated`, `Deleted`, `ExpiryChanged`, `Expired`, and `Modified`. A command that changes a
structured value in place raises `Modified`, with `event.command` naming it and `event.value_type`
and `event.version` set. Snapshots and clones raise `SnapshotCreated`, `SnapshotDeleted`,
`SnapshotRolledBack`, `CloneCreated`, `CloneReady`, and `CloneFailed` for their container. A rename raises one
`Renamed` event, also for a folder with everything under it: `event.key` is the new key and `event.previous_key` the old
one (a folder's keys end in `/`; `event.previous_key_bytes` holds the bytes, also when the old key is not valid UTF-8). A
rename that replaced a target also raises `Deleted` for the target. `event.object_id` is the object's ID, which a rename does not
change (None when it is not known). Every filter is optional. Delivery is at-most-once with no replay, and
subscriptions end when the connection closes.

```python
from pepperx import AsyncPepperXWebsocketClient, ObjectEventType

async with AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/") as ws:
    @ws.on_notification
    def changed(notification):
        event = notification.event
        print(event.event_type.value, event.container_name, event.key, event.expires_utc)

    @ws.on_overflow
    def fell_behind(overflow):
        print(overflow.dropped_events, "events dropped; re-list to resynchronize")

    subscription_id = await ws.subscribe(
        containers=["sessions"],
        key_prefix="s-",
        event_types=[ObjectEventType.EXPIRED, ObjectEventType.DELETED],
    )
    ...
    await ws.unsubscribe(subscription_id)    # or unsubscribe() to end every subscription
```

Callbacks run on the client's receive loop, so keep them short; a coroutine function is scheduled as
a task instead. A callback that raises is logged to the `pepperx` logger and never stops delivery.

To pull rather than push, iterate the client's notification queue. It yields `ObjectNotification`
and `OverflowNotification` items and ends when the connection closes:

```python
async for item in ws.notifications():
    if isinstance(item, ObjectNotification):
        print(item.event.event_type, item.event.key)

item = await ws.next_notification(timeout=5.0)   # None on timeout
```

The queue holds `notification_queue_size` items (default 1000; the oldest is discarded when full).
Pass `notification_queue_size=0` to the constructor when you only use callbacks.

## Data types

A key holds either a string (its bytes, as above) or a structured value: a hash, list, set, sorted
set, stream, JSON document, Bloom or Cuckoo filter, Count-min sketch, Top-K, t-digest, time series,
or vector set. Every client reads and writes structured values as typed envelopes and runs data-type
commands directly, so an application can use hashes or streams without a Redis client.

### Reading and writing values

`read_value` returns a `ValueReadResult`: `value` is the typed envelope (`HashValue`, `ListValue`,
`SetValue`, `SortedSetValue`, `StreamValue`, `JsonValue`, `BloomFilterValue`, `CuckooFilterValue`,
`CountMinSketchValue`, `TopKValue`, `TDigestValue`, `TimeSeriesValue`, or `VectorSetValue`), and a
string key arrives as bytes in `data` instead. `version` changes on every write and is what a
transaction watches. `read_value_as` narrows the result to one class and raises `TypeError` when the
key holds another type.

```python
from pepperx import HashValue, ListValue, SortedSetEntry, SortedSetValue

client.write_value("app", "session:42", HashValue(fields={"user": "ada", "visits": "1"}), ttl_seconds=1800)
client.write_value("app", "board", SortedSetValue(entries=[SortedSetEntry("ada", 120), SortedSetEntry("grace", 99.5)]))

session = client.read_value_as("app", "session:42", HashValue)
print(session.fields, session.field_expires_utc)

result = client.read_value("app", "board", offset=0, count=10)   # page through members
print(result.value_type, result.version, result.member_count, result.value.entries)

for page in client.read_value_pages("app", "big-list", page_size=500):
    print(len(page.value.items))
```

Writing an envelope replaces whatever the key held, of any type, the same way `SET` replaces any
value in Redis. Labels, tags, the metadata object, and expiry work exactly as for `write_object`. An
envelope with no members deletes the key (`result.deleted` is `True`). A plain `write_object`, even
with `content_type="application/json"`, always stores a string.

Notes on the envelope classes:

- Members are in a deterministic order: hash fields and set members by bytes, sorted sets by score
  then member, lists by position, streams by id.
- When any string inside a value is not valid UTF-8, `encoding` is `"Base64"` and every string in it
  is base64 text. `envelope.to_bytes(text)` decodes one.
- `count` is the total member count even when the read was paged or `truncated`.
- Scores may be `math.inf` or `-math.inf`.
- `StreamEntry.fields` is a flat list of field, value pairs (Redis allows repeated names);
  `field_map()` returns a dict.
- Sketches (`BloomFilterValue` and the other probabilistic types) are opaque: `data` is base64, and
  `parameters` and `info` describe them. They can be written back only as a copy of one that was read.
- Vector sets read back the stored (quantized) vectors, so a `Q8` set carries quantization error.

### Commands

`execute_command` runs one data-type command against one key and returns a `CommandReply`, with
helpers `as_integer`, `as_double` (handles `"inf"`), `as_string`, `as_bytes`, `as_boolean`,
`as_array`, and `as_map`. Arguments are strings or numbers. Pass `None` as the key for keyless
commands such as `FT.SEARCH` or `XREADGROUP`, and put extra keys (for `SMOVE`, `LMOVE`, `RENAME`) in
the arguments; they must be in the same container.

```python
reply = client.execute_command("app", "session:42", "HINCRBY", "visits", 1)
print(reply.as_integer())

client.execute_command("app", "session:42", "HEXPIRE", 600, "FIELDS", 1, "cart")
client.execute_command("app", "blob", "SET", "/w==", argument_encoding="Base64")   # binary arguments
```

Lua scripts:

```python
reply = client.eval("app", "return redis.call('incrby', KEYS[1], ARGV[1])", keys=["visits"], arguments=[5])
print(reply.as_integer())
```

`eval` sends the SHA-1 of the script and, when the controller does not know it, the source. `evalsha` sends only the SHA-1 (from
`script_sha1`); an unknown script raises a `CommandError` whose `is_no_script` is true. `fcall` calls a function of a library
loaded over RESP. All three take `read_only=True` for the `_RO` commands. The controller refuses scripts with
`CommandNotAllowedError` unless its setting `Resp.Scripting.AllowOnCommandInterface` is on. See
[REST_API.md](../../docs/REST_API.md#lua-scripts).

For the common operations of each type there is a thin wrapper that returns a typed result:

| Type | Wrappers |
|---|---|
| Strings and keys | `increment`, `key_type` |
| Hash | `hash_set`, `hash_get`, `hash_get_all`, `hash_delete`, `hash_increment_by` |
| List | `list_push`, `list_pop`, `list_range`, `list_length` |
| Set | `set_add`, `set_remove`, `set_members`, `set_is_member` |
| Sorted set | `sorted_set_add`, `sorted_set_increment_by`, `sorted_set_score`, `sorted_set_range`, `sorted_set_rank` |
| Stream | `stream_add`, `stream_range`, `stream_length`, `stream_create_group`, `stream_read_group`, `stream_ack` |
| JSON | `json_set`, `json_get` |
| Bloom filter | `bloom_reserve`, `bloom_add`, `bloom_exists` |
| Time series | `time_series_create`, `time_series_add`, `time_series_range` |
| Vector set | `vector_add`, `vector_similar` |
| Query Engine | `search_index`, `aggregate_index`, `list_indexes`, `index_info` (raw), `search_index_info` (typed) |

```python
client.sorted_set_add("app", "board", {"ada": 120, "grace": 99.5})
top = client.sorted_set_range("app", "board", 0, 2, descending=True)      # [SortedSetEntry(...), ...]

client.stream_create_group("app", "jobs", "workers", "$")
client.stream_add("app", "jobs", {"job": "resize"})
for entry in client.stream_read_group("app", "jobs", "workers", "worker-1", count=10):
    client.stream_ack("app", "jobs", "workers", entry.id)

client.vector_add("app", "docs", "doc:1", [0.12, -0.4, 0.9], {"year": 1999})
matches = client.vector_similar("app", "docs", [0.1, -0.4, 0.8], count=5)   # [VectorMatch(element, score)]
```

The wrappers are the same on every client. On `AsyncPepperXClient` and `AsyncPepperXWebsocketClient`
they return awaitables.

`search_index_info` runs `FT.INFO` and returns a `SearchIndexInfo`: the index name, key type and
prefixes, document and term counts, `indexing` and `percent_indexed` for background indexing, and
the schema as `SearchIndexAttribute` entries (identifier, attribute name, type, keyed `options` such
as `WEIGHT` or `SEPARATOR`, and value-less `flags` such as `SORTABLE` or `NOSTEM`). Every other field
stays in `fields` under Redis's name. On the REST clients, `read_index_info` reads the same report
from `GET /v1.0/containers/{container}/indexes/{name}` and returns None for a missing index.

```python
info = client.search_index_info("app", "idx:products")
ready = not info.indexing
price = info.attribute("price")
sortable = price is not None and price.sortable
```

### Transactions

`execute_transaction` runs a list of commands atomically, as `MULTI`/`EXEC`. With `watch`, the
commands run only if every watched key still has the given version (0 for a key that did not exist);
otherwise `executed` is `False` and `replies` is `None`.

```python
from pepperx import CommandRequest, TransactionRequest, TransactionWatch

stock = client.read_value("shop", "stock:42")
result = client.execute_transaction(
    "shop",
    TransactionRequest(
        watch=[TransactionWatch("stock:42", stock.version)],
        commands=[
            CommandRequest("DECRBY", [1], key="stock:42"),
            CommandRequest("RPUSH", ["order-981"], key="orders"),
        ],
    ),
)
if result.executed:
    print([r.as_integer() for r in result.replies])
```

A command that fails at run time (for example `WRONGTYPE`) has an error reply in its place
(`reply.is_error`, `reply.error_message`) and the later commands still run, as in Redis. A command
that does not parse discards the whole transaction with a `CommandError` starting `EXECABORT`.

### Binary keys and the empty key

A key is a byte string, as in Redis. Every method that takes a key accepts `str` or `bytes`
(`bytearray` and `memoryview` too), and `""` is a valid key:

- A `str` is UTF-8 text. `bytes` that are valid UTF-8 are sent as that text.
- `bytes` that are not valid UTF-8 are sent as base64: `?keyBase64=` on REST object routes and
  `/command`, and `KeyBase64` in JSON bodies, WebSocket envelopes, and `TransactionWatch` entries.
- `""` is the empty key on the command interface (REST `/command` and `/transaction`, WebSocket
  `Command` and `Transaction`), sent as `"Key": ""`. `None` means a keyless command. The SDK never
  turns one into the other.
- Keys must be file paths (F15), so the server refuses the empty key on every protocol. The REST,
  S3, WebSocket, and MCP object operations answer a 400 error whose message is
  `pepperx.EMPTY_KEY_MESSAGE` ("Keys must be file paths, so the empty key is refused on every
  protocol."); a command that writes it fails with `InvalidKey`.

Models that carry a key (`ObjectMetadata`, `ObjectWriteResult`, `ObjectExpiryResult`, `ObjectEvent`,
`TopKeyEntry`, `ValueReadResult`) have `key` and `key_bytes`. For a text key `key` is the text and
`key_bytes` its UTF-8. For a key that is not valid UTF-8 the server sends `Key` null plus
`KeyBase64`, so `key` is `None` and `key_bytes` holds the exact bytes. Pass `key_bytes` back to address
the same object. Time series envelopes have `source_key_bytes` and, on each rule,
`destination_key_bytes`; `SearchIndexInfo` has `prefixes_bytes` alongside `prefixes`.

```python
from pepperx import format_key

key = b"\xff\x00session"
client.write_object("app", key, b"payload")               # PUT ...?keyBase64=%2FwBzZXNzaW9u
for meta in client.enumerate_objects("app").objects:
    print(format_key(meta.key_bytes), meta.key is None)   # "\xff\x00session" True
    client.delete_object("app", meta.key_bytes)

client.execute_command("app", "", "SET", "value of the empty key")
print(client.execute_command("app", "", "GET").as_string())
client.execute_command("app", b"\x80h", "HSET", "f", "v")    # Key travels as KeyBase64
```

Bytes arguments that are not valid UTF-8 switch a command to `ArgumentEncoding: "Base64"` on their
own (string arguments are then sent as base64 of their UTF-8, numbers stay numbers). Replies that
hold binary strings, such as `KEYS` or `SCAN` over binary keys, arrive with `ReplyEncoding: "Base64"`;
read them with `as_bytes`. A Python `str` holding lone surrogates U+DC80..U+DCFF (the
`surrogateescape` form) stands for those bytes, which is also how the server represents such keys
internally. Helpers: `key_to_bytes`, `key_to_base64`, `key_from_base64`, `is_text_key`, and
`format_key` (redis-cli quoted form for display).

## Versioning

A container can keep every version of its objects, as an Amazon S3 bucket does. A container is
`VersioningState.UNVERSIONED` (the default: an overwrite or a delete replaces the object, and every
object is version `"null"`), `ENABLED` (an overwrite keeps the previous version as *noncurrent*, and a
delete without a version ID leaves a *delete marker*, so the key reads as absent but its versions
remain), or `SUSPENDED` (new writes get version `"null"`; kept versions stay). Once versioned, a
container can be suspended but never returned to `UNVERSIONED`. Structured values keep every version
too: each command that changes a hash, list, or other Redis type keeps a copy of the value as it was,
and reading one of those versions by ID returns its JSON envelope, as a read of the current value does.

```python
from pepperx import ContainerRetention, ObjectVersionQuery, PepperXClient, VersioningState

with PepperXClient("http://127.0.0.1:8000") as client:
    client.create_container("docs")
    client.set_container_versioning("docs", VersioningState.ENABLED)

    first = client.write_object("docs", "report.txt", b"draft", content_type="text/plain")
    second = client.write_object("docs", "report.txt", b"final", content_type="text/plain")
    print(first.version_id, second.version_id)              # each write answers its version ID

    for version in client.list_object_versions("docs", "report.txt"):     # newest first
        print(version.version_id, version.is_latest, version.is_delete_marker, version.size_bytes)

    old = client.read_object("docs", "report.txt", version_id=first.version_id)   # b"draft"
    meta = client.read_object_metadata("docs", "report.txt", version_id=first.version_id)

    marker = client.delete_object_with_result("docs", "report.txt")     # leaves a delete marker
    print(marker.delete_marker_created, marker.version_id)
    client.read_object("docs", "report.txt")                            # None: the key reads as absent

    client.delete_object("docs", "report.txt", version_id=marker.version_id)   # undelete: remove the marker
    restored = client.restore_version("docs", "report.txt", first.version_id)  # copy "draft" to a new current version
    print(restored.source_version_id, restored.version_id)

    client.delete_object("docs", "report.txt", version_id=first.version_id)    # remove one version for good

    # Keep 30 days of history, at least the 5 newest noncurrent versions, and drop lone delete markers.
    client.set_container_retention("docs", ContainerRetention(30, 5, True))
```

| Method | What it does |
|---|---|
| `read_container_versioning(name)`, `set_container_versioning(name, state)` | Read or change the state (`GET`/`PUT .../versioning`); `UNVERSIONED` after versioning raises `InvalidVersioningTransitionError` |
| `read_container_retention(name)`, `set_container_retention(name, ContainerRetention)` | Read or replace all three retention values (`GET`/`PUT .../retention`); `None` clears a number |
| `list_versions(container, ObjectVersionQuery)` | One `ObjectVersionPage` (`GET .../versions`): `versions`, `common_prefixes`, `is_truncated`, `next_key_marker`, `next_version_id_marker` |
| `enumerate_versions(container, ObjectVersionQuery)` | The same page with the query in a body (`POST .../versions/enumerate`) |
| `iterate_version_pages(...)`, `iterate_versions(...)` | Every page, or every version, following `next_key_marker` and `next_version_id_marker` |
| `list_object_versions(container, key)` | Every version and delete marker of one key, newest first |
| `read_object`, `read_object_metadata`, `object_exists`, `delete_object`, `update_object_metadata` | Take `version_id` (a version ID from a listing or a write, or `"null"`) |
| `delete_object_with_result(container, key, version_id=None)` | An `ObjectDeleteResult`: `version_id`, `delete_marker_created`, `is_delete_marker` (from `x-pepperx-version-id` and `x-pepperx-delete-marker`) |
| `restore_version(container, key, version_id)` | Copy a version to a new current version: the undo of an overwrite or a delete |

`Container` carries `versioning_state`, the three retention values, and `noncurrent_version_count`,
`noncurrent_bytes`, and `delete_marker_count` (`object_count` and `total_bytes` count current objects
only). `ObjectMetadata` carries `version_id`, `is_latest`, `is_delete_marker`, `version_sequence`, and
`noncurrent_since_utc`; `ObjectWriteResult` and `ObjectReadResult` carry `version_id`. An unknown
version raises `NoSuchVersionError` (404); a delete marker's version ID on a read or a restore raises
`MethodNotAllowedError` (405), while its metadata reads with `is_delete_marker` True. Reading an object
that does not exist still returns `None`. `BackupCreateRequest(include_versions=True)` also backs up
noncurrent versions and delete markers.

The WebSocket client has the same calls (`ContainerVersioningRead`, `ContainerVersioningUpdate`,
`ContainerRetentionRead`, `ContainerRetentionUpdate`, `ObjectVersionList`, `ObjectVersionRestore`, and
`VersionId` on `ObjectRead`, `ObjectReadMetadata`, and `ObjectDelete`); its `list_versions` and
`iterate_versions` also take `key=` to list one key's versions on the server. Its
`delete_object_with_result` also reports `promoted_version_id`, the version that became current. Through
Warden, permanently deleting a version or a delete marker needs `ObjectVersion:Delete`
(`WardenResourceType.OBJECT_VERSION`), and each one is audited as
`WardenAuditEventType.OBJECT_VERSION_DELETED`.

See [examples/versioning.py](examples/versioning.py).

## Backups

A backup references the extents of every object at one point in time, so taking one copies no
payload. Backups are a Durable-mode feature; a Memory-mode controller raises `NotSupportedInModeError`.

```python
from pepperx import BackupCreateRequest, BackupRestoreRequest

backup = client.create_backup(BackupCreateRequest(name="nightly", container="app"))
print(backup.state, backup.object_count)

started = client.create_backup(BackupCreateRequest(container="app"), run_async=True)   # returns at once
print(client.read_backup(started.id).progress)

page = client.list_backups(max_results=100, container="app")
client.restore_backup(backup.id, BackupRestoreRequest(target_container="app-restored"))
client.delete_backup(backup.id)
```

The WebSocket client offers the same calls (without `run_async`).

## Snapshots and clones

A snapshot is a read-only view of one container at one instant: every object, noncurrent version, and delete marker.
Snapshots work in Durable and Memory modes. On a Durable node taking one copies no payload (it holds objects by
reference), and writers wait at most `Snapshots.MaxCaptureStallMs` while the instant is fixed. A snapshot is addressed
by its name or its `snp_` identifier under the container it was taken of, and it outlives the container.

```python
from pepperx import (
    CloneCreateRequest,
    CloneFailedError,
    CloneWaitTimeoutError,
    SnapshotCreateRequest,
    SnapshotListRequest,
    SnapshotObjectListRequest,
    SnapshotRestoreRequest,
    SnapshotScheduleRequest,
)

snap = client.create_snapshot("app", SnapshotCreateRequest(name="before-migration", retention_days=7))
print(snap.state, snap.object_count, snap.as_of_utc)

page = client.list_snapshots("app", SnapshotListRequest(max_results=100))
every = client.list_all_snapshots(containers=["app", "photos"])      # GET /v1.0/snapshots
objects = client.list_snapshot_objects("app", "before-migration", SnapshotObjectListRequest(prefix="2026/"))
old = client.read_snapshot_object("app", "before-migration", "2026/a.txt")   # ObjectReadResult, or None
record = client.read_snapshot_object_metadata("app", "before-migration", "2026/a.txt")

# The same as folders and files, as NFS shows them in .snapshot and SMB as previous versions.
holding = client.list_folder_snapshots("app", "root")                        # or a folder's object ID; newest first
folder = client.list_snapshot_files("app", "before-migration", "2026", max_results=100)
file = client.read_snapshot_file("app", "before-migration", "2026/a.txt")    # by path, or node_id=...; None if missing
data = client.read_snapshot_file_data("app", "before-migration", "2026/a.txt", offset=0, count=4096)

# See what a rollback would change first. Nothing is written.
look = client.preview_snapshot_rollback("app", "before-migration")
print(look.keys_restored, "to restore,", look.keys_deleted, "to delete:", [change.key for change in look.changes or []])

# Put the container back as it was; a safety snapshot is taken first, so this can be undone.
result = client.rollback_snapshot("app", "before-migration")
print(result.keys_restored, result.keys_deleted, result.safety_snapshot_name)
# A large rollback can outlast the client's timeout; the server finishes it all the same, so do not send it again.
if not result.succeeded:                              # 200 even when some keys failed
    print(result.failed, "keys failed:", result.warnings)

# Restore some keys into another container (created when missing). Name keys, keys_base64, or prefix, or all=True.
client.restore_snapshot("app", "before-migration", SnapshotRestoreRequest(keys=["2026/a.txt"], target_container="app-restored"))

# Clone a snapshot, or the container as it is now. Without wait the call returns at once with state COPYING.
client.clone_snapshot("app", "before-migration", CloneCreateRequest(name="app-copy"))
started = client.clone_container("app", CloneCreateRequest(name="app-dev"))
try:
    clone = client.wait_for_clone("app-dev", poll_seconds=1.0, timeout_seconds=1800)
    print(clone.state, clone.percent_complete, client.read_lineage("app").clones)
except CloneFailedError as failed:
    print("copy failed:", failed.clone_error)        # delete the partial container
except CloneWaitTimeoutError as waiting:
    print(waiting)                                    # the copy keeps running on the server

print(client.read_snapshot_space("app").snapshot_exclusive_bytes)

client.put_snapshot_schedule("app", "nightly", SnapshotScheduleRequest(cron="0 2 * * *", keep_daily=7))
plan = client.preview_snapshot_schedule("app", "nightly", SnapshotScheduleRequest(cron="0 2 * * *", keep_daily=2))
print(plan.deleted, "snapshots would go")             # what a change of the rules would delete; saves nothing
client.list_snapshot_schedules("app")
client.delete_snapshot_schedule("app", "nightly")

client.delete_snapshot("app", "before-migration")    # False when there was none
```

Reads return `None` and deletes return `False` when the snapshot, schedule, or container does not exist. The
snapshot errors have their own codes: `ApiError.SNAPSHOT_NOT_FOUND`, `SNAPSHOT_NOT_READY`, `SNAPSHOT_LIMIT_REACHED`,
`SNAPSHOTS_DISABLED`, `CLONE_IN_PROGRESS` (deleting a snapshot a clone still copies from), `CLONE_FAILED` (409),
`CAPTURE_TIMEOUT` (503 with `Retry-After`: writers did not pause within `Snapshots.MaxCaptureStallMs`; retry), and
`CLUSTER_UPGRADE_REQUIRED` (409: an older node refuses the operation). `statistics()` reports the node's totals in
`container_snapshots`.

`wait_for_clone` is the recommended way to wait for a clone: it polls `read_clone` (every `poll_seconds`, default
1.0, for up to `timeout_seconds`, default 1800; None for no limit) and returns the record once it is `READY`. It raises
`CloneFailedError` (`clone` holds the record and `clone_error` the reason; delete the partial container) when the copy
failed, `CloneWaitTimeoutError` (a `TimeoutError` with `container` and the last `clone`) when the time is up (the copy
keeps running), and a `NOT_FOUND` `PepperXError` when the container is not a clone. `wait=True` is bounded by the HTTP
timeout; a failed copy then answers 409 `CloneFailed`, raised as `CloneFailedError` with the record from the error's
`Context`. Clone records carry `percent_complete` (0 to 100).

Rollback and restore return even when some keys failed: check `succeeded` (True only when `failed` is 0). A restore
must name `keys`, `keys_base64`, or `prefix`, or set `all=True`; the server refuses an empty request (including the
default None) with 400. To make the container match the snapshot, roll back instead.

Subscriptions can name `ObjectEventType.SNAPSHOT_CREATED`, `SNAPSHOT_DELETED`, `SNAPSHOT_ROLLED_BACK`,
`CLONE_CREATED`, `CLONE_READY`, and `CLONE_FAILED`. These events set `snapshot_id` (also in `key`, for older clients)
and the snapshot's name in `reason`; on a clone event `container_name` is the clone. `size_bytes` is the snapshot's
total bytes on `SNAPSHOT_CREATED` and the bytes copied on `CLONE_READY` and `CLONE_FAILED`. An event type the SDK does
not know is kept as its string; it is never dropped.

The async client offers the same calls. The WebSocket client has `create_snapshot`, `list_snapshots` (with
`container` None for every container's), `read_snapshot`, `list_snapshot_objects`, and `read_snapshot_object`.

## Storage administration

The sync, async, and WebSocket clients manage where object bytes live: the cluster's controllers and storage nodes, volumes, protection
policies, storage jobs, and rebalance plans. [REST_API.md](../../docs/REST_API.md#storage) explains each of them. In Memory mode the reads
work and every change raises `NotSupportedInModeError`.

```python
from pepperx.models import StorageJobState

health = client.storage_health()
print(f"{health.status.value}: {health.summary}")

for node in client.iterate_storage_nodes():
    print(node.hostname, node.state.value)

drain = client.drain_storage_node("stn_mz1k4c2a_Qh7Tn2LxV9d")
done = client.wait_for_storage_job(drain.id, on_progress=lambda job: print(f"{job.progress}%"))
print("drained" if done.state is StorageJobState.COMPLETED else f"stopped: {done.error}")
```

`wait_for_storage_job` asks every two seconds unless you give `poll_interval` (seconds), and returns the finished job whatever its
state, so check `state`. It raises `TimeoutError` after `timeout` seconds, when you give one.

`enumerate_...` methods return one page and take a query. `iterate_storage_nodes`, `iterate_storage_volumes`,
`iterate_storage_jobs`, `iterate_jobs`, `iterate_rebalance_moves`, `iterate_unreadable_objects`, and `iterate_orphan_shards` read every page; on the async clients use `async for`.

Every background job, whatever its kind (`Backup`, `Clone`, `ContainerDelete`, `Rename`, and the others of `GET /v1.0/admin/jobs/kinds`), is read through the jobs routes under `/v1.0/admin/jobs` (global administrators only).
`list_jobs` sends a `JobQuery` (`kind`, `state`, `container`, `tenant_id`, `parent_job_id`, `schedule_id`, and the paging fields) in
the query string, `enumerate_jobs` sends it as a body, and `iterate_jobs` reads every page. `read_job` reads one (None when there is
none), `cancel_job` cancels one (409 `Conflict` when its kind cannot be cancelled or it has ended), and `retry_job` queues a `FAILED`
one again (409 `Conflict` for any other state). `read_job_summary` returns `pending`, `failed`, `lag_seconds`, and the same for each
kind; `list_job_kinds` lists the kind registry. `list_job_schedules`, `read_job_schedule`, `update_job_schedule` (a
`JobScheduleUpdateRequest`: `enabled`, `interval_seconds` or `cron`, or `reset` alone), and `run_job_schedule` manage the schedules
by identifier or name; `list_liveness_loops` lists the liveness loops of the controller. The async and WebSocket clients have the
same methods.

```python
from pepperx import JobQuery, JobScheduleUpdateRequest, JobState

summary = client.read_job_summary()
if summary.failed:
    for job in client.iterate_jobs(JobQuery(state=JobState.FAILED)):
        client.retry_job(job.id)
client.update_job_schedule("expiry-sweep", JobScheduleUpdateRequest(interval_seconds=600))
run = client.run_job_schedule("expiry-sweep")
```

```python
from pepperx.models import StorageVolumeQuery

for volume in client.iterate_storage_volumes(StorageVolumeQuery(min_fill_percent=80, fullest_first=True)):
    print(volume.path, f"{volume.fill_percent}%")
```

A protection policy says how a container's objects are kept safe. Give a container one when you create it, or later:

```python
from pepperx.errors import PolicyUnsatisfiableError
from pepperx.models import ContainerProtectionRequest, ProtectionPolicyRequest, ProtectionScheme

try:
    policy = client.create_protection_policy(
        ProtectionPolicyRequest(name="archive", scheme=ProtectionScheme.ERASURE_CODING, data_shards=4, parity_shards=2)
    )
    client.create_container("scans", protection_policy_id=policy.id)
    protection = client.set_container_protection(
        "reports", ContainerProtectionRequest(policy_id=policy.id, reprotect=True)
    )
    if protection.reprotect_job_id:
        client.wait_for_storage_job(protection.reprotect_job_id)
except PolicyUnsatisfiableError as error:
    print(error.message)
    print(f"needs {error.required_domains}, has {error.available_domains}")
```

A rebalance plan moves nothing until you execute it:

```python
import time
from pepperx.models import RebalancePlanState

plan = client.create_rebalance_plan(tolerance_percent=5)
while plan.state is RebalancePlanState.PLANNING:
    time.sleep(1)
    plan = client.read_rebalance_plan(plan.id)
if plan.state is RebalancePlanState.READY and plan.total_moves > 0:
    client.execute_rebalance_plan(plan.id)
```

Two calls can lose data and need a confirmation: `retire_storage_node` and `retire_storage_volume` (`confirm_data_loss=True`) when
shards on them were not rebuilt elsewhere, and `purge_orphan_shards(OrphanPurgeRequest(older_than_hours=48, confirm=True))`. Without it they raise
`DataLossConfirmationRequiredError`. After a database restore, rehydrate before you purge.

`read_...` methods return `None` and `delete_protection_policy` returns `False` for an ID that does not exist; the others raise.

## Files

Every container is also a folder tree. The filesystem API ([FILESYSTEM_API.md](../../docs/FILESYSTEM_API.md)) addresses
it by path and by object ID, which stays the same across renames; `"root"` (`FILE_ROOT`) names the root folder. Objects
written over S3 or REST appear here, and files written here read back over every other protocol.

```python
from pepperx import FileAttributesUpdate, FileEntryCreateRequest, FileEntryQuery, FileKind

folder = client.create_directories("shop", "reports/2026")                     # mkdir -p; returns a FileObject
file = client.create_entry("shop", folder.object_id, FileEntryCreateRequest(name="q1.csv", kind=FileKind.FILE))

client.write_file("shop", file.object_id, 0, b"id,sku,qty\n")                  # stable=True: committed on return
client.write_file("shop", file.object_id, 11, b"1,A-100,3\n")
part = client.read_file("shop", file.object_id, offset=11, count=9)
print(part.data, part.eof, part.etag)                                          # b'1,A-100,3' False "c-2"

found = client.resolve_path("shop", "reports/2026/q1.csv")                    # None when a part is missing
client.update_file_attributes("shop", found.object.object_id, FileAttributesUpdate(mode="0600"), if_match=found.object.etag)

for entry in client.iterate_entries("shop", folder.object_id, FileEntryQuery(max_results=100, include_attributes=True)):
    print(entry.name, entry.kind, entry.attributes.size_bytes)                 # follows ContinuationToken

client.rename_path("shop", "reports", "archive")                               # moves the whole folder
with client.open_file("shop", file.object_id) as f:                            # read-only, seekable file-like object
    f.seek(11)
    print(f.read())
client.remove_entry("shop", folder.object_id, "q1.csv", FileKind.FILE)        # False when the name does not exist

with open("archive.zip", "wb") as out:
    for chunk in client.iterate_zip("shop", ["archive"]):                     # raises when the server could not finish it
        out.write(chunk)
status = client.delete_files("shop", ["archive"])                              # a folder with everything in it
status = client.wait_for_file_delete("shop", status.job_id)
print(status.deleted, [(left.path, left.error) for left in status.failures])

client.write_file_by_path("shop", "logs/today.txt", b"hello\n")              # create (with parents) and replace
print(client.read_file_by_path("shop", "logs/today.txt").data)
```

| Method | Does |
|---|---|
| `resolve_path(container, path, follow_symlinks=False)` | A path to its `FileResolution` (`path`, `parent_id`, `name`, `object`), or None |
| `read_file_object`, `update_file_attributes` | Read an object's `FileObject` (None when the ID is stale); change mode, owner, times, or size (truncate or extend), optionally with `if_match` |
| `enumerate_entries`, `iterate_entries` | One page of a folder's `FileEntry` names, or every name across pages |
| `create_entry`, `create_directories` | Create a file, folder, or link (`FileEntryCreateRequest`, `exclusive=False` to accept an existing one); `mkdir -p` |
| `remove_entry(container, parent_id, name, expect_kind=None)` | Remove a name; False when it does not exist. A folder must be empty |
| `delete_files(container, entries)`, `read_file_delete`, `cancel_file_delete`, `wait_for_file_delete` | Delete up to 1000 paths or `FileEntryReference` objects, folders with everything in them. A large delete goes on after the call: wait for it by its `job_id`. `failures` says what was left |
| `iterate_zip(container, entries)` | Files and folders as one zip archive, in chunks (REST only) |
| `rename`, `rename_path`, `link` | Rename or move inside the container (`replace=True` to rename over a name); give a file another name |
| `read_file(container, object_id, offset, count)` | A `FileReadResult` with `data`, `eof`, and `etag`; past the end it is empty with `eof` True; None when the ID is stale |
| `open_file(container, object_id)` | A seekable, read-only file-like object (`FileReader`; `AsyncFileReader` with `await read()` on the async clients) |
| `write_file(container, object_id, offset, data, stable=True)`, `commit_file` | Write up to 64 MiB at an offset; `stable=False` buffers the write on that controller until `commit_file` on the same controller |
| `write_file_by_path`, `read_file_by_path` | The same by path: create the file and its folders, cut it, and write; resolve (following links) and read |

`stable` defaults to True because a buffered write lives on the controller that took it: behind a balancer, a buffered
write and its commit can reach different controllers. Use `stable=False` only when every request reaches one controller.
Names and paths may be `str` or `bytes`; bytes that are not UTF-8 travel as base64. `mode` is a string of octal digits
(`"0644"`) or an int (`0o644`).

`AsyncPepperXClient` and `AsyncPepperXWebsocketClient` have the same methods (`async for` over `iterate_entries`); over
WebSockets they are the `File*` operations, with bytes in `DataBase64`.

The filesystem errors raise subclasses of `PepperXError`: `StaleObjectError` (404; the ID names nothing now, resolve the path
again; `object_id`), `LockConflictError` (409; `holder` is a `FileLockHolder` with `client_id`, `owner`, `offset`, and
`length`), `ShareModeConflictError` and `TooManyLinksError` (409), and `WriteBufferFullError` (503; `retry_after` in
seconds), as well as the file-path errors below.

## Key renames and file-path errors

From 0.7.0 every key must also be a file path. The 0.7.0 migration renames the keys that cannot be (an empty part, a leading `/`, a
`.` or `..` part, a NUL byte, a part over 255 bytes, a file and folder clash, or a taken target) and records each rename. The REST
clients list the records ([Key renames](../../docs/REST_API.md#key-renames)); a Memory-mode node lists none:

```python
from pepperx import KeyRenameQuery, KeyRenameRule

page = client.enumerate_key_renames(KeyRenameQuery(container="shop", rule=KeyRenameRule.NUL_BYTE))
for rename in client.iterate_key_renames(KeyRenameQuery(container="shop")):
    print(rename.old_key or "base64:" + rename.old_key_base64, "->", rename.new_key, rename.rule)
csv = client.export_key_renames_csv(KeyRenameQuery(container="shop"))  # header row first (KEY_RENAMES_CSV_HEADER), unpaged
```

`export_key_renames_csv` applies `container`, `rule`, `created_after_utc`, and `created_before_utc` and ignores paging.
`AsyncPepperXClient` has the same three methods.

The file-path errors raise subclasses of `PepperXError`: `InvalidKeyError` (400; `key`, `reason` as `InvalidKeyReason`, and
`part` from the error's `Context`), `AlreadyExistsError`, `NotADirectoryError`, `IsADirectoryError`, `NotAFileError`,
`RenameCycleError`, and `NameCaseConflictError` (409 each). `IsADirectoryError` and `NotADirectoryError` also subclass the
built-in exceptions of the same names, so `except IsADirectoryError` catches them either way.

## NFS exports

Both REST clients manage the controller's NFS exports (`/v1.0/admin/nfs/exports`, see the NFS exports section of
[docs/REST_API.md](../../docs/REST_API.md)). An export publishes a folder of a container, the root by default, to clients in
the given networks, which mount `host:/{name}`. The export holds the folder's object ID, so it follows a later rename.

```python
from pepperx import NfsExportQuery, NfsExportRequest, NfsSquash

export = client.create_nfs_export(
    NfsExportRequest(
        name="shop",
        container_name="shop",
        path="",  # the container root
        client_networks=["10.0.4.0/24"],
        squash=NfsSquash.ROOT,  # the default; NONE and ALL are the others
    )
)
for warning in export.warnings or []:
    print(warning)  # for example, NFS is off

page = client.enumerate_nfs_exports(NfsExportQuery(container_name="shop"))
for each in client.iterate_nfs_exports(NfsExportQuery(prefix="shop")):
    print(each.name)

change = NfsExportRequest.from_export(client.read_nfs_export(export.id))  # read is None when missing
change.read_only = True
export = client.update_nfs_export(export.id, change)  # full replace
deleted = client.delete_nfs_export(export.id)  # False when it did not exist
```

| Method | Route |
|---|---|
| `create_nfs_export(request)` | `POST /v1.0/admin/nfs/exports`; the answer carries `warnings` |
| `enumerate_nfs_exports(query)`, `iterate_nfs_exports(query)` | `POST .../enumerate` (`max_results`, `skip`, `continuation_token`, `container_name`, `prefix`); ordered by name |
| `read_nfs_export(id)` | `GET .../{id}`; None on 404 |
| `update_nfs_export(id, request)` | `PUT .../{id}`, a full replace; start from `NfsExportRequest.from_export` |
| `delete_nfs_export(id)` | `DELETE .../{id}`; False on 404 |

`AsyncPepperXClient` has the same methods as coroutines (`iterate_nfs_exports` is an async iterator). Every field of
`NfsExportRequest` is sent: `path` `""`, `read_only` False, `squash` `NfsSquash.ROOT`, `anonymous_uid` and `anonymous_gid`
65534 (0 to 4294967294, `NFS_MAX_ID`; outside that the call raises `ValueError`), `require_tls` False by default. `warnings`
(create and update only, otherwise None) says when NFS is off on the controller, when `0.0.0.0/0` or `::/0` lets any address
mount, and when `squash` is `NONE`. `last_client_address` and `last_client_utc` are the last client that mounted. Errors: an
empty or invalid field is a `PepperXError` with `ApiError.BAD_REQUEST` (400; the body's `Context.Field` names it), a missing
container or folder `NOT_FOUND` (404), a taken name or `require_tls` without an `Nfs.Tls` certificate `CONFLICT` (409), and a
`path` that names a file `NotADirectoryError` (409).

### NFS settings

`ServerSettings.nfs` is the `Nfs` block of the settings: hostname, ports, versions, `tls`, grace period, limits, and
`proxy_protocol`. It never holds the file handle secret, which is set only in the controller's environment
(`PEPPERX_NFS_FILE_HANDLE_SECRET`). `protocols` lists `NFS` with scheme `nfs`. `SettingsUpdateRequest` takes the fields below.
`nfs_grace_period_seconds`, `nfs_snapshot_directory`, and `nfs_server_hostnames` apply at once, the others at the next start; an empty string clears a TLS file.

`nfs_enabled`, `nfs_hostname`, `nfs_port`, `nfs_mount_port`, `nfs_lock_manager_port`, `nfs_rpc_bind_port`,
`nfs_nsm_port`, `nfs_enable_nsm_udp`, `nfs_server_hostnames`, `nfs_enable_v3`, `nfs_enable_v40`, `nfs_enable_v41`,
`nfs_enable_v42`, `nfs_tls_pem_certificate_file`, `nfs_tls_pem_private_key_file`, `nfs_tls_required`,
`nfs_grace_period_seconds`, `nfs_snapshot_directory`, `nfs_proxy_protocol_enabled`, `nfs_trusted_proxies`,
`nfs_proxy_protocol_header_timeout_ms`, `nfs_max_connections`, `nfs_max_io_bytes`.

`ServerSettings.files` is the `Files` block ([docs/STORAGE.md](../../docs/STORAGE.md#files-settings)), changed with the fields below.
`files_rename_workers` and `files_deferred_delete_workers` apply at the next start, the others at once. The two modes are numbers, not octal strings:
0644 is `0o644`.

`files_piece_bytes`, `files_inline_max_bytes`, `files_manifest_checkpoint_every`, `files_default_file_mode`,
`files_default_directory_mode`, `files_default_uid`, `files_default_gid`, `files_feature_check_interval_seconds`,
`files_entry_cache_entries`, `files_write_back_max_bytes`, `files_write_back_max_age_ms`,
`files_compaction_max_bytes_per_second`, `files_lock_lease_seconds`, `files_rename_batch_keys`,
`files_rename_workers`, `files_deferred_delete_interval_seconds`, `files_deferred_delete_batch_size`,
`files_deferred_delete_workers`, `files_max_symlink_depth`, `files_max_link_count`, `files_enforce_mode_bits`.

## File sharing

SMB shares and SMB accounts of the controller (`/v1.0/admin/smb/shares` and `/v1.0/admin/smb/accounts`, see
[docs/SMB.md](../../docs/SMB.md)). They work whether or not `Smb.Enabled` is set; a change reaches this controller's listener
at once. Shares are addressed by ID (`shr_...`), accounts by name, ignoring case.

```python
from pepperx import SmbAccountRequest, SmbEncryption, SmbShareQuery, SmbShareRequest

alice = client.create_smb_account(
    SmbAccountRequest(name="alice", uid=1000, gid=1000, groups=[2000], password="correct horse battery")
)
share = client.create_smb_share(
    SmbShareRequest(
        name="shop",
        container_name="shop",
        path="",                                    # the container root; a folder follows renames
        client_networks=["10.0.4.0/24"],
        accounts=["alice"],                         # None: every account
        encryption=SmbEncryption.REQUIRED,
    )
)
for warning in share.warnings or []:                # SMB off, guests off, Memory mode
    print(warning)

print(client.generate_smb_account_password("alice").password)   # shown this once
client.set_smb_account_password("alice", "another long password")

for item in client.iterate_smb_shares(SmbShareQuery(container="shop")):
    print(item.name, item.path, item.last_client_address)
```

| Method | Does |
|---|---|
| `create_smb_share`, `update_smb_share(id, request)` | Create a share; replace the whole share (a field left at its default takes that default) |
| `enumerate_smb_shares`, `iterate_smb_shares` | One page, or every share across pages; `SmbShareQuery(container=, prefix=)`, ordered by name |
| `read_smb_share(id)`, `delete_smb_share(id)` | None and False on 404; deleting leaves the files |
| `create_smb_account`, `update_smb_account(name, request)` | Create an account; replace `uid`, `gid`, and `groups` (the password stays; `password` is refused) |
| `enumerate_smb_accounts`, `iterate_smb_accounts` | One page, or every account; `SmbAccountQuery(source=SmbAccountSource.API, prefix=)` |
| `read_smb_account(name)`, `delete_smb_account(name)` | None and False on 404 |
| `set_smb_account_password(name, password)`, `generate_smb_account_password(name)` | An `SmbAccountPasswordResult`; `password` is set only when generated |

Neither the password nor its NT one-way function value is ever returned: an account shows `has_password` and
`password_set_utc`. Accounts from `Smb.Accounts` list with `source` `SmbAccountSource.SETTINGS`; changing or deleting one
raises `PepperXError` with 409 `Conflict`. A `path` that names a file raises `NotADirectoryError`. `AsyncPepperXClient` and
`AsyncPepperXWebsocketClient` have the same methods; over WebSockets they are the `SmbShare*` and `SmbAccount*` operations with
the share ID or account name in `Key`.

`ServerSettings.smb` is the `Smb` block of the settings (never the account key), and `protocols` lists `SMB` with scheme
`smb`. `SettingsUpdateRequest` takes `smb_enabled`, `smb_port`, `smb_min_dialect`, `smb_max_dialect`, `smb_server_name`,
and `smb_max_connections` (at the next start) and `smb_allow_guest`, `smb_previous_versions`, `smb_guest_uid`, `smb_guest_gid`,
`smb_max_credits`, and `smb_min_account_password_length` (live).

## Open files and locks

The files that NFS and SMB clients have open and the byte ranges they have locked (`/v1.0/admin/files/holds`), on every
controller and on Warden's file servers. Release what a client left behind when it is gone for good: nothing checks that
it is, and a client that is still there loses its lock or open file without being asked.

```python
from pepperx import FileHoldKind, FileHoldQuery, FileHoldReleaseRequest

for hold in client.iterate_file_holds(FileHoldQuery(kind=FileHoldKind.LOCK, containers=["shop"])):
    print(hold.path, "locked by", hold.client_name, "since", hold.since_utc, hold.id)

result = client.release_file_holds(FileHoldReleaseRequest(id=hold_id, reason="build-07 was replaced"))
for item in result.items:
    print(item.hold.path, item.outcome, item.message)

client.release_file_holds(FileHoldReleaseRequest(client_id=client_id))   # everything it holds; containers= limits it
```

| Method | Purpose |
|---|---|
| `enumerate_file_holds`, `iterate_file_holds` | One page, or all; `FileHoldQuery(kind=, protocol=, client_id=, node_id=, containers=)`, the oldest first |
| `release_file_holds(request)` | A `FileHoldReleaseResult`; exactly one of `id` and `client_id`; raises `PepperXError` on 404 |

A release takes up to about 10 seconds when another controller or a Warden serves the client. An item that is still
`PENDING` then is released by that server when it can. `AsyncPepperXClient` and `AsyncPepperXWebsocketClient` have the same
methods; over WebSockets they are the `FileHoldEnumerate` and `FileHoldRelease` operations.

## Server mode and memory

A controller runs in Durable mode (PostgreSQL and storage nodes) or Memory mode (process memory only; data
is lost when the process stops). `health_info()` and `statistics()` report it:

```python
from pepperx import ServerMode

if client.server_mode() is ServerMode.MEMORY:
    stats = client.statistics().memory
    print(stats.used_bytes, "of", stats.max_memory_bytes, "bytes, policy", stats.eviction_policy)
```

`memory_statistics()` (`GET /v1.0/admin/memory`) and `top_keys(count, container, value_type)`
(`GET /v1.0/admin/memory/top-keys`), and the WebSocket client's `memory_statistics()` and `top_keys()`
(the `Memory` and `MemoryTopKeys` operations), work in either mode. A Durable controller answers without
an error: the result has `applicable` False, zero counters, and no keys, because Durable mode has no
memory limit. Check `applicable` before reading the numbers. Restarting a Memory-mode controller discards
its data, so `client.restart()` raises `DataLossConfirmationRequiredError` unless you pass
`confirm_data_loss=True`.

`update_memory()` changes a Memory-mode controller's limit, eviction policy, or sampling at once, as Redis
`CONFIG SET` does (REST `PUT /v1.0/admin/memory`, WebSocket `MemoryUpdate`). A Durable controller raises
`NotSupportedInModeError`.

```python
from pepperx import MemoryUpdateRequest

after = client.update_memory(MemoryUpdateRequest(eviction_policy="allkeys-lru"))
```

### Settings

`read_settings()` returns the controller's settings, including the `memory`, `structured_values`, and
`resp_data_types` blocks. `update_settings()` applies a partial update and saves it to the controller's
settings file; only the fields you set are sent. The result lists what took effect at once in
`applied_live` and what waits for the next start in `restart_required` (both by settings-file path,
such as `Storage.Memory.EvictionPolicy`). `warnings` carries only the data-loss notice of a mode
switch. `mode` is the mode in the settings file, which can differ from the running mode until the
controller restarts.

```python
from pepperx import SettingsUpdateRequest

updated = client.update_settings(SettingsUpdateRequest(resp_notify_keyspace_events="KEA", memory_lock_stripes=8192))
print(updated.applied_live, updated.restart_required)
```

#### For the whole cluster

`update_cluster_settings()` gives settings one value for every controller, also for those that start later. `cluster` in the
result says what became of the change on each. `read_cluster_settings()` returns the same `ClusterSettings` later; its
`settings` are keyed by the server's names (`DistributedRepairConcurrency`). `release_cluster_setting()` takes that name or the
field name (`distributed_repair_concurrency`), lets each controller have its own value again, and returns None when the setting
was not set for the cluster. Until then `update_settings()` with another value raises a `PepperXError` with `error_type`
`CONFLICT`; `ServerSettings.set_for_cluster` lists the names. A Memory-mode controller raises `NotSupportedInModeError`. A state
that the SDK does not know stays its string. The async client has the same methods.

```python
result = client.update_cluster_settings(SettingsUpdateRequest(distributed_repair_concurrency=8))
for controller in result.cluster.controllers:
    print(controller.hostname, controller.state, controller.error)

cluster = client.read_cluster_settings()
print(cluster.revision, cluster.settings["DistributedRepairConcurrency"])

client.release_cluster_setting("distributed_repair_concurrency")
```

`statistics()` also reports `keys_by_type` and a `snapshots` section (structured-value snapshot lag
and counters; `applicable` is False on a Memory-mode controller).

## Errors

Every error is a `PepperXError` with `error_type` (an `ApiError`) and `status_code`. The data-type
classifications raise a subclass, so you can catch exactly what you handle:

| Exception | `ApiError` | Status | When |
|---|---|---|---|
| `InsufficientStorageError` | `INSUFFICIENT_STORAGE` | 507 | Memory mode: the memory limit is reached and nothing can be evicted. Otherwise no volume has room |
| `StorageUnavailableError` | `STORAGE_UNAVAILABLE` | 503 | Too few storage nodes can be reached to read or write the object now. Try again later |
| `PolicyUnsatisfiableError` | `POLICY_UNSATISFIABLE` | 409 | A protection policy needs more failure domains than there are; `policy_name`, `failure_domain_level`, `required_domains`, and `available_domains` say what is missing |
| `NotSupportedInModeError` | `NOT_SUPPORTED_IN_MODE` | 409 | Backups, rehydrate, or a storage change in Memory mode; changing memory settings (`PUT /v1.0/admin/memory`) on a Durable controller |
| `DataLossConfirmationRequiredError` | `DATA_LOSS_CONFIRMATION_REQUIRED` | 409 | Restarting a Memory-mode controller, retiring a storage node or volume whose data is not rebuilt, or purging orphan shards, without confirmation |
| `InvalidValueEnvelopeError` | `INVALID_VALUE_ENVELOPE` | 400 | A malformed envelope; `json_path` names the spot, for example `$.Value[0].Score` |
| `CommandError` | `COMMAND_ERROR` | 400 | A Redis error from a command; `redis_message` is the Redis text, for example `WRONGTYPE ...` |
| `InvalidVersioningTransitionError` | `INVALID_VERSIONING_TRANSITION` | 400 | Returning a versioned container to `Unversioned` |
| `NoSuchVersionError` | `NO_SUCH_VERSION` | 404 | The key has no version with that version ID |
| `MethodNotAllowedError` | `METHOD_NOT_ALLOWED` | 405 | Reading or restoring a delete marker's version ID |
| `PreconditionFailedError` | `PRECONDITION_FAILED` | 412 | A conditional write or read whose condition did not hold |
| `ConditionalWriteConflictError` | `CONFLICT` | 409 | A conditional write lost a race to another write; read again and retry |
| `CommandNotAllowedError` | `COMMAND_NOT_ALLOWED` | 400 | Blocking, pub/sub, connection, server, or transaction-control commands, which run only over RESP, or a script on a controller that does not allow scripts here |
| `StaleObjectError` | `STALE_OBJECT` | 404 | A filesystem object ID that no longer names anything; resolve the path again |
| `LockConflictError` | `LOCK_CONFLICT` | 409 | A file client holds an overlapping byte-range lock; `holder` says who |
| `ShareModeConflictError` | `SHARE_MODE_CONFLICT` | 409 | A file client holds the name open with a share mode that refuses the operation |
| `TooManyLinksError` | `TOO_MANY_LINKS` | 409 | The file already has the most names it can have |
| `WriteBufferFullError` | `WRITE_BUFFER_FULL` | 503 | The controller's write-back buffer is full; retry after `retry_after` seconds |

```python
from pepperx import CommandError, InvalidValueEnvelopeError

try:
    client.list_push("app", "session:42", ["x"])
except CommandError as exc:
    print(exc.redis_message)          # WRONGTYPE Operation against a key holding the wrong kind of value
```

## Analytics

The controller's built-in analytics (see [ANALYTICS.md](../../docs/ANALYTICS.md)): request counts, errors,
throughput, and latency split into time to first byte and total, for every protocol, plus gauges,
slow requests, and top keys. `PepperXClient` and `AsyncPepperXClient` have `analytics_series`,
`analytics_breakdown`, `analytics_histogram`, `analytics_gauges`, `analytics_live`,
`analytics_slow_requests`, `analytics_top_keys`, `analytics_catalog`, and `reset_analytics(confirm)`.
`AsyncPepperXWebsocketClient` has the same reads through the `Analytics` operation; reset is REST
only.

Each read takes an optional `AnalyticsQuery`: `range` (`AnalyticsRange.HOUR`, `DAY`, `WEEK`, `MONTH`)
or `from_utc` and `to_utc`, `bucket_minutes`, filters (`protocols`, `operations`, `container`, `node`,
`status_class`, `exclude_status`), `group_by`, `top`, `latency` (`TTFB` or `TOTAL`), and `exclude_blocking`. Enum
arguments also accept their wire strings (`"hour"`, `"p99"`). Every windowed response carries `mode`,
`from_utc`, `to_utc`, `bucket_minutes`, `resolution`, `partial`, and `nodes`.

Watch your traffic:

```python
from pepperx import (
    AnalyticsGroupBy, AnalyticsMetric, AnalyticsOrderBy, AnalyticsQuery, AnalyticsRange, PepperXClient,
)

with PepperXClient("http://127.0.0.1:8000") as client:
    # Requests per protocol over the last hour, one point per minute
    requests = client.analytics_series(
        AnalyticsMetric.REQUESTS, AnalyticsQuery(range=AnalyticsRange.HOUR, group_by=AnalyticsGroupBy.PROTOCOL)
    )
    print(requests.totals.count, "requests, peak", requests.totals.peak_requests_per_second, "/s")
    for series in requests.series:
        print(series.name, sum(p.count for p in series.points))

    # The slowest operations of the day by p99 time to first byte
    slowest = client.analytics_breakdown(
        AnalyticsGroupBy.OPERATION, AnalyticsQuery(range="day"), order_by=AnalyticsOrderBy.P99, limit=5
    )
    for row in slowest.rows:
        print(row.protocol, row.operation, row.ttfb.p99_ms if row.ttfb else None, "ms to first byte")

    # Hot keys; applicable is False when Analytics.CaptureKeys is off
    hot = client.analytics_top_keys(limit=10)
    for key in hot.keys:
        print(key.container_name, key.key if key.key is not None else key.key_bytes, key.estimated_count)
```

Top keys, slow requests, and the live upload list carry `key` and `key_base64` (a key that is not
valid text has `key` None), and `key_bytes` returns the key's bytes either way. Enum values the SDK
does not know read as None instead of failing. The settings block is `ServerSettings.analytics`
(`AnalyticsSettings`), and `SettingsUpdateRequest` has the flat fields `analytics_enabled` through
`analytics_capture_clients`:

```python
updated = client.update_settings(SettingsUpdateRequest(analytics_capture_keys=False))
print(updated.applied_live)          # ['Analytics.CaptureKeys']
```

## Authenticating through Warden

PepperX.Warden adds authentication, roles, and tenants in front of PepperX. A client sends no
credentials unless you ask it to; pass `auth` (a `PepperXAuth`, or the keyword arguments to build one) to turn it on:

```python
from pepperx import AsyncPepperXWebsocketClient, PepperXClient

# A user session: signs in with POST /v1.0/token and refreshes before the token expires.
client = PepperXClient("http://127.0.0.1:8000", auth={"email": "ada@example.com", "password": password, "tenant_id": tenant_id})

# Other modes.
{"token": token, "tenant_id": tenant_id}                                       # fixed bearer token
{"access_key": ak, "secret_key": sk, "exchange": True}                         # credential exchanged for a session
{"access_key": ak, "secret_key": sk, "tenant_id": tenant_id}                   # x-access-key and x-secret-key
{"access_key": ak, "secret_key": sk, "tenant_id": tenant_id, "sign": True}     # HMAC-SHA256 signed requests

# The WebSocket client can share the REST client's session; credentials travel as upgrade headers
# (or as access_token in the query with token_in_query=True).
ws = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/", auth=client.auth)
```

`tenant_id` is sent as `x-tenant-guid`. Token helpers call Warden's token routes directly:
`issue_token`, `issue_credential_token`, `refresh_token`, `revoke_token`, `validate_token`,
`token_details`, `who_am_i`, and `logout`. `signature_headers` and `canonical_for_url` expose the
signing function on its own; it matches Warden's signer byte for byte (checked against
`sdk/fixtures/auth/signing-vectors.json`, which Warden's test suite generates).

Warden writes its enums in camelCase (`"administrator"`, `"tenant"`). `TokenResult`, `TokenDetails`, and
`TokenPermission`, and the audit record's and session's `auth_scheme`, `authentication_result`,
`authorization_result`, and `resource_type`, parse them into the `Warden*` enums in any case
(`WardenPrincipalType`, `WardenAuthScheme`, `WardenAuthenticationResult`, `WardenAuthorizationResult`, and the
rest); a value the SDK does not know stays the raw string. Compare with the enum members
(`WardenPrincipalType.ADMINISTRATOR`), not with `"Administrator"`.

## Managing Warden

`WardenManagementClient` (and `AsyncWardenManagementClient`, the same surface with `await` and
`async for`) talks to Warden's management port. It takes the same `auth` as the other clients, with
its token routes on the management port, or an admin API key (`x-api-key`, management port only):

```python
from pepperx import WardenManagementClient

# The bootstrap administrator signs in without a tenant. admin@pepperx / password are Warden's public
# development defaults: change the password in production.
warden = WardenManagementClient("http://127.0.0.1:9000", auth={"email": "admin@pepperx", "password": "password"})

# Or an admin API key from Warden's settings (not together with auth).
warden = WardenManagementClient("http://127.0.0.1:9000", api_key=admin_key)

print(warden.health().status, warden.ready().ready, warden.who_am_i().principal_type)
```

System collections hang off the client (`accounts`, `administrators`, `tenants`, `audit`,
`request_history`); a tenant's collections hang off `warden.tenant(tenant_id)`: `users`,
`credentials`, `sessions`, `roles`, `permissions`, `role_permission_maps`, `user_role_assignments`,
`user_role_maps`, `credential_scope_assignments`, `audit`, `containers`, `protection_policies`,
`kerberos_realms`, and `file_protocols` (see [NFS through Warden](#nfs-through-warden)). Records, requests, and
queries are typed and named `Warden...`; a request sends only the fields you set, so an update
changes only those.

```python
from pepperx import (
    WardenCredentialRequest, WardenCredentialScopeAssignmentRequest, WardenTenantRequest,
    WardenUserRequest, WardenUserRoleAssignmentRequest,
)

tenant = warden.tenants.create(WardenTenantRequest(name="acme"))
acme = warden.tenant(tenant.id)
user = acme.users.create(WardenUserRequest(email="ada@acme.test", password=password, first_name="Ada"))
acme.user_role_assignments.create(
    WardenUserRoleAssignmentRequest(user_id=user.id, role_name="TenantAdmin", resource_scope="tenant")
)
acme.users.update(user.id, WardenUserRequest(first_name="Augusta"))
print(acme.users.permissions(user.id).roles)
```

Every collection has `list(query)` (`GET` with query parameters), `enumerate(query)` (`POST
.../enumerate` with a body), and `all(query)`, which yields every record by following continuation
tokens. `read(id)` returns None when the record does not exist; `create`, `update`, and `delete`
raise on errors, a missing record included.

```python
from pepperx import WardenEnumerationQuery

page = acme.users.list(WardenEnumerationQuery(max_results=2))
while True:
    print([u.email for u in page.objects])
    if page.end_of_results or not page.continuation_token:
        break
    page = acme.users.enumerate(WardenEnumerationQuery(max_results=2, continuation_token=page.continuation_token))

emails = [u.email for u in acme.users.all()]
```

A credential's secret key is shown once, when it is created or rotated; afterwards only
`secret_key_last4` is returned. A credential needs a scope assignment (and its owner's rights) to do
anything:

```python
secret = acme.credentials.create(WardenCredentialRequest(user_id=user.id, name="ci", auth_mode="signedRequest"))
acme.credential_scope_assignments.create(
    WardenCredentialScopeAssignmentRequest(credential_id=secret.credential.id, role_name="TenantAdmin", resource_scope="tenant")
)
store = PepperXClient(
    "http://127.0.0.1:8000",
    auth={"access_key": secret.credential.access_key, "secret_key": secret.secret_key, "tenant_id": tenant.id, "sign": True},
)
rotated = acme.credentials.rotate(secret.credential.id)   # the old secret stops working
```

Nukes delete everything a tenant or user owns. A tenant nuke takes the tenant ID a second time as
the confirmation, which the client never fills in for you; it is for system administrators only. A
user nuke needs a system administrator or one of the tenant's `is_tenant_admin` users.

```python
acme.users.nuke(user.id)                                  # with its credentials, sessions, and assignments
result = warden.tenants.nuke(tenant.id, confirm=tenant.id)
print(result.containers_deleted, result.users_deleted)
```

Only system administrators (an administrator, an admin API key, or a user with `is_admin`) may set
a user's `is_admin`. `is_tenant_admin` may be set by system administrators and by the tenant's own
`is_tenant_admin` users; the `TenantAdmin` role is not enough, and a credential never inherits
either flag.

Management errors raise `WardenError`, a `PepperXError` with `code` (Warden's error string, such as
`AuthorizationDenied`, `Protected`, or `ConfirmationRequired`), `status_code`, `error_type` from the
status (`FORBIDDEN` for 403, `NOT_FOUND`, `CONFLICT`, and so on), `message`, `request_id`,
`trace_id`, and the raw `details`. A partial tenant nuke raises `WardenError` with code
`TenantNukeIncomplete` and the partial result in `nuke_result`; run the nuke again to finish.

```python
from pepperx import ApiError, WardenError

try:
    acme.users.delete(user_id)
except WardenError as exc:
    if exc.error_type == ApiError.FORBIDDEN:
        print(exc.code, exc.details)
```

`WardenError.field_errors` maps each refused field to its message when Warden lists them in `details` (an
`InvalidSettings` answer), for example `{"DataPlane.S3Protocol.BaseDomains": "... is not a domain name ..."}`.

The S3 data plane's settings (`dataPlane.s3Protocol`) have a typed model. They apply live:

```python
from pepperx import WardenS3ProtocolSettings

s3 = warden.get_s3_settings()
print(s3.regions, s3.base_domains, s3.post_object_enabled, s3.max_presigned_expiry_seconds)

# Sends {"dataPlane": {"s3Protocol": {...}}} with only the fields you set.
result = warden.update_s3_settings(WardenS3ProtocolSettings(base_domains=["s3.example.com"], post_object_enabled=False))
print(result.applied_live, result.restart_required, result.warnings, result.persisted)

try:
    warden.update_s3_settings(WardenS3ProtocolSettings(base_domains=["bad domain!"]))
except WardenError as exc:
    print(exc.code, exc.field_errors)        # InvalidSettings {'DataPlane.S3Protocol.BaseDomains': '...'}

print(warden.get_overridden_fields())         # settings an environment variable overrides
```

`WardenS3ProtocolSettings` has `regions`, `service`, `clock_skew_seconds`, `max_presigned_expiry_seconds`,
`list_buffer_limit_bytes`, `error_buffer_limit_bytes`, `delete_objects_body_limit_bytes`, `base_domains`, and
`post_object_enabled`. Tenants carry `s3_base_domain` and `rest_base_domain`.

Audit queries filter by `protocol`, `request_type` (exact: the logical operation every protocol shares, so an S3
bucket creation is `ContainerCreate` and a `PutObject` is `ObjectWrite`), and `status_code`, on both `list` (query
parameters) and `enumerate` (body):

```python
from pepperx import WardenAuditQuery, WardenProtocol

page = acme.audit.list(WardenAuditQuery(protocol=WardenProtocol.S3, request_type="ContainerCreate", status_code=200))
denied = acme.audit.enumerate(WardenAuditQuery(protocol="S3", request_type="ObjectWrite", status_code=403))
```

Warden audits the data-plane decisions it denies and container lifecycle events, not every permitted request: a
successful S3 `PutObject` leaves no audit record, while a denied one is audited as
`ObjectWrite` with status 403.

### NFS through Warden

Warden can terminate NFS (v3, v4.0, v4.1, v4.2) for a tenant's containers. AUTH_SYS alone is never accepted: a client
authenticates with mutual TLS (a client certificate registered on a credential) or Kerberos (a realm the tenant
registers, a service keytab, and principals mapped to users). A tenant turns NFS on with its file-protocol settings:

```python
from pepperx import (
    WardenClientCertificateRequest, WardenKerberosPrincipalMapRequest, WardenKerberosRealmRequest,
    WardenNfsTenantSettingsRequest, WardenTenantFileProtocolsRequest,
)

settings = acme.file_protocols.get()
print(settings.nfs.enabled, settings.nfs.tls, settings.nfs.kerberos_flavors, settings.system.nfs_hostnames)
acme.file_protocols.update(WardenTenantFileProtocolsRequest(
    nfs=WardenNfsTenantSettingsRequest(enabled=True, tls="allowed", kerberos="allowed", kerberos_minimum_flavor="krb5i")
))

# Mutual TLS: register the client's certificate (never its private key) on a credential.
certificates = acme.credentials.certificates(secret.credential.id)
cert = certificates.create(WardenClientCertificateRequest(certificate_pem=pem, name="build host"))
certificates.update(cert.id, WardenClientCertificateRequest(active=False))   # name and active only

# Kerberos: register the realm, upload the nfs/<host>@REALM keytab, map principals to users.
realm = acme.kerberos_realms.create(WardenKerberosRealmRequest(realm="CORP.EXAMPLE", kdcs=["kdc1.corp.example"]))
realm = acme.kerberos_realms.upload_keytab(realm.id, open("nfs.keytab", "rb").read())   # sent as keytabBase64
print(realm.has_keytab, [e.principal for e in realm.keytab_entries])
acme.kerberos_realms.principals(realm.id).create(WardenKerberosPrincipalMapRequest(principal="ada", user_id=user.id))
```

`upload_keytab_base64` takes a keytab that is already base64 encoded and `remove_keytab` deletes it. Certificates and
principal mappings page like every collection (`list`, `enumerate`, `all`); a principal mapping cannot be updated.
Users and credentials carry `posix_uid` and `posix_gid`, the owner NFS clients see, allocated on create and settable
on `WardenUserRequest` and `WardenCredentialRequest` (1000 to 2147483646, not 65534, the uid unique in the tenant).
System administrators read and change the system side with `get_files_settings` / `update_files_settings` (`files`:
`allowed_nfs_methods`, `enforce_mode_bits`, `posix_id_first`, `posix_id_last`; live) and `get_nfs_settings` /
`update_nfs_settings` (`dataPlane.nfs`, `WardenNfsListenerSettings`; a restart applies every field but
`server_hostnames`).

### SMB through Warden

A tenant offers SMB when it turns it on with access keys, SMB passwords, Kerberos, or any of them together. A client signs in with an access key and
its secret key, or with a user's ID and the SMB password an administrator set. With
Kerberos it presents a ticket of a realm the tenant registered, whose keytab holds the `cifs/<host>@REALM` key.

```python
from pepperx import WardenSmbListenerSettings, WardenSmbTenantSettingsRequest, WardenTenantFileProtocolsRequest

admin.update_smb_settings(WardenSmbListenerSettings(enabled=True, server_hostnames=["files.example.com"]))  # restart
acme.file_protocols.update(WardenTenantFileProtocolsRequest(
    smb=WardenSmbTenantSettingsRequest(enabled=True, access_key=True, password=True, encryption="preferred")
))
updated = acme.users.set_smb_password(user.id, smb_password)  # 12 to 256 characters, not the login password
acme.users.remove_smb_password(user.id)
```

The SMB password is never returned; `smb_password_set_utc` on the user says when it was set. Changing or removing it ends
the SMB sessions made with it. `WardenFilesSettings.allowed_smb_methods` limits what tenants may turn on.

### Containers over NFS and SMB

Every container is offered over the file protocols its tenant offers. `containers.set_file_access` withdraws one from NFS or SMB, or lets every
NFS and SMB client only read it, administrators included; clients that are connected follow. It never grants anything, and
REST and S3 are not affected. It needs Update on the container and is audited as `WardenAuditEventType.CONTAINER_FILE_ACCESS_UPDATED`. `file_protocols.get_connect` returns what
connecting needs (the methods in force, host names, ports, encryption) to anyone of the tenant.

```python
media = acme.containers.set_file_access(container_id, smb=False, read_only=True)   # nfs keeps its value
connect = acme.file_protocols.get_connect()
print(media.file_access.smb, connect.nfs.enabled, connect.nfs.port)
```

### Open files and locks through Warden

`acme.file_protocols.holds` lists and releases what NFS and SMB clients hold in the tenant's containers, by their names in
the tenant. It needs Admin on Tenant. `release` is meant for a client that is known to be gone, as
[above](#open-files-and-locks), and is audited as `WardenAuditEventType.FILE_HOLDS_RELEASED`.

```python
from pepperx import WardenFileHoldQuery, WardenFileHoldReleaseRequest

for hold in acme.file_protocols.holds.all(WardenFileHoldQuery(protocol="smb")):
    print(hold.container, hold.path, hold.client_name)
acme.file_protocols.holds.release(WardenFileHoldReleaseRequest(client_id=client_id, reason="laptop lost"))
```

The client also covers `audit` (`delete_matching`, `prune`), `request_history` (`summary`,
`delete_matching`), `container_findings`, `get_settings`, `update_settings`, `restart`, and the
token helpers (`issue_token`, `refresh_token`, `validate_token`, `token_details`, `logout`, and the
rest). Controller status and drain (`/v1.0/proxy/...`) are not wrapped yet; call them over HTTP as
`docs/WARDEN_REST_API.md` shows.

## Using S3

PepperX speaks S3 on its own port (8001 by default), and PepperX.Warden fronts it with SigV4 credentials. This SDK
does not wrap S3: use `boto3`. The S3 surface and the REST client share one namespace (a bucket is a container, and
user metadata, content headers, and checksums are the same fields). [examples/s3.py](examples/s3.py) is the tested
walkthrough; the test suite runs it against a controller and through Warden, path-style and virtual-hosted.

```python
import boto3
from botocore.config import Config

s3 = boto3.client(
    "s3",
    endpoint_url="http://127.0.0.1:8001",       # a node's S3 port, or Warden's S3 data plane
    region_name="us-west-1",
    aws_access_key_id=access_key,                # a Warden credential's keys; anything on an anonymous node
    aws_secret_access_key=secret_key,
    config=Config(signature_version="s3v4", s3={"addressing_style": "path"}),
)
```

The configuration the tests run (boto3 1.44):

- **Endpoint and region.** The controller's or Warden's S3 port, region `us-west-1` (the default of both; a controller accepts
  any credentials while `S3.AllowAnonymous` is on).
- **Addressing.** Path-style (`addressing_style: "path"`) works everywhere. Virtual-hosted (`"virtual"`, so
  requests go to `http://{bucket}.s3.example.com:{port}`) needs the endpoint's host to be a base domain: the controller's
  `S3.BaseDomains`, or Warden's `dataPlane.s3Protocol.baseDomains` (`update_s3_settings` above). The Warden tests
  use `s3.localhost`, since `*.localhost` resolves to 127.0.0.1.
- **Through Warden.** The tests give the credential's user a `TenantAdmin` role assignment *and* the credential a
  `TenantAdmin` credential scope assignment; both are needed, and `is_tenant_admin` alone grants no data access. `CreateBucket` with that credential
  provisions the container in the tenant. A `hybrid` credential's keys also work as the REST client's direct
  access-key auth, which reads the same objects.
- **Checksums.** Current boto3 sends a CRC32 checksum on uploads by default; PepperX verifies and stores the
  checksum it is sent (CRC32 by default, `ChecksumAlgorithm="SHA256"` when asked), and computes a CRC64NVME for a
  REST write, which sends none. `GetObject(..., ChecksumMode="ENABLED")` returns it and boto3 validates the body.
- **Presigned URLs.** `generate_presigned_url` with `signature_version="s3v4"`; without it boto3 presigns with SigV2,
  which Warden refuses (403).
- **Conditional writes as a lock.** `put_object(..., IfNoneMatch="*")` creates only, and `IfMatch=etag` swaps only
  while the ETag matches; a failure is a `ClientError` with status 412 (`PreconditionFailed`).
- **Conditional reads.** `get_object(..., IfNoneMatch=etag)` on an unchanged object raises a `ClientError` with
  status 304: treat it as "not modified".
- **Headers.** `head_object` also lists `pepperx-value-type` among `Metadata` (PepperX's own `x-amz-meta-pepperx-*`
  header); names starting `pepperx-` are reserved.

Run the example against a controller (set `PEPPERX_URL` too to read the object back over REST):

```bash
PEPPERX_S3_URL=http://127.0.0.1:8001 PEPPERX_URL=http://127.0.0.1:8000 python examples/s3.py
```

Redis RESP and MCP are best consumed with their standard clients (`redis-py` and any MCP client); this SDK has no
MCP client. See the protocol references in the [repository root](../../README.md).

## Development

```bash
pip install -e ".[dev]"

export PEPPERX_URL=http://127.0.0.1:8000
export PEPPERX_WS_URL=ws://127.0.0.1:8002/

pytest                        # unit tests always; live tests skip when no node is reachable (or it needs auth)
PEPPERX_M24=1 pytest tests/test_keys_live.py   # binary and empty keys; needs a node with M24
PEPPERX_VERSIONING=1 pytest tests/test_versioning.py   # versioned containers; needs the versioning engine
PEPPERX_STORAGE_CLUSTER=1 pytest tests/test_storage.py  # drains too; needs 4 or more storage nodes whose data may be lost
python examples/console.py    # narrated end-to-end walkthrough
python examples/datatypes.py  # data types, commands, transactions, backups, and snapshots (either mode)
python examples/versioning.py # versioning: overwrite, list, read an old version, delete, undelete, restore
PEPPERX_S3_URL=http://127.0.0.1:8001 python examples/s3.py   # boto3 against PepperX's S3 surface
ruff check . && mypy pepperx
```

The live tests run only when the controller answers and serves data-plane requests: before running them the
suite (`tests/live.py`) lists containers with the configured credentials (none by default). When the server answers 401 or
403, as PepperX.Warden does without credentials, the live tests skip with that reason (for example "the
server at http://127.0.0.1:8000 requires authentication") instead of failing. Point `PEPPERX_URL` and
`PEPPERX_WS_URL` at a bare controller, or set credentials to run them through Warden:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The controller under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |
| `PEPPERX_S3_URL` | The S3 endpoint the S3 example test (`tests/test_s3.py`) runs against. Default `http://127.0.0.1:8001`. |
| `PEPPERX_S3_ACCESS_KEY`, `PEPPERX_S3_SECRET_KEY` | The S3 credential. Default `PEPPERX_ACCESS_KEY` and `PEPPERX_SECRET_KEY` when set, else a placeholder an anonymous controller accepts. |
| `PEPPERX_S3_REGION` | The SigV4 region. Default `us-west-1`. |
| `PEPPERX_S3_ADDRESSING` | `path` (default) or `virtual` (the endpoint's host must be a configured base domain). |

The S3 test needs boto3 (in the `dev` extra) and skips, with the reason, when the S3 endpoint does not answer or
refuses the configured credentials (401 or 403).

Through Warden, use a tenant administrator (or a user with equivalent roles) in the tenant named by
`PEPPERX_TENANT`. Controller administration calls (statistics, nodes, memory, settings) and the controller's own
health fields are not served to tenant users on Warden's data plane. The suite detects that from the
server (health without the controller's `Status`, or 403/404 on `GET /v1.0/admin/statistics`) and skips the
controller-admin tests with that reason; run them against a bare controller.

The Warden tests (`tests/test_warden_live.py`) start their own Memory-mode PepperX controller and Warden
on free ports on 127.0.0.1, with SQLite in a temporary directory, once per run, and stop them at
the end. They need `dotnet` on PATH and the repository's `src` directory, and build
`src/PepperX.Server` and `src/PepperX.Warden.Server` first. Both serve S3: Warden's S3 data plane forwards to the
controller's S3 port with `s3.localhost` as a base domain, and the suite runs the S3 example through it path-style and
virtual-hosted, checks the S3 audit filters, and reads and changes (then restores) the S3 settings. Environment
variables:

| Variable | Effect |
|---|---|
| `PEPPERX_WARDEN_TESTS=0` | Skip the Warden tests (they also skip when `dotnet` is not on PATH) |
| `PEPPERX_WARDEN_SKIP_BUILD=1` | Run the already-built binaries without `dotnet build` |
| `PEPPERX_WARDEN_DLL` | Path of `PepperX.Warden.dll` to run instead of building |
| `PEPPERX_NODE_DLL` | Path of `PepperX.Server.dll` to run instead of building |
