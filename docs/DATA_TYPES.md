# PepperX Data Types

PepperX 0.6.0 (alpha) stores the Redis data types natively, next to the plain byte strings it has
always stored. This document says, for every type and every protocol, what a read returns and what a
write does.

- Over RESP, the types behave as they do in Redis 8.12.1: same commands, same replies, same errors.
  See [`RESP_API.md`](RESP_API.md).
- Over REST, S3, WebSockets, and MCP, a structured value is read and written as a JSON document called
  the envelope. REST, WebSockets, and MCP can also run data-type commands directly through the
  command interface.
- Every type works in both modes. Memory mode keeps values in process memory
  ([`MEMORY_MODE.md`](MEMORY_MODE.md)); Durable mode keeps them in PostgreSQL member tables and extent
  snapshots, shared by every controller.

Search indexes over hashes and JSON documents are described in [`SEARCH.md`](SEARCH.md). Backups of
structured values are described in [`BACKUPS.md`](BACKUPS.md).

---

## Contents

- [Types at a glance](#types-at-a-glance)
- [Reading a structured value](#reading-a-structured-value)
- [Envelopes by type](#envelopes-by-type)
- [Writing a structured value](#writing-a-structured-value)
- [When the type of a key changes](#when-the-type-of-a-key-changes)
- [The command interface](#the-command-interface)
- [Transactions](#transactions)
- [Binary keys and the empty key](#binary-keys-and-the-empty-key)
- [Metadata and expiry](#metadata-and-expiry)
- [Versioned containers](#versioned-containers)
- [Storage by mode](#storage-by-mode)
- [Durability and snapshots in Durable mode](#durability-and-snapshots-in-durable-mode)
- [Complexity differences](#complexity-differences)
- [Which protocol for which job](#which-protocol-for-which-job)
- [Settings](#settings)
- [Errors](#errors)
- [See also](#see-also)

---

## Types at a glance

Every key holds exactly one value of one type. `ValueType` is the name PepperX reports in object
metadata, listings, search results, events, and the `x-pepperx-value-type` header. `TYPE` is what the
RESP `TYPE` command replies, which is Redis's name for the type.

| `ValueType` | RESP `TYPE` | Commands | What it is |
|---|---|---|---|
| `String` | `string` | `GET`, `SET`, `INCR`, `APPEND`, bit and HyperLogLog commands, ... | A byte string. Bitmaps, bitfields, and HyperLogLog values are strings, as in Redis. |
| `Hash` | `hash` | `H*` | Field to value map, with optional per-field expiry. |
| `List` | `list` | `L*`, `R*`, `B*POP` | Ordered sequence of byte strings. |
| `Set` | `set` | `S*` | Unordered set of byte strings, with optional per-member expiry. |
| `SortedSet` | `zset` | `Z*`, `GEO*` | Members ordered by a double score, then by member bytes. Geospatial keys are sorted sets. |
| `Stream` | `stream` | `X*` | Append-only log of entries with consumer groups. |
| `Json` | `ReJSON-RL` | `JSON.*` | A JSON document addressed with JSONPath or legacy paths. |
| `BloomFilter` | `MBbloom--` | `BF.*` | Scaling or non-scaling Bloom filter. |
| `CuckooFilter` | `MBbloomCF` | `CF.*` | Cuckoo filter (supports deletion). |
| `CountMinSketch` | `CMSk-TYPE` | `CMS.*` | Count-min sketch. |
| `TopK` | `TopK-TYPE` | `TOPK.*` | Top-K heavy hitters (HeavyKeeper). |
| `TDigest` | `TDIS-TYPE` | `TDIGEST.*` | t-digest for quantiles and ranks. |
| `TimeSeries` | `TSDB-TYPE` | `TS.*` | Timestamped samples with retention, labels, and compaction rules. |
| `VectorSet` | `vectorset` | `V*` | Elements with vectors, searched by similarity (HNSW). |

Every value, whatever its type, has what a PepperX object has always had: a container, a key, an
extent id, labels, tags, an optional metadata object, created and updated times, and an optional
expiry. A sorted set used as a leaderboard can be labeled, tagged, listed in the dashboard, and found
by the search API like any other object.

Every value also has a version, a number that changes on every write to that key from any
protocol, and on expiry and eviction. It is reported as `Version` in metadata and as the
`x-pepperx-version` header, and it is what a transaction's `Watch` compares
([Transactions](#transactions)).

---

## Reading a structured value

Reading any non-string value over an object read returns its envelope with the content type
`application/vnd.pepperx.value+json`:

| Protocol | Read | Where the envelope is |
|---|---|---|
| REST | `GET /v1.0/containers/{container}/object?key={key}` | The response body |
| S3 | `GetObject` | The response body |
| WebSockets | `ObjectRead` | `Result.Value` in the response, with `ValueType`, `Version`, `MemberCount`, `Truncated` beside it |
| MCP | `pepperx_object_read` | `value` in the tool result, with `valueType` beside it |
| RESP | `GET` | Not available: `GET` on a structured key replies `WRONGTYPE`, as in Redis. Use the type's own commands, or `DUMP`. |

Strings are not affected: an object read of a string returns its bytes, exactly as in earlier
versions, with the content type it was written with.

A REST read of a hash:

```bash
curl -i "http://127.0.0.1:8000/v1.0/containers/app/object?key=user:1"
```

```
HTTP/1.1 200 OK
Content-Type: application/vnd.pepperx.value+json
x-pepperx-value-type: Hash
x-pepperx-member-count: 2
x-pepperx-version: 2
ETag: "365508441c22dbc85c644e9a496eab02"

{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"},"FieldExpiresUtc":{"visits":"2026-12-06T15:17:41.771Z"}}
```

The rules that apply to every envelope:

- **Order is deterministic.** Hash fields are ordered by field bytes, set members by member bytes,
  sorted sets by score and then member (Redis order), lists by position, streams by id, time series
  by timestamp. Two reads of an unchanged value return identical bytes and the same ETag.
- **Encoding.** For the hash, list, set, sorted set, stream, and vector set envelopes, `Encoding` is
  `Utf8` when every string in the value is valid UTF-8. If any field, value, member, element, stream
  field, group name, or consumer name is not, `Encoding` is `Base64` and every string in the
  envelope is base64, including the keys of `FieldExpiresUtc` and `MemberExpiresUtc`. The sketch
  envelopes always say `Base64`. JSON and time series envelopes have no `Encoding`.
- **Scores** are JSON numbers in their shortest round-trip form. Infinite scores are the strings
  `"inf"` and `"-inf"`.
- **`Count`** is the total number of members, even when the body holds only a page of them or is
  truncated.
- **Paging.** `offset` and `count` select a page of members: `?offset=&count=` on REST, `Offset` and
  `Count` in the WebSocket `ObjectRead` body, `offset` and `count` on the MCP tool. Without `count`,
  a read returns at most `Storage.MaxRenderMembers` members (default 100,000) and sets
  `"Truncated": true` when there were more.
- **Headers.** REST `GET` and `HEAD` send `x-pepperx-value-type`, `x-pepperx-member-count`, and
  `x-pepperx-version`. S3 sends `x-amz-meta-pepperx-value-type`. `Content-Length` and `ETag` describe
  the JSON body (the ETag is the MD5 of the body), and a `Range` request applies to the JSON body.
- **Listings.** Enumeration, search, and S3 `ListObjectsV2` report `ValueType` for every object, and
  enumeration and search accept a `valueType` filter. `SizeBytes` (S3 `Size`) of a structured value
  is its member byte total, not the length of its JSON: the payload bytes in Durable mode and the
  accounted bytes in Memory mode. Metadata also reports `MemberCount` and `MemberBytes`.

---

## Envelopes by type

Every envelope is a JSON object with a `Type`. The examples below are responses captured from a running
controller, reformatted for reading. The server writes them on one line.

### Hash

```json
{ "Type": "Hash", "Encoding": "Utf8", "Count": 2,
  "Value": { "name": "Ada", "visits": "42" },
  "FieldExpiresUtc": { "visits": "2026-12-06T15:17:41.771Z" } }
```

`Value` maps field to value. `FieldExpiresUtc` is present only when at least one field has an expiry
(set with `HEXPIRE`, `HSETEX`, `HGETEX`, and the rest of the hash field expiry family); times are ISO
8601 UTC with milliseconds. On write, `FieldExpiresUtc` sets those field expiries, and a key in it that
is not in `Value` is an error.

### List

```json
{ "Type": "List", "Encoding": "Utf8", "Count": 3, "Value": [ "job-1", "job-2", "job-3" ] }
```

Elements in list order, head first. Duplicates are allowed.

### Set

```json
{ "Type": "Set", "Encoding": "Utf8", "Count": 2, "Value": [ "blue", "red" ],
  "MemberExpiresUtc": { "red": "2026-12-06T15:00:00.000Z" } }
```

Members in byte order. `MemberExpiresUtc` appears only when a member has an expiry (Redis 8.x
set-member expiry, `SADDEX` and the `SEXPIRE` family); on write it sets them. A set with a member
that is not valid UTF-8 reads like this:

```json
{ "Type": "Set", "Encoding": "Base64", "Count": 2, "Value": [ "YQ==", "/w==" ] }
```

### SortedSet

```json
{ "Type": "SortedSet", "Encoding": "Utf8", "Count": 2,
  "Value": [ { "Member": "grace", "Score": 99.5 }, { "Member": "ada", "Score": 120 } ] }
```

Entries in Redis order: ascending score, ties by member bytes. `Score` may be `"inf"` or `"-inf"`;
`nan` is refused, as in Redis.

### Stream

```json
{ "Type": "Stream", "Encoding": "Utf8", "Count": 2, "LastId": "1733400000000-1",
  "Value": [ { "Id": "1733400000000-0", "Fields": [ "temp", "21.5" ] },
             { "Id": "1733400000000-1", "Fields": [ "temp", "21.7" ] } ],
  "Groups": [ { "Name": "workers", "LastDeliveredId": "1733400000000-0", "EntriesRead": 1,
                "Consumers": [ "w1" ], "Pending": 1 } ] }
```

`Fields` is a flat array of field, value pairs, because Redis allows a field name to repeat within
one entry. `Groups` is present only when the stream has consumer groups; `EntriesRead` is `null` when
Redis would report it as unknown. `Pending` is the size of the group's pending entries list, which
the envelope does not carry.

On write, entry ids must increase and be greater than `0-0`, `Fields` must hold one or more pairs, and
`LastId` and `Pending` are ignored. `Groups` is restored with each group's last delivered id,
`EntriesRead`, and consumer names, but not its pending entries. A stream with no entries but with
groups is kept, as Redis keeps it:

```json
{ "Type": "Stream", "Encoding": "Utf8", "Count": 0, "LastId": "0-0", "Value": [],
  "Groups": [ { "Name": "g", "LastDeliveredId": "0-0", "EntriesRead": null, "Consumers": [], "Pending": 0 } ] }
```

### Json

```json
{ "Type": "Json", "Value": { "name": "Ada", "langs": [ "en", "fr" ], "age": 36 } }
```

`Value` is the document itself, in the key order it was written and with RedisJSON's number
formatting: integers stay integers, and doubles use Redis's shortest form, so a document written as
`{"a":1.50}` reads back as `{"a":1.5}`. There is no `Encoding` and no `Count`, because JSON strings are
Unicode. A document is capped at `Storage.MaxJsonDocumentBytes` (default 64 MiB) in both modes.

JSON paths, `JSON.GET` formatting (`INDENT`, `NEWLINE`, `SPACE`, matched byte for byte), and the rest
of the `JSON.*` family are reached through RESP or the command interface:

```bash
curl -X POST "http://127.0.0.1:8000/v1.0/containers/app/command?key=doc:1" \
  -H 'Content-Type: application/json' \
  -d '{"Command":"JSON.GET","Arguments":["$.langs[0]"]}'
# {"Reply":"[\"en\"]"}
```

### Sketches: BloomFilter, CuckooFilter, CountMinSketch, TopK, TDigest

The five probabilistic types share one envelope shape:

| Member | Meaning |
|---|---|
| `Encoding` | Always `Base64`. |
| `Count` | Items the sketch has counted (Bloom and Cuckoo: insertions as `BF.CARD` and `CF.INFO` count them, Count-min: total increments, t-digest: observations, Top-K: 1). |
| `Parameters` | How the sketch was created. |
| `Counters` | Its internal counters. |
| `Info` | The fields `BF.INFO`, `CF.INFO`, `CMS.INFO`, `TOPK.INFO`, or `TDIGEST.INFO` reports, under the same names. Informational; ignored on write. |
| `Header` | Bloom and Cuckoo only: base64 of the header chunk, byte for byte what `BF.SCANDUMP` or `CF.SCANDUMP` returns first. |
| `Value` | Base64 of the sketch's data. |

A Bloom filter created with `BF.RESERVE seen 0.01 1000` after one `BF.ADD` (the base64 is shortened
here):

```json
{ "Type": "BloomFilter", "Encoding": "Base64", "Count": 1,
  "Parameters": { "Options": 5, "Growth": 2 },
  "Counters": { "Size": 1, "Links": [ { "Bytes": 1384, "Bits": 11072, "Size": 1, "Error": 0.005,
               "Hashes": 8, "Bpe": 11.027753418256411, "Entries": 1000, "N2": 0 } ] },
  "Info": { "Capacity": 1000, "Size": 1480, "Number of filters": 1,
            "Number of items inserted": 1, "Expansion rate": 2 },
  "Header": "AQAAAAAAAAABAAAABQAAAAIAAABoBQAAAAAAAEArAAAA...",
  "Value": "AAAAAAAAAAAAAAAAAAAAAAAA..." }
```

The other four, with `Value` shortened:

```json
{ "Type": "CuckooFilter", "Encoding": "Base64", "Count": 1,
  "Parameters": { "NumBuckets": 512, "BucketSize": 2, "MaxIterations": 20, "Expansion": 1 },
  "Counters": { "NumItems": 1, "NumDeletes": 0, "NumFilters": 1 },
  "Info": { "Size": 1080, "Number of buckets": 512, "Number of filters": 1,
            "Number of items inserted": 1, "Number of items deleted": 0, "Bucket size": 2,
            "Expansion rate": 1, "Max iterations": 20 },
  "Header": "AQAAAAAAAAAAAgAAAAAAAAAAAAAAAAAAAQAAAAAAAAACABQAAQA=", "Value": "AAAA..." }

{ "Type": "CountMinSketch", "Encoding": "Base64", "Count": 3,
  "Parameters": { "Width": 8, "Depth": 2, "CellSize": 4 }, "Counters": { "Count": 3 },
  "Info": { "width": 8, "depth": 2, "count": 3, "cell_size": 4 }, "Value": "AAAA..." }

{ "Type": "TopK", "Encoding": "Base64", "Count": 1,
  "Parameters": { "K": 3, "Width": 8, "Depth": 7, "Decay": 0.9 }, "Counters": { "HeapBytes": 46 },
  "Info": { "k": 3, "width": 8, "depth": 7, "decay": 0.9 }, "Value": "AAAA..." }

{ "Type": "TDigest", "Encoding": "Base64", "Count": 3,
  "Parameters": { "Compression": 100, "Capacity": 610 },
  "Counters": { "Min": 1, "Max": 3, "MergedNodes": 0, "UnmergedNodes": 3, "TotalCompressions": 0,
                "MergedWeight": 0, "UnmergedWeight": 3 },
  "Info": { "Compression": 100, "Capacity": 610, "Merged nodes": 0, "Unmerged nodes": 3,
            "Merged weight": 0, "Unmerged weight": 3, "Observations": 3, "Total compressions": 0,
            "Memory usage": 9840 },
  "Value": "AAAA..." }
```

Sketches are opaque. Reading one gives you a copy you can write back to the same or another key, but
you cannot edit the data meaningfully by hand. On write, Bloom and Cuckoo envelopes need `Header` and
`Value`; the other three need `Parameters`, `Counters`, and `Value`. The data length must match what
the header or parameters describe. The Top-K items themselves are not listed in the envelope; use
`TOPK.LIST`.

**Portability with Redis.** PepperX uses RedisBloom's algorithms, hash functions, and layouts, so the
same inputs give the same answers. To move a sketch between PepperX and Redis, use RESP:
`BF.SCANDUMP`/`BF.LOADCHUNK` and `CF.SCANDUMP`/`CF.LOADCHUNK` use Redis's chunk format in both
directions, and `DUMP`/`RESTORE` works for all five types.

### TimeSeries

```json
{ "Type": "TimeSeries", "Retention": 86400000, "ChunkSize": 4096, "ChunkEncoding": "Compressed",
  "DuplicatePolicy": "BLOCK", "IgnoreMaxTimeDiff": 0, "IgnoreMaxValDiff": 0,
  "Labels": { "sensor": "t1" }, "SourceKey": null,
  "Rules": [ { "DestinationKey": "t1:hourly", "Aggregation": "AVG", "BucketDuration": 3600000,
               "AlignTimestamp": 0, "State": "AQD2sJaTAQAA..." } ],
  "Count": 2, "Value": [ [ 1733400000000, 21.5 ], [ 1733400060000, 21.7 ] ] }
```

- `Value` holds `[timestamp in milliseconds, value]` pairs in timestamp order. A value that is not a
  finite number is written as `"nan"`, `"inf"`, or `"-inf"`.
- `Retention`, `ChunkSize` (a multiple of 8), `ChunkEncoding` (`Compressed` or `Uncompressed`),
  `DuplicatePolicy` (`null` when the series uses the server default), `IgnoreMaxTimeDiff`,
  `IgnoreMaxValDiff`, and `Labels` match the `TS.CREATE` options of the same names.
- `Rules` are the compaction rules this series feeds. `State` is base64 of the rule's open bucket, so
  a copy continues aggregating where the original stopped; it may be omitted on write. A destination
  key a rule names must already exist when the envelope is written. `SourceKey` names the series that
  feeds this one, if any. It is reported on reads and ignored on writes: an envelope write replaces the
  key the way a delete followed by a create would, so any rule that fed the old series is unlinked and
  nothing feeds the new one, as when Redis replaces a series.
- A source or destination key that is not valid UTF-8 is `null` in `SourceKey` or `DestinationKey`,
  and its bytes are in `SourceKeyBase64` or `DestinationKeyBase64` (standard base64). On write, a rule
  may name its destination with either field, or with both when they name the same bytes.
- Only `Value` is required on write. Paging and truncation apply to samples.

### VectorSet

```json
{ "Type": "VectorSet", "Encoding": "Utf8", "Count": 1, "Dimensions": 3, "Quantization": "Q8", "M": 16,
  "Value": [ { "Element": "doc:1", "Vector": [ 0.12047244, -0.39685038, 0.9 ],
               "Attributes": { "year": 1999 } } ] }
```

- `Quantization` is `Q8` (the default), `BIN`, or `NOQUANT`. `M` is the HNSW graph's connectivity.
  `ProjectionInputDimension` appears when the set was created with `REDUCE`.
- `Vector` is the stored, quantized vector converted back to floats, so a `Q8` or `BIN` set reads
  back with quantization error: `VADD` was given `0.12, -0.4, 0.9` above. Writing the envelope
  quantizes again, so a read and write-back can move each component by a small amount (about 1e-8 for
  `Q8` in testing).
- `Attributes` is the element's JSON attributes as set by `VSETATTR` or `VADD ... SETATTR`. If the
  stored attributes are not valid JSON, they are given as the string `AttributesText` instead.
- On write, `Dimensions` is required and every vector must have that many components; element names
  must be unique.

### Geospatial and HyperLogLog

Redis stores a geospatial index as a sorted set and a HyperLogLog as a string, and clients depend on
it, so PepperX does the same:

- A geo key is a `SortedSet` whose scores are 52-bit geohashes. Its envelope is a sorted set envelope:

  ```json
  { "Type": "SortedSet", "Encoding": "Utf8", "Count": 1,
    "Value": [ { "Member": "Palermo", "Score": 3479099956230698 } ] }
  ```

- A HyperLogLog key is a `String` holding Redis's exact `HYLL` representation, so an HLL copied
  between PepperX and Redis with `GET` and `SET` keeps working.

Object metadata reports `"EncodingHint": "geo"` or `"EncodingHint": "hyperloglog"` for these keys
(a geo key is one last written by a `GEO*` command; an HLL string starts with the `HYLL` header). The
hint is informational: it is shown in the dashboard and never changes behavior.

### Search indexes

A search index is not a key and has no envelope. REST lists them at
`GET /v1.0/containers/{container}/indexes` and describes one at `/indexes/{name}` (the `FT.INFO`
fields as JSON). They are created and changed with `FT.*` over RESP or the command interface. See
[`SEARCH.md`](SEARCH.md).

---

## Writing a structured value

Send the envelope you read, with the content type `application/vnd.pepperx.value+json`. The key's
existing value, of any type, is replaced by a new value of the envelope's `Type`, the way `SET`
replaces any value in Redis. Labels, tags, the metadata object, and expiry are set exactly as for a
string write. The S3 object attributes (user metadata, content headers, checksums) are not: a
structured value has none ([Rules for writes](#rules-for-writes)).

### REST

```bash
curl -X PUT "http://127.0.0.1:8000/v1.0/containers/app/object?key=user:2" \
  -H 'Content-Type: application/vnd.pepperx.value+json' \
  -H 'x-pepperx-labels: team-a' \
  -H 'x-pepperx-ttl-seconds: 3600' \
  -d '{"Type":"Hash","Value":{"name":"Grace","visits":"7"}}'
```

```json
{"ExtentId":"ext_mxbxfmto_NYydtfYgVYD","Key":"user:2","ContainerId":"ctr_mxbxek50_xOkaGFbnUpP",
 "SizeBytes":143,"Sha256":"","ContentType":"application/vnd.pepperx.value+json","Replaced":false,
 "ValueType":"Hash","Version":33,"MemberCount":2,"Deleted":false}
```

`PUT` and `POST` on `/object` both accept an envelope. A write that creates or replaces a value answers
`201`. The container must exist, as for any REST object write.

### S3

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-object \
  --bucket app --key user:2 \
  --content-type application/vnd.pepperx.value+json \
  --body user2.json

aws --endpoint-url http://127.0.0.1:8001 s3api get-object --bucket app --key user:2 out.json
# out.json holds the envelope; the response metadata includes "pepperx-value-type": "Hash"
```

### WebSockets

`ObjectWrite` takes `ValueType` and `Value`. `Value` may be the whole envelope, or, with `ValueType`,
only the inner value:

```json
{ "RequestId": "w1", "Operation": "ObjectWrite", "Container": "app", "Key": "user:2",
  "Body": { "ValueType": "Hash", "Value": { "name": "Grace", "visits": "7" }, "TtlSeconds": 3600 } }
```

An envelope can also be sent as bytes: `DataBase64` holding the envelope JSON, with `ContentType` set to
`application/vnd.pepperx.value+json`. See [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md).

### MCP

`pepperx_object_write` takes `value` (the whole envelope, or the inner value together with
`valueType`), plus the usual `labels`, `tags`, `ttlSeconds`, `expiresUtc`, and `noExpiry`:

```json
{ "container": "app", "key": "user:2", "valueType": "Hash", "value": { "name": "Grace", "visits": "7" } }
```

The tool's `valueType` argument lists the six core types. A Redis 8 type (JSON, sketches, time series,
vector sets) is written by passing its whole envelope as `value`. See [`MCP_API.md`](MCP_API.md).

### SDKs

The three SDKs have a class per envelope type and handle base64, paging, and `inf` scores for you.

```csharp
await client.WriteValueAsync("app", "user:42", new HashValue(new Dictionary<string, string>
{
    { "name", "Ada" },
    { "visits", "1" }
}));
HashValue? user = await client.ReadValueAsync<HashValue>("app", "user:42");
```

```python
client.write_value("app", "board", SortedSetValue(entries=[SortedSetEntry("ada", 120), SortedSetEntry("grace", 99.5)]))
result = client.read_value("app", "board", offset=0, count=10)
```

```ts
await client.writeValue('app', 'session:42', new HashValue({ fields: { user: 'ada', cart: '3' } }), { ttlSeconds: 1800 });
const session = await client.readValueAs('app', 'session:42', 'Hash');
```

### Rules for writes

- **The content type decides.** Only `application/vnd.pepperx.value+json` writes a structured value.
  Any other content type, including plain `application/json`, stores the body as a string, as
  PepperX always has. An application that stores its own JSON documents as objects is unaffected.
- `Count`, `Truncated`, `LastId`, `Info`, and the stream groups' `Pending` are ignored on write.
- `Encoding` is optional and defaults to `Utf8`. With `Base64`, every string in the envelope is
  decoded from base64.
- Duplicate hash fields, set members, sorted set members, vector set elements, stream group names, or
  consumer names in one envelope are a `400`. A list may contain duplicates.
- An envelope with `"Type": "String"` is refused: a string is written as its bytes.
- An envelope larger than `Storage.MaxStructuredWriteBytes` (default 64 MiB) is a `413`, because it is
  parsed in memory. Each member is also capped by `Resp.MaxValueBytes`, as over RESP.
- **An empty value deletes the key.** Redis never keeps an empty hash, list, set, or sorted set, so
  writing one with no members deletes the key; the response is `200` with `"Deleted": true`. A stream
  with no entries but with groups is kept.
- **No S3 object attributes.** A structured value takes no user metadata (`x-amz-meta-*` over S3,
  `x-pepperx-user-*` or `UserMetadata` elsewhere) and no `Content-Disposition`, `Content-Encoding`, or
  `Content-Language`. Its bytes over HTTP are a rendered envelope, not stored bytes, so those fields
  would describe something that does not exist. A write that carries one is refused before anything
  is written, with a message naming the header or field: `400 BadRequest` on REST and WebSockets, a
  tool error on MCP, and `400 InvalidArgument` on S3. The `Cache-Control` and `Expires` request headers are the exception: HTTP
  clients send them on their own (Postman and browsers send `Cache-Control: no-cache` on every
  request), so an envelope `PUT` over REST or S3 ignores them, neither refusing nor storing them. The
  JSON fields `CacheControl` and `ExpiresHeader` (REST `POST`, WebSockets, MCP) are deliberate and
  are still refused.
- **Checksums are checked, not kept.** Every current AWS SDK sends a checksum with `PutObject`, so an
  S3 envelope write verifies a `Content-MD5` or `x-amz-checksum-*` header against the envelope bytes
  it received (`400 BadDigest` on a mismatch) and then stores no checksum. A structured value gets no
  default CRC64NVME either, and a read reports no checksum.
- Multipart uploads and POST uploads always store strings. A POST upload with the envelope content
  type is `400 InvalidArgument`.
- The container's default TTL applies to an envelope write that names no expiry, as for a string.
- Restored or replaced values keep no member-level state the envelope does not carry: a stream's
  pending entries lists, and the internal state listed under each type above.

---

## When the type of a key changes

A key can change type in three ways:

1. **An envelope write** replaces the value with one of the envelope's type.
2. **A string write** (REST or S3 with any other content type, `SET` over RESP, a WebSocket or MCP
   write with `DataBase64`) replaces a structured value with a string, as `SET` does in Redis.
3. **A command that creates a value** (`HSET`, `RPUSH`, ...) on a missing key creates that type.

A command of the wrong type on an existing key fails with
`WRONGTYPE Operation against a key holding the wrong kind of value`, over RESP and the command
interface alike, and changes nothing. Labels, tags, and the metadata object are replaced by those of
the new write. Watchers of the key see a new `Version`.

Object events report in-place changes to a structured value as `Modified`, with `ValueType`, the
keyspace event name in `Command` (for example `hset`), and the new `Version`. Creating or replacing a
value with an envelope or a string emits `Written`, as before.

---

## The command interface

REST, WebSockets, and MCP can run one data-type command against one key without a Redis client:

```
POST /v1.0/containers/{container}/command?key={key}
Content-Type: application/json

{ "Command": "HINCRBY", "Arguments": [ "visits", 1 ] }
```

```json
{ "Reply": 43 }
```

The same request is the WebSocket `Command` operation and the MCP `pepperx_command` tool, and they
return the same reply. The command runs on the same engine as RESP, with the same parser, so its
arguments, errors, and replies are Redis's.

### The request

| Field | Meaning |
|---|---|
| `Command` | The command name, case-insensitive. A command with a subcommand may name both: `"XGROUP CREATE"`, `"XINFO GROUPS"`, `"OBJECT ENCODING"`. |
| `Key` | The key (REST: the `key` query parameter; WebSockets: the envelope's `Key`; MCP: `key`). Never repeated in `Arguments`. `""` is the empty key; absent or null means a keyless command. |
| `KeyBase64` | The key bytes in standard base64, in place of `Key`, for a key that is not valid UTF-8 (REST: also `?keyBase64=`; MCP: `keyBase64`). With `Key` as well, both must name the same bytes. |
| `Arguments` | The command's remaining arguments, as JSON strings or numbers. |
| `ArgumentEncoding` | Optional. `Base64` decodes every string argument from base64, for binary values. |

PepperX inserts the key where the command expects it: first for most commands, after the subcommand
for commands that have one, after `numkeys` for `LMPOP`, `ZMPOP`, `SINTERCARD`, `ZINTERCARD`, `ZUNION`,
`ZINTER`, `ZDIFF`, and `MSETEX`, after the operation for `BITOP`, and after `STREAMS` for `XREAD` and
`XREADGROUP`. So:

```bash
# XGROUP CREATE temps workers 0
curl -X POST "http://127.0.0.1:8000/v1.0/containers/app/command?key=temps" \
  -H 'Content-Type: application/json' -d '{"Command":"XGROUP CREATE","Arguments":["workers","0"]}'

# XREADGROUP GROUP workers w1 COUNT 1 STREAMS temps >
curl -X POST "http://127.0.0.1:8000/v1.0/containers/app/command?key=temps" \
  -H 'Content-Type: application/json' \
  -d '{"Command":"XREADGROUP","Arguments":["GROUP","workers","w1","COUNT",1,"STREAMS",">"]}'
# {"Reply":{"temps":[["1733400000000-0",["temp","21.5"]]]}}
```

Commands that take more than one key (`SMOVE`, `LMOVE`, `RENAME`, `ZUNIONSTORE`, `JSON.MGET`, and so
on) take the other keys in `Arguments`. Every key a command reaches must be in the URL's container.
`COPY ... DB n` and `MOVE` are allowed only when `n` is the container's own RESP database index;
otherwise they fail with `CommandNotAllowed`.

**Keyless commands** are sent without a key: every `FT.*` command, `TS.MGET`, `TS.MRANGE`,
`TS.MREVRANGE`, `TS.QUERYINDEX`, and container-wide commands such as `DBSIZE`, `KEYS`, `SCAN`,
`RANDOMKEY`, and `FLUSHDB`. Sending a key with one of them is a `400`.

```bash
curl -X POST "http://127.0.0.1:8000/v1.0/containers/app/command" \
  -H 'Content-Type: application/json' -d '{"Command":"TS.MGET","Arguments":["FILTER","sensor=t1"]}'
# {"Reply":{"t1":[{},[1733400060000,21.7]]}}
```

`JSON.MGET` and `JSON.MSET` may be sent either way: with no key and every key in `Arguments`, or
with the first key in the URL.

The container is created on first use if it does not exist, as RESP does.

### What is allowed

Every string, bit, HyperLogLog, key, expiry, hash, list, set, sorted set, geo, stream, JSON,
probabilistic, time series, vector set, Query Engine, and `DUMP`/`RESTORE` command is allowed. These
are refused with `400 CommandNotAllowed` and a reason:

| Refused | Reason given |
|---|---|
| `PING`, `ECHO`, `HELLO`, `SELECT`, `QUIT`, `RESET`, `AUTH`, `CLIENT`, `COMMAND`, `READONLY`, `READWRITE` | Connection commands run only over RESP. |
| `CONFIG`, `INFO`, `TIME`, `LASTSAVE`, `FLUSHALL`, `SAVE`, `BGSAVE`, `BGREWRITEAOF`, `SHUTDOWN`, `DEBUG`, `MONITOR`, `SWAPDB`, `REPLICAOF`, `SLAVEOF`, `CLUSTER`, `FAILOVER`, `WAIT`, `WAITAOF`, `ACL`, `MODULE`, `SLOWLOG`, `LATENCY`, `LOLWUT`, `ROLE`, `SYNC`, `PSYNC`, `MIGRATE` | Server commands run only over RESP or the admin API. |
| `MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH` | Use the transaction endpoint. |
| `SUBSCRIBE`, `UNSUBSCRIBE`, `PSUBSCRIBE`, `PUNSUBSCRIBE`, `SSUBSCRIBE`, `SUNSUBSCRIBE`, `PUBLISH`, `SPUBLISH`, `PUBSUB` | Pub/sub runs only over RESP. |
| `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `FCALL`, `FCALL_RO` | Scripts run only over RESP, unless the controller allows them here ([Lua scripts](REST_API.md#lua-scripts)). |
| `SCRIPT`, `FUNCTION` | `SCRIPT` and `FUNCTION` run only over RESP. |
| `BLPOP`, `BRPOP`, `BLMOVE`, `BRPOPLPUSH`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`, and `XREAD`/`XREADGROUP` with `BLOCK` | Blocking commands run only over RESP. |

`XREAD` and `XREADGROUP` without `BLOCK` are allowed. An unknown command is a `400 CommandError` with
Redis's `unknown command` text.

### Reply mapping

The reply is the command's RESP3 reply, converted to JSON:

| RESP3 reply | JSON |
|---|---|
| Simple string, bulk string, verbatim string | String |
| Integer | Number |
| Double | Number in shortest round-trip form; `"inf"`, `"-inf"`, and `"nan"` as strings |
| Big number | String of its digits |
| Boolean | `true` or `false` |
| Null (nil bulk string, nil array, RESP3 null) | `null` |
| Array, set, push | Array |
| Map with string keys, all distinct | Object |
| Any other map | Array of `[key, value]` pairs |
| Error nested in an array (for example one reply of a transaction) | `{ "Error": "<Redis text>" }` |

Examples from a running controller:

| Command | Reply |
|---|---|
| `HGETALL user:1` | `{"Reply":{"name":"Ada","visits":"42"}}` |
| `ZRANGE board 0 -1 WITHSCORES` | `{"Reply":[["grace",99.5],["ada",120]]}` |
| `ZSCORE zinf a` | `{"Reply":"-inf"}` |
| `BF.ADD seen a` | `{"Reply":true}` |
| `XINFO GROUPS temps` | `{"Reply":[{"name":"workers","consumers":1,"pending":1,"last-delivered-id":"1733400000000-0","entries-read":1,"lag":1}]}` |
| `GET missing` | `{"Reply":null}` |
| `TYPE doc:1` | `{"Reply":"ReJSON-RL"}` |

**Binary replies.** If any string anywhere in the reply is not valid UTF-8, every string in the reply
is base64 and the response says so:

```json
{ "Reply": "/w==", "ReplyEncoding": "Base64" }
```

`DUMP` is the usual case: its payload is binary, so it always comes back this way.

**Errors.** A Redis error reply becomes `400` with `"Error": "CommandError"` and the Redis text
verbatim in `Message`:

```json
{ "Error": "CommandError", "Message": "WRONGTYPE Operation against a key holding the wrong kind of value", "StatusCode": 400 }
```

---

## Transactions

`POST /v1.0/containers/{container}/transaction` runs a list of commands atomically, the equivalent of
`MULTI`/`EXEC`, with an optional `Watch`. It is also the WebSocket `Transaction` operation and the MCP
`pepperx_transaction` tool.

```
POST /v1.0/containers/shop/transaction
{ "Watch": [ { "Key": "stock:42", "Version": 17 } ],
  "Commands": [
    { "Key": "stock:42", "Command": "DECRBY", "Arguments": [ 1 ] },
    { "Key": "orders",   "Command": "RPUSH",  "Arguments": [ "order-981" ] } ] }
```

```json
{ "Executed": true, "Replies": [ 6, 12 ] }
```

- Each entry of `Commands` has the same fields as a `/command` request, with its own `Key` or
  `KeyBase64` (omitted for a keyless command). Every key must be in the URL's container. A `Watch`
  entry also takes `KeyBase64` in place of `Key`, and `"Key": ""` watches the empty key.
- **`Watch`** lists keys and the `Version` you read them at, from `x-pepperx-version` on any read or
  `Version` in metadata. A version of `0` means "the key did not exist". If any watched key's version
  differs when the transaction runs, nothing runs and the reply is
  `{ "Executed": false, "Replies": null }` with status `200`, as `EXEC` replies a null array in Redis.
- **Queuing errors abort everything.** If any command does not parse (unknown command, wrong number
  of arguments, a refused command), nothing runs and the response is `400 CommandError` with an
  `EXECABORT` message that names the command's index and its error:

  ```json
  { "Error": "CommandError", "Message": "EXECABORT Transaction discarded because of previous errors: Commands[0] (HINCRBY): ERR wrong number of arguments for 'hincrby' command", "StatusCode": 400 }
  ```

- **Runtime errors do not roll back**, as in Redis. A command that fails while running (for example
  `WRONGTYPE`) gets an error in its place and the others still apply:

  ```json
  { "Executed": true, "Replies": [ 43, 4, { "Error": "WRONGTYPE Operation against a key holding the wrong kind of value" } ] }
  ```

- A transaction holds at most `Resp.MaxTransactionCommands` commands (default 10,000).
- Atomicity: in Memory mode the transaction holds the lock stripes of every key it touches; in
  Durable mode it runs in one PostgreSQL transaction holding every key's advisory lock, so it is
  atomic and isolated across controllers.

Over RESP, `MULTI`, `EXEC`, `DISCARD`, `WATCH`, and `UNWATCH` behave as in Redis, and `WATCH` notices
a change made over any protocol. See [`RESP_API.md`](RESP_API.md).

---

## Binary keys and the empty key

A key is a byte string, as in Redis. Every data type can live at any key that is a file path, including
keys that are not valid UTF-8, in both modes. Since 0.7.0 (F15) the empty key is refused on every
protocol, RESP included, because it cannot be a file path. Over RESP nothing special is needed. On the
protocols that carry keys as text:

| Protocol | A key that is not valid UTF-8 | The empty key |
|---|---|---|
| RESP | Raw bytes | Refused (`it is empty; name the object`) |
| Command interface (REST `/command` and `/transaction`, WebSocket `Command` and `Transaction`, MCP `pepperx_command` and `pepperx_transaction`) | `KeyBase64` in the request (`?keyBase64=` on REST `/command`, `keyBase64` on MCP); keys inside a reply come back with `"ReplyEncoding": "Base64"` | `"Key": ""` names it; a write is refused with `InvalidKey` |
| REST object routes | `?keyBase64=`, or `?key=` with percent-encoded octets (`%FF` is byte 0xFF) | Refused with `400`: "Keys must be file paths, so the empty key is refused on every protocol." |
| WebSocket object operations | Envelope `KeyBase64` | Refused with the same message |
| MCP object tools | `keyBase64` | Refused with the same message |
| S3 | Not addressable; omitted from listings | Not addressable; omitted from listings |

In every JSON body that carries a key (metadata, listings, searches, write and expiry results, top
keys, backups, events), a text key is `Key` alone and a key that is not valid UTF-8 is `Key` null plus
`KeyBase64`. The same pattern covers the time series envelope (`SourceKeyBase64`,
`DestinationKeyBase64`) and search index prefixes (`PrefixesBase64`). Listings ordered by key use
unsigned byte order in both modes. Details are in
[`REST_API.md`](REST_API.md#binary-keys-and-the-empty-key) and
[`RESP_API.md`](RESP_API.md#keys-and-values).

In Durable mode a key is at most `Storage.MaxKeyBytes` bytes (default 1024, at most 2048) on every
path that creates or renames a key; Memory mode has no key limit over RESP and the command interface.
REST, S3, WebSocket, and MCP object writes apply `Storage.MaxKeyBytes` in both modes.

---

## Metadata and expiry

Metadata and expiry work on every type and never change the value:

- `PUT /object/metadata` sets labels, tags, and the metadata object.
- `PUT /object/expiry` (and its WebSocket and MCP equivalents) sets, extends, or clears the key's
  expiry. Over RESP, `EXPIRE`, `PEXPIRE`, `TTL`, `PERSIST`, and the rest apply to any type.
- **Hash field expiry** (`HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`, `HTTL`, `HPTTL`,
  `HEXPIRETIME`, `HPEXPIRETIME`, `HPERSIST`, `HGETEX`, `HSETEX`) and **set member expiry** (`SADDEX`,
  the `SEXPIRE` family, `STTL`, `SPERSIST`) are available over RESP and the command interface, and in
  envelopes as `FieldExpiresUtc` and `MemberExpiresUtc`. When the last field or member expires, the
  key is deleted.
- An expired key, field, or member is invisible on every protocol at once. Memory mode expires lazily
  on access plus an active sampler; Durable mode checks expiry in every query and removes expired
  keys, fields, members, and time series samples past retention with its sweeper.

A value written over RESP or the command interface has no labels, tags, or metadata object until you
set them. A value restored from a backup does not keep its metadata object (see
[`BACKUPS.md`](BACKUPS.md)).

---

## Versioned containers

In a container with [object versioning](VERSIONING.md) enabled, structured values (hashes, lists,
sets, sorted sets, streams, JSON documents, Bloom and Cuckoo filters, Count-min sketches, Top-K,
t-digest, time series, and vector sets) keep every version, as strings do:

- Every command that changes the value (`HSET`, `RPUSH`, `JSON.SET`, `TS.ADD`) keeps a copy of the
  whole value as it was before the command as a noncurrent version, one per command (each command in
  `MULTI`/`EXEC` counts on its own). A command that does not move the `Version` counter (the `WATCH`
  counter), such as `SADD` of a member already there, makes no version.
- Replacing a structured value, with an envelope write or a string, and deleting it by any path (`DEL`,
  a REST or S3 delete, expiry, `FLUSHDB`) keep the prior value as a noncurrent version; a delete adds a
  marker in front of it, so the value can be restored or undeleted.
- Field and member TTL commands and field and member expiry, `EXPIRE`, `PERSIST`, stream
  consumer-group commands, and tag, label, and metadata changes make no version.
- A version holds the whole value, a stream's consumer groups and a time series' rules included. A read
  by version ID returns the same envelope a read of the current value returns.
- Each changing command copies the whole value, so its cost grows with the value's size, and `RENAME`
  and `MOVE` copy instead of moving. Keep large or frequently changed values in an unversioned container,
  or set retention.

The `Version` counter of a structured value (`x-pepperx-version`) is unrelated to version IDs: it
counts writes to the key and works as before. The full rules are in
[Structured values keep every version](VERSIONING.md#structured-values-keep-every-version).

---

## Storage by mode

Both modes run the same commands with the same replies. What differs is where the members live.

| Type | Memory mode | Durable mode (PostgreSQL) |
|---|---|---|
| String | An immutable buffer: one array of any length for a value written whole (a RESP `SET` keeps the bytes it received), or 64 KiB segments for an object body streamed in (REST and S3 uploads) | An extent file, as in earlier versions |
| Hash | Field-to-value dictionary plus a per-field expiry map | `hash_fields`, one row per field |
| List | Ring-buffer deque | `list_items`, one row per element at a sparse position |
| Set | Hash set of members, plus member expiries | `set_members`, one row per member (with `expires_utc`) |
| Sorted set | Skip list plus member-to-score map | `zset_members`, indexed by `(extent_id, score, member)` |
| Stream | Entries in a B+ tree keyed by id, groups, consumers, pending lists | `stream_entries`, `stream_meta`, `stream_groups`, `stream_consumers`, `stream_pending` |
| JSON | Mutable document tree | `json_documents`: the canonical text, read and rewritten under the key lock |
| Sketches | Native structures | `sketch_meta` and `sketch_pages` (1 MiB pages; a write rewrites only the pages it touched) |
| Time series | Chunked sample arrays plus a per-container label index | `ts_meta`, `ts_samples` (one row per sample), `ts_labels`, `ts_rules` |
| Vector set | An HNSW graph per key | `vset_meta` and `vset_elements`, plus a per-controller HNSW cache rebuilt from rows when another controller changed the set |

**Atomicity.** In Memory mode a command takes its key's lock stripe (multi-key commands take theirs in
ascending order, container-wide commands take the container's gate). In Durable mode each command is
one PostgreSQL transaction holding a transaction-scoped advisory lock per key, taken in ascending
order. Every command, including `INCR` and the other read-modify-write string commands, is therefore
atomic across all controllers. A mutation touches only the members it changes.

**Consistency across controllers (Durable).** A structured value is in PostgreSQL the moment the command
returns, so the next read on any controller sees it. Structured values bypass the per-container cache,
which caches strings only. See [`CACHING.md`](CACHING.md).

**Memory mode** is single-node and does not persist. See [`MEMORY_MODE.md`](MEMORY_MODE.md).

---

## Durability and snapshots in Durable mode

PostgreSQL is the authoritative store for structured values. For disaster recovery, rehydration
(rebuilding the database from extent files) also needs a copy on disk. The snapshot writer writes a
typed snapshot of each changed value to an extent file (PXE1 format version 2, a binary encoding of
the members, not JSON) within `Storage.StructuredSnapshotDelaySeconds` of the change (default 5).
`0` writes the snapshot before the command returns, at a latency cost.

- A controller that dies before writing a snapshot leaves the value marked dirty in PostgreSQL, and any
  controller's writer picks it up.
- Each snapshot is its own immutable extent record in state `Snapshot`, so a backup can reference the
  snapshot that existed when it was taken.
- `rehydrate --mode Rebuild` restores structured values as of their last snapshot.
  `rehydrate --mode Verify` reports values whose snapshot is older than their last change.
- Snapshot lag is reported in `GET /v1.0/admin/stats` (`Snapshots`) and as the
  `pepperx.snapshot.lag_seconds` and `pepperx.snapshot.dirty` metrics.
- Strings are unchanged: their extent file is the value, and they still write PXE1 version 1.
- Controllers older than 0.2.0 skip version 2 files, so upgrade every Durable controller together.
- Every extent file's JSON header names its key. A key that is valid UTF-8 is written as `Key`; any
  other key is written as `"Key": null` plus `KeyBase64` (the key's bytes in base64), and readers
  prefer `KeyBase64`. A time series snapshot stores its rule destinations and source key as their
  exact bytes. So rehydration restores binary keys exactly; headers written before 0.2.0 carry only
  `Key` and still read.

---

## Complexity differences

Memory mode keeps Redis's complexity for every command. Durable mode works over PostgreSQL rows, and
a few operations cost more than in Redis:

| Operation | Redis and Memory mode | Durable mode |
|---|---|---|
| `ZRANK`, `ZREVRANK`, `ZRANGE` by rank | O(log n) | O(rank): an index scan with a count |
| `LINDEX`, `LRANGE`, `LSET` by index | O(n) to the index | O(n) to the index (`OFFSET`), with renumbering when list positions run out |
| Set algebra (`SINTER`, `SUNION`, `SDIFF`, and their `STORE` forms), sorted-set combines (`ZUNION`, `ZINTER`, `ZDIFF`, ...), geo searches | As Redis | Load the whole values involved |
| `SPOP`, `SRANDMEMBER` with a count | As Redis in Redis; O(set size) in Memory mode | O(set size) |
| `VSIM` on a set below `Storage.VectorExactScanThreshold` (default 1,000), or with `TRUTH` | HNSW, or exact with `TRUTH` | Exact scan over the rows |
| `SCAN`, `HSCAN`, `SSCAN`, `ZSCAN` cursors | Redis cursors | Cursors based on a hash of the key |

Other Durable-mode differences:

- `OBJECT FREQ` is refused and `OBJECT IDLETIME` reports time since the last change, because Durable
  mode keeps no access clock. `MEMORY USAGE` is an estimate.
- A hash's member count includes expired fields until the sweeper removes them.
- `TS.INFO` chunk fields are computed, because samples are stored as rows, not chunks.
- Search indexes are held in memory on each controller and kept current from a change log in PostgreSQL;
  see [`SEARCH.md`](SEARCH.md).

---

## Which protocol for which job

| Job | Use |
|---|---|
| Existing Redis code, client libraries, pipelines, pub/sub, blocking pops, keyspace notifications | RESP |
| One command from a service that has no Redis client, or from a browser | REST `/command`, or WebSockets `Command` |
| Several commands that must apply together, optionally guarded by a version | REST `/transaction`, WebSockets `Transaction`, or `MULTI`/`EXEC` over RESP |
| Read or replace a whole value as JSON (export, import, copy between keys or controllers, inspection) | REST or S3 object read and write with the envelope |
| Page through a very large value | REST `?offset=&count=`, WebSockets `Offset`/`Count`, MCP `offset`/`count` |
| Labels, tags, metadata, expiry, listing, and search by label across all types | REST, WebSockets, MCP, or the dashboard |
| Change notifications in an application | WebSockets `Subscribe` (with a `ValueTypes` filter), or keyspace notifications over RESP |
| An AI agent working with the data | MCP: `pepperx_object_read`, `pepperx_command`, `pepperx_transaction` |
| Moving a value to or from Redis | RESP `DUMP` and `RESTORE` (every type), or `SCANDUMP`/`LOADCHUNK` for Bloom and Cuckoo filters |
| Large binary files | S3 or REST with any content type other than the envelope's; these are strings |

---

## Settings

| Setting | Default | Range | Applies to |
|---|---|---|---|
| `Storage.MaxRenderMembers` | 100,000 | 1 to 10,000,000 | Members per envelope read before `Truncated` |
| `Storage.MaxStructuredWriteBytes` | 67,108,864 (64 MiB) | 1 KiB to 1 GiB | Size of an envelope written over REST, S3, WebSockets, or MCP |
| `Storage.MaxJsonDocumentBytes` | 67,108,864 (64 MiB) | 1 KiB to 1 GiB | Size of one JSON document, both modes |
| `Storage.StructuredSnapshotDelaySeconds` | 5 | 0 to 3,600 | Durable mode: delay before a changed value's snapshot is written; `0` writes it before the command returns |
| `Storage.VectorExactScanThreshold` | 1,000 | 0 to 1,000,000 | Durable mode: vector sets smaller than this are searched exactly |
| `Resp.MaxValueBytes` | 67,108,864 (64 MiB) | | One member, field, or argument |
| `Resp.MaxTransactionCommands` | 10,000 | 1 to 1,000,000 | Commands in one transaction, on every protocol |

`PEPPERX_MAX_JSON_DOCUMENT_BYTES` and `PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD` override the two settings of
those names. Memory-mode settings are in [`MEMORY_MODE.md`](MEMORY_MODE.md#configuration); every setting
is listed in [`REST_API.md`](REST_API.md).

---

## Errors

| Condition | REST | S3 | WebSockets and MCP |
|---|---|---|---|
| Malformed envelope (bad JSON, unknown `Type`, duplicate members, decreasing stream ids, bad base64, non-numeric score) | `400 InvalidValueEnvelope`, naming the problem and its JSON path, for example `Duplicate set member. (at $.Value[1])` | `400 InvalidArgument` | `InvalidValueEnvelope` |
| Envelope over `Storage.MaxStructuredWriteBytes` | `413 TooLarge` | `EntityTooLarge` | `TooLarge` |
| User metadata or a content header on an envelope write | `400 BadRequest` | `400 InvalidArgument` | `BadRequest` (WebSockets), a tool error (MCP) |
| A Redis error from a command (`WRONGTYPE`, arguments, unknown command, `EXECABORT`) | `400 CommandError`, Redis's text in `Message` | n/a | `CommandError` |
| Command not allowed on the command interface | `400 CommandNotAllowed` | n/a | `CommandNotAllowed` |
| Watched key changed | `200`, `"Executed": false` | n/a | `"Executed": false` |
| Memory mode: write over the memory limit with nothing evictable | `507 InsufficientStorage` | `503 SlowDown` | `InsufficientStorage` |

---

## See also

- [`RESP_API.md`](RESP_API.md): every command family over RESP, and where PepperX differs from Redis
- [`SEARCH.md`](SEARCH.md): the Query Engine (`FT.*`)
- [`MEMORY_MODE.md`](MEMORY_MODE.md): Memory mode, accounting, and eviction
- [`BACKUPS.md`](BACKUPS.md): backups and restore
- [`VERSIONING.md`](VERSIONING.md): object versioning, and the history of structured values
- [`REST_API.md`](REST_API.md), [`S3_API.md`](S3_API.md), [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md),
  [`MCP_API.md`](MCP_API.md): the routes, operations, and tools
