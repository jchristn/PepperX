"""A data-types walkthrough of the PepperX Python SDK. Runs against a node in either mode.

Point it at a node with ``PEPPERX_URL`` and ``PEPPERX_WS_URL``; set ``PEPPERX_M24=1`` on a node with binary
key support to include the binary-key and empty-key step:

    python examples/datatypes.py
"""

from __future__ import annotations

import asyncio
import os
import time
import uuid

from pepperx import (
    AsyncPepperXWebsocketClient,
    BackupCreateRequest,
    BackupRestoreRequest,
    CloneCreateRequest,
    CommandRequest,
    HashValue,
    PepperXClient,
    PepperXError,
    ServerMode,
    SnapshotCreateRequest,
    SortedSetValue,
    TransactionRequest,
    TransactionWatch,
    format_key,
)

REST_URL = os.environ.get("PEPPERX_URL", "http://127.0.0.1:8000")
WS_URL = os.environ.get("PEPPERX_WS_URL", "ws://127.0.0.1:8002/")


def step(message: str) -> None:
    """Print a step heading."""
    print(f"> {message}")


def detail(message: str) -> None:
    """Print an indented detail line."""
    print(f"    {message}")


def walkthrough(client: PepperXClient, container: str, mode: ServerMode) -> None:
    """Exercise each data type through the REST client."""
    step("Leaderboard: a sorted set")
    client.sorted_set_add(container, "leaderboard", {"ada": 120, "grace": 99.5, "linus": 87})
    client.sorted_set_increment_by(container, "leaderboard", "grace", 30)
    for rank, entry in enumerate(client.sorted_set_range(container, "leaderboard", 0, 2, descending=True), 1):
        detail(f"#{rank} {entry.member} {entry.score:g}")
    board = client.read_value_as(container, "leaderboard", SortedSetValue)
    detail(f"envelope holds {board.count if board else 0} members")

    step("Session: a hash with a field that expires")
    client.hash_set(container, "session:42", {"user": "ada", "cart": "3 items", "visits": 1})
    client.hash_increment_by(container, "session:42", "visits", 1)
    client.execute_command(container, "session:42", "HEXPIRE", 600, "FIELDS", 1, "cart")
    session = client.read_value_as(container, "session:42", HashValue)
    if session is not None:
        detail(f"fields {session.fields}")
        detail(f"cart expires {session.field_expires_utc.get('cart')}")

    step("Job queue: a stream with a consumer group")
    client.stream_create_group(container, "jobs", "workers", "$")
    for job in ("resize", "thumbnail", "publish"):
        client.stream_add(container, "jobs", {"job": job})
    delivered = client.stream_read_group(container, "jobs", "workers", "worker-1", count=2)
    for entry in delivered:
        detail(f"worker-1 took {entry.id} {entry.field_map()}")
    acked = client.stream_ack(container, "jobs", "workers", *[e.id for e in delivered])
    detail(f"acknowledged {acked}; {client.stream_length(container, 'jobs')} entries remain in the stream")

    step("Atomic transfer: a transaction guarded by a watched version")
    client.increment(container, "account:alice", 100)
    client.increment(container, "account:bob", 20)
    alice = client.read_value(container, "account:alice")
    transfer = TransactionRequest(
        watch=[TransactionWatch("account:alice", alice.version if alice else 0)],
        commands=[
            CommandRequest("DECRBY", [30], key="account:alice"),
            CommandRequest("INCRBY", [30], key="account:bob"),
        ],
    )
    result = client.execute_transaction(container, transfer)
    detail(f"executed {result.executed}, balances {[r.as_integer() for r in result.replies or []]}")
    retry = client.execute_transaction(container, transfer)
    detail(f"replaying with the old version: executed {retry.executed} (the watched key changed)")

    step("JSON document")
    client.json_set(container, "profile:ada", {"name": "Ada", "langs": ["en"], "age": 36})
    client.execute_command(container, "profile:ada", "JSON.ARRAPPEND", "$.langs", '"fr"')
    detail(f"document {client.json_get(container, 'profile:ada')}")

    step("Bloom filter")
    client.bloom_reserve(container, "seen-emails", 0.01, 10000)
    client.bloom_add(container, "seen-emails", "ada@example.com")
    detail(f"ada seen: {client.bloom_exists(container, 'seen-emails', 'ada@example.com')}")
    detail(f"grace seen: {client.bloom_exists(container, 'seen-emails', 'grace@example.com')}")

    step("Time series")
    client.time_series_create(container, "temp:lab", retention_ms=86_400_000, labels={"room": "lab"})
    start = int(time.time() * 1000) - 180_000
    for minute, reading in enumerate((21.5, 21.7, 22.1)):
        client.time_series_add(container, "temp:lab", reading, start + minute * 60_000)
    for sample in client.time_series_range(container, "temp:lab", aggregation="avg", bucket_ms=120_000):
        detail(f"{sample.timestamp} avg {sample.value:g}")

    step("Vector similarity")
    client.vector_add(container, "docs", "doc:cats", [0.9, 0.1, 0.0], {"topic": "pets"})
    client.vector_add(container, "docs", "doc:dogs", [0.8, 0.2, 0.1], {"topic": "pets"})
    client.vector_add(container, "docs", "doc:tax", [0.0, 0.1, 0.9], {"topic": "finance"})
    for match in client.vector_similar(container, "docs", [1.0, 0.0, 0.0], count=2):
        detail(f"{match.element} {match.score:.3f}")

    if os.environ.get("PEPPERX_M24") == "1":
        binary_keys(client, container)

    step("Backups")
    if mode == ServerMode.MEMORY:
        detail("skipped: a Memory-mode node keeps no extent files, so backups are Durable-only")
        return
    backup = client.create_backup(BackupCreateRequest(name="walkthrough", container=container))
    state = getattr(backup.state, "value", backup.state)
    detail(f"backup {backup.id}: {state}, {backup.object_count} objects, no payload copied")
    target = container + "r"
    try:
        restored = client.restore_backup(backup.id, BackupRestoreRequest(target_container=target))
        detail(f"restored {restored.objects_restored} objects into '{target}'")
        detail(f"restored leaderboard top: {client.sorted_set_range(target, 'leaderboard', 0, 0, descending=True)}")
    finally:
        client.delete_container(target, force=True)
        client.delete_backup(backup.id)

    step("Snapshots and clones")
    snapshot = client.create_snapshot(container, SnapshotCreateRequest(name="walkthrough"))
    detail(f"snapshot {snapshot.id}: {snapshot.object_count} objects as of {snapshot.as_of_utc}, no payload copied")
    client.sorted_set_add(container, "leaderboard", {"latecomer": 99})
    held = client.read_snapshot_object_metadata(container, "walkthrough", "leaderboard")
    if held is not None:
        detail(f"the snapshot still holds leaderboard version {held.version}")
    clone = container + "c"
    try:
        client.clone_snapshot(container, "walkthrough", CloneCreateRequest(name=clone))
        made = client.wait_for_clone(clone, poll_seconds=0.5, timeout_seconds=300)
        detail(f"cloned into '{clone}': {made.copied_objects} objects, {getattr(made.state, 'value', made.state)}")
        rolled = client.rollback_snapshot(container, "walkthrough")
        detail(f"rolled back: {rolled.keys_restored} restored, safety snapshot {rolled.safety_snapshot_name}")
        if rolled.safety_snapshot_id:
            client.delete_snapshot_by_id(rolled.safety_snapshot_id)
    finally:
        client.delete_container(clone, force=True)
        client.delete_snapshot(container, "walkthrough")


def binary_keys(client: PepperXClient, container: str) -> None:
    """Binary keys and the empty key (needs a node with M24; set PEPPERX_M24=1)."""
    step("Binary keys and the empty key")
    key = b"\xff\x00session"
    client.write_object(container, key, b"payload")
    meta = client.read_object_metadata(container, key)
    if meta is not None:
        detail(f"wrote {format_key(meta.key_bytes)}: key {meta.key!r}, key_bytes {meta.key_bytes!r}")
    client.execute_command(container, "", "SET", "value of the empty key")
    detail(f'GET "" -> {client.execute_command(container, "", "GET").as_string()}')
    try:
        client.read_object(container, "")
    except PepperXError as exc:
        detail(f"object routes refuse the empty key: {exc.message}")
    client.delete_object(container, key)
    client.execute_command(container, "", "DEL")


async def websocket_walkthrough(container: str) -> None:
    """The same command surface over one WebSocket connection."""
    step("WebSockets: commands and a Modified event")
    async with AsyncPepperXWebsocketClient(WS_URL) as ws:
        events = []
        ws.on_notification(events.append)
        await ws.subscribe(containers=[container], key_prefix="ws:")
        await ws.hash_set(container, "ws:counter", {"hits": 1})
        await ws.hash_increment_by(container, "ws:counter", "hits", 5)
        detail(f"hits {await ws.hash_get(container, 'ws:counter', 'hits')}")
        for _ in range(100):
            if events:
                break
            await asyncio.sleep(0.02)
        for notification in events:
            event = notification.event
            kind = getattr(event.event_type, "value", event.event_type)
            value_type = event.value_type.value if event.value_type else ""
            detail(f"event {kind} {event.key} ({value_type} {event.command or ''})")
        await ws.unsubscribe()


def main() -> None:
    """Run the walkthrough against a fresh container, then remove it."""
    container = "pydemo" + uuid.uuid4().hex[:12]
    with PepperXClient(REST_URL) as client:
        info = client.health_info()
        step(f"Connected to {info.product} {info.version} in {info.mode.value} mode")
        client.create_container(container)
        try:
            walkthrough(client, container, info.mode)
            asyncio.run(websocket_walkthrough(container))
        finally:
            client.delete_container(container, force=True)
    step("Done")


if __name__ == "__main__":
    main()
