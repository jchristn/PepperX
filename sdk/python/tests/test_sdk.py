"""Tests for the PepperX Python SDK.

These exercise a live node. Point them at one with ``PEPPERX_URL`` and ``PEPPERX_WS_URL``; when no
node is reachable, or it requires authentication and no ``PEPPERX_TOKEN``/``PEPPERX_EMAIL`` is set (see
``live.py``), the tests skip rather than fail.
"""

from __future__ import annotations

import asyncio
import uuid
from collections.abc import Iterator
from datetime import datetime, timedelta, timezone

import pytest
from live import async_live_client, live_client, live_skip_reason, live_ws, node_admin_skip_reason

from pepperx import (
    ApiError,
    EnumerationQuery,
    ExpiryCondition,
    ObjectEventType,
    ObjectNotification,
    PepperXClient,
    PepperXError,
)

SKIP_REASON = live_skip_reason()
requires_node = pytest.mark.skipif(SKIP_REASON is not None, reason=SKIP_REASON or "")
requires_node_admin = pytest.mark.skipif(node_admin_skip_reason() is not None, reason=node_admin_skip_reason() or "")


def _name() -> str:
    """Generate a unique, valid container name."""
    return "py" + uuid.uuid4().hex[:18]


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    """A synchronous client bound to the node under test."""
    with live_client() as instance:
        yield instance


@pytest.fixture
def container(client: PepperXClient) -> Iterator[str]:
    """A container that is created for the test and removed afterward."""
    name = _name()
    client.create_container(name)
    try:
        yield name
    finally:
        client.delete_container(name, force=True)


@requires_node
def test_health(client: PepperXClient) -> None:
    """The node reports healthy."""
    assert client.health() is True


@requires_node
def test_container_lifecycle(client: PepperXClient) -> None:
    """Containers can be created, read, tagged, enumerated, and deleted."""
    name = _name()
    created = client.create_container(name, tags={"team": "python"})
    assert created.name == name
    assert created.tags["team"] == "python"

    assert client.container_exists(name) is True
    read = client.read_container(name)
    assert read is not None and read.id == created.id

    updated = client.update_container_tags(name, {"tier": "gold"})
    assert updated.tags == {"tier": "gold"}

    page = client.enumerate_containers(EnumerationQuery(max_results=1000))
    assert page.total_records >= 1

    client.delete_container(name)
    assert client.container_exists(name) is False
    assert client.read_container(name) is None


@requires_node
def test_object_lifecycle(client: PepperXClient, container: str) -> None:
    """Objects round-trip with their payload, labels, tags, and metadata object."""
    written = client.write_object(
        container,
        "a/b/c.txt",
        b"python-payload",
        content_type="text/plain",
        labels=["sdk", "python"],
        tags={"lang": "python"},
        metadata_object={"nested": {"value": 1}},
    )
    assert written.extent_id
    assert written.size_bytes == len(b"python-payload")

    read = client.read_object(container, "a/b/c.txt")
    assert read is not None
    assert read.data == b"python-payload"
    assert read.sha256 == written.sha256
    # S12.5: REST reads send the ETag (the content MD5, quoted) and Last-Modified.
    assert read.etag is not None and read.etag.startswith('"') and len(read.etag) == 34
    assert read.last_modified_utc is not None
    assert abs((read.last_modified_utc - datetime.now(timezone.utc)).total_seconds()) < 300

    metadata = client.read_object_metadata(container, "a/b/c.txt")
    assert metadata is not None
    assert sorted(metadata.labels) == ["python", "sdk"]
    assert metadata.tags["lang"] == "python"
    assert metadata.metadata_object == {"nested": {"value": 1}}

    assert client.object_exists(container, "a/b/c.txt") is True
    assert client.delete_object(container, "a/b/c.txt") is True
    assert client.object_exists(container, "a/b/c.txt") is False
    assert client.read_object(container, "a/b/c.txt") is None


@requires_node
def test_binary_payload(client: PepperXClient, container: str) -> None:
    """Binary payloads survive a round trip byte for byte."""
    payload = bytes(range(256)) * 64
    client.write_object(container, "binary.bin", payload)
    read = client.read_object(container, "binary.bin")
    assert read is not None and read.data == payload


@requires_node
def test_streaming_write(client: PepperXClient, container: str) -> None:
    """A chunked iterator can be streamed as an object payload."""
    chunks = [bytes([i % 251]) * 4096 for i in range(16)]
    expected = b"".join(chunks)

    client.write_object_stream(container, "streamed.bin", iter(chunks))
    read = client.read_object(container, "streamed.bin")
    assert read is not None and read.data == expected


@requires_node
def test_metadata_update(client: PepperXClient, container: str) -> None:
    """Updating metadata preserves the payload."""
    client.write_object(container, "k", b"keep-me", labels=["before"])
    client.update_object_metadata(container, "k", labels=["after"], tags={"t": "v"})

    metadata = client.read_object_metadata(container, "k")
    assert metadata is not None
    assert metadata.labels == ["after"]
    assert metadata.tags == {"t": "v"}

    read = client.read_object(container, "k")
    assert read is not None and read.data == b"keep-me"


@requires_node
def test_label_and_tag_search(client: PepperXClient, container: str) -> None:
    """Label and tag filters use AND semantics."""
    client.write_object(container, "match", b"a", labels=["red", "blue"], tags={"tier": "gold"})
    client.write_object(container, "partial", b"b", labels=["red"], tags={"tier": "gold"})
    client.write_object(container, "other", b"c", labels=["red", "blue"], tags={"tier": "silver"})

    found = client.enumerate_objects(container, EnumerationQuery(labels=["red", "blue"], tags={"tier": "gold"}))
    assert found.total_records == 1
    assert found.objects[0].key == "match"


@requires_node
def test_no_overwrite_conflict(client: PepperXClient, container: str) -> None:
    """A no-overwrite write against an existing key raises a typed conflict."""
    client.write_object(container, "once", b"first")

    with pytest.raises(PepperXError) as raised:
        client.write_object(container, "once", b"second", no_overwrite=True)

    assert raised.value.error_type == ApiError.CONFLICT
    assert raised.value.status_code == 409


@requires_node
def test_duplicate_container_conflict(client: PepperXClient, container: str) -> None:
    """Creating an existing container raises a typed conflict."""
    with pytest.raises(PepperXError) as raised:
        client.create_container(container)

    assert raised.value.error_type == ApiError.CONFLICT


@requires_node
@requires_node_admin
def test_statistics_and_nodes(client: PepperXClient) -> None:
    """Statistics and node listings return typed objects."""
    stats = client.statistics()
    assert stats.container_count >= 0
    assert len(client.nodes()) >= 1


@requires_node
@pytest.mark.asyncio
async def test_async_client() -> None:
    """The async client mirrors the synchronous surface."""
    async with async_live_client() as client:
        assert await client.health() is True

        name = _name()
        await client.create_container(name)
        try:
            await client.write_object(name, "async-key", b"async-payload", content_type="text/plain")
            read = await client.read_object(name, "async-key")
            assert read is not None and read.data == b"async-payload"

            page = await client.enumerate_objects(name)
            assert page.total_records == 1
        finally:
            await client.delete_container(name, force=True)


@requires_node
@pytest.mark.asyncio
async def test_websocket_client() -> None:
    """The WebSocket client round-trips objects over one connection."""
    async with live_ws() as client:
        assert await client.health() is True

        name = _name()
        await client.create_container(name)
        try:
            await client.write_object(name, "ws-key", b"ws-payload", content_type="text/plain", labels=["ws"])
            assert await client.read_object(name, "ws-key") == b"ws-payload"

            metadata = await client.read_object_metadata(name, "ws-key")
            assert metadata is not None and metadata.labels == ["ws"]

            assert await client.delete_object(name, "ws-key") is True
            assert await client.read_object(name, "ws-key") is None
        finally:
            await client.delete_container(name)


@requires_node
@pytest.mark.asyncio
async def test_websocket_concurrency() -> None:
    """Concurrent operations on one WebSocket connection correlate correctly."""
    import asyncio

    async with live_ws() as client:
        results = await asyncio.gather(*[client.health() for _ in range(16)])
        assert all(results)


@requires_node
def test_write_with_ttl(client: PepperXClient, container: str) -> None:
    """A TTL on write surfaces as an expiry on the write result, the read, and the metadata."""
    before = datetime.now(timezone.utc)
    written = client.write_object(container, "ttl", b"short-lived", ttl_seconds=600)
    assert written.expires_utc is not None
    assert before + timedelta(seconds=590) < written.expires_utc < before + timedelta(seconds=610)

    read = client.read_object(container, "ttl")
    assert read is not None and read.expires_utc is not None
    assert abs((read.expires_utc - written.expires_utc).total_seconds()) < 1

    metadata = client.read_object_metadata(container, "ttl")
    assert metadata is not None and metadata.expires_utc == written.expires_utc

    absolute = datetime.now(timezone.utc) + timedelta(days=1)
    pinned = client.write_object(container, "absolute", b"x", expires_utc=absolute)
    assert pinned.expires_utc is not None
    assert abs((pinned.expires_utc - absolute).total_seconds()) < 1

    forever = client.write_object(container, "forever", b"x")
    assert forever.expires_utc is None
    forever_metadata = client.read_object_metadata(container, "forever")
    assert forever_metadata is not None and forever_metadata.expires_utc is None


@requires_node
def test_write_with_conflicting_expiry_options(client: PepperXClient, container: str) -> None:
    """More than one expiry option on a write is rejected."""
    with pytest.raises(PepperXError) as raised:
        client.write_object(container, "both", b"x", ttl_seconds=60, no_expiry=True)

    assert raised.value.error_type == ApiError.BAD_REQUEST
    assert raised.value.status_code == 400


@requires_node
def test_update_expiry(client: PepperXClient, container: str) -> None:
    """Expiry can be set, conditionally skipped, cleared, and forced to expire now."""
    client.write_object(container, "k", b"payload")

    result = client.update_expiry(container, "k", ttl_seconds=300)
    assert result is not None
    assert result.applied is True
    assert result.previous_expires_utc is None
    assert result.expires_utc is not None

    skipped = client.update_expiry(container, "k", ttl_seconds=60, condition=ExpiryCondition.IF_NO_EXPIRY)
    assert skipped is not None
    assert skipped.applied is False
    assert skipped.expires_utc == result.expires_utc

    later = client.update_expiry(container, "k", ttl_seconds=3600, condition=ExpiryCondition.IF_GREATER)
    assert later is not None and later.applied is True

    cleared = client.update_expiry(container, "k")
    assert cleared is not None
    assert cleared.applied is True
    assert cleared.expires_utc is None
    metadata = client.read_object_metadata(container, "k")
    assert metadata is not None and metadata.expires_utc is None

    expired = client.update_expiry(container, "k", ttl_seconds=0)
    assert expired is not None and expired.applied is True
    assert client.read_object(container, "k") is None
    assert client.read_object_metadata(container, "k") is None
    assert client.object_exists(container, "k") is False
    assert client.update_expiry(container, "k", ttl_seconds=60) is None

    assert client.update_expiry(container, "missing", ttl_seconds=60) is None


@requires_node
def test_container_default_ttl(client: PepperXClient) -> None:
    """A container default TTL applies to writes without an explicit expiry, and can be cleared."""
    name = _name()
    created = client.create_container(name, default_ttl_seconds=3600)
    try:
        assert created.default_ttl_seconds == 3600

        defaulted = client.write_object(name, "defaulted", b"x")
        assert defaulted.expires_utc is not None

        pinned = client.write_object(name, "pinned", b"x", no_expiry=True)
        assert pinned.expires_utc is None

        updated = client.set_container_default_ttl(name, 120)
        assert updated.default_ttl_seconds == 120
        read = client.read_container(name)
        assert read is not None and read.default_ttl_seconds == 120

        cleared = client.set_container_default_ttl(name, None)
        assert cleared.default_ttl_seconds is None
        assert client.write_object(name, "after", b"x").expires_utc is None
    finally:
        client.delete_container(name, force=True)


@requires_node
@pytest.mark.asyncio
async def test_async_expiry() -> None:
    """The async client writes with a TTL and updates expiry."""
    async with async_live_client() as client:
        name = _name()
        await client.create_container(name, default_ttl_seconds=600)
        try:
            written = await client.write_object(name, "k", b"x", ttl_seconds=60)
            assert written.expires_utc is not None
            result = await client.update_expiry(name, "k")
            assert result is not None and result.expires_utc is None
            assert await client.update_expiry(name, "missing") is None
        finally:
            await client.delete_container(name, force=True)


async def _wait_for(events: list[ObjectNotification], count: int, timeout: float = 10.0) -> None:
    """Wait until at least ``count`` notifications have arrived."""
    deadline = asyncio.get_running_loop().time() + timeout
    while len(events) < count and asyncio.get_running_loop().time() < deadline:
        await asyncio.sleep(0.05)


@requires_node
@pytest.mark.asyncio
async def test_websocket_expiry(client: PepperXClient) -> None:
    """The WebSocket client writes with a TTL, reads the expiry, and updates it."""
    name = _name()
    async with live_ws() as ws:
        created = await ws.create_container(name, default_ttl_seconds=600)
        try:
            assert created.default_ttl_seconds == 600

            written = await ws.write_object(name, "k", b"ws", ttl_seconds=120)
            assert written.expires_utc is not None

            read = await ws.read_object_result(name, "k")
            assert read is not None and read.data == b"ws"
            assert read.expires_utc == written.expires_utc

            skipped = await ws.update_expiry(name, "k", ttl_seconds=10, condition=ExpiryCondition.IF_NO_EXPIRY)
            assert skipped is not None and skipped.applied is False

            expired = await ws.update_expiry(name, "k", ttl_seconds=0)
            assert expired is not None and expired.applied is True
            assert await ws.read_object(name, "k") is None
            assert await ws.update_expiry(name, "k") is None
            # A container whose only object has expired deletes without force.
            await ws.delete_container(name)
            assert client.read_container(name) is None
        except BaseException:
            client.delete_container(name, force=True)
            raise


@requires_node
@pytest.mark.asyncio
async def test_websocket_notifications(client: PepperXClient) -> None:
    """Subscribers receive Written, ExpiryChanged, and Deleted events, and nothing after unsubscribing."""
    name = _name()
    client.create_container(name)
    try:
        async with live_ws() as ws:
            received: list[ObjectNotification] = []

            @ws.on_notification
            def broken(notification: ObjectNotification) -> None:
                raise RuntimeError("a failing callback must not stop delivery")

            ws.on_notification(received.append)

            subscription_id = await ws.subscribe(containers=[name], key_prefix="watched/")
            assert subscription_id.startswith("sub_")

            client.write_object(name, "ignored", b"x")
            client.write_object(name, "watched/a", b"x")
            client.update_expiry(name, "watched/a", ttl_seconds=600)
            client.delete_object(name, "watched/a")

            await _wait_for(received, 3)
            assert [n.event.event_type for n in received] == [
                ObjectEventType.WRITTEN,
                ObjectEventType.EXPIRY_CHANGED,
                ObjectEventType.DELETED,
            ]
            assert all(n.subscription_id == subscription_id for n in received)
            assert all(n.event.container_name == name and n.event.key == "watched/a" for n in received)
            assert received[1].event.expires_utc is not None

            queued = [await ws.next_notification(timeout=1.0) for _ in range(3)]
            assert [q.event.event_type for q in queued if isinstance(q, ObjectNotification)] == [
                n.event.event_type for n in received
            ]

            assert await ws.unsubscribe(subscription_id) == 1
            assert await ws.unsubscribe("sub_unknown") == 0

            client.write_object(name, "watched/b", b"x")
            assert await ws.health() is True
            await asyncio.sleep(0.5)
            assert len(received) == 3
            assert await ws.next_notification(timeout=0.2) is None
    finally:
        client.delete_container(name, force=True)


@requires_node
@pytest.mark.asyncio
async def test_websocket_notification_filter() -> None:
    """Event-type filters limit delivery, and unsubscribing without an id ends every subscription."""
    async with live_ws() as ws:
        name = _name()
        await ws.create_container(name)
        try:
            await ws.subscribe(containers=[name], event_types=[ObjectEventType.DELETED])
            await ws.subscribe(containers=[name], event_types=["ExpiryChanged"])

            await ws.write_object(name, "k", b"x")
            await ws.update_expiry(name, "k", ttl_seconds=600)
            await ws.delete_object(name, "k")

            first = await ws.next_notification(timeout=5.0)
            second = await ws.next_notification(timeout=5.0)
            types = sorted(n.event.event_type.value for n in (first, second) if isinstance(n, ObjectNotification))
            assert types == ["Deleted", "ExpiryChanged"]

            assert await ws.unsubscribe() == 2
        finally:
            await ws.delete_container(name)
