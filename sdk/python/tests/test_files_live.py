"""Live tests for the node filesystem API over REST and WebSockets.

They run when a node answers at ``PEPPERX_URL`` / ``PEPPERX_WS_URL`` (authenticated as ``live.py`` describes, if it
needs it); run them once against a Durable node and once against a Memory node.
"""

from __future__ import annotations

import asyncio
import uuid
from collections.abc import Iterator

import pytest
from live import live_client, live_skip_reason, live_ws

from pepperx import (
    FileAttributesUpdate,
    FileEntryCreateRequest,
    FileEntryQuery,
    FileKind,
    IsADirectoryError,
    PepperXClient,
    StaleObjectError,
)

requires_live = pytest.mark.skipif(live_skip_reason() is not None, reason=live_skip_reason() or "")


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with live_client() as instance:
        yield instance


@pytest.fixture
def container(client: PepperXClient) -> Iterator[str]:
    name = "pyfiles" + uuid.uuid4().hex[:16]
    client.create_container(name)
    try:
        yield name
    finally:
        client.delete_container(name, force=True)


@requires_live
def test_files_over_rest(client: PepperXClient, container: str) -> None:
    """Create a tree, write and read by range, change attributes, list by page, rename, remove."""
    folder = client.create_directories(container, "reports/2026")
    assert folder.kind == FileKind.DIRECTORY

    client.write_file_by_path(container, "reports/2026/q1.csv", b"id,qty\n1,3\n")
    found = client.resolve_path(container, "reports/2026/q1.csv")
    assert found is not None and found.object.size_bytes == 11
    object_id = found.object.object_id

    assert client.write_file(container, object_id, 11, b"2,9\n").size_bytes == 15
    part = client.read_file(container, object_id, offset=7, count=100)
    assert part is not None and part.data == b"1,3\n2,9\n" and part.eof

    updated = client.update_file_attributes(container, object_id, FileAttributesUpdate(mode="0640"))
    assert updated.file_attributes is not None and updated.file_attributes.mode == "0640"

    for index in range(5):
        client.create_entry(
            container, folder.object_id, FileEntryCreateRequest(name=f"n{index}.txt", kind=FileKind.FILE)
        )
    names = sorted(
        e.name or "" for e in client.iterate_entries(container, folder.object_id, FileEntryQuery(max_results=2))
    )
    assert names == ["n0.txt", "n1.txt", "n2.txt", "n3.txt", "n4.txt", "q1.csv"]

    client.create_directories(container, "archive")
    assert client.rename_path(container, "reports/2026", "archive/2026").object_id == folder.object_id
    moved = client.read_file_by_path(container, "archive/2026/q1.csv")
    assert moved is not None and moved.data == b"id,qty\n1,3\n2,9\n"
    assert client.resolve_path(container, "reports/2026/q1.csv") is None

    with pytest.raises(IsADirectoryError):
        client.read_file(container, folder.object_id, offset=0, count=10)
    with client.open_file(container, client.resolve_path(container, "archive/2026/q1.csv").object.object_id) as f:  # type: ignore[union-attr]
        f.seek(7)
        assert f.read() == b"1,3\n2,9\n"

    assert client.remove_entry(container, folder.object_id, "q1.csv", FileKind.FILE) is True
    assert client.remove_entry(container, folder.object_id, "q1.csv", FileKind.FILE) is False
    assert client.read_file_object(container, object_id) is None
    with pytest.raises(StaleObjectError):
        client.update_file_attributes(container, object_id, FileAttributesUpdate(mode="0600"))


@requires_live
def test_files_over_websockets(container: str) -> None:
    """The same operations over one WebSocket connection, with bytes carried as base64."""

    async def run() -> None:
        async with live_ws() as ws:
            folder = await ws.create_directories(container, "reports/2026")
            entry = await ws.create_entry(
                container, folder.object_id, FileEntryCreateRequest(name="q1.csv", kind=FileKind.FILE)
            )
            await ws.write_file(container, entry.object_id, 0, b"id,qty\n")
            await ws.write_file(container, entry.object_id, 7, b"1,3\n")
            part = await ws.read_file(container, entry.object_id, offset=7, count=100)
            assert part is not None and part.data == b"1,3\n" and part.eof

            found = await ws.resolve_path(container, "reports/2026/q1.csv")
            assert found is not None and found.object.object_id == entry.object_id

            names = [
                e.name async for e in ws.iterate_entries(container, folder.object_id, FileEntryQuery(max_results=1))
            ]
            assert names == ["q1.csv"]

            await ws.create_directories(container, "archive")
            await ws.rename_path(container, "reports/2026", "archive/2026")
            moved = await ws.read_file_by_path(container, "archive/2026/q1.csv")
            assert moved is not None and moved.data == b"id,qty\n1,3\n"

            with pytest.raises(IsADirectoryError):
                await ws.read_file(container, folder.object_id, offset=0, count=10)
            assert await ws.remove_entry(container, folder.object_id, "q1.csv", FileKind.FILE) is True
            assert await ws.read_file_object(container, entry.object_id) is None

    asyncio.run(run())
