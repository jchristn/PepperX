# PepperX C# SDK

Typed .NET client for [PepperX](../../README.md). Two clients ship in the package:

- **`PepperXRestClient`**: the full native REST surface, including streaming reads and writes.
- **`PepperXWebsocketClient`**: the same operations over one persistent connection, with many
  requests in flight at once, plus push notifications when objects change.

Every method returns a typed object. Server errors arrive as `PepperXException`, which carries the
server's `ApiErrorEnum` classification and HTTP status code, so you branch on values rather than
parsing message text.

PepperX is unauthenticated by design. It is backend infrastructure, and access control belongs to
the application in front of it. There are no credentials to configure.

## Install

```bash
dotnet add package PepperX.Sdk
```

Targets `net8.0` and `net10.0`.

## REST quickstart

```csharp
using PepperX.Sdk;
using PepperX.Sdk.Models;

using (PepperXRestClient client = new PepperXRestClient("http://localhost:8000"))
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
}
```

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

## WebSocket quickstart

Reach for this when you are issuing many operations and want to avoid per-request connection
overhead. Requests are correlated by identifier, so concurrent calls on one client are safe.

```csharp
await using (PepperXWebsocketClient client = new PepperXWebsocketClient("ws://localhost:8002/"))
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

### Change notifications

Subscribe to object events on a connected `PepperXWebsocketClient` and handle them through
`NotificationReceived`. Every filter field is optional; a null field matches everything.

```csharp
await using (PepperXWebsocketClient client = new PepperXWebsocketClient("ws://localhost:8002/"))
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

Event types are `Written`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, and `Expired`. A few
things to know:

- Delivery is at-most-once with no replay, and events fan out across every node in the cluster.
- `SubscribeAsync` returns before the subscription's first notification arrives.
- Subscriptions end when the connection closes. A connection holds at most 32 subscriptions by
  default, and `SubscribeAsync` throws a `BadRequest` when notifications are disabled on the node.
- `UnsubscribeAsync` returns the number of subscriptions ended, and zero for an unknown identifier.
- Handlers run one at a time, in arrival order, on a background task separate from the receive loop,
  so a handler can await other calls on the same client. An exception thrown by a handler is caught
  and discarded; it does not stop delivery or break the connection.

## Other protocols

PepperX also speaks S3, Redis RESP, and MCP. Those surfaces are best consumed with their standard
clients (`AWSSDK.S3`, `StackExchange.Redis`, and any MCP client) rather than through this SDK.
See the protocol references in the [repository root](../../README.md).

## Running the tests and the walkthrough

Both need a running node:

```bash
export PEPPERX_URL=http://localhost:8000
export PEPPERX_WS_URL=ws://localhost:8002/

dotnet run --project src/Test.Automated     # Touchstone suites
dotnet run --project src/Sdk.ConsoleApp     # narrated end-to-end walkthrough
```

The test suites skip rather than fail when no node is reachable.
