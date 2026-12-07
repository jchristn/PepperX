"""Live tests for binary keys and the empty key (M24, T-SDK additions).

These exercise a node that implements M24 (binary keys and the empty key on the text protocols).
They run only when ``PEPPERX_M24=1`` is set and a node answers at ``PEPPERX_URL`` /
``PEPPERX_WS_URL``; run them once against a Durable node and once against a Memory node.
"""

from __future__ import annotations

import asyncio
import os
import uuid
from collections.abc import Iterator

import pytest

from pepperx import (
    EMPTY_KEY_MESSAGE,
    AsyncPepperXWebsocketClient,
    CommandRequest,
    EnumerationOrder,
    EnumerationQuery,
    ObjectNotification,
    PepperXClient,
    PepperXError,
    TransactionRequest,
    TransactionWatch,
)

REST_URL = os.environ.get("PEPPERX_URL", "http://127.0.0.1:8000")
WS_URL = os.environ.get("PEPPERX_WS_URL", "ws://127.0.0.1:8002/")
M24_ENABLED = os.environ.get("PEPPERX_M24") == "1"


def _node_available() -> bool:
    if not M24_ENABLED:
        return False
    try:
        with PepperXClient(REST_URL, timeout=3.0) as client:
            return client.health()
    except Exception:
        return False


requires_m24 = pytest.mark.skipif(
    not _node_available(), reason=f"Set PEPPERX_M24=1 with an M24 node at {REST_URL} to run the binary-key tests"
)

BINARY = b"\xff\x00abc"
NASTY: list[bytes] = [
    b"\x00start",
    b"mid\x00dle",
    b"\x80",
    b"\xff",
    b"\xef\xbf\xbd",
    b"\xc0\x80",
    b"\xe2\x82",
    "café".encode(),
    b"\xff" * 8,
]


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with PepperXClient(REST_URL) as instance:
        yield instance


@pytest.fixture
def container(client: PepperXClient) -> Iterator[str]:
    name = "pybin" + uuid.uuid4().hex[:16]
    client.create_container(name)
    try:
        yield name
    finally:
        client.delete_container(name, force=True)


@requires_m24
def test_binary_keys_over_rest_objects_and_listing(client: PepperXClient, container: str) -> None:
    """Every nasty key writes, reads, lists with its exact bytes, and deletes; similar keys stay distinct."""
    for index, key in enumerate(NASTY):
        client.write_object(container, key, f"v{index}".encode("ascii"))
    for index, key in enumerate(NASTY):
        read = client.read_object(container, key)
        assert read is not None and read.data == f"v{index}".encode("ascii"), key
        metadata = client.read_object_metadata(container, key)
        assert metadata is not None and metadata.key_bytes == key

    page = client.enumerate_objects(
        container, EnumerationQuery(max_results=1000, ordering=EnumerationOrder.KEY_ASCENDING)
    )
    listed = sorted(o.key_bytes or b"" for o in page.objects)
    assert listed == sorted(NASTY)
    for o in page.objects:
        if o.key is None:
            assert o.key_bytes is not None
    # KeyAscending is unsigned byte order.
    assert [o.key_bytes or b"" for o in page.objects] == sorted(NASTY)

    for key in NASTY:
        assert client.delete_object(container, key) is True
    assert client.read_object(container, b"\x80") is None


@requires_m24
def test_binary_keys_over_the_command_interface(client: PepperXClient, container: str) -> None:
    """Commands address binary keys; replies holding binary keys come back as base64."""
    assert client.execute_command(container, BINARY, "SET", "v").as_string() == "OK"
    assert client.execute_command(container, BINARY, "GET").as_string() == "v"
    client.hash_set(container, b"\x80h", {"f": "1"})
    assert client.hash_get(container, b"\x80h", "f") == "1"
    keys = client.execute_command(container, None, "KEYS", "*")
    assert sorted(k.as_bytes() or b"" for k in keys.as_array()) == sorted([BINARY, b"\x80h"])
    # The same bytes written over the object routes are the same key.
    read = client.read_object(container, BINARY)
    assert read is not None and read.data == b"v"


@requires_m24
def test_the_empty_key(client: PepperXClient, container: str) -> None:
    """``""`` works on the command interface, is refused on object routes, and is listed."""
    assert client.execute_command(container, "", "SET", "empty").as_string() == "OK"
    assert client.execute_command(container, "", "GET").as_string() == "empty"
    assert client.execute_command(container, b"", "STRLEN").as_integer() == 5

    with pytest.raises(PepperXError) as refused:
        client.read_object(container, "")
    assert refused.value.status_code == 400
    assert EMPTY_KEY_MESSAGE in str(refused.value)
    with pytest.raises(PepperXError):
        client.write_object(container, b"", b"x")

    page = client.enumerate_objects(container, EnumerationQuery(max_results=100))
    assert [o.key for o in page.objects] == [""]
    assert page.objects[0].key_bytes == b""

    assert client.execute_command(container, "", "DEL").as_integer() == 1


@requires_m24
def test_transaction_watching_binary_and_empty_keys(client: PepperXClient, container: str) -> None:
    """A watch on a binary key aborts after another write; a watch on ``""`` passes when unchanged."""
    client.execute_command(container, BINARY, "SET", "1")
    version = client.read_object_metadata(container, BINARY)
    assert version is not None
    client.execute_command(container, BINARY, "SET", "2")
    stale = client.execute_transaction(
        container,
        TransactionRequest(
            commands=[CommandRequest(command="SET", key=BINARY, arguments=["3"])],
            watch=[TransactionWatch(key=BINARY, version=version.version)],
        ),
    )
    assert stale.executed is False

    fresh = client.execute_transaction(
        container,
        TransactionRequest(
            commands=[CommandRequest(command="SET", key="", arguments=["x"])],
            watch=[TransactionWatch(key="", version=0)],
        ),
    )
    assert fresh.executed is True
    assert client.execute_command(container, "", "GET").as_string() == "x"


@requires_m24
def test_websocket_binary_and_empty_keys_and_events(client: PepperXClient, container: str) -> None:
    """WebSocket object operations take ``KeyBase64``, refuse ``""``, and events carry ``KeyBase64``."""

    async def run() -> None:
        async with AsyncPepperXWebsocketClient(WS_URL) as ws:
            received: list[ObjectNotification] = []
            ws.on_notification(received.append)
            await ws.subscribe(containers=[container])

            written = await ws.write_object(container, BINARY, b"ws")
            assert written.key is None and written.key_bytes == BINARY
            assert await ws.read_object(container, BINARY) == b"ws"
            assert (await ws.execute_command(container, BINARY, "GET")).as_string() == "ws"
            assert (await ws.execute_command(container, "", "SET", "e")).as_string() == "OK"
            with pytest.raises(PepperXError):
                await ws.read_object(container, "")

            for _ in range(50):
                if any(n.event.key_bytes == BINARY for n in received) and any(n.event.key == "" for n in received):
                    break
                await asyncio.sleep(0.1)
            binary_events = [n.event for n in received if n.event.key_bytes == BINARY]
            assert binary_events and all(e.key is None for e in binary_events)
            assert any(n.event.key == "" and n.event.key_bytes == b"" for n in received)

    asyncio.run(run())
