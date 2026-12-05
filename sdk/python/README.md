# PepperX Python SDK

Typed Python client for [PepperX](../../README.md). Three clients ship in the package:

- **`PepperXClient`**: synchronous REST client.
- **`AsyncPepperXClient`**: the same surface, `async`/`await`.
- **`AsyncPepperXWebsocketClient`**: operations over one persistent connection, many in flight at once,
  plus pushed change notifications.

Every method returns a dataclass rather than a raw dict. Server errors raise `PepperXError`, which
carries the server's `ApiError` classification and HTTP status code, so you branch on values rather
than parsing message text.

PepperX is unauthenticated by design: it is backend infrastructure, and access control belongs to
the application in front of it. There are no credentials to configure.

## Install

```bash
pip install pepperx
```

Requires Python 3.9 or newer.

## Quickstart

```python
from pepperx import PepperXClient

with PepperXClient("http://localhost:8000") as client:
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
```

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
straight through to storage.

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

### Async and WebSockets

```python
import asyncio
from pepperx import AsyncPepperXClient, AsyncPepperXWebsocketClient

async def main():
    async with AsyncPepperXClient("http://localhost:8000") as client:
        await client.create_container("events")
        await client.write_object("events", "e-1", b"payload")

    async with AsyncPepperXWebsocketClient("ws://localhost:8002/") as ws:
        # Concurrent calls on one connection are correlated by request id.
        results = await asyncio.gather(*[ws.health() for _ in range(16)])

asyncio.run(main())
```

The WebSocket client also offers `update_expiry`, `read_object_result` (payload plus `extent_id`,
`sha256`, and `expires_utc`), and the expiry options on `write_object` and `create_container`.

### Change notifications

A WebSocket connection can subscribe to object events (`Written`, `MetadataUpdated`, `Deleted`,
`ExpiryChanged`, `Expired`) across the whole cluster. Every filter is optional. Delivery is
at-most-once with no replay, and subscriptions end when the connection closes.

```python
from pepperx import AsyncPepperXWebsocketClient, ObjectEventType

async with AsyncPepperXWebsocketClient("ws://localhost:8002/") as ws:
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

## Other protocols

PepperX also speaks S3, Redis RESP, and MCP. Those surfaces are best consumed with their standard
clients (`boto3`, `redis-py`, and any MCP client) rather than through this SDK. See the protocol
references in the [repository root](../../README.md).

## Development

```bash
pip install -e ".[dev]"

export PEPPERX_URL=http://localhost:8000
export PEPPERX_WS_URL=ws://localhost:8002/

pytest                        # skips when no node is reachable
python examples/console.py    # narrated end-to-end walkthrough
ruff check . && mypy pepperx
```
