"""Live tests for data types, the command interface, transactions, backups, and server mode.

These exercise a live node in either mode. Point them at one with ``PEPPERX_URL`` and
``PEPPERX_WS_URL``; when no node is reachable, or it requires authentication that is not configured (see
``live.py``), the tests skip rather than fail. Run the suite once per mode (Durable and Memory).
"""

from __future__ import annotations

import asyncio
import math
import time
import uuid
from collections.abc import Iterator

import pytest
from live import REST_URL, async_live_client, live_client, live_skip_reason, live_ws, node_admin_skip_reason

from pepperx import (
    ApiError,
    BackupCreateRequest,
    BackupRestoreRequest,
    BackupState,
    BloomFilterValue,
    CloneCreateRequest,
    CloneState,
    CommandError,
    CommandNotAllowedError,
    CommandRequest,
    CountMinSketchValue,
    CuckooFilterValue,
    DataLossConfirmationRequiredError,
    HashValue,
    InvalidValueEnvelopeError,
    JsonValue,
    ListValue,
    MemoryUpdateRequest,
    NotSupportedInModeError,
    ObjectEventType,
    ObjectNotification,
    PepperXClient,
    PepperXError,
    ServerMode,
    SettingsUpdateRequest,
    SetValue,
    SnapshotCreateRequest,
    SnapshotRestoreRequest,
    SnapshotScheduleRequest,
    SnapshotState,
    SortedSetEntry,
    SortedSetValue,
    StreamEntry,
    StreamValue,
    TDigestValue,
    TimeSeriesValue,
    TopKValue,
    TransactionRequest,
    TransactionWatch,
    ValueType,
    VectorSetValue,
)

SKIP_REASON = live_skip_reason()


def _node_mode() -> object:
    """Return the node's mode, or None when the live tests cannot run."""
    if SKIP_REASON is not None:
        return None
    try:
        with live_client(timeout=3.0) as client:
            return client.health_info().mode
    except Exception:
        return None


MODE = _node_mode()
requires_node = pytest.mark.skipif(MODE is None, reason=SKIP_REASON or f"No PepperX node at {REST_URL}")
# Statistics, memory, settings, restart, and the node's health fields: a bare node only (not through Warden).
requires_node_admin = pytest.mark.skipif(node_admin_skip_reason() is not None, reason=node_admin_skip_reason() or "")


def _name() -> str:
    return "pydt" + uuid.uuid4().hex[:16]


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with live_client() as instance:
        yield instance


@pytest.fixture
def container(client: PepperXClient) -> Iterator[str]:
    name = _name()
    client.create_container(name)
    try:
        yield name
    finally:
        client.delete_container(name, force=True)


@requires_node
@requires_node_admin
def test_health_reports_mode(client: PepperXClient) -> None:
    """Health and statistics report the same mode."""
    info = client.health_info()
    assert info.mode in (ServerMode.DURABLE, ServerMode.MEMORY)
    assert client.server_mode() == info.mode
    stats = client.statistics()
    assert stats.mode == info.mode
    assert (stats.memory is not None) == (info.mode == ServerMode.MEMORY)


@requires_node
def test_core_types_write_read_and_page(client: PepperXClient, container: str) -> None:
    """Each core type writes as an envelope and reads back typed, with paging."""
    client.write_value(container, "h", HashValue(fields={"a": "1", "b": "2", "c": "3"}))
    page = client.read_value(container, "h", offset=1, count=1)
    assert page is not None and isinstance(page.value, HashValue)
    assert page.value.fields == {"b": "2"} and page.member_count == 3 and page.value.count == 3
    assert page.version > 0

    client.write_value(container, "l", ListValue(items=["x", "y", "x"]))
    listed = client.read_value_as(container, "l", ListValue)
    assert listed is not None and listed.items == ["x", "y", "x"]

    client.write_value(container, "s", SetValue(encoding="Base64", members=["/w==", "YQ=="]))
    members = client.read_value_as(container, "s", SetValue)
    assert members is not None and members.is_base64
    assert sorted(members.to_bytes(m) for m in members.members) == [b"a", b"\xff"]

    entries = [SortedSetEntry("top", math.inf), SortedSetEntry("a", 1)]
    client.write_value(container, "z", SortedSetValue(entries=entries))
    zset = client.read_value_as(container, "z", SortedSetValue)
    assert zset is not None and zset.entries[-1] == SortedSetEntry("top", math.inf)

    stream = StreamValue(entries=[StreamEntry("1-0", ["t", "1"]), StreamEntry("2-0", ["t", "2"])])
    client.write_value(container, "x", stream)
    read_stream = client.read_value_as(container, "x", StreamValue)
    assert read_stream is not None and [e.id for e in read_stream.entries] == ["1-0", "2-0"]

    client.write_value(container, "j", JsonValue(document={"n": 1, "tags": ["a"]}))
    doc = client.read_value_as(container, "j", JsonValue)
    assert doc is not None and doc.document == {"n": 1, "tags": ["a"]}

    pages = list(client.read_value_pages(container, "h", page_size=2))
    assert len(pages) == 2
    fields = {}
    for p in pages:
        assert isinstance(p.value, HashValue)
        fields.update(p.value.fields)
    assert fields == {"a": "1", "b": "2", "c": "3"}

    with pytest.raises(TypeError):
        client.read_value_as(container, "h", ListValue)
    assert client.read_value(container, "missing") is None


@requires_node
def test_redis8_types_read_typed(client: PepperXClient, container: str) -> None:
    """Every Redis 8 type created by commands reads back as its typed envelope."""
    client.bloom_add(container, "bf", "x")
    client.execute_command(container, "cf", "CF.ADD", "x")
    client.execute_command(container, "cms", "CMS.INITBYDIM", 10, 3)
    client.execute_command(container, "tk", "TOPK.RESERVE", 3)
    client.execute_command(container, "td", "TDIGEST.CREATE")
    client.time_series_create(container, "ts", retention_ms=60000, labels={"sensor": "t1"})
    client.time_series_add(container, "ts", 21.5, 1000)
    client.vector_add(container, "vs", "a", [1.0, 0.0, 0.0], {"year": 1999})
    expected = {
        "bf": BloomFilterValue,
        "cf": CuckooFilterValue,
        "cms": CountMinSketchValue,
        "tk": TopKValue,
        "td": TDigestValue,
        "ts": TimeSeriesValue,
        "vs": VectorSetValue,
    }
    for key, cls in expected.items():
        result = client.read_value(container, key)
        assert result is not None and isinstance(result.value, cls), key
        assert result.value_type == cls.TYPE
    series = client.read_value_as(container, "ts", TimeSeriesValue)
    assert series is not None and series.labels == {"sensor": "t1"} and series.samples[0].value == 21.5
    vectors = client.read_value_as(container, "vs", VectorSetValue)
    assert vectors is not None and vectors.dimensions == 3 and vectors.elements[0].attributes == {"year": 1999}

    bloom = client.read_value_as(container, "bf", BloomFilterValue)
    assert bloom is not None and bloom.items_inserted == 1
    client.write_value(container, "bf-copy", bloom)
    assert client.bloom_exists(container, "bf-copy", "x") is True

    series.samples.append(type(series.samples[0])(timestamp=2000, value=22.0))
    client.write_value(container, "ts-copy", series)
    assert len(client.time_series_range(container, "ts-copy")) == 2


@requires_node
def test_replace_across_types_and_empty_delete(client: PepperXClient, container: str) -> None:
    """A write replaces any type; an empty envelope deletes the key; a plain write stores a string."""
    client.write_object(container, "k", b"plain")
    result = client.write_value(container, "k", ListValue(items=["a"]))
    assert result.value_type == ValueType.LIST and result.member_count == 1
    assert client.key_type(container, "k") == "list"
    client.write_object(container, "k", b"again", content_type="application/json")
    read = client.read_value(container, "k")
    assert read is not None and read.value_type == ValueType.STRING and read.data == b"again"
    client.write_value(container, "k", HashValue(fields={"f": "v"}))
    deleted = client.write_value(container, "k", SetValue(members=[]))
    assert deleted.deleted
    assert client.read_value(container, "k") is None


@requires_node
def test_envelope_errors_have_json_path(client: PepperXClient, container: str) -> None:
    """Malformed envelopes raise InvalidValueEnvelopeError with the JSON path."""
    bad = SortedSetValue(entries=[SortedSetEntry("a", 1), SortedSetEntry("b", math.nan)])
    with pytest.raises(InvalidValueEnvelopeError) as raised:
        client.write_value(container, "bad", bad)
    assert raised.value.json_path == "$.Value[1].Score"
    assert raised.value.error_type == ApiError.INVALID_VALUE_ENVELOPE


@requires_node
def test_wrappers_per_family(client: PepperXClient, container: str) -> None:
    """One command per family through the wrappers, with typed replies."""
    assert client.increment(container, "counter", 5) == 5
    assert client.hash_set(container, "session", {"user": "ada", "visits": 1}) == 2
    assert client.hash_increment_by(container, "session", "visits", 2) == 3
    assert client.hash_get(container, "session", "user") == "ada"
    assert client.hash_get(container, "session", "nope") is None
    assert client.hash_get_all(container, "session") == {"user": "ada", "visits": "3"}
    assert client.hash_delete(container, "session", "visits") == 1

    assert client.list_push(container, "jobs", ["j1", "j2"]) == 2
    assert client.list_range(container, "jobs") == ["j1", "j2"]
    assert client.list_pop(container, "jobs") == "j1"
    assert client.list_length(container, "jobs") == 1

    assert client.set_add(container, "tags", ["a", "b"]) == 2
    assert client.set_is_member(container, "tags", "a") is True
    assert sorted(client.set_members(container, "tags")) == ["a", "b"]
    assert client.set_remove(container, "tags", ["a"]) == 1

    assert client.sorted_set_add(container, "board", {"ada": 120, "grace": 99.5}) == 2
    assert client.sorted_set_increment_by(container, "board", "grace", 30) == 129.5
    top = client.sorted_set_range(container, "board", 0, 0, descending=True)
    assert top == [SortedSetEntry("grace", 129.5)]
    assert client.sorted_set_score(container, "board", "ada") == 120
    assert client.sorted_set_rank(container, "board", "ada", descending=True) == 1
    assert client.sorted_set_score(container, "board", "nobody") is None

    client.stream_create_group(container, "events", "workers", "$")
    entry_id = client.stream_add(container, "events", {"type": "signup"})
    assert "-" in entry_id
    assert client.stream_length(container, "events") == 1
    assert client.stream_range(container, "events")[0].field_map() == {"type": "signup"}
    delivered = client.stream_read_group(container, "events", "workers", "w1")
    assert [e.id for e in delivered] == [entry_id]
    assert client.stream_read_group(container, "events", "workers", "w1") == []
    assert client.stream_ack(container, "events", "workers", entry_id) == 1

    assert client.json_set(container, "doc", {"name": "Ada", "langs": ["en"]}) is True
    assert client.json_get(container, "doc") == {"name": "Ada", "langs": ["en"]}
    assert client.json_get(container, "doc", "$.langs") == [["en"]]

    client.bloom_reserve(container, "seen", 0.01, 1000)
    assert client.bloom_add(container, "seen", "u1") is True
    assert client.bloom_exists(container, "seen", "u2") is False

    client.time_series_create(container, "temp")
    client.time_series_add(container, "temp", 21.5, 1000)
    client.time_series_add(container, "temp", 22.5, 2000)
    assert [s.value for s in client.time_series_range(container, "temp")] == [21.5, 22.5]
    assert client.time_series_range(container, "temp", aggregation="avg", bucket_ms=10000)[0].value == 22.0

    client.vector_add(container, "docs", "a", [1, 0, 0])
    client.vector_add(container, "docs", "b", [0, 1, 0])
    matches = client.vector_similar(container, "docs", [1, 0, 0], count=2)
    assert matches[0].element == "a" and matches[0].score == pytest.approx(1.0)
    assert client.vector_similar(container, "docs", "a", count=1)[0].element == "a"

    reply = client.execute_command(container, "binary", "SET", "/w==", argument_encoding="Base64")
    assert reply.as_string() == "OK"
    assert client.execute_command(container, "binary", "GET").as_bytes() == b"\xff"
    assert client.execute_command(container, "z", "ZINCRBY", "inf", "m").as_double() == math.inf


@requires_node
def test_command_errors(client: PepperXClient, container: str) -> None:
    """Redis errors and refused commands raise their typed errors."""
    client.hash_set(container, "h", {"f": "v"})
    with pytest.raises(CommandError) as wrong:
        client.list_push(container, "h", ["x"])
    assert wrong.value.redis_message.startswith("WRONGTYPE")
    with pytest.raises(CommandNotAllowedError):
        client.execute_command(container, "l", "BLPOP", 0)
    with pytest.raises(CommandNotAllowedError):
        client.execute_command(container, None, "PING")


@requires_node
def test_transactions(client: PepperXClient, container: str) -> None:
    """Transactions commit, abort on a changed watched version, and report runtime errors in place."""
    client.increment(container, "stock", 10)
    read = client.read_value(container, "stock")
    assert read is not None
    transaction = TransactionRequest(
        watch=[TransactionWatch("stock", read.version)],
        commands=[CommandRequest("DECRBY", [1], key="stock"), CommandRequest("RPUSH", ["order-1"], key="orders")],
    )
    result = client.execute_transaction(container, transaction)
    assert result.executed and result.replies is not None
    assert [r.as_integer() for r in result.replies] == [9, 1]

    stale = client.execute_transaction(container, transaction)
    assert not stale.executed and stale.replies is None

    mixed = client.execute_transaction(
        container,
        TransactionRequest(commands=[CommandRequest("INCR", key="n"), CommandRequest("LPUSH", ["x"], key="n")]),
    )
    assert mixed.replies is not None and mixed.replies[1].is_error
    with pytest.raises(CommandError) as aborted:
        client.execute_transaction(container, TransactionRequest(commands=[CommandRequest("INCR", [1, 2], key="n")]))
    assert aborted.value.redis_message.startswith("EXECABORT")


@requires_node
def test_backups(client: PepperXClient, container: str) -> None:
    """Backups work in Durable mode and are refused in Memory mode."""
    client.hash_set(container, "h", {"a": "1"})
    client.write_object(container, "s", b"text")
    if MODE == ServerMode.MEMORY:
        with pytest.raises(NotSupportedInModeError) as refused:
            client.create_backup(BackupCreateRequest(container=container))
        assert refused.value.status_code == 409
        with pytest.raises(NotSupportedInModeError):
            client.list_backups()
        return

    backup = client.create_backup(BackupCreateRequest(name="py", container=container))
    try:
        assert backup.state == BackupState.COMPLETED and backup.object_count == 2
        read = client.read_backup(backup.id)
        assert read is not None and read.container_name == container
        page = client.list_backups(max_results=1000, container=container)
        assert backup.id in [b.id for b in page.objects]
        target = _name()
        try:
            restored = client.restore_backup(backup.id, BackupRestoreRequest(target_container=target))
            assert restored.objects_restored + restored.structured_restored >= 2
            assert client.hash_get_all(target, "h") == {"a": "1"}
        finally:
            client.delete_container(target, force=True)
        started = client.create_backup(BackupCreateRequest(container=container), run_async=True)
        assert started.id
        deadline = time.monotonic() + 30.0
        while time.monotonic() < deadline:
            current = client.read_backup(started.id)
            if current is not None and current.state != BackupState.CREATING:
                break
            time.sleep(0.05)
        assert client.delete_backup(started.id)
    finally:
        assert client.delete_backup(backup.id)
    assert client.read_backup(backup.id) is None
    assert client.delete_backup(backup.id) is False


@requires_node
def test_snapshots(client: PepperXClient, container: str) -> None:
    """Snapshots, rollback, restore, clones, and schedules work in Durable and Memory modes."""
    client.write_object(container, "s", b"first")

    snapshot = client.create_snapshot(container, SnapshotCreateRequest(name="py"))
    clone = _name()
    target = _name()
    try:
        assert snapshot.state == SnapshotState.READY and snapshot.object_count == 1
        client.write_object(container, "s", b"second")
        client.write_object(container, "extra", b"x")
        read = client.read_snapshot(container, "py")
        assert read is not None and read.id == snapshot.id
        assert client.read_snapshot_by_id(snapshot.id) is not None
        assert snapshot.id in [s.id for s in client.list_snapshots(container).objects]
        assert snapshot.id in [s.id for s in client.list_all_snapshots(containers=[container]).objects]
        assert [o.key for o in client.list_snapshot_objects(container, "py").objects] == ["s"]
        old = client.read_snapshot_object(container, "py", "s")
        assert old is not None and old.data == b"first"
        record = client.read_snapshot_object_metadata(container, "py", "s")
        assert record is not None and record.size_bytes == 5
        assert client.read_snapshot_object(container, "py", "extra") is None
        space = client.read_snapshot_space(container)
        assert space is not None and space.snapshot_count >= 1

        rolled = client.rollback_snapshot(container, "py")
        assert (rolled.keys_restored, rolled.keys_deleted) == (1, 1) and rolled.safety_snapshot_id
        assert client.read_object(container, "s").data == b"first"  # type: ignore[union-attr]
        assert client.delete_snapshot_by_id(rolled.safety_snapshot_id)
        restored = client.restore_snapshot(container, "py", SnapshotRestoreRequest(keys=["s"], target_container=target))
        assert restored.keys_restored == 1 and restored.succeeded
        with pytest.raises(PepperXError) as unnamed:
            client.restore_snapshot(container, "py", SnapshotRestoreRequest())
        assert unnamed.value.status_code == 400

        made = client.clone_snapshot(container, "py", CloneCreateRequest(name=clone, wait=True))
        assert made.state == CloneState.READY
        assert client.read_clone(clone) is not None and client.read_clone(container) is None
        assert client.wait_for_clone(clone, poll_seconds=0.1, timeout_seconds=30).percent_complete == 100
        lineage = client.read_lineage(container)
        assert lineage is not None and clone in [c.container_name for c in lineage.clones]

        schedule = client.put_snapshot_schedule(
            container, "nightly", SnapshotScheduleRequest(cron="0 2 * * *", keep_daily=7)
        )
        assert schedule.name == "nightly" and schedule.next_run_utc is not None
        assert [s.name for s in client.list_snapshot_schedules(container).objects] == ["nightly"]
        assert client.delete_snapshot_schedule(container, "nightly")
        assert client.read_snapshot_schedule(container, "nightly") is None
    finally:
        client.delete_container(clone, force=True)
        client.delete_container(target, force=True)
        assert client.delete_snapshot(container, "py")
    assert client.read_snapshot(container, "py") is None
    assert client.delete_snapshot(container, "py") is False


@requires_node
@requires_node_admin
def test_restart_requires_confirmation_in_memory_mode(client: PepperXClient) -> None:
    """Memory mode refuses an unconfirmed restart (the restart itself is never sent)."""
    if MODE != ServerMode.MEMORY:
        pytest.skip("Restart is only exercised for its Memory-mode refusal.")
    with pytest.raises(DataLossConfirmationRequiredError) as refused:
        client.restart()
    assert refused.value.status_code == 409


@requires_node
@requires_node_admin
def test_memory_statistics_and_top_keys(client: PepperXClient, container: str) -> None:
    """Memory mode returns memory statistics and top keys; Durable mode answers with applicable False."""
    if MODE == ServerMode.DURABLE:
        none = client.memory_statistics()
        assert not none.applicable and none.mode == "Durable"
        no_keys = client.top_keys()
        assert not no_keys.applicable and no_keys.keys == []
        with pytest.raises(NotSupportedInModeError):
            client.update_memory(MemoryUpdateRequest(eviction_sample_size=5))
        snapshots = client.statistics().snapshots
        assert snapshots is not None and snapshots.applicable
        return
    client.list_push(container, "big", ["x" * 100] * 50)
    stats = client.memory_statistics()
    assert stats.applicable and stats.used_bytes > 0 and stats.keys >= 1
    top = client.top_keys(count=100)
    assert top.applicable
    assert any(k.key == "big" and k.bytes >= 5000 for k in top.keys)
    big = next(k for k in top.keys if k.key == "big")
    assert big.container_name == container and big.value_type == ValueType.LIST and big.member_count == 50
    assert client.top_keys(count=100, container=container, value_type=ValueType.HASH).keys == []
    assert stats.keys_by_type.get("List", 0) >= 1 and stats.lock_stripes > 0 and stats.eviction_sample_size > 0
    usage = next(u for u in stats.containers if u.name == container)
    assert usage.keys == 1 and usage.accounted_bytes > 0
    totals = client.statistics()
    assert totals.keys_by_type.get("List", 0) >= 1
    assert totals.snapshots is not None and not totals.snapshots.applicable


@requires_node
@requires_node_admin
def test_memory_update(client: PepperXClient) -> None:
    """A live memory policy change in Memory mode, restored afterwards."""
    if MODE != ServerMode.MEMORY:
        pytest.skip("Live memory changes apply only to a Memory-mode node (Durable refusal: test above).")
    before = client.memory_statistics()
    try:
        after = client.update_memory(MemoryUpdateRequest(eviction_policy="allkeys-lru", eviction_sample_size=7))
        assert after.eviction_policy == "allkeys-lru" and after.eviction_sample_size == 7
        with pytest.raises(PepperXError) as bad:
            client.update_memory(MemoryUpdateRequest(eviction_sample_size=1000))
        assert bad.value.status_code == 400
    finally:
        policy, sample = before.eviction_policy, before.eviction_sample_size
        client.update_memory(MemoryUpdateRequest(eviction_policy=policy, eviction_sample_size=sample))


@requires_node
@requires_node_admin
def test_settings_blocks_and_update(client: PepperXClient) -> None:
    """Settings blocks, applied_live, restart_required, and the mode-switch warning."""
    settings = client.read_settings()
    assert settings.mode == MODE
    assert any(p.name == "REST" and p.port > 0 for p in settings.protocols)
    assert settings.memory.lock_stripes > 0 and settings.memory.eviction_policy
    assert settings.structured_values.max_render_members > 0
    assert settings.resp_data_types.max_transaction_commands > 0
    assert settings.applied_live == [] and settings.restart_required == [] and settings.warnings == []

    other = ServerMode.DURABLE if MODE == ServerMode.MEMORY else ServerMode.MEMORY
    try:
        updated = client.update_settings(
            SettingsUpdateRequest(
                max_render_members=settings.structured_values.max_render_members,
                memory_lock_stripes=settings.memory.lock_stripes,
            )
        )
        assert "Storage.MaxRenderMembers" in updated.applied_live
        assert "Storage.Memory.LockStripes" in updated.restart_required
        assert updated.warnings == []
        switched = client.update_settings(SettingsUpdateRequest(mode=other))
        assert switched.mode == other and "Mode" in switched.restart_required and len(switched.warnings) == 1
    finally:
        back = client.update_settings(SettingsUpdateRequest(mode=ServerMode(MODE)))
        assert back.mode == MODE and back.warnings == []
    with pytest.raises(PepperXError) as bad:
        client.update_settings(SettingsUpdateRequest(memory_eviction_policy="sometimes"))
    assert bad.value.status_code == 400


@requires_node
def test_search_wrappers(client: PepperXClient, container: str) -> None:
    """Query Engine wrappers: FT.CREATE, FT._LIST, FT.INFO, the REST index route, FT.SEARCH, FT.AGGREGATE."""
    assert client.list_indexes(container) == []
    client.execute_command(
        container, None, "FT.CREATE", "pyidx", "ON", "HASH", "SCHEMA",
        "name", "TEXT", "NOSTEM", "SORTABLE", "city", "TAG", "SEPARATOR", ";",
    )  # fmt: skip
    client.hash_set(container, "doc:1", {"name": "ada"})
    assert "pyidx" in client.list_indexes(container)
    assert not client.index_info(container, "pyidx").is_null
    info = client.search_index_info(container, "pyidx")
    assert info.index_name == "pyidx" and info.key_type == "HASH" and len(info.attributes) == 2
    name = info.attribute("name")
    assert name is not None and name.has_flag("NOSTEM") and name.sortable
    city = info.attribute("city")
    assert city is not None and city.option("SEPARATOR") == ";"
    rest = client.read_index_info(container, "pyidx")
    assert rest is not None and rest.index_name == "pyidx" and len(rest.attributes) == 2
    assert client.read_index_info(container, "missing") is None
    with pytest.raises(CommandError):
        client.search_index_info(container, "missing")
    assert not client.search_index(container, "pyidx", "ada").is_null
    assert not client.aggregate_index(container, "pyidx", "*").is_null


@requires_node
async def test_async_rest_client() -> None:
    """The async REST client shares the wrappers and value methods."""
    async with async_live_client() as client:
        name = _name()
        await client.create_container(name)
        try:
            assert await client.hash_set(name, "h", {"a": 1, "b": 2}) == 2
            pages = [p async for p in client.read_value_pages(name, "h", page_size=1)]
            assert len(pages) == 2
            assert (await client.server_mode()) == MODE
            incr = TransactionRequest(commands=[CommandRequest("INCR", key="n")])
            result = await client.execute_transaction(name, incr)
            assert result.replies is not None and result.replies[0].as_integer() == 1
        finally:
            await client.delete_container(name, force=True)


@requires_node
async def test_websocket_values_commands_and_events() -> None:
    """WebSocket read and write of values, commands, transactions, backups, and Modified events."""
    name = _name()
    received: list = []
    async with live_ws() as ws:
        await ws.create_container(name)
        try:
            ws.on_notification(lambda n: received.append(n))
            await ws.subscribe(containers=[name])
            assert await ws.hash_set(name, "h", {"a": 1, "b": 2}) == 2
            page = await ws.read_value(name, "h", offset=1, count=1)
            assert page is not None and isinstance(page.value, HashValue) and page.value.fields == {"b": "2"}
            written = await ws.write_value(name, "l", ListValue(items=["x", "y"]))
            assert written.value_type == ValueType.LIST
            listed = await ws.read_value_as(name, "l", ListValue)
            assert listed == ListValue(encoding="Utf8", count=2, items=["x", "y"])
            await ws.write_object(name, "s", b"text")
            text = await ws.read_value(name, "s")
            assert text is not None and text.data == b"text" and text.value is None
            result = await ws.execute_transaction(name, TransactionRequest(commands=[CommandRequest("INCR", key="n")]))
            assert result.executed
            with pytest.raises(CommandError):
                await ws.list_push(name, "h", ["x"])
            if node_admin_skip_reason() is None:  # the node's own health fields; Warden answers health itself
                assert (await ws.health_info()).mode == MODE

            for _ in range(200):
                if any(isinstance(n, ObjectNotification) and n.event.event_type == "Modified" for n in received):
                    break
                await asyncio.sleep(0.025)
            modified = [n for n in received if n.event.event_type == ObjectEventType.MODIFIED]
            assert modified and modified[0].event.value_type == ValueType.HASH and modified[0].event.command

            if MODE == ServerMode.MEMORY:
                with pytest.raises(NotSupportedInModeError):
                    await ws.create_backup(BackupCreateRequest(container=name))
            else:
                backup = await ws.create_backup(BackupCreateRequest(container=name))
                assert (await ws.read_backup(backup.id)) is not None
                listed = await ws.list_backups(container=name)
                assert backup.id in [b.id for b in listed.objects]
                assert await ws.delete_backup(backup.id)
        finally:
            await ws.unsubscribe()
            with live_client() as rest:
                rest.delete_container(name, force=True)


@requires_node
@requires_node_admin
async def test_websocket_memory_operation() -> None:
    """The WebSocket Memory operation in Memory mode; applicable False in Durable mode."""
    async with live_ws(timeout=3.0) as ws:
        stats = await ws.memory_statistics()
        if MODE == ServerMode.DURABLE:
            assert not stats.applicable
            return
        assert stats.applicable and stats.max_memory_bytes > 0


@requires_node
@requires_node_admin
async def test_websocket_memory_top_keys_and_update() -> None:
    """MemoryTopKeys and MemoryUpdate over WebSockets in both modes."""
    name = _name()
    async with live_ws() as ws:
        await ws.create_container(name)
        try:
            await ws.hash_set(name, "big", {"a": "x" * 2048})
            top = await ws.top_keys(count=5, container=name, value_type=ValueType.HASH)
            if MODE == ServerMode.DURABLE:
                assert not top.applicable and top.keys == []
                with pytest.raises(NotSupportedInModeError):
                    await ws.update_memory(MemoryUpdateRequest(eviction_sample_size=5))
                return
            assert top.applicable and any(k.key == "big" and k.bytes >= 2048 for k in top.keys)
            assert (await ws.top_keys(count=5, container=name, value_type="Stream")).keys == []
            before = await ws.memory_statistics()
            try:
                after = await ws.update_memory(MemoryUpdateRequest(active_expiry_sample_size=25))
                assert after.active_expiry_sample_size == 25
            finally:
                await ws.update_memory(MemoryUpdateRequest(active_expiry_sample_size=before.active_expiry_sample_size))
        finally:
            with live_client() as rest:
                rest.delete_container(name, force=True)
