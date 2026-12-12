"""An object versioning walkthrough of the PepperX Python SDK.

Enables versioning on a new container, overwrites an object, lists its versions, reads an old version,
deletes it (leaving a delete marker), undeletes it, and restores an old version. Point it at a node with
``PEPPERX_URL`` and ``PEPPERX_WS_URL``:

    python examples/versioning.py
"""

from __future__ import annotations

import asyncio
import os
import uuid

from pepperx import (
    AsyncPepperXWebsocketClient,
    ContainerRetention,
    PepperXClient,
    PepperXError,
    VersioningState,
)

REST_URL = os.environ.get("PEPPERX_URL", "http://127.0.0.1:8000")
WS_URL = os.environ.get("PEPPERX_WS_URL", "ws://127.0.0.1:8002/")


def step(message: str) -> None:
    """Print a step heading."""
    print(f"> {message}")


def detail(message: str) -> None:
    """Print an indented detail line."""
    print(f"  {message}")


def history(client: PepperXClient, container: str, key: str) -> None:
    """Print every version and delete marker of a key, newest first."""
    for version in client.list_object_versions(container, key):
        kind = "delete marker" if version.is_delete_marker else f"{version.size_bytes} bytes"
        latest = " (latest)" if version.is_latest else ""
        detail(f"{version.version_id}  {kind}{latest}")


def rest_walkthrough(client: PepperXClient, container: str) -> str:
    """The REST client: every versioning step. Returns the first version's ID."""
    step("Enable versioning")
    state = client.set_container_versioning(container, VersioningState.ENABLED)
    detail(f"state: {state.value}")

    step("Write report.txt twice")
    first = client.write_object(container, "report.txt", b"draft", content_type="text/plain")
    second = client.write_object(container, "report.txt", b"final", content_type="text/plain")
    detail(f"first version:  {first.version_id}")
    detail(f"second version: {second.version_id}")

    step("List the versions of report.txt")
    history(client, container, "report.txt")

    step("Read the old version")
    old = client.read_object(container, "report.txt", version_id=first.version_id)
    detail(f"{old.data.decode() if old else None!r} (version {old.version_id if old else None})")
    metadata = client.read_object_metadata(container, "report.txt", version_id=first.version_id)
    if metadata is not None:
        detail(f"is_latest={metadata.is_latest}, noncurrent since {metadata.noncurrent_since_utc}")

    step("Delete report.txt (leaves a delete marker)")
    marker = client.delete_object_with_result(container, "report.txt")
    detail(f"delete marker {marker.version_id}, created={marker.delete_marker_created}")
    detail(f"current read: {client.read_object(container, 'report.txt')}")
    history(client, container, "report.txt")

    step("Undelete: remove the delete marker by its version ID")
    if marker.version_id:
        client.delete_object(container, "report.txt", version_id=marker.version_id)
    current = client.read_object(container, "report.txt")
    detail(f"current read: {current.data.decode() if current else None!r}")

    step("Restore the first version as a new current version")
    restored = client.restore_version(container, "report.txt", first.version_id)
    detail(f"copied {restored.source_version_id} to {restored.version_id}")
    current = client.read_object(container, "report.txt")
    detail(f"current read: {current.data.decode() if current else None!r}")
    history(client, container, "report.txt")

    step("Keep 30 days of history and at least the 5 newest noncurrent versions")
    retention = client.set_container_retention(container, ContainerRetention(30, 5, True))
    detail(str(retention))
    read = client.read_container(container)
    if read is not None:
        detail(
            f"{read.object_count} current objects, {read.noncurrent_version_count} noncurrent versions, "
            f"{read.delete_marker_count} delete markers"
        )
    return first.version_id


async def websocket_walkthrough(container: str, first_version_id: str) -> None:
    """The WebSocket client: list one key's versions and read an old one."""
    step("Over WebSockets: list versions and read the first one")
    async with AsyncPepperXWebsocketClient(WS_URL) as ws:
        versions = await ws.list_object_versions(container, "report.txt")
        detail(f"{len(versions)} versions of report.txt")
        data = await ws.read_object(container, "report.txt", version_id=first_version_id)
        detail(f"version {first_version_id}: {data!r}")


def main() -> None:
    """Run the walkthrough in a container of its own, then remove it."""
    container = "versioning-" + uuid.uuid4().hex[:8]
    with PepperXClient(REST_URL) as client:
        client.create_container(container)
        try:
            first_version_id = rest_walkthrough(client, container)
            asyncio.run(websocket_walkthrough(container, first_version_id))
        except PepperXError as exc:
            print(f"! {exc}")
        finally:
            client.delete_container(container, force=True)


if __name__ == "__main__":
    main()
