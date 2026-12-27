# PepperX C# SDK

Typed .NET client for [PepperX](../../README.md). Two clients ship in the package:

- **`PepperXRestClient`**: the full native REST surface, including streaming reads and writes.
- **`PepperXWebsocketClient`**: the same operations over one persistent connection, with many
  requests in flight at once, plus push notifications when objects change.

Every method returns a typed object. Server errors arrive as `PepperXException`, which carries the
server's `ApiErrorEnum` classification and HTTP status code, so you branch on values rather than
parsing message text.

PepperX is unauthenticated by design. It is backend infrastructure, and access control belongs to
the application in front of it. Against a bare controller there are no credentials to configure; to reach
PepperX through PepperX.Warden, see [Authenticating through Warden](#authenticating-through-warden).

## Install

```bash
dotnet add package PepperX.Sdk
```

Targets `net10.0`.

## REST quickstart

```csharp
using PepperX.Sdk;
using PepperX.Sdk.Models;

using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000"))
{
    await client.CreateContainerAsync("photos");

    ObjectWriteResponse write = await client.WriteObjectAsync(
        "photos",
        "2026/07/cat.jpg",                       // keys may contain slashes
        File.ReadAllBytes("cat.jpg"),
        new WriteObjectRequest
        {
            ContentType = "image/jpeg",
            Labels = new List<string> { "animal", "cute" },
            Tags = new Dictionary<string, string> { { "team", "mammals" } },
            Object = new { camera = "X100V", iso = 400 }   // freeform JSON metadata
        });

    ObjectReadResult? read = await client.ReadObjectAsync("photos", "2026/07/cat.jpg");
    Console.WriteLine(read!.Data.Length + " bytes, sha256 " + read.Sha256);
    Console.WriteLine(read.ETag + " " + read.LastModifiedUtc);   // the validators S3 reports too
}
```

A REST read also returns the object's `ETag` (quoted, the value S3 reports) and `LastModifiedUtc`; the controller honors
`If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` on its object routes (`docs/REST_API.md`,
Conditional reads), and a failed `If-Match` is a `PepperXException` with `ApiErrorEnum.PreconditionFailed` (412).

### Searching by labels and tags

Both filters use AND semantics: every label listed must be present, and every tag key must be
present with the given value.

```csharp
EnumerationResult<ObjectMetadata> found = await client.EnumerateObjectsAsync("photos",
    new EnumerationQuery
    {
        Labels = new List<string> { "animal" },
        Tags = new Dictionary<string, string> { { "team", "mammals" } },
        MaxResults = 50
    });

Console.WriteLine(found.TotalRecords + " matches, " + found.RecordsRemaining + " remaining");
```

Use `SearchAsync` for the same query across every container, optionally narrowed by setting
`EnumerationQuery.Containers`.

### Streaming large objects

Neither direction buffers the payload in memory.

```csharp
using (FileStream source = File.OpenRead("archive.tar"))
{
    await client.WriteObjectAsync("backups", "archive.tar", source);
}

using (Stream? download = await client.OpenObjectAsync("backups", "archive.tar"))
using (FileStream target = File.Create("restored.tar"))
{
    await download!.CopyToAsync(target);
}
```

### Handling errors

```csharp
try
{
    await client.CreateContainerAsync("photos");
}
catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.Conflict)
{
    // The container already exists.
}
```

Through PepperX.Warden, a refusal carries one of Warden's codes instead of PepperX's, and `ErrorType` classifies it:
`AuthenticationFailed` is `NotAuthorized`, `AuthorizationDenied` is `Forbidden` (`NotAuthorized` at status 401),
`TenantRequired` is `BadRequest`, and so on (`PepperXErrorMap.WardenErrorTypes`). A code the SDK does not know is
classified by the HTTP status (`PepperXErrorMap.ForStatus`); `PepperXErrorMap.Classify(code, status)` does both. On
the WebSocket client, `ApiErrorResponse.Code` keeps the code as Warden sent it.

Reads of missing resources return `null` rather than throwing: `ReadContainerAsync`,
`ReadObjectAsync`, `ReadObjectMetadataAsync`, and `OpenObjectAsync`.

### Object expiry (TTL)

Any object can carry an absolute UTC expiry. Once it passes, the object is invisible to reads,
existence checks, listings, and searches, even before the background sweeper removes it. Set at most
one of `TtlSeconds`, `ExpiresUtc`, and `NoExpiry` on a write; setting more than one is a `BadRequest`.

```csharp
// Expire ten minutes after the write.
ObjectWriteResponse write = await client.WriteObjectAsync("sessions", "s-42", data,
    new WriteObjectRequest { TtlSeconds = 600 });
Console.WriteLine("expires at " + write.ExpiresUtc);

// Expire at an absolute time, which must be in the future.
await client.WriteObjectAsync("sessions", "s-43", data,
    new WriteObjectRequest { ExpiresUtc = DateTime.UtcNow.AddHours(1) });

// The expiry is reported on reads, metadata, listings, and searches; null means the object never expires.
ObjectReadResult? read = await client.ReadObjectAsync("sessions", "s-42");
ObjectMetadata? meta = await client.ReadObjectMetadataAsync("sessions", "s-42");
Console.WriteLine(read!.ExpiresUtc + " / " + meta!.ExpiresUtc);
```

A plain overwrite replaces the expiry; a metadata update keeps it. `DateTime` values of kind
`Local` are converted to UTC, and values of kind `Unspecified` are treated as UTC.

Change an existing object's expiry with `UpdateExpiryAsync`. The optional condition mirrors Redis
`EXPIRE` flags, with "no expiry" counting as infinitely far away:

| `ExpiryConditionEnum` | Applies when |
|---|---|
| `Always` (default) | always |
| `IfNoExpiry` | the object has no expiry (NX) |
| `IfHasExpiry` | the object has an expiry (XX) |
| `IfGreater` | the new expiry is later than the current one (GT) |
| `IfLess` | the new expiry is earlier than the current one (LT) |

```csharp
// Extend to one hour, but never shorten it.
ObjectExpiryResponse result = await client.UpdateExpiryAsync("sessions", "s-42",
    new UpdateExpiryRequest { TtlSeconds = 3600, Condition = ExpiryConditionEnum.IfGreater });
Console.WriteLine(result.Applied + ": " + result.PreviousExpiresUtc + " -> " + result.ExpiresUtc);

// Clear the expiry so the object never expires (like Redis PERSIST).
await client.UpdateExpiryAsync("sessions", "s-42", new UpdateExpiryRequest());

// Expire it now. A TTL of zero or less, or a past ExpiresUtc, expires the object immediately.
await client.UpdateExpiryAsync("sessions", "s-42", new UpdateExpiryRequest { TtlSeconds = 0 });
```

`Applied` is `false` when the condition was not met. `UpdateExpiryAsync` throws a
`PepperXException` with `ApiErrorEnum.NotFound` when the object does not exist or has already
expired, because an expired object cannot be revived.

### Container default TTL

A container can apply a default time-to-live to every write that specifies no expiry. `NoExpiry`
on a write opts out of it.

```csharp
ContainerResponse cache = await client.CreateContainerAsync("cache", null, 3600);   // one hour
Console.WriteLine(cache.DefaultTtlSeconds);

await client.SetContainerDefaultTtlAsync("cache", 300);    // change it to five minutes
await client.SetContainerDefaultTtlAsync("cache", null);   // remove it
```

### User metadata and content headers

A string can carry the per-object attributes S3 clients use: user metadata (S3's `x-amz-meta-*`) and the
content headers `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, and `Expires`.
They belong to the object, not to a protocol: what you write here, S3 `HeadObject` returns, and what an S3 client
writes, these reads return. They are separate from labels, tags, and the metadata object.

```csharp
await client.WriteObjectAsync("reports", "2026/q4.pdf", File.ReadAllBytes("q4.pdf"), new WriteObjectRequest
{
    ContentType = "application/pdf",
    UserMetadata = new Dictionary<string, string> { { "owner", "ada" }, { "mtime", "1765530000" } },
    ContentDisposition = "attachment; filename=\"q4.pdf\"",
    ContentLanguage = "en-US",
    CacheControl = "max-age=3600",
    ExpiresHeader = "Thu, 31 Dec 2026 23:59:59 GMT"     // the Expires header text; not the object's expiry
});

ObjectReadResult? read = await client.ReadObjectAsync("reports", "2026/q4.pdf");
Console.WriteLine(read!.UserMetadata["owner"] + " " + read.ContentDisposition + " " + read.CacheControl);

ObjectMetadata? metadata = await client.ReadObjectMetadataAsync("reports", "2026/q4.pdf");
Console.WriteLine(metadata!.ChecksumAlgorithm + " " + metadata.ChecksumValue + " " + metadata.ChecksumType);
```

| Field | On `WriteObjectRequest` | On `ObjectReadResult` | On `ObjectMetadata` |
|---|---|---|---|
| `UserMetadata` (names lowercase) | yes | yes | yes |
| `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, `ExpiresHeader` | yes | yes | yes |
| `ChecksumAlgorithm` (`Crc32`, `Crc32c`, `Crc64Nvme`, `Sha1`, `Sha256`), `ChecksumValue` (base64; a composite one ends `-N`), `ChecksumType` (`FullObject` or `Composite`) | computed by the server | no | yes |
| `PartCount` (objects uploaded over S3 in parts), `Etag` (their stored `digest-N` ETag) | no | no | yes |

- **How they travel.** The REST client sends them as headers on its raw `PUT` (`x-pepperx-user-<name>` per entry,
  and the content headers themselves). HTTP header values must be US-ASCII, so when a user metadata value or a
  content header is not printable US-ASCII (bytes 0x20 to 0x7E, or tab), the write is sent as JSON
  (`POST .../object`, the payload in base64) instead, which carries any value exactly. The streaming overload then
  buffers the stream in memory.
- **Non-ASCII on REST reads.** A REST `GET` sends a user metadata value that is not printable US-ASCII RFC 2047
  encoded (`=?UTF-8?B?...?=`), and the client decodes it, so `ReadObjectAsync` returns `café` exactly, as
  `ReadObjectMetadataAsync` and WebSocket reads do. A content header that is not US-ASCII arrives encoded the same
  way and is returned as sent.
- **Content-Encoding labels the bytes.** PepperX stores and returns the bytes as written: a gzip body written with
  `ContentEncoding = "gzip"` reads back as the same gzip bytes. The SDK's own `HttpClient` does not decompress; if
  you pass your own `HttpClient`, leave `AutomaticDecompression` off.
- **A write replaces them.** Each write sets them from that write alone (an overwrite without them leaves none),
  while `UpdateObjectMetadataAsync` and expiry updates keep them. Each version keeps its own: a read or metadata read
  with a version ID returns that version's.
- **Strings only.** The server refuses them on a structured value with `400`; `WriteValueAsync` refuses them with
  `ArgumentException` before sending.
- **Checksums.** Every string written over REST, WebSockets, or S3 gets a full-object CRC64NVME unless the controller's
  `S3.DefaultChecksumAlgorithm` is `None`; an S3 upload that sends its own checksum keeps that one.

### Conditional writes

`IfNoneMatch = "*"` writes only when the key has no current value, so it works as a lock; `IfMatch` writes only
when the current value's ETag matches (`ObjectReadResult.ETag`, quoted or not; `"*"` matches any value), which is
compare and swap. Both are REST only.

```csharp
try
{
    await client.WriteObjectAsync("jobs", "lock", Encoding.UTF8.GetBytes("worker-1"), new WriteObjectRequest { IfNoneMatch = "*" });
    // This worker holds the lock.
}
catch (PreconditionFailedException)
{
    // Another worker holds it (412).
}

ObjectReadResult current = (await client.ReadObjectAsync("jobs", "counter"))!;
long next = Int64.Parse(Encoding.UTF8.GetString(current.Data)) + 1;
try
{
    await client.WriteObjectAsync("jobs", "counter", Encoding.UTF8.GetBytes(next.ToString()), new WriteObjectRequest { IfMatch = current.ETag });
}
catch (PreconditionFailedException)
{
    // The value changed since it was read (412): read again and retry.
}
catch (ConditionalWriteConflictException)
{
    // Another write committed between the check and this commit (409): read again and retry.
}
```

| Outcome | Result |
|---|---|
| The condition holds | `201`, the usual `ObjectWriteResponse` |
| `IfNoneMatch = "*"` on an existing key, or a stale `IfMatch` | `PreconditionFailedException` (412, `ApiErrorEnum.PreconditionFailed`); nothing was written |
| `IfMatch` on a key with no current value | `PepperXException` with `ApiErrorEnum.NotFound` (404); not null, the write did not happen |
| The condition held when checked, but another write committed first | `ConditionalWriteConflictException` (409, `ApiErrorEnum.Conflict`). A 409 from an unconditional or `NoOverwrite` write stays a plain `PepperXException` with `Conflict` |

Both typed exceptions are `PepperXException`s. The SDK refuses with `ArgumentException`, before sending, an
`IfNoneMatch` other than `"*"` (the server can never accept an ETag there; it would answer `501`) and a condition
combined with `NoOverwrite` (the server ignores conditions when `NoOverwrite` is set). `WriteValueAsync` takes the
same conditions, compared with the ETag of the value's JSON envelope.

### Conditional reads

`ObjectReadOptions` adds the conditional request headers (and the version ID) to a REST read. A `304 Not Modified`
is a result, never null and never an exception: `NotModified` is true, `Data` is empty, and `ETag`,
`LastModifiedUtc`, and `VersionId` are filled. Every other read has `NotModified` false.

```csharp
ObjectReadResult cached = (await client.ReadObjectAsync("photos", "cat.jpg"))!;

ObjectReadResult? fresh = await client.ReadObjectAsync("photos", "cat.jpg", new ObjectReadOptions { IfNoneMatch = cached.ETag });
if (fresh != null && fresh.NotModified)
{
    // Keep the cached copy.
}

// IfMatch and IfUnmodifiedSince that do not hold throw PreconditionFailedException (412).
await client.ReadObjectAsync("photos", "cat.jpg", new ObjectReadOptions { IfMatch = cached.ETag, IfModifiedSince = cached.LastModifiedUtc });
```

| Option | Header | When it does not hold |
|---|---|---|
| `IfMatch` | `If-Match` | `PreconditionFailedException` (412) |
| `IfUnmodifiedSince` | `If-Unmodified-Since` (HTTP date, UTC) | `PreconditionFailedException` (412) |
| `IfNoneMatch` | `If-None-Match` | `NotModified` result (304) |
| `IfModifiedSince` | `If-Modified-Since` (HTTP date, UTC) | `NotModified` result (304) |
| `VersionId` | `versionId` query parameter | As `ReadObjectAsync(container, key, versionId)` |

The server evaluates them exactly as S3 `GetObject` does. A missing key is still null whatever the conditions.
Pass a typed `null` (`(ObjectReadOptions?)null`) if you need one, since a bare `null` is ambiguous with the
`versionId` overload. WebSocket reads take no conditions.

## WebSocket quickstart

Use it when you issue many operations and want to avoid per-request connection overhead. Requests are correlated by identifier, so concurrent calls on one client are safe.

```csharp
await using (PepperXWebsocketClient client = new PepperXWebsocketClient("ws://127.0.0.1:8002/"))
{
    await client.ConnectAsync();

    await client.CreateContainerAsync("events");
    await client.WriteObjectAsync("events", "e-1", Encoding.UTF8.GetBytes("payload"));

    byte[]? payload = await client.ReadObjectAsync("events", "e-1");
}
```

The WebSocket client also supports expiry. `WriteObjectAsync` honors the same
`WriteObjectRequest` fields, `CreateContainerAsync` accepts a default TTL, and `UpdateExpiryAsync`
behaves as it does over REST. `ReadObjectResultAsync` returns the payload together with its extent
identifier, checksum, and `ExpiresUtc`; `ReadObjectAsync` still returns only the bytes.

User metadata and the content headers travel in the WebSocket `write` and come back from `ReadObjectResultAsync`
and `ReadObjectMetadataAsync`, exactly, non-ASCII included. Conditional writes and reads are REST only: a
`WriteObjectRequest` with `IfMatch` or `IfNoneMatch` throws `NotSupportedException` before anything is sent, and
`WriteValueAsync` refuses the attributes with `ArgumentException`, as over REST.

`UpdateObjectMetadataAsync` changes labels, tags, the metadata object (or clears it with `ClearObject`), and file
attributes through the `ObjectUpdateMetadata` operation, with the same `UpdateMetadataRequest` and
`ObjectWriteResponse` as the REST client; the payload is kept. It takes a `string` or `byte[]` key (bytes that are
not valid UTF-8 travel as `KeyBase64`) and an optional `versionId`: a noncurrent version takes labels and tags only,
and file attributes are refused with a version ID.

```csharp
ObjectWriteResponse updated = await client.UpdateObjectMetadataAsync("events", "e-1", new UpdateMetadataRequest
{
    Labels = new List<string> { "processed" },
    Tags = new Dictionary<string, string> { { "stage", "done" } }
});
```

### Change notifications

Subscribe to object events on a connected `PepperXWebsocketClient` and handle them through
`NotificationReceived`. Every filter field is optional; a null field matches everything.

```csharp
await using (PepperXWebsocketClient client = new PepperXWebsocketClient("ws://127.0.0.1:8002/"))
{
    client.NotificationReceived += (sender, e) =>
    {
        ObjectEvent evt = e.Event;
        Console.WriteLine(evt.EventType + " " + evt.ContainerName + "/" + evt.Key + " expires " + evt.ExpiresUtc);
    };

    client.OverflowReceived += (sender, e) =>
    {
        // The server dropped events because this client fell behind. Resynchronize, for example by
        // listing the container again.
        Console.WriteLine(e.DroppedEvents + " events dropped on " + e.SubscriptionId);
    };

    await client.ConnectAsync();

    string subscriptionId = await client.SubscribeAsync(new ObjectEventFilter
    {
        Containers = new List<string> { "sessions" },
        KeyPrefix = "user/",
        EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Written, ObjectEventTypeEnum.Expired }
    });

    // ... events arrive while the connection is open ...

    await client.UnsubscribeAsync(subscriptionId);   // or UnsubscribeAsync() to end every subscription
}
```

Event types are `Written`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, `Expired`, `Modified`, and `Renamed` for
objects, and `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`, and `CloneFailed` for a
container's snapshots and clones. A few things to know:

- Delivery is at-most-once with no replay, and events fan out across every controller in the cluster.
- `Renamed` is one event per rename, also for a folder with everything under it: `Key` is the new key and `PreviousKey`
  the old one (a folder's keys end in `/`). A previous key that is not valid UTF-8 arrives as `PreviousKey` null with
  `PreviousKeyBase64`; `PreviousKeyBytes` gives the bytes either way. A rename that replaced a target also sends
  `Deleted` for the target.
- `ObjectId` is the object's ID, the one the filesystem API uses; it stays the same when the object is renamed. It is null
  when it is not known.
- `SubscribeAsync` returns before the subscription's first notification arrives.
- Subscriptions end when the connection closes. A connection holds at most 32 subscriptions by
  default, and `SubscribeAsync` throws a `BadRequest` when notifications are disabled on the controller.
- `UnsubscribeAsync` returns the number of subscriptions ended, and zero for an unknown identifier.
- Handlers run one at a time, in arrival order, on a background task separate from the receive loop,
  so a handler can await other calls on the same client. An exception thrown by a handler is caught
  and discarded; it does not stop delivery or break the connection.

## Data types

A key holds a string (raw bytes, everything above) or a structured value: a hash, list, set, sorted
set, stream, JSON document, Bloom filter, Cuckoo filter, Count-min sketch, Top-K, t-digest, time
series, or vector set. Both clients implement `IPepperXCommandClient`, and the wrappers below are
extension methods on that interface, so everything in this section works the same over REST and
WebSockets.

### Reading and writing values

A structured value travels as a typed envelope (`application/vnd.pepperx.value+json`). Each type has
a class deriving from `ValueEnvelope`: `HashValue`, `ListValue`, `SetValue`, `SortedSetValue`,
`StreamValue`, `JsonDocumentValue`, `BloomFilterValue`, `CuckooFilterValue`, `CountMinSketchValue`,
`TopKValue`, `TDigestValue`, `TimeSeriesValue`, and `VectorSetValue`.

```csharp
await client.WriteValueAsync("app", "user:42", new HashValue(new Dictionary<string, string>
{
    { "name", "Ada" },
    { "visits", "1" }
}));

HashValue? user = await client.ReadValueAsync<HashValue>("app", "user:42");
Console.WriteLine(user!.Fields["name"]);

// Any type, with its version and member count:
ValueReadResult? result = await client.ReadValueAsync("app", "user:42");
Console.WriteLine(result!.ValueType + " v" + result.Version + ", " + result.MemberCount + " members");
```

- Writing an envelope replaces whatever the key held, of any type. An envelope with no members
  deletes the key, and the response reports `Deleted`.
- A string key reads back with `ValueType == ValueTypeEnum.String` and its bytes in `Data`.
- Large values page by member: `ReadValueAsync(container, key, offset, count)` returns one page with
  the total in `MemberCount`, and `ReadValuePagesAsync(container, key, pageSize)` walks every page as
  an `IAsyncEnumerable<ValueReadResult>`.
- Members that are not valid UTF-8 arrive base64-encoded, with `Encoding == "Base64"`.
- Sorted-set scores of `inf` and `-inf` map to `Double.PositiveInfinity` and `NegativeInfinity`.
- The five sketch types are kept exactly as read (`Parameters`, `Counters`, `Info`, and the base64
  `Data`) and write back unchanged, which is how you copy one. Typed accessors such as
  `BloomFilterValue.Capacity` read from `Info`.
- `ReadObjectMetadataAsync` and `ReadObjectAsync` also report `ValueType`, `Version`, and
  `MemberCount`, and `EnumerationQuery.ValueTypes` filters an enumeration by type.

### Commands

`ExecuteCommandAsync` runs one data-type command, written as in Redis, against one key. The container
is created if it does not exist. The reply is a `CommandReply` with helpers for each shape:
`AsInteger`, `AsDouble` (which understands `inf` and `nan`), `AsString`, `AsBytes`, `AsBoolean`,
`AsArray`, `AsMap`, `IsNull`, and `As<T>`.

```csharp
CommandReply reply = await client.ExecuteCommandAsync("app", "page:home", "INCRBY", 5);
long views = reply.AsInteger();

// Keyless commands, or binary arguments:
CommandRequest request = new CommandRequest("blob", "SET", "/w==") { ArgumentEncoding = "Base64" };
await client.ExecuteCommandAsync("app", request);
```

Wrappers cover the common operations of each family:

| Family | Methods |
|---|---|
| Strings and keys | `IncrementAsync`, `KeyTypeAsync` |
| Hashes | `HashSetAsync`, `HashGetAsync`, `HashGetAllAsync`, `HashDeleteAsync`, `HashIncrementByAsync` |
| Lists | `ListPushAsync`, `ListPopAsync`, `ListRangeAsync`, `ListLengthAsync` |
| Sets | `SetAddAsync`, `SetRemoveAsync`, `SetMembersAsync`, `SetIsMemberAsync` |
| Sorted sets | `SortedSetAddAsync`, `SortedSetIncrementByAsync`, `SortedSetScoreAsync`, `SortedSetRangeAsync`, `SortedSetRankAsync` |
| Streams | `StreamAddAsync`, `StreamRangeAsync`, `StreamLengthAsync`, `StreamCreateGroupAsync`, `StreamReadGroupAsync`, `StreamAckAsync` |
| JSON | `JsonSetAsync`, `JsonGetAsync` |
| Bloom filters | `BloomReserveAsync`, `BloomAddAsync`, `BloomExistsAsync` |
| Time series | `TimeSeriesCreateAsync`, `TimeSeriesAddAsync`, `TimeSeriesRangeAsync` |
| Vector sets | `VectorAddAsync`, `VectorSimilarAsync` (by vector or by element) |
| Search | `SearchIndexAsync`, `AggregateIndexAsync`, `ListIndexesAsync`, `IndexInfoAsync` (raw), `SearchIndexInfoAsync` (typed) |

```csharp
await client.SortedSetAddAsync("app", "leaderboard", new Dictionary<string, double> { { "ada", 120 }, { "grace", 99.5 } });
List<SortedSetEntry> top = await client.SortedSetRangeAsync("app", "leaderboard", 0, 9, true);
```

The search wrappers are named `SearchIndexAsync` and `AggregateIndexAsync` because `SearchAsync`
already searches objects by label and tag.

`SearchIndexInfoAsync` runs `FT.INFO` and returns a `SearchIndexInfo`: the index name, key type and
prefixes, document and term counts, `Indexing` and `PercentIndexed` for background indexing, and the
schema as `SearchIndexAttribute` entries (identifier, attribute name, type, keyed `Options` such as
`WEIGHT` or `SEPARATOR`, and value-less `Flags` such as `SORTABLE` or `NOSTEM`). Every other field
stays in `Fields` under Redis's name. On the REST client, `ReadIndexInfoAsync` reads the same report
from `GET /v1.0/containers/{container}/indexes/{name}` and returns null for a missing index.

```csharp
SearchIndexInfo info = await client.SearchIndexInfoAsync("app", "idx:products");
bool ready = !info.Indexing;
bool sortable = info.Attribute("price")?.Sortable ?? false;
```

### Transactions

`ExecuteTransactionAsync` runs commands atomically, as MULTI/EXEC. Watch a key at the version you
read; if it changed, nothing runs and `Executed` is false. A watched version of 0 means "the key does
not exist".

```csharp
ValueReadResult stock = (await client.ReadValueAsync("shop", "stock:sku1"))!;

TransactionRequest order = new TransactionRequest()
    .WatchKey("stock:sku1", stock.Version)
    .Add("stock:sku1", "DECRBY", 1)
    .Add("orders", "RPUSH", "order-1");

TransactionResult result = await client.ExecuteTransactionAsync("shop", order);
if (!result.Executed)
{
    // Someone changed the stock first: read it again and retry.
}
```

As in Redis, a command that fails at run time (for example `WRONGTYPE`) does not roll back the
others: its reply has `IsError` set and `ErrorMessage` holds the Redis text. A command that does not
parse discards the whole transaction with `CommandErrorException` (`EXECABORT`).

## Binary keys and the empty key

A PepperX key is a byte string, as in Redis: any bytes, including NUL and bytes that are not valid
UTF-8, and `""` is a valid key. These need a server with binary and empty key support (v0.2.0 or later).

Every model that carries a key has three members:

| Member | Meaning |
|---|---|
| `Key` | The key as text when its bytes are valid UTF-8 (`""` for the empty key). Null for a binary key. |
| `KeyBase64` | Standard base64 of the bytes when the key is not valid UTF-8; otherwise null. |
| `KeyBytes` | The exact bytes, from whichever field is set. Use this when keys may be binary. |

The models are `ObjectMetadata`, `ObjectEvent`, `TopKeyEntry`, `ObjectWriteResponse`,
`ObjectExpiryResponse`, `ValueReadResult`, `CommandRequest`, and `TransactionWatch`. Time series
envelopes have `SourceKey`/`SourceKeyBase64`/`SourceKeyBytes` and, on each rule,
`DestinationKey`/`DestinationKeyBase64`/`DestinationKeyBytes`. `SearchIndexInfo.PrefixBytes` holds
the index prefixes as exact bytes. Code that reads only `Key` sees null for a binary key, so it fails
visibly instead of acting on a look-alike key.

**Object routes.** Every object method on both clients has an overload that takes the key as
`byte[]`. Bytes that are valid UTF-8 are sent as `?key=` (REST) or the envelope `Key` (WebSockets),
exactly like the `string` overload; other bytes are sent as `?keyBase64=` or the envelope `KeyBase64`.

```csharp
byte[] key = new byte[] { 0xff, 0x00, 0x61, 0x62, 0x63 };
await client.WriteObjectAsync("app", key, Encoding.UTF8.GetBytes("payload"));
ObjectReadResult? read = await client.ReadObjectAsync("app", key);
ObjectMetadata? meta = await client.ReadObjectMetadataAsync("app", key);
// meta.Key is null, meta.KeyBase64 is "/wBhYmM=", meta.KeyBytes equals key

EnumerationResult<ObjectMetadata> page = await client.EnumerateObjectsAsync("app");
foreach (ObjectMetadata item in page.Objects)
    Console.WriteLine(PepperXKey.Display(item.KeyBytes));   // "\xff\x00abc" in redis-cli form
```

**Commands and transactions.** `CommandRequest.ForKeyBytes`, `KeyBytes`, and the
`ExecuteKeyBytesCommandAsync` extension send `KeyBase64` for a binary key. Transactions take
`AddKeyBytes` and `WatchKey(byte[], version)`. `ReadValueAsync` and `WriteValueAsync` take `byte[]`
keys on both clients, and every typed helper that takes a key (`IncrementAsync`, `HashSetAsync`,
`ListPushAsync`, `SortedSetAddAsync`, `StreamAddAsync`, `JsonSetAsync`, `TimeSeriesAddAsync`,
`VectorAddAsync`, and the rest) has a `byte[]` overload, where an empty array is the empty key. The
exception is `StreamReadGroupAsync`, whose key travels after `STREAMS`: for a binary stream, send
`XREADGROUP` with `ArgumentEncoding` `Base64`. Replies that hold keys (`KEYS`, `SCAN`, `FT.SEARCH`
ids) come back with `ReplyEncoding` `Base64` when any key is binary; `CommandReply.AsBytesList()`
returns the exact bytes.

```csharp
byte[] cart = new byte[] { 0x80, 0x01 };
await client.HashSetAsync("app", cart, new Dictionary<string, string> { { "sku1", "2" } });
HashValue? items = await client.ReadValueAsync<HashValue>("app", cart);

TransactionRequest tx = new TransactionRequest()
    .WatchKey(cart, (await client.ReadValueAsync("app", cart))!.Version)
    .AddKeyBytes(cart, "HINCRBY", "sku1", 1);
await client.ExecuteTransactionAsync("app", tx);

CommandReply keys = await client.ExecuteCommandAsync("app", null, "KEYS", "*");
List<byte[]?> exact = keys.AsBytesList();
```

**The empty key.** On the command interface, `""` is the empty key and null means a keyless command,
so `ExecuteCommandAsync("app", null, "DBSIZE")` runs without a key. Both clients send the key in the
request body (REST) or the envelope and body (WebSockets), so `""` is never dropped. Keys must be file
paths (F15), so the server refuses the empty key on every protocol: `ExecuteCommandAsync("app", "",
"SET", "v")` fails with `InvalidKey`, and the REST, WebSocket, S3, and MCP object operations refuse it
with a `PepperXException` whose message is "Keys must be file paths, so the empty key is refused on
every protocol."

```csharp
await client.ReadObjectAsync("app", "");   // throws PepperXException (400)
```

`PepperXKey` has the helpers the clients use: `IsText`, `ToText`, `ToBytes`, `ToBase64`,
`FromBase64` (standard or URL-safe, padding optional), `FromWire`, `ToWire`, `QueryParameter`, and
`Display`/`Quote` for redis-cli quoted output.

## Versioning

A container can keep every version of its objects, as an Amazon S3 bucket does. It starts
`Unversioned`; `Enabled` keeps the previous version on every overwrite and turns a delete into a
*delete marker*; `Suspended` stops creating versions but keeps the ones already there. A container
that has been versioned can never return to `Unversioned` (`InvalidVersioningTransitionException`).
Structured values keep every version too: each command that changes a hash, list, or other Redis
type keeps a copy of the value as it was, and reading one of those versions by ID returns its JSON
envelope, as a read of the current value does.

```csharp
await client.SetContainerVersioningAsync("docs", ContainerVersioningStateEnum.Enabled);

ObjectWriteResponse v1 = await client.WriteObjectAsync("docs", "report.txt", Encoding.UTF8.GetBytes("draft"));
ObjectWriteResponse v2 = await client.WriteObjectAsync("docs", "report.txt", Encoding.UTF8.GetBytes("final"));

// Every version and delete marker, newest first within a key, across pages.
await foreach (ObjectVersion version in client.AllObjectVersionsAsync("docs", new ObjectVersionQuery { Prefix = "report.txt" }))
    Console.WriteLine(version.VersionId + (version.IsLatest ? " (latest)" : "") + (version.IsDeleteMarker ? " (marker)" : ""));

ObjectReadResult? old = await client.ReadObjectAsync("docs", "report.txt", v1.VersionId);   // "draft"

ObjectDeleteResult deleted = await client.DeleteObjectWithResultAsync("docs", "report.txt");
// deleted.DeleteMarkerCreated is true; ReadObjectAsync("docs", "report.txt") is now null.

await client.DeleteObjectWithResultAsync("docs", "report.txt", deleted.DeleteMarkerVersionId);   // undelete
ObjectVersionRestoreResult restored = await client.RestoreObjectVersionAsync("docs", "report.txt", v1.VersionId);
// restored.VersionId is a new current version holding "draft".

await client.SetContainerRetentionAsync("docs", new ContainerRetentionSettings
{
    NoncurrentVersionExpirationDays = 30,
    NewerNoncurrentVersions = 5,
    ExpiredObjectDeleteMarkerCleanup = true
});
```

| Method | Route |
|---|---|
| `ReadContainerVersioningAsync`, `SetContainerVersioningAsync` | `GET`/`PUT .../versioning` |
| `ReadContainerRetentionAsync`, `SetContainerRetentionAsync` | `GET`/`PUT .../retention`; setting replaces all three values, null clears a number |
| `ListObjectVersionsAsync`, `EnumerateObjectVersionsAsync` | One page: `GET .../versions` or `POST .../versions/enumerate` (`ObjectVersionPage`) |
| `AllObjectVersionsAsync` | Every version, following `NextKeyMarker` and `NextVersionIdMarker` |
| `ReadObjectAsync`, `OpenObjectAsync`, `ReadObjectMetadataAsync`, `ObjectExistsAsync`, `UpdateObjectMetadataAsync` with a `versionId` | That version; `"null"` names the null version, and a null `versionId` the current one |
| `DeleteObjectWithResultAsync` | `ObjectDeleteResult` (`VersionId`, `IsDeleteMarker`, `DeleteMarkerCreated`, `DeleteMarkerVersionId`); with a `versionId`, a permanent delete |
| `RestoreObjectVersionAsync` | `POST .../object/restore`: copies a version to a new current version |

`ObjectWriteResponse.VersionId` and `ObjectReadResult.VersionId` carry the version a write created or a
read returned, and `ObjectMetadata` carries `VersionId`, `IsLatest`, `IsDeleteMarker`, `VersionSequence`,
and `NoncurrentSinceUtc`. The container record has `VersioningState`, the three retention settings,
and `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount`. Set
`BackupCreateRequest.IncludeVersions` to back up noncurrent versions and delete markers too.

Without a version ID a missing object is still null or false. With one, an unknown version throws
`NoSuchVersionException` (404), and a delete marker's version ID throws `MethodNotAllowedException`
(405, `IsDeleteMarker` true) on a read or a restore; its metadata reads with `IsDeleteMarker` true, and
`ObjectExistsAsync` is false. The WebSocket client has the same methods (no `OpenObjectAsync`,
`ObjectExistsAsync`, or `UpdateObjectMetadataAsync`), plus `ListKeyVersionsAsync` to list one key's
versions; its `ObjectDeleteResult` also reports `PromotedVersionId`. A permanent delete through
PepperX.Warden needs the `ObjectVersion:Delete` permission (`WardenResourceTypeEnum.ObjectVersion`),
audited as `WardenAuditEventTypeEnum.ObjectVersionDeleted`.

## Lua scripts

```csharp
CommandReply reply = await client.EvalAsync("app", "return redis.call('incrby', KEYS[1], ARGV[1])",
    new string[] { "visits" }, new object?[] { 5 });
Console.WriteLine(reply.AsInteger());
```

`EvalAsync` sends the SHA-1 of the script and, when the controller does not know it, the source. `EvalShaAsync` sends only the SHA-1
(from `PepperXScriptExtensions.ScriptSha1`); an unknown script throws a `CommandErrorException` whose `IsNoScript` is true.
`FCallAsync` calls a function of a library loaded over RESP. All three take `readOnly: true` for the `_RO` commands and work on both
clients. Keys and arguments are text or numbers; for binary data, send a `CommandRequest` with `ArgumentEncoding`.

The controller refuses scripts with `CommandNotAllowedException` unless its setting `Resp.Scripting.AllowOnCommandInterface` is on. See
[REST_API.md](../../docs/REST_API.md#lua-scripts).

## Backups

On a Durable controller, a backup records the extents of every object at one point in time, so no payload
is copied. Restoring shares those extents with the backup.

```csharp
Backup backup = await client.CreateBackupAsync(new BackupCreateRequest { Name = "nightly", Container = "app" });
EnumerationResult<Backup> page = await client.ListBackupsAsync(maxResults: 50);
BackupRestoreResult restored = await client.RestoreBackupAsync(backup.Id,
    new BackupRestoreRequest { TargetContainer = "app-restored" });
await client.DeleteBackupAsync(backup.Id);
```

Pass `runAsync: true` to `CreateBackupAsync` to return at once in state `Creating` and follow it with
`ReadBackupAsync`. `BackupRestoreResult.StructuredRestored` counts the structured values among
`ObjectsRestored`; it is part of that total, not added to it. The WebSocket client has the same
methods, except that `CreateBackupAsync` always waits. Backups raise `NotSupportedInModeException`
on a Memory controller.

## Snapshots and clones

A snapshot is a read-only view of a container at one instant: every object, noncurrent version, and delete
marker. Snapshots work in Durable and Memory modes; on a Durable controller a snapshot holds objects by
reference, so taking one copies no payload. A snapshot is addressed by its name or its `snp_` identifier, and it
outlives its container. A clone is a new container
that is an independent full copy of a snapshot, or of a container now.

```csharp
Snapshot snap = await client.CreateSnapshotAsync("app",
    new SnapshotCreateRequest { Name = "before-migration", RetentionDays = 7 });
EnumerationResult<SnapshotObjectRecord> objects = await client.ListSnapshotObjectsAsync("app", "before-migration",
    new SnapshotObjectListRequest { Prefix = "users/" });
ObjectReadResult? old = await client.ReadSnapshotObjectAsync("app", "before-migration", "users/42");

SnapshotRollbackResult rolled = await client.RollbackSnapshotAsync("app", "before-migration");
if (!rolled.Succeeded) Console.WriteLine(rolled.Failed + " keys failed: " + String.Join("; ", rolled.Warnings));
SnapshotRestoreResult restored = await client.RestoreSnapshotAsync("app", "before-migration",
    new SnapshotRestoreRequest { Keys = new List<string> { "users/42" }, TargetContainer = "app-restored" });

await client.CloneSnapshotAsync("app", "before-migration", new CloneCreateRequest { Name = "app-dev" });
try
{
    CloneRecord clone = await client.WaitForCloneAsync("app-dev", TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(30));
}
catch (CloneFailedException ex)
{
    Console.WriteLine("Copy failed: " + ex.CloneError);   // delete the partial container "app-dev"
}
catch (CloneWaitTimeoutException ex)
{
    Console.WriteLine(ex.Message);                       // the copy keeps running on the server
}
await client.DeleteSnapshotAsync("app", "before-migration");
```

| Method | Route |
|---|---|
| `CreateSnapshotAsync(container, request)` | `POST /v1.0/containers/{container}/snapshots` |
| `ListSnapshotsAsync(container, request)` | `GET /v1.0/containers/{container}/snapshots` |
| `ListAllSnapshotsAsync(request, containers)` | `GET /v1.0/snapshots` |
| `ReadSnapshotAsync(container, snapshot)` | `GET /v1.0/containers/{container}/snapshots/{snapshot}` |
| `ReadSnapshotByIdAsync(id)` | `GET /v1.0/snapshots/{id}` |
| `DeleteSnapshotAsync(container, snapshot)` | `DELETE /v1.0/containers/{container}/snapshots/{snapshot}` |
| `DeleteSnapshotByIdAsync(id)` | `DELETE /v1.0/snapshots/{id}` |
| `ListSnapshotObjectsAsync(container, snapshot, request)` | `GET .../snapshots/{snapshot}/objects` |
| `ReadSnapshotObjectAsync(container, snapshot, key, versionId)` | `GET .../snapshots/{snapshot}/object` |
| `ReadSnapshotObjectMetadataAsync(container, snapshot, key, versionId)` | `GET .../snapshots/{snapshot}/object/metadata` |
| `ListFolderSnapshotsAsync(container, objectId)` | `GET .../fs/objects/{id}/snapshots`: the snapshots that hold a live folder |
| `ListSnapshotFilesAsync(container, snapshot, path, nodeId, maxResults, continuationToken)` | `GET .../snapshots/{snapshot}/fs/entries` |
| `ReadSnapshotFileAsync(container, snapshot, path, nodeId)` | `GET .../snapshots/{snapshot}/fs/entry` |
| `ReadSnapshotFileDataAsync(container, snapshot, path, offset, count, nodeId)` | `GET .../snapshots/{snapshot}/fs/data` |
| `PreviewSnapshotRollbackAsync(container, snapshot)` | `POST .../snapshots/{snapshot}/rollback/preview` |
| `RollbackSnapshotAsync(container, snapshot, request)` | `POST .../snapshots/{snapshot}/rollback` |
| `RestoreSnapshotAsync(container, snapshot, request)` | `POST .../snapshots/{snapshot}/restore` |
| `CloneSnapshotAsync(container, snapshot, request)` | `POST .../snapshots/{snapshot}/clone` |
| `CloneContainerAsync(container, request)` | `POST /v1.0/containers/{container}/clone` |
| `ReadCloneAsync(container)` | `GET /v1.0/containers/{container}/clone` |
| `WaitForCloneAsync(container, pollInterval, timeout)` | polls `GET /v1.0/containers/{container}/clone` |
| `ReadSnapshotSpaceAsync(container)` | `GET /v1.0/containers/{container}/snapshot-space` |
| `ReadLineageAsync(container)` | `GET /v1.0/containers/{container}/lineage` |
| `ListSnapshotSchedulesAsync(container, request)` | `GET /v1.0/containers/{container}/snapshot-schedules` |
| `PutSnapshotScheduleAsync(container, schedule, request)` | `PUT .../snapshot-schedules/{schedule}` |
| `PreviewSnapshotScheduleAsync(container, schedule, request)` | `POST .../snapshot-schedules/{schedule}/preview` |
| `ReadSnapshotScheduleAsync(container, schedule)` | `GET .../snapshot-schedules/{schedule}` |
| `DeleteSnapshotScheduleAsync(container, schedule)` | `DELETE .../snapshot-schedules/{schedule}` |

Reads return null and deletes return false when the snapshot, schedule, or container does not exist.
`RollbackSnapshotAsync` takes a safety snapshot first unless `PreserveCurrent` is false, so a rollback can
be undone by rolling back to `SafetySnapshotName`. Rollback and restore answer 200 even when some keys failed:
check `Succeeded` (true only when `Failed` is 0). A restore must name `Keys`, `KeysBase64`, or `Prefix`, or set
`All = true`; the server refuses an empty request (including a null one) with 400, and to make the container
match the snapshot you roll back instead.

A clone returns at once in state `Copying` (the new container is writable already) unless `Wait` is true. Wait
for it with `WaitForCloneAsync`, which polls `ReadCloneAsync` (every second and for up to 30 minutes by default;
`Timeout.InfiniteTimeSpan` for no limit) and returns the record once it is `Ready`. It throws
`CloneFailedException` (its `Clone` carries the record and `CloneError` the reason; delete the partial container)
when the copy failed, `CloneWaitTimeoutException` (a `TimeoutException` with `Container` and `LastClone`) when the
time is up (the copy keeps running), and a `NotFound` `PepperXException` when the container is not a clone.
`Wait = true` is bounded by the HTTP timeout; a failed copy then answers 409 `CloneFailed`, raised as
`CloneFailedException` with the record from the error's `Context`. `CloneRecord.PercentComplete` gives progress
from 0 to 100. A schedule takes
snapshots on a five-field UTC cron expression and keeps what `KeepLast`, `KeepHourly`, `KeepDaily`, and
`KeepWeekly` say. `StatisticsResponse.ContainerSnapshots` carries the node's counters.

The WebSocket client has `CreateSnapshotAsync`, `ListSnapshotsAsync`, `ReadSnapshotAsync`,
`ListSnapshotObjectsAsync`, and `ReadSnapshotObjectAsync`; the rest are REST only. Snapshot errors arrive as
`PepperXException` with `ErrorType` `SnapshotNotFound`, `SnapshotNotReady`, `SnapshotLimitReached`,
`SnapshotsDisabled`, `CloneInProgress`, `CloneFailed` (409), `CaptureTimeout` (503 with `Retry-After`: writers
did not pause within `Snapshots.MaxCaptureStallMs`; retry), or `ClusterUpgradeRequired` (409: an older node
refuses the operation).

Subscriptions can name `ObjectEventTypeEnum.SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`,
`CloneCreated`, `CloneReady`, and `CloneFailed`. These events set `ObjectEvent.SnapshotId` (also in `Key`, for
older clients) and the snapshot's name in `Reason`; on a clone event `ContainerName` is the clone. `SizeBytes` is
the snapshot's total bytes on `SnapshotCreated` and the bytes copied on `CloneReady` and `CloneFailed`. An event
type this SDK does not know arrives as `ObjectEventTypeEnum.Unknown`; it is never dropped.

## Storage administration

Both clients manage where object bytes live: the cluster's controllers and storage nodes, volumes, protection policies, storage
jobs, and rebalance plans. [REST_API.md](../../docs/REST_API.md#storage) explains each of them. In Memory mode the reads work and every
change throws `NotSupportedInModeException`.

```csharp
StorageHealth health = await client.StorageHealthAsync();
Console.WriteLine(health.Status + ": " + health.Summary);

await foreach (StorageNode node in client.AllStorageNodesAsync())
    Console.WriteLine(node.Hostname + " " + node.State);

StorageJob drain = await client.DrainStorageNodeAsync("stn_mz1k4c2a_Qh7Tn2LxV9d");
Progress<StorageJob> progress = new Progress<StorageJob>(job => Console.WriteLine(job.Progress + "%"));
StorageJob done = await client.WaitForStorageJobAsync(drain.Id, progress: progress);
Console.WriteLine(done.State == StorageJobStateEnum.Completed ? "drained" : "stopped: " + done.Error);
```

`WaitForStorageJobAsync` asks every two seconds unless you give a `pollInterval`, and returns the finished job whatever its state, so
check `State`. It throws `TimeoutException` after `timeout`, when you give one.

`Enumerate...Async` methods return one page and take a query (`StorageNodeQuery`, `StorageVolumeQuery`, `StorageJobQuery`, ...).
`AllStorageNodesAsync`, `AllStorageVolumesAsync`, `AllStorageJobsAsync`, `AllJobsAsync`, `AllRebalanceMovesAsync`, `AllUnreadableObjectsAsync`, and `AllOrphanShardsAsync` read every page.

Every background job, whatever its kind (`Backup`, `Clone`, `ContainerDelete`, `Rename`, and the others of `GET /v1.0/admin/jobs/kinds`), is read through the jobs routes under `/v1.0/admin/jobs` (global administrators only).
`ListJobsAsync` sends a `JobQuery` (`Kind`, `State`, `Container`, `TenantId`, `ParentJobId`, `ScheduleId`, and the paging fields) in
the query string, `EnumerateJobsAsync` sends it as a body, and `AllJobsAsync` reads every page. `ReadJobAsync` reads one (null when
there is none), `CancelJobAsync` cancels one (409 `Conflict` when its kind cannot be cancelled or it has ended), and `RetryJobAsync`
queues a `Failed` one again (409 `Conflict` for any other state). `ReadJobSummaryAsync` returns `Pending`, `Failed`, `LagSeconds`, and
the same for each kind; `ListJobKindsAsync` lists the kind registry (`JobKindInfo`). `ListJobSchedulesAsync`, `ReadJobScheduleAsync`,
`UpdateJobScheduleAsync` (a `JobScheduleUpdateRequest`: `Enabled`, `IntervalSeconds` or `Cron`, or `Reset` alone), and
`RunJobScheduleAsync` manage the schedules by identifier or name; `ListLivenessLoopsAsync` lists the liveness loops of the controller.
The WebSocket client has the same methods (operations `JobList`, `JobRead`, `JobCancel`, `JobRetry`, `JobSummary`, `JobKindList`,
`JobScheduleList`, `JobScheduleRead`, `JobScheduleUpdate`, `JobScheduleRun`, `LivenessList`).

```csharp
JobSummary summary = await client.ReadJobSummaryAsync();
if (summary.Failed > 0)
{
    await foreach (Job job in client.AllJobsAsync(new JobQuery { State = JobStateEnum.Failed }))
        await client.RetryJobAsync(job.Id);
}

await client.UpdateJobScheduleAsync("expiry-sweep", new JobScheduleUpdateRequest { IntervalSeconds = 600 });
Job run = await client.RunJobScheduleAsync("expiry-sweep");
```

```csharp
StorageVolumeQuery full = new StorageVolumeQuery { MinFillPercent = 80, FullestFirst = true };
await foreach (StorageVolume volume in client.AllStorageVolumesAsync(full))
    Console.WriteLine(volume.Path + " " + volume.FillPercent + "%");
```

A protection policy says how a container's objects are kept safe. Give a container one when you create it, or later:

```csharp
try
{
    ProtectionPolicy policy = await client.CreateProtectionPolicyAsync(new ProtectionPolicyRequest
    {
        Name = "archive",
        Scheme = ProtectionSchemeEnum.ErasureCoding,
        DataShards = 4,
        ParityShards = 2
    });
    await client.CreateContainerAsync(new ContainerCreateRequest { Name = "scans", ProtectionPolicyId = policy.Id });
    ContainerProtection protection = await client.SetContainerProtectionAsync("reports",
        new ContainerProtectionRequest { PolicyId = policy.Id, Reprotect = true });
    if (protection.ReprotectJobId != null) await client.WaitForStorageJobAsync(protection.ReprotectJobId);
}
catch (PolicyUnsatisfiableException ex)
{
    Console.WriteLine(ex.Message);
    Console.WriteLine("needs " + ex.RequiredDomains + ", has " + ex.AvailableDomains);
}
```

A rebalance plan moves nothing until you execute it:

```csharp
RebalancePlan plan = await client.CreateRebalancePlanAsync(tolerancePercent: 5);
while (plan.State == RebalancePlanStateEnum.Planning)
{
    await Task.Delay(1000);
    plan = (await client.ReadRebalancePlanAsync(plan.Id))!;
}
if (plan.State == RebalancePlanStateEnum.Ready && plan.TotalMoves > 0) await client.ExecuteRebalancePlanAsync(plan.Id);
```

Two calls can lose data and need a confirmation: `RetireStorageNodeAsync` and `RetireStorageVolumeAsync` (`confirmDataLoss: true`) when shards
on them were not rebuilt elsewhere, and `PurgeOrphanShardsAsync` (`Confirm = true`). Without it they throw
`DataLossConfirmationRequiredException`. After a database restore, rehydrate before you purge.

`Read...Async` methods return null and `DeleteProtectionPolicyAsync` returns false for an ID that does not exist; the others throw.

## Key renames and file-path errors

From 0.7.0 every key must also be a file path. The 0.7.0 migration renames the keys that cannot be (an empty part, a leading `/`, a
`.` or `..` part, a NUL byte, a part over 255 bytes, a file and folder clash, or a taken target) and records each rename. The REST
client lists the records ([Key renames](../../docs/REST_API.md#key-renames)); a Memory-mode node lists none:

```csharp
EnumerationResult<KeyRename> page = await client.EnumerateKeyRenamesAsync(new KeyRenameQuery { Container = "shop", Rule = KeyRenameRuleEnum.NulByte });
await foreach (KeyRename rename in client.AllKeyRenamesAsync(new KeyRenameQuery { Container = "shop" }))
{
    Console.WriteLine((rename.OldKey ?? "base64:" + rename.OldKeyBase64) + " -> " + rename.NewKey + " (" + rename.Rule + ")");
}
string csv = await client.ExportKeyRenamesCsvAsync(new KeyRenameQuery { Container = "shop" }); // header row first, unpaged
```

`ExportKeyRenamesCsvAsync` applies `Container`, `Rule`, `CreatedAfterUtc`, and `CreatedBeforeUtc` and ignores paging.

The file-path errors have exceptions of their own, all `PepperXException`: `InvalidKeyException` (400; `Key`, `Reason` as
`InvalidKeyReasonEnum`, `ReasonText`, and `Part` from the error's `Context`), `AlreadyExistsException`, `NotADirectoryException`,
`IsADirectoryException`, `NotAFileException`, `RenameCycleException`, and `NameCaseConflictException` (409 each).

## Files

The node filesystem API (`/v1.0/containers/{container}/fs`, see [docs/FILESYSTEM_API.md](../../docs/FILESYSTEM_API.md)) treats a container
as a tree of folders and files. Objects are named by a numeric ID that does not change on rename;
`PepperXRestClient.RootFolderId` (0) names the root folder. Path helpers resolve a path first.

```csharp
using System.Text;
using PepperX.Sdk;
using PepperX.Sdk.Models;

FileObject folder = await client.CreateDirectoriesAsync("shop", "reports/2026");                      // mkdir -p
FileEntry file = await client.CreateEntryAsync("shop", folder.ObjectId,
    new FileEntryCreateRequest { Name = "q1.csv", Kind = FileKindEnum.File });

await client.WriteFileAsync("shop", file.ObjectId, 0, Encoding.UTF8.GetBytes("id,sku,qty\n"));
await client.WriteFileAsync("shop", file.ObjectId, 11, Encoding.UTF8.GetBytes("1,A-100,3\n"));
FileReadResult? part = await client.ReadFileAsync("shop", file.ObjectId, 11, 9);                     // Data, Eof, ETag

await client.RenamePathAsync("shop", "reports", "archive");
await foreach (FileEntry entry in client.AllEntriesAsync("shop", folder.ObjectId, new FileEntryQuery { MaxResults = 100 }))
{
    Console.WriteLine(entry.Name + " " + entry.Kind);
}

FileResolution? found = await client.ResolvePathAsync("shop", "archive/2026/q1.csv");                // null when missing
using (Stream? stream = await client.OpenFileAsync("shop", file.ObjectId)) { /* seekable, reads by range */ }
await client.WriteFileByPathAsync("shop", "notes/todo.txt", Encoding.UTF8.GetBytes("ship it"), createParents: true);
```

| Method | Route |
|---|---|
| `ResolvePathAsync(container, path, followSymlinks)` | `GET .../fs/resolve`; null on 404 |
| `ReadFileObjectAsync`, `UpdateFileAttributesAsync(container, id, FileAttributesUpdate, ifMatch)` | `GET`, `PATCH .../fs/objects/{id}`; read is null on 404 |
| `EnumerateEntriesAsync(container, folderId, FileEntryQuery?)`, `AllEntriesAsync` | `POST .../entries/enumerate`; `AllEntriesAsync` follows `ContinuationToken` |
| `CreateEntryAsync(container, parentId, FileEntryCreateRequest)`, `CreateDirectoriesAsync(container, path)` | `POST .../entries` |
| `RemoveEntryAsync(container, parentId, name, expectKind)` | `DELETE .../entries?name=`; false on 404 |
| `DeleteFilesAsync(container, entries)`, `ReadFileDeleteAsync`, `CancelFileDeleteAsync`, `WaitForFileDeleteAsync(container, jobId, timeout, pollInterval, progress)` | `POST .../fs/delete`, `GET` and `DELETE .../fs/delete/{jobId}`; folders go with everything in them |
| `OpenZipAsync(container, entries)` | `POST .../fs/zip`; a `Stream` that arrives while the server writes it (REST only) |
| `RenameAsync`, `RenamePathAsync(container, source, target, replace)`, `LinkAsync` | `POST .../fs/rename`, `POST .../fs/link` |
| `ReadFileAsync(container, id, offset, count)`, `OpenFileAsync(container, id)` | `GET .../data?offset=&count=`; null on 404 |
| `WriteFileAsync(container, id, offset, data, stable = true, ifMatch)`, `CommitFileAsync` | `PUT .../data`, `POST .../commit` |
| `WriteFileByPathAsync(container, path, data, createParents)`, `ReadFileByPathAsync(container, path, offset, count)` | create, write at 0, truncate; resolve, read |

A large delete goes on after the call. Wait for it, and look at what was left:

```csharp
FileDeleteStatus status = await client.DeleteFilesAsync("shop", new[] { new FileEntryReference("reports/2025") });
status = await client.WaitForFileDeleteAsync("shop", status.JobId);
foreach (FileDeleteFailure left in status.Failures) Console.WriteLine(left.Path + ": " + left.Message);
```

`WriteFileAsync` commits before it answers by default. `stable: false` buffers the write on the controller that took it and
answers `Committed: false`; call `CommitFileAsync` on the same controller, and send the writes again when the commit's
`WriteVerifier` differs from theirs. Behind a balancer that spreads requests, keep `stable: true`.

The WebSocket client has the same methods over the `FileResolve`, `FileObjectRead`, `FileAttributesUpdate`, `FileEntryList`,
`FileEntryCreate`, `FileEntryDelete`, `FileDelete`, `FileDeleteRead`, `FileDeleteCancel`, `FileRename`, `FileLink`, `FileDataRead`, `FileDataWrite`, and `FileCommit` operations; bytes
travel in `DataBase64`, bounded by the server's message size.

Errors, all `PepperXException`: `StaleObjectException` (404, the ID no longer names anything; `ObjectId`), `LockConflictException`
(409; `Holder` with `ClientId`, `Owner`, `Offset`, `Length`, `InstanceId`), `ShareModeConflictException` and
`TooManyLinksException` (409), `WriteBufferFullException` (503; `RetryAfter`), and the file-path exceptions above. A folder that is
not empty is a `PepperXException` with `ApiErrorEnum.NotEmpty`.

`PepperX.Sdk.Models.FileAttributes` has the same name as `System.IO.FileAttributes`; in a file that imports both namespaces, add
`using FileAttributes = PepperX.Sdk.Models.FileAttributes;`.

## NFS exports

The REST client manages the controller's NFS exports (`/v1.0/admin/nfs/exports`, see the NFS exports section of
[docs/REST_API.md](../../docs/REST_API.md)). An export publishes a folder of a container, the root by default, to clients in
the given networks, which mount `host:/{Name}`. The export holds the folder's object ID, so it follows a later rename.

```csharp
using PepperX.Sdk;
using PepperX.Sdk.Models;

NfsExport export = await client.CreateNfsExportAsync(new NfsExportRequest
{
    Name = "shop",
    ContainerName = "shop",
    Path = "",                                            // the container root
    ClientNetworks = new List<string> { "10.0.4.0/24" },
    Squash = NfsSquashEnum.Root                           // the default; None and All are the others
});
foreach (string warning in export.Warnings ?? new List<string>()) Console.WriteLine(warning); // for example, NFS is off

EnumerationResult<NfsExport> page = await client.EnumerateNfsExportsAsync(new NfsExportQuery { ContainerName = "shop" });
await foreach (NfsExport each in client.AllNfsExportsAsync(new NfsExportQuery { Prefix = "shop" })) Console.WriteLine(each.Name);

NfsExportRequest change = NfsExportRequest.FromExport((await client.ReadNfsExportAsync(export.Id))!);
change.ReadOnly = true;
export = await client.UpdateNfsExportAsync(export.Id, change);  // full replace
bool deleted = await client.DeleteNfsExportAsync(export.Id);    // false when it did not exist
```

| Method | Route |
|---|---|
| `CreateNfsExportAsync(NfsExportRequest)` | `POST /v1.0/admin/nfs/exports`; the answer carries `Warnings` |
| `EnumerateNfsExportsAsync(NfsExportQuery?)`, `AllNfsExportsAsync` | `POST .../enumerate` (`MaxResults`, `Skip`, `ContinuationToken`, `ContainerName`, `Prefix`); ordered by name |
| `ReadNfsExportAsync(id)` | `GET .../{id}`; null on 404 |
| `UpdateNfsExportAsync(id, NfsExportRequest)` | `PUT .../{id}`, a full replace; start from `NfsExportRequest.FromExport` |
| `DeleteNfsExportAsync(id)` | `DELETE .../{id}`; false on 404 |

`NfsExportRequest` defaults: `Path` `""`, `ReadOnly` false, `Squash` `Root`, `AnonymousUid` and `AnonymousGid` 65534 (0 to
4294967294; the setters throw `ArgumentOutOfRangeException` outside that), `RequireTls` false. `Warnings` (create and update
only) says when NFS is off on the controller, when `0.0.0.0/0` or `::/0` lets any address mount, and when `Squash` is `None`.
`LastClientAddress` and `LastClientUtc` are the last client that mounted. Errors: an empty or invalid field is a
`PepperXException` with `ApiErrorEnum.BadRequest` (400; the body's `Context.Field` names it), a missing container or folder
`NotFound` (404), a taken name or `RequireTls` without an `Nfs.Tls` certificate `Conflict` (409), and a `Path` that names a file
`NotADirectoryException` (409).

### NFS settings

`ServerSettings.Nfs` is the `Nfs` block of the settings: hostname, ports, versions, `Tls`, grace period, limits, and
`ProxyProtocol`. It never holds the file handle secret, which is set only in the controller's environment
(`PEPPERX_NFS_FILE_HANDLE_SECRET`). `Protocols` lists `NFS` with scheme `nfs`. `SettingsUpdateRequest` takes the fields below.
`NfsGracePeriodSeconds`, `NfsSnapshotDirectory`, and `NfsServerHostnames` apply at once, the others at the next start; an empty string clears a TLS file.

`NfsEnabled`, `NfsHostname`, `NfsPort`, `NfsMountPort`, `NfsLockManagerPort`, `NfsRpcBindPort`, `NfsNsmPort`,
`NfsEnableNsmUdp`, `NfsServerHostnames`, `NfsEnableV3`, `NfsEnableV40`, `NfsEnableV41`, `NfsEnableV42`,
`NfsTlsPemCertificateFile`, `NfsTlsPemPrivateKeyFile`, `NfsTlsRequired`, `NfsGracePeriodSeconds`,
`NfsSnapshotDirectory`, `NfsProxyProtocolEnabled`, `NfsTrustedProxies`, `NfsProxyProtocolHeaderTimeoutMs`,
`NfsMaxConnections`, `NfsMaxIoBytes`.

`ServerSettings.Files` is the `Files` block ([docs/STORAGE.md](../../docs/STORAGE.md#files-settings)), changed with the fields below.
`FilesRenameWorkers` and `FilesDeferredDeleteWorkers` apply at the next start, the others at once. The two modes are numbers, not octal strings:
0644 is 420.

`FilesPieceBytes`, `FilesInlineMaxBytes`, `FilesManifestCheckpointEvery`, `FilesDefaultFileMode`,
`FilesDefaultDirectoryMode`, `FilesDefaultUid`, `FilesDefaultGid`, `FilesFeatureCheckIntervalSeconds`,
`FilesEntryCacheEntries`, `FilesWriteBackMaxBytes`, `FilesWriteBackMaxAgeMs`, `FilesCompactionMaxBytesPerSecond`,
`FilesLockLeaseSeconds`, `FilesRenameBatchKeys`, `FilesRenameWorkers`, `FilesDeferredDeleteIntervalSeconds`,
`FilesDeferredDeleteBatchSize`, `FilesDeferredDeleteWorkers`, `FilesMaxSymlinkDepth`, `FilesMaxLinkCount`,
`FilesEnforceModeBits`.

## File sharing

SMB shares and SMB accounts of the controller (`/v1.0/admin/smb/shares` and `/v1.0/admin/smb/accounts`, see
[docs/SMB.md](../../docs/SMB.md)). They work whether or not `Smb.Enabled` is set; a change reaches this controller's listener at
once. Shares are addressed by ID (`shr_...`), accounts by name, ignoring case.

```csharp
SmbAccount alice = await client.CreateSmbAccountAsync(new SmbAccountRequest
{
    Name = "alice", Uid = 1000, Gid = 1000, Groups = new List<long> { 2000 }, Password = "correct horse battery"
});

SmbShare share = await client.CreateSmbShareAsync(new SmbShareRequest
{
    Name = "shop",
    ContainerName = "shop",
    Path = "",                                            // the container root; a folder follows renames
    ClientNetworks = new List<string> { "10.0.4.0/24" },
    Accounts = new List<string> { "alice" },              // null: every account
    Encryption = SmbEncryptionEnum.Required
});
foreach (string warning in share.Warnings ?? new List<string>()) Console.WriteLine(warning); // SMB off, guests off, Memory mode

SmbAccountPasswordResult generated = await client.GenerateSmbAccountPasswordAsync("alice");
Console.WriteLine(generated.Password);                   // shown this once
await client.SetSmbAccountPasswordAsync("alice", "another long password");

await foreach (SmbShare item in client.AllSmbSharesAsync(new SmbShareQuery { Container = "shop" }))
{
    Console.WriteLine(item.Name + " " + item.Path + " " + item.LastClientAddress);
}
```

| Method | Route |
|---|---|
| `CreateSmbShareAsync(SmbShareRequest)` | `POST /v1.0/admin/smb/shares` |
| `EnumerateSmbSharesAsync(SmbShareQuery?)`, `AllSmbSharesAsync` | `POST .../shares/enumerate`; filters `Container`, `Prefix`; ordered by name |
| `ReadSmbShareAsync(id)` | `GET .../shares/{id}`; null on 404 |
| `UpdateSmbShareAsync(id, SmbShareRequest)` | `PUT .../shares/{id}`; replaces the whole share |
| `DeleteSmbShareAsync(id)` | `DELETE .../shares/{id}`; false on 404; the files stay |
| `CreateSmbAccountAsync(SmbAccountRequest)` | `POST /v1.0/admin/smb/accounts` |
| `EnumerateSmbAccountsAsync(SmbAccountQuery?)`, `AllSmbAccountsAsync` | `POST .../accounts/enumerate`; filters `Source`, `Prefix`; ordered by name |
| `ReadSmbAccountAsync(name)` | `GET .../accounts/{name}`; null on 404 |
| `UpdateSmbAccountAsync(name, SmbAccountRequest)` | `PUT .../accounts/{name}`; replaces `Uid`, `Gid`, `Groups`; keeps the password |
| `DeleteSmbAccountAsync(name)` | `DELETE .../accounts/{name}`; false on 404 |
| `SetSmbAccountPasswordAsync(name, password)`, `GenerateSmbAccountPasswordAsync(name)` | `PUT .../accounts/{name}/password` with `{ Password }` or `{ Generate: true }` |

`UpdateSmbShareAsync` sends every field of `SmbShareRequest`: one left at its default takes that default (`Accounts` null is every
account, `GuestAccess` `ReadWrite`, `Encryption` `Preferred`). Neither the password nor its NT one-way function value is ever returned:
an account shows `HasPassword` and `PasswordSetUtc`, and only `GenerateSmbAccountPasswordAsync` answers with a password. Accounts from
`Smb.Accounts` list with `Source` `SmbAccountSourceEnum.Settings`; changing or deleting one throws a `PepperXException` with 409
`Conflict`. A `Path` that names a file throws `NotADirectoryException`.

The WebSocket client has the same methods over the `SmbShareList`, `SmbShareCreate`, `SmbShareRead`, `SmbShareUpdate`,
`SmbShareDelete`, `SmbAccountList`, `SmbAccountCreate`, `SmbAccountRead`, `SmbAccountUpdate`, `SmbAccountDelete`, and
`SmbAccountSetPassword` operations, with the share ID or account name in `Key`.

`ServerSettings.Smb` is the `Smb` block of the settings (listener, dialects, guest IDs, `MinAccountPasswordLength`, the names in
`Smb.Accounts`; never the account key), and `Protocols` lists `SMB` with scheme `smb`. `SettingsUpdateRequest` takes `SmbEnabled`,
`SmbPort`, `SmbMinDialect`, `SmbMaxDialect`, `SmbServerName`, and `SmbMaxConnections` (at the next start) and `SmbAllowGuest`, `SmbPreviousVersions`,
`SmbGuestUid`, `SmbGuestGid`, `SmbMaxCredits`, and `SmbMinAccountPasswordLength` (live).

## Open files and locks

The files that NFS and SMB clients have open and the byte ranges they have locked (`/v1.0/admin/files/holds`), on every
controller and on Warden's file servers. Release what a client left behind when it is gone for good: nothing checks that it
is, and a client that is still there loses its lock or open file without being asked.

```csharp
await foreach (FileHold hold in client.AllFileHoldsAsync(new FileHoldQuery { Kind = FileHoldKindEnum.Lock, Containers = new List<string> { "shop" } }))
{
    Console.WriteLine(hold.Path + " locked by " + hold.ClientName + " since " + hold.SinceUtc + ", id " + hold.Id);
}

FileHoldReleaseResult result = await client.ReleaseFileHoldsAsync(new FileHoldReleaseRequest { Id = holdId, Reason = "build-07 was replaced" });
foreach (FileHoldReleaseItem item in result.Items) Console.WriteLine(item.Hold.Path + ": " + item.Outcome + " " + item.Message);

// Everything one client holds; Containers limits it.
await client.ReleaseFileHoldsAsync(new FileHoldReleaseRequest { ClientId = clientId });
```

| Method | Route |
|---|---|
| `EnumerateFileHoldsAsync(FileHoldQuery?)`, `AllFileHoldsAsync` | `POST /v1.0/admin/files/holds/enumerate`; filters `Kind`, `Protocol`, `ClientId`, `NodeId`, `Containers`; the oldest first |
| `ReleaseFileHoldsAsync(FileHoldReleaseRequest)` | `POST /v1.0/admin/files/holds/release`; exactly one of `Id` and `ClientId`; throws on 404 |

A release takes up to about 10 seconds when another controller or a Warden serves the client. An item that is still
`Pending` then is released by that server when it can. The WebSocket client has the same methods over the `FileHoldEnumerate`
and `FileHoldRelease` operations.

## Server mode and memory

A controller runs in Durable mode (PostgreSQL and disk) or Memory mode (RAM only, nothing survives a
restart). `ServerModeAsync()` and `HealthInfoAsync()` report it, and `StatisticsAsync()` adds a
`Memory` section on a Memory controller.

```csharp
if (await client.ServerModeAsync() == ServerModeEnum.Memory)
{
    MemoryStatistics memory = await client.MemoryStatisticsAsync();
    TopKeysResponse largest = await client.TopKeysAsync(count: 10);
}
```

`RestartAsync(confirmDataLoss)` asks the controller to restart onto its current settings file. A Memory
controller refuses with `DataLossConfirmationRequiredException` unless `confirmDataLoss` is true.

`MemoryStatisticsAsync` and `TopKeysAsync` (REST, `GET /v1.0/admin/memory` and
`GET /v1.0/admin/memory/top-keys`) and the WebSocket `MemoryStatisticsAsync` (the `Memory` operation)
work in either mode. A Durable controller answers without an error: the result has `Applicable` false,
zero counters, and no keys, because Durable mode has no memory limit. Check `Applicable` before
reading the numbers. `TopKeysAsync(count, container, valueType)` filters by value type, and the
WebSocket client has `TopKeysAsync` too (the `MemoryTopKeys` operation).

`UpdateMemoryAsync` changes a Memory controller's limit, eviction policy, or sampling at once, as Redis
`CONFIG SET` does (REST `PUT /v1.0/admin/memory`, WebSocket `MemoryUpdate`). A Durable controller refuses it
with `NotSupportedInModeException`.

```csharp
MemoryStatistics after = await client.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionPolicy = "allkeys-lru" });
```

### Settings

`ReadSettingsAsync` returns the controller's settings, including the `Memory`, `StructuredValues`, and
`RespDataTypes` blocks. `UpdateSettingsAsync` applies a partial update and saves it to the controller's
settings file; only the properties you set are sent. The result lists what took effect at once in
`AppliedLive` and what waits for the next start in `RestartRequired` (both by settings-file path,
such as `Storage.Memory.EvictionPolicy`). `Warnings` carries only the data-loss notice of a mode
switch. `ServerSettings.Mode` is the mode in the settings file, which can differ from the running mode
until the controller restarts.

```csharp
ServerSettings updated = await client.UpdateSettingsAsync(new SettingsUpdateRequest
{
    RespNotifyKeyspaceEvents = "KEA",
    MemoryLockStripes = 8192
});
// updated.AppliedLive: Resp.NotifyKeyspaceEvents; updated.RestartRequired: Storage.Memory.LockStripes
```

#### For the whole cluster

`UpdateClusterSettingsAsync` gives settings one value for every controller, also for those that start later. `Cluster` in
the result says what became of the change on each. `ReadClusterSettingsAsync` returns the same `ClusterSettings` later, with
the values as `JsonElement` by setting name. `ReleaseClusterSettingAsync` lets each controller have its own value again, and returns
null when the setting was not set for the cluster. Until then `UpdateSettingsAsync` with another value throws a
`PepperXException` with `ErrorType` `Conflict`; `ServerSettings.SetForCluster` lists the names. A Memory controller throws
`NotSupportedInModeException`. A state that the SDK does not know reads as `Unknown`.

```csharp
ServerSettings result = await client.UpdateClusterSettingsAsync(new SettingsUpdateRequest { DistributedRepairConcurrency = 8 });
foreach (ControllerSettingsState controller in result.Cluster!.Controllers)
    Console.WriteLine(controller.Hostname + ": " + controller.State + " " + controller.Error);

ClusterSettings cluster = await client.ReadClusterSettingsAsync();
int value = cluster.Settings["DistributedRepairConcurrency"].GetInt32();

await client.ReleaseClusterSettingAsync(nameof(SettingsUpdateRequest.DistributedRepairConcurrency));
```

`StatisticsAsync` also reports `KeysByType` and a `Snapshots` section (structured-value snapshot lag
and counters; `Applicable` is false on a Memory controller).

## Errors for data types

Each of these derives from `PepperXException`, so existing `catch` blocks still see them:

| Exception | When |
|---|---|
| `CommandErrorException` | The command returned a Redis error. `RedisMessage` is the Redis text verbatim and `ErrorCode` its first word, such as `WRONGTYPE`. |
| `CommandNotAllowedException` | The command is refused on the command interface: blocking, pub/sub, connection, server, and transaction-control commands run only over RESP. Also a script, on a controller that does not allow scripts here. |
| `InvalidValueEnvelopeException` | A written envelope is malformed. `JsonPath` points at the offending member, such as `$.Value[0].Score`. |
| `InsufficientStorageException` | A Memory controller reached its memory limit, or no volume has room (507). |
| `StorageUnavailableException` | Too few storage nodes can be reached to read or write the object now (503). Try again later. |
| `PolicyUnsatisfiableException` | A protection policy needs more failure domains than there are (409). `PolicyName`, `FailureDomainLevel`, `RequiredDomains`, and `AvailableDomains` say what is missing. |
| `NotSupportedInModeException` | The operation does not apply in this controller's mode (409): backups, rehydrate, or a storage change on a Memory controller, or changing memory settings (`PUT /v1.0/admin/memory`) on a Durable controller. |
| `DataLossConfirmationRequiredException` | Restarting a Memory controller, retiring a storage node or volume whose data is not rebuilt, or purging orphan shards, without confirming data loss. |

Change notifications also report in-place changes: a command that modifies a value raises an event
with `EventType == ObjectEventTypeEnum.Modified`, plus `ValueType`, `Command`, and `Version`. Event
types this SDK does not know map to `Unknown` instead of failing.

## Analytics

The controller's built-in analytics (see [ANALYTICS.md](../../docs/ANALYTICS.md)): request counts, errors,
throughput, and latency split into time to first byte and total, for every protocol, plus gauges,
slow requests, and top keys. `PepperXRestClient` has `AnalyticsSeriesAsync`,
`AnalyticsBreakdownAsync`, `AnalyticsHistogramAsync`, `AnalyticsGaugesAsync`, `AnalyticsLiveAsync`,
`AnalyticsSlowRequestsAsync`, `AnalyticsTopKeysAsync`, `AnalyticsCatalogAsync`, and
`ResetAnalyticsAsync(bool confirm)`. `PepperXWebsocketClient` has the same reads through the
`Analytics` operation; reset is REST only.

Each read takes an optional `AnalyticsQuery`: a `Range` (`AnalyticsRangeEnum.Hour`, `Day`, `Week`,
`Month`) or `FromUtc` and `ToUtc`, `BucketMinutes`, filters (`Protocols`, `Operations`, `Container`,
`Node`, `StatusClass`, `ExcludeStatus`), `GroupBy`, `Top`, `Latency` (`Ttfb` or `Total`), and `ExcludeBlocking`. Every
windowed response carries `Mode`, `FromUtc`, `ToUtc`, `BucketMinutes`, `Resolution`, `Partial`, and
`Nodes`.

Watch your traffic:

```csharp
using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000"))
{
    // Requests per protocol over the last hour, one point per minute
    AnalyticsSeriesResponse requests = await client.AnalyticsSeriesAsync(
        AnalyticsMetricEnum.Requests,
        new AnalyticsQuery(AnalyticsRangeEnum.Hour) { GroupBy = AnalyticsGroupByEnum.Protocol });

    Console.WriteLine($"{requests.Totals.Count} requests, peak {requests.Totals.PeakRequestsPerSecond}/s");
    foreach (AnalyticsSeries series in requests.Series)
        Console.WriteLine($"{series.Name}: {series.Points.Sum(p => p.Count)}");

    // The slowest operations of the day by p99 time to first byte
    AnalyticsBreakdownResponse slowest = await client.AnalyticsBreakdownAsync(
        AnalyticsGroupByEnum.Operation,
        new AnalyticsQuery(AnalyticsRangeEnum.Day),
        orderBy: AnalyticsOrderByEnum.P99,
        limit: 5);

    foreach (AnalyticsBreakdownRow row in slowest.Rows)
        Console.WriteLine($"{row.Protocol} {row.Operation}: p99 {row.Ttfb?.P99Ms} ms to first byte, {row.Total?.P99Ms} ms total");

    // Hot keys; Applicable is false when Analytics.CaptureKeys is off
    AnalyticsTopKeysResponse hot = await client.AnalyticsTopKeysAsync(limit: 10);
    foreach (AnalyticsTopKey key in hot.Keys)
        Console.WriteLine($"{key.ContainerName}/{key.Key ?? key.KeyBase64}: about {key.EstimatedCount}");
}
```

`AnalyticsTopKey`, `AnalyticsSlowRequest`, and `AnalyticsUploadInfo` carry `Key` and `KeyBase64` (a
key that is not valid text has `Key == null`), and `KeyBytes` returns the key's bytes either way.
Enum values the SDK does not know read as `null` instead of failing. The settings block is
`ServerSettings.Analytics` (`AnalyticsSettings`), and `SettingsUpdateRequest` has the flat fields
`AnalyticsEnabled` through `AnalyticsCaptureClients`:

```csharp
ServerSettings updated = await client.UpdateSettingsAsync(new SettingsUpdateRequest { AnalyticsCaptureKeys = false });
// updated.AppliedLive: Analytics.CaptureKeys
```

## Authenticating through Warden

PepperX.Warden adds authentication, roles, and tenants in front of PepperX. A client sends no
credentials unless you ask it to; pass `PepperXAuthOptions` to turn it on:

```csharp
// A user session: signs in with POST /v1.0/token and refreshes before the token expires.
PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", PepperXAuthOptions.FromLogin("ada@example.com", password, tenantId));

// Other modes.
PepperXAuthOptions.FromToken(token, tenantId);                      // fixed bearer token
PepperXAuthOptions.FromCredentialSession(accessKey, secretKey);     // credential exchanged for a session
PepperXAuthOptions.FromAccessKey(accessKey, secretKey, tenantId);   // x-access-key and x-secret-key
PepperXAuthOptions.FromSignedRequests(accessKey, secretKey, tenantId); // HMAC-SHA256 signed requests

// The WebSocket client can share the REST client's session.
PepperXWebsocketClient ws = new PepperXWebsocketClient("ws://127.0.0.1:8002/", client.Authenticator!);
```

`TenantId` is sent as `x-tenant-guid`. Token helpers call Warden's token routes directly:
`IssueTokenAsync`, `IssueCredentialTokenAsync`, `RefreshTokenAsync`, `RevokeTokenAsync`,
`ValidateTokenAsync`, `TokenDetailsAsync`, `WhoAmIAsync`, and `LogoutAsync`.

Warden writes its enums in camelCase (`"administrator"`, `"tenant"`). The SDK reads them into the
`PepperX.Sdk.Warden` enums in any case, and an unknown value reads as `null`: `TokenDetails.PrincipalType`
and `Scheme`, `TokenResponse.PrincipalType`, `TokenPermission.Type`, `Scope`, `ResourceTypes`, and
`OperationTypes`, `WardenEffectivePermissions.PrincipalType`, `WardenPermissionSummary.Type` and `Scope`, and
`WardenAuditRecord.ResourceType`. Compare with the enum members (`WardenPrincipalTypeEnum.Administrator`), not
with strings. `PepperXRequestSigner`
exposes the signing function on its own; it matches Warden's signer byte for byte (checked against
`sdk/fixtures/auth/signing-vectors.json`, which Warden's test suite generates).

## Managing Warden

`WardenManagementClient` (namespace `PepperX.Sdk.Warden`) covers Warden's management API, which
listens on its own port (9000 by default). Sign in with any `PepperXAuthOptions` above (leave the tenant
out for an administrator), share a `PepperXAuthenticator`, or use an admin API key (`x-api-key`,
accepted on the management port only). Session tokens are issued against the management URL.

```csharp
using PepperX.Sdk.Warden;

// Warden's bootstrap administrator defaults: public development values, change the password in production.
using (WardenManagementClient warden = new WardenManagementClient("http://127.0.0.1:9000", PepperXAuthOptions.FromLogin("admin@pepperx", "password")))
{
    WardenHealth health = await warden.HealthAsync();      // no credentials needed; ReadyAsync returns its body on 503 too
    TokenDetails me = await warden.WhoAmIAsync();          // PrincipalType, IsAdmin, IsTenantAdmin, roles, permissions
}

// Or with an admin API key.
WardenManagementClient admin = WardenManagementClient.WithApiKey("http://127.0.0.1:9000", apiKey);
```

System collections hang off the client (`Accounts`, `Administrators`, `Tenants`, `Audit`,
`RequestHistory`); everything inside a tenant hangs off `Tenant(id)`:

```csharp
WardenTenant tenant = await admin.Tenants.CreateAsync(new WardenTenantRequest { Name = "acme" });
WardenTenantScope acme = admin.Tenant(tenant.Id);

WardenUser user = await acme.Users.CreateAsync(new WardenUserRequest { Email = "ada@acme.test", Password = "S3cret-pass!" });
await acme.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = user.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant });
await acme.Users.UpdateAsync(user.Id, new WardenUserRequest { FirstName = "Ada" });   // properties left null keep their values
WardenUser? missing = await acme.Users.ReadAsync("usr_missing");                       // null when missing or in another tenant
```

The tenant scope has `Users` (with `NukeAsync`, `RevokeSessionsAsync`, and `PermissionsAsync`),
`Credentials` (with `RotateAsync` and `PermissionsAsync`), `Sessions` (with `RevokeAsync`), `Roles` (with
`BuiltInAsync` and `CloneAsync`), `Permissions`, `RolePermissionMaps`, `UserRoleAssignments`,
`UserRoleMaps`, `CredentialScopeAssignments`, `Audit`, `Containers` (with `AdoptAsync`, `ReleaseAsync`,
`SetRespIndexAsync`, and `SetFileAccessAsync`), `ProtectionPolicies`, `FileProtocols`, and `KerberosRealms` (see
[NFS through Warden](#nfs-through-warden)). The client also has `ListContainerFindingsAsync`, `GetSettingsAsync`,
`UpdateSettingsAsync`, `RestartAsync`, and the token helpers listed above. Controller status and drain
(`/v1.0/proxy/...`) are not wrapped yet; call them over HTTP as `docs/WARDEN_REST_API.md` shows.

### Paging

Every collection has `ListAsync` (`GET` with query parameters), `EnumerateAsync` (`POST .../enumerate`
with the query in the body), and `AllAsync`, which follows `ContinuationToken` until the last page:

```csharp
WardenEnumerationResult<WardenUser> page = await acme.Users.ListAsync(new WardenEnumerationQuery { MaxResults = 2 });
WardenEnumerationResult<WardenUser> next = await acme.Users.EnumerateAsync(new WardenEnumerationQuery { MaxResults = 2, ContinuationToken = page.ContinuationToken });

await foreach (WardenUser u in acme.Users.AllAsync(new WardenEnumerationQuery { MaxResults = 100, Ordering = WardenEnumerationOrderEnum.CreatedAscending }))
{
    Console.WriteLine(u.Email);
}
```

`ListAsync` throws `ArgumentException` for fields its `GET` route does not take (creation bounds, more
than one audit event type); use `EnumerateAsync` for those.

Audit queries (`WardenAuditQuery`) filter by `Protocol`, `RequestType` (for example `ContainerCreate` or
`ObjectWrite`), `StatusCode`, and `SessionId` on both `ListAsync` and `EnumerateAsync`. Warden audits refusals and
management events, not every permitted request (request history has those), so a successful S3 `PutObject` leaves
no `ObjectWrite` audit record while a denied one does:

```csharp
WardenEnumerationResult<WardenAuditRecord> denied = await acme.Audit.ListAsync(new WardenAuditQuery
{
    Protocol = WardenProtocolEnum.S3,
    RequestType = "ObjectWrite",
    StatusCode = 403
});
```

### S3 data plane settings

`dataPlane.s3Protocol` is typed as `WardenS3ProtocolSettings`: `Regions`, `Service`, `ClockSkewSeconds`,
`MaxPresignedExpirySeconds`, `ListBufferLimitBytes`, `ErrorBufferLimitBytes`, `DeleteObjectsBodyLimitBytes`,
`BaseDomains` (for virtual-hosted addressing), and `PostObjectEnabled`. An update sends only the properties you set
and applies without a restart.

```csharp
WardenS3ProtocolSettings s3 = await admin.GetS3ProtocolSettingsAsync();
await admin.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { BaseDomains = new List<string> { "s3.example.com" } });

try
{
    await admin.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { BaseDomains = new List<string> { "bad domain!" } });
}
catch (WardenException ex) when (ex.Code == "InvalidSettings")
{
    foreach (WardenFieldError error in ex.FieldErrors())
        Console.WriteLine(error.Field + ": " + error.Message);   // DataPlane.S3Protocol.BaseDomains: ...
}

List<string> fromEnvironment = await admin.GetOverriddenFieldsAsync();   // fields an environment variable sets
```

`WardenException.FieldErrors()` reads the `field` and `message` of each entry in `Details`, for any validation
error. `GetOverriddenFieldsAsync` returns the settings fields an environment variable overrides; changing them
through the settings API has no effect until that variable is removed.

### NFS through Warden

Warden can terminate NFS for its tenants. A system administrator turns the listener on and chooses which methods
tenants may use; each tenant then turns NFS on with mutual TLS (client certificates registered on credentials),
Kerberos (realms with a service keytab), or both. AUTH_SYS alone is never accepted.

```csharp
// System settings: files (live) and dataPlane.nfs (restart, except ServerHostnames).
await admin.UpdateFilesSettingsAsync(new WardenFilesSettings { AllowedNfsMethods = new List<WardenNfsAuthMethodEnum> { WardenNfsAuthMethodEnum.Tls, WardenNfsAuthMethodEnum.Kerberos } });
await admin.UpdateNfsListenerSettingsAsync(new WardenNfsListenerSettings { Enabled = true, ServerHostnames = new List<string> { "nfs.example.com" } });

// A tenant's file-protocol settings; System reports what the system allows.
WardenTenantFileProtocols files = await acme.FileProtocols.UpdateAsync(new WardenTenantFileProtocolsRequest
{
    Nfs = new WardenNfsTenantSettingsRequest { Enabled = true, Tls = WardenFileAuthModeEnum.Allowed, Kerberos = WardenFileAuthModeEnum.Allowed, KerberosMinimumFlavor = WardenKerberosFlavorEnum.Krb5i }
});

// Mutual TLS: register the client's certificate (PEM, never a private key) on a credential.
WardenClientCertificate cert = await acme.Credentials.Certificates(credentialId).CreateAsync(new WardenClientCertificateRequest { Name = "build-host", CertificatePem = pem });

// Kerberos: register the realm, upload its keytab (bytes, sent base64), and map principals.
WardenKerberosRealm realm = await acme.KerberosRealms.CreateAsync(new WardenKerberosRealmRequest { Realm = "CORP.EXAMPLE", Kdcs = new List<string> { "kdc.corp.example" } });
realm = await acme.KerberosRealms.UploadKeytabAsync(realm.Id, File.ReadAllBytes("nfs.keytab"));   // or UploadKeytabBase64Async
await acme.KerberosRealms.Principals(realm.Id).CreateAsync(new WardenKerberosPrincipalMapRequest { Principal = "ada", UserId = user.Id });
```

`Credentials.Certificates(id)` has the paging methods plus `CreateAsync`, `ReadAsync`, `UpdateAsync` (name and
`Active` only), and `DeleteAsync`. `KerberosRealms` has the same plus `UploadKeytabAsync`, `UploadKeytabBase64Async`,
`RemoveKeytabAsync`, and `Principals(id)`, whose mappings are created, read, and deleted but never updated. A realm
lists its keytab's entries (`KeytabEntries`) but never the keytab itself. Users and credentials carry `PosixUid` and
`PosixGid`, the ids NFS clients see as owners; Warden allocates them on create, and `WardenUserRequest` and
`WardenCredentialRequest` may set them (1000 to 2147483646, not 65534, a uid unique in the tenant).

### SMB through Warden

A tenant offers SMB when it turns it on with access keys, SMB passwords, Kerberos, or any of them together. A client signs in with an access key and
its secret key, or with a user's ID and the SMB password an administrator set. With
Kerberos it presents a ticket of a realm the tenant registered, whose keytab holds the `cifs/<host>@REALM` key.

```csharp
await admin.UpdateSmbListenerSettingsAsync(new WardenSmbListenerSettings { Enabled = true, ServerHostnames = new List<string> { "files.example.com" } });   // needs a restart
await acme.FileProtocols.UpdateAsync(new WardenTenantFileProtocolsRequest
{
    Smb = new WardenSmbTenantSettingsRequest { Enabled = true, AccessKey = true, Password = true, Encryption = WardenSmbEncryptionEnum.Preferred }
});
WardenUser updated = await acme.Users.SetSmbPasswordAsync(user.Id, smbPassword);   // 12 to 256 characters, not the login password
await acme.Users.RemoveSmbPasswordAsync(user.Id);
```

The SMB password is never returned; `WardenUser.SmbPasswordSetUtc` says when it was set. Changing or removing it ends the SMB
sessions made with it. `WardenFilesSettings.AllowedSmbMethods` limits what tenants may turn on.

### Containers over NFS and SMB

Every container is offered over the file protocols its tenant offers. `Containers.SetFileAccessAsync` withdraws one from NFS or SMB, or lets every
NFS and SMB client only read it, administrators included; clients that are connected follow. It never grants anything, and
REST and S3 are not affected. It needs Update on the container and is audited as `WardenAuditEventTypeEnum.ContainerFileAccessUpdated`. `FileProtocols.ReadConnectAsync` returns what
connecting needs (the methods in force, host names, ports, encryption) to anyone of the tenant.

```csharp
WardenContainer media = await acme.Containers.SetFileAccessAsync(containerId, new WardenContainerFileAccessRequest { Smb = false, ReadOnly = true });   // NFS keeps its value
WardenFileProtocolsConnect connect = await acme.FileProtocols.ReadConnectAsync();
Console.WriteLine($"{media.FileAccess!.Smb} {connect.Nfs.Enabled} {connect.Nfs.Port}");
```

### Open files and locks through Warden

`acme.FileProtocols.Holds` lists and releases what NFS and SMB clients hold in the tenant's containers, by their names in the
tenant. It needs Admin on Tenant. `ReleaseAsync` is meant for a client that is known to be gone, as
[above](#open-files-and-locks), and is audited as `WardenAuditEventTypeEnum.FileHoldsReleased`.

```csharp
await foreach (FileHold hold in acme.FileProtocols.Holds.AllAsync(new WardenFileHoldQuery { Protocol = FileStateProtocolEnum.Smb })) Console.WriteLine(hold.Path);
FileHoldReleaseResult released = await acme.FileProtocols.Holds.ReleaseAsync(new FileHoldReleaseRequest { ClientId = clientId, Reason = "laptop lost" });
```

### Credentials

Creating or rotating a credential returns its secret key once; afterwards only `SecretKeyLast4` is
readable. A credential never exceeds its owner's rights and also needs a scope assignment:

```csharp
WardenCredentialSecret key = await acme.Credentials.CreateAsync(new WardenCredentialRequest { UserId = user.Id, Name = "ci", AuthMode = WardenCredentialAuthModeEnum.Hybrid });
await acme.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = key.Credential!.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant });

using (PepperXRestClient data = new PepperXRestClient("http://127.0.0.1:8000", PepperXAuthOptions.FromSignedRequests(key.Credential.AccessKey!, key.SecretKey!, tenant.Id)))
{
    await data.CreateContainerAsync("photos");
}

WardenCredentialSecret rotated = await acme.Credentials.RotateAsync(key.Credential.Id);   // the old secret stops working
```

### Nukes

`Tenants.NukeAsync` deletes a tenant with its containers on the controller, users, credentials, sessions,
roles, assignments, request history, and audit records; one system audit record survives. It takes the
tenant ID again as an explicit confirmation, never filled in for you, and is for system administrators
only. A plain tenant delete is refused with 409 `TenantHasContainers` while containers exist.
`Users.NukeAsync` deletes a user with its credentials, sessions, and assignments.

```csharp
WardenTenantNukeResult result = await admin.Tenants.NukeAsync(tenant.Id, tenant.Id);
WardenUserNukeResult gone = await acme.Users.NukeAsync(user.Id);
```

When a backend container cannot be deleted, the tenant nuke throws a `WardenException` with code
`TenantNukeIncomplete`; `TenantNukeResult()` on it says what was deleted and what remains. Run the nuke
again to finish.

Only system administrators (an administrator, an admin API key, or a user with `IsAdmin`) may grant
`IsAdmin` or nuke tenants. `IsTenantAdmin` may be granted by system administrators or by the tenant's
own `IsTenantAdmin` users, who may also nuke other users of their tenant (not themselves, and not
`IsAdmin` users). The `TenantAdmin` role alone is not enough for either, and a tenant administrator's
credential is not a tenant administrator.

### Management errors

Failures throw `WardenException`, a `PepperXException` with `Code` (Warden's error code, such as
`Forbidden`, `Protected`, `ConfirmationRequired`, or `TenantHasContainers`), `StatusCode`, `ErrorType`
(from the status: `BadRequest`, `NotAuthorized`, `Forbidden`, `NotFound`, `Conflict`, and so on),
`RequestId`, `TraceId`, and `Details`.

```csharp
try
{
    await acme.Users.NukeAsync(user.Id);
}
catch (WardenException ex) when (ex.ErrorType == ApiErrorEnum.Forbidden)
{
    Console.WriteLine(ex.Code + " " + ex.RequestId);
}
```

## Using S3

PepperX's S3 endpoint (port 8001 by default, or Warden's S3 data plane) works with `AWSSDK.S3`; this SDK does not
wrap it. Objects written over S3 and over this SDK share one namespace: a bucket is a container, and user
metadata, content headers, and checksums written on one side read back on the other.
`src/Sdk.ConsoleApp/S3Example.cs` is a complete, tested example.

```csharp
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

AmazonS3Config config = new AmazonS3Config
{
    ServiceURL = "http://127.0.0.1:8001",
    ForcePathStyle = true,                 // false for virtual-hosted addressing, below
    AuthenticationRegion = "us-west-1",    // the node's S3.Region, or one of Warden's regions
    UseHttp = true
};
using AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);

await s3.PutBucketAsync(new PutBucketRequest { BucketName = "reports" });
PutObjectRequest put = new PutObjectRequest
{
    BucketName = "reports",
    Key = "q4.txt",
    ContentBody = "Quarterly numbers",
    ChecksumAlgorithm = ChecksumAlgorithm.SHA256
};
put.Metadata.Add("owner", "ada");
put.Headers.ContentDisposition = "attachment; filename=\"q4.txt\"";
await s3.PutObjectAsync(put);

// Lock: create only if absent; a second attempt is 412 PreconditionFailed.
await s3.PutObjectAsync(new PutObjectRequest { BucketName = "reports", Key = "lock", ContentBody = "worker-1", IfNoneMatch = "*" });

// Compare and swap: write only if the ETag still matches.
await s3.PutObjectAsync(new PutObjectRequest { BucketName = "reports", Key = "counter", ContentBody = "2", IfMatch = etag });

string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
{
    BucketName = "reports", Key = "q4.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(10), Protocol = Protocol.HTTP
});
```

- **Credentials.** A bare controller takes its `S3.StaticAccessKey` and `S3.StaticSecretKey` (or any keys when
  `S3.AllowAnonymous` is true). Through Warden, use a credential's access key and secret key; the credential needs
  a scope assignment, and its user a role, that permit the operations.
- **Addressing.** Path-style (`ForcePathStyle = true`) always works. For virtual-hosted addressing set
  `ForcePathStyle = false` and point `ServiceURL` at a base domain the server knows: the controller's `S3.BaseDomains` or
  Warden's `dataPlane.s3Protocol.baseDomains`. `s3.localhost` works locally because `*.localhost` resolves to the
  loopback address.
- **Checksums.** Uploads at the SDK's default checksum setting (CRC32) and uploads with an explicit
  `ChecksumAlgorithm` both have their checksum stored and returned by `HeadObject` and `GetObject` with
  `ChecksumMode = ChecksumMode.ENABLED`.
- **Conditional GET.** `EtagToNotMatch` with the current ETag answers 304, which `AWSSDK.S3` surfaces as an
  `AmazonS3Exception` with `StatusCode` `NotModified`.

Run the example with `dotnet run --project src/Sdk.ConsoleApp -- s3`. It reads `PEPPERX_S3_URL` (default
`http://127.0.0.1:8001`), `PEPPERX_S3_ACCESS_KEY` and `PEPPERX_S3_SECRET_KEY` (default `PEPPERX_ACCESS_KEY` and
`PEPPERX_SECRET_KEY`), `PEPPERX_S3_REGION` (default `us-west-1`), and `PEPPERX_S3_ADDRESSING` (`virtual` for
virtual-hosted, otherwise path-style). When the controller at `PEPPERX_URL` answers over REST (with `PEPPERX_ACCESS_KEY`,
`PEPPERX_SECRET_KEY`, and `PEPPERX_TENANT` if set), it also reads the S3-written object back over REST.

## Other protocols

PepperX also speaks Redis RESP and MCP. Use their standard clients (`StackExchange.Redis` and any MCP client); this
SDK has no MCP client. See the protocol references in the [repository root](../../README.md).

## Running the tests and the walkthrough

Both need a running controller:

```bash
export PEPPERX_URL=http://127.0.0.1:8000
export PEPPERX_WS_URL=ws://127.0.0.1:8002/

dotnet run --project src/Test.Automated     # Touchstone suites
dotnet run --project src/Sdk.ConsoleApp     # narrated end-to-end walkthrough
dotnet run --project src/Sdk.ConsoleApp -- datatypes   # data types walkthrough, either mode
dotnet run --project src/Sdk.ConsoleApp -- keys        # binary keys and the empty key
dotnet run --project src/Sdk.ConsoleApp -- versioning  # versioning: overwrite, list, delete, undelete, restore
dotnet run --project src/Sdk.ConsoleApp -- s3          # the S3 example with AWSSDK.S3 (see "Using S3")
```

The data types walkthrough builds a leaderboard, a session hash with field expiry, a job queue on a
stream with a consumer group, an atomic transfer, a JSON document, a Bloom filter, a time series,
vector similarity search, a backup and restore, and a snapshot, rollback, and clone (both skipped on a Memory controller). The `SdkUnit` and
`SdkKeys` suites need no controller. The `SdkKeysLive` suite (binary keys and the empty key) runs only when
`PEPPERX_M24=1` is set, against a server with binary and empty key support. The `SdkVersioning` suite
needs no controller; `SdkVersioningLive` runs only when `PEPPERX_VERSIONING=1` is set, against a server with
the versioning engine. The `SdkObjectAttributes` suite (user metadata, content headers, conditions, Warden S3
settings, from the shared fixtures) needs no controller; `SdkObjectAttributesLive` runs against the controller, its per-version
case only with `PEPPERX_VERSIONING=1`. `SdkS3Live` runs the S3 example against `PEPPERX_S3_URL` and skips when
nothing answers there. The `SdkSnapshotUnit` suite (snapshots and clones, from the shared fixture) needs no controller; `SdkSnapshot`
runs against the controller. The `SdkNfsExportsUnit` and `SdkNfsSettingsUnit` suites (NFS exports and settings, from the shared fixtures) need no controller;
`SdkNfsExports` runs against a bare controller (it skips through Warden). The `SdkFileHoldsUnit` suite (open files and locks, from the
shared fixture) needs no controller; `SdkFileHolds` runs against a bare one, and opens its file through the internal state routes. The `SdkStorageUnit` suite (storage
administration, from the shared fixture) needs no controller; `SdkStorage` runs against the controller, and its drain case runs only when `PEPPERX_STORAGE_CLUSTER=1` is set, against a Durable controller with at least four
storage nodes whose data may be lost. `SdkClusterSettingsUnit` (settings for the whole cluster, from the shared fixture) needs
no controller; `SdkClusterSettings` needs a Durable one, and releases what it sets. Run the live suites once
against a Durable controller and once against a Memory controller.

The test suites skip rather than fail when no controller is reachable. The live suites run only when the
controller answers and serves data-plane requests: before running them the runner lists containers with the
configured credentials (none by default). When the server answers 401 or 403, as PepperX.Warden does
without credentials, the live suites skip with that reason (printed at the top of the run, for example
"the server at http://127.0.0.1:8000 requires authentication") instead of failing. Point `PEPPERX_URL` and
`PEPPERX_WS_URL` at a bare controller, or set credentials to run them through Warden:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The controller under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |
| `PEPPERX_S3_URL` | The S3 endpoint for `SdkS3Live` and the `s3` example. Default `http://127.0.0.1:8001`. |
| `PEPPERX_S3_ACCESS_KEY`, `PEPPERX_S3_SECRET_KEY` | S3 signing keys. Default `PEPPERX_ACCESS_KEY` and `PEPPERX_SECRET_KEY`, else placeholders for a controller with `S3.AllowAnonymous`. |
| `PEPPERX_S3_REGION` | S3 signing region. Default `us-west-1`. |
| `PEPPERX_S3_ADDRESSING` | `virtual` for virtual-hosted addressing (point `PEPPERX_S3_URL` at a base domain, for example `http://s3.localhost:8001`); otherwise path-style. |

Through Warden, use a tenant administrator (or a user with equivalent roles) in the tenant named by
`PEPPERX_TENANT`. Controller administration calls (statistics, nodes, memory, settings) and the controller's own
health fields are not served to tenant users on Warden's data plane. The suite detects that from the
server (health without the controller's `Status`, or 403/404 on `GET /v1.0/admin/statistics`) and skips the
controller-admin tests with that reason; run them against a bare controller.

The `SdkWarden` suite needs no running controller: it starts its own Memory-mode PepperX controller and Warden on
free ports on 127.0.0.1 (SQLite, temporary directories, S3 enabled on both with Warden's base domain
`s3.localhost`) and stops them afterwards. It runs the S3 example through Warden path-style and virtual-hosted. It builds
`src/PepperX.Server` and `src/PepperX.Warden.Server` first. These variables change that:

| Variable | Effect |
|---|---|
| `PEPPERX_WARDEN_TESTS=0` | Skip the Warden suite. |
| `PEPPERX_WARDEN_SKIP_BUILD=1` | Use the existing Debug builds without running `dotnet build`. |
| `PEPPERX_NODE_DLL`, `PEPPERX_WARDEN_DLL` | Run these assemblies instead of the Debug builds. |
