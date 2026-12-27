"""Tests for storage administration in the Python SDK.

The unit tests need no node: they run every method of ``sdk/fixtures/storage/storage.json`` over an
``httpx.MockTransport`` and over a scripted WebSocket client. The live tests run against ``PEPPERX_URL`` and
``PEPPERX_WS_URL``. Those that drain storage nodes or purge files need ``PEPPERX_STORAGE_CLUSTER=1``: a Durable node
with at least four storage nodes whose data may be lost.
"""

from __future__ import annotations

import asyncio
import json
import os
import uuid
from collections.abc import Iterator
from datetime import datetime, timezone
from enum import Enum
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client as new_live_client
from live import live_skip_reason, live_ws

import pepperx
from pepperx import (
    ApiError,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    Container,
    ContainerProtectionRequest,
    DataLossConfirmationRequiredError,
    EnumerationOrder,
    FailureDomainLevel,
    NodeRole,
    NotSupportedInModeError,
    OrphanPurgeRequest,
    PepperXClient,
    PepperXError,
    PolicyUnsatisfiableError,
    ProtectionPolicyQuery,
    ProtectionPolicyRequest,
    ProtectionScheme,
    RebalancePlanState,
    ServerMode,
    StorageHealthStatus,
    StorageJob,
    StorageJobKind,
    StorageJobState,
    StorageNodeQuery,
    StorageNodeState,
    StorageUnavailableError,
    StorageVolumeQuery,
    classify_error,
    create_error,
)
from pepperx.models import ClusterQuery, ServerSettings, SettingsUpdateRequest

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "storage" / "storage.json").read_text(encoding="utf-8")
)
CALLS: list[dict[str, Any]] = FIXTURE["Calls"]
RECORDS: dict[str, Any] = FIXTURE["Records"]
JOB_ID = RECORDS["StorageJob"]["Id"]


def snake(name: str) -> str:
    """``StorageNodeId`` as ``storage_node_id``."""
    return "".join("_" + c.lower() if c.isupper() else c for c in name).lstrip("_")


def arguments(call: dict[str, Any]) -> tuple[list[Any], dict[str, Any]]:
    """The arguments of the SDK method behind a fixture call."""
    positional = [call[name] for name in ("Container", "Id") if name in call]
    keywords: dict[str, Any] = {}
    if "Type" in call:
        fields = {snake(name): value for name, value in (call.get("Request") or call["Query"]).items()}
        if "ordering" in fields:
            fields["ordering"] = EnumerationOrder(fields["ordering"])
        positional.append(getattr(pepperx, call["Type"])(**fields))
    elif "Request" in call:
        positional.append(call["Request"]["TolerancePercent"])
    if "confirmDataLoss" in call["Rest"]["Path"]:
        keywords["confirm_data_loss"] = True
    return positional, keywords


def answer(call: dict[str, Any]) -> Any:
    """The result that the server gives for a fixture call."""
    if "Returns" not in call:
        return None
    record = RECORDS[call["Returns"]]
    if call.get("Array"):
        return [record]
    if not call["Page"]:
        return record
    return {"Success": True, "MaxResults": 25, "EndOfResults": True, "TotalRecords": 1, "Objects": [record]}


def check_record(value: Any, record: dict[str, Any]) -> None:
    """Every field of the wire record is on the model, under its Python name."""
    for name, expected in record.items():
        actual = getattr(value, snake(name))
        if isinstance(actual, Enum):
            assert actual.value == expected, name
        elif isinstance(actual, datetime):
            assert actual == datetime.fromisoformat(expected.replace("Z", "+00:00")), name
        elif isinstance(expected, list) and expected and isinstance(expected[0], dict):
            assert len(actual) == len(expected), name
            for item, wire in zip(actual, expected):
                check_record(item, wire)
        elif isinstance(expected, dict) and not isinstance(actual, dict):
            check_record(actual, expected)
        else:
            assert actual == expected, name


def check_result(call: dict[str, Any], result: Any) -> None:
    if "Returns" not in call:
        assert result is True
        return
    if call.get("Array"):
        assert len(result) == 1
        result = result[0]
    elif call["Page"]:
        result = result.objects[0]
    assert type(result).__name__ == call["Returns"]
    check_record(result, RECORDS[call["Returns"]])


def check_rest(call: dict[str, Any], request: httpx.Request) -> None:
    assert (request.method, request.url.raw_path.decode()) == (call["Rest"]["Method"], call["Rest"]["Path"])
    body = json.loads(request.content) if request.content else {}
    expected = call.get("Request", {})
    assert {name: body.get(name) for name in expected} == expected
    assert bool(request.content) == bool(expected)


def sync_client(handler: Any) -> PepperXClient:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_client(handler: Any) -> AsyncPepperXClient:
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


class ScriptedWebsocketClient(AsyncPepperXWebsocketClient):
    """A WebSocket client whose envelopes go to a list and whose answers come from one."""

    def __init__(self, *answers: dict[str, Any]) -> None:
        super().__init__("ws://127.0.0.1:1/")
        self.answers = list(answers)
        self.sent: list[dict[str, Any]] = []

    async def _send(
        self, operation: str, container: Any = None, key: Any = None, body: Any = None, version_id: Any = None
    ) -> dict[str, Any]:
        self.sent.append({"Operation": operation, "Container": container, "Key": key, "Body": body})
        return self.answers.pop(0)


def failed(error: dict[str, Any]) -> dict[str, Any]:
    """A WebSocket answer with an error."""
    return {"Success": False, "StatusCode": error["StatusCode"], "Error": error}


NOT_FOUND = {"Error": "NotFound", "Message": "No such thing.", "StatusCode": 404}


# ------------------------------------------------------------------------------------------- calls


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_every_call(call: dict[str, Any]) -> None:
    """Each method sends the request of the fixture on the three clients, and maps every field of the answer."""
    positional, keywords = arguments(call)
    name = snake(call["Name"])
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        result = answer(call)
        return httpx.Response(call["Status"]) if result is None else httpx.Response(call["Status"], json=result)

    with sync_client(handler) as client:
        check_result(call, getattr(client, name)(*positional, **keywords))

    async def run() -> None:
        async with async_client(handler) as rest:
            check_result(call, await getattr(rest, name)(*positional, **keywords))
        websocket = ScriptedWebsocketClient(
            {"Success": True, "StatusCode": call["Status"], "Result": answer(call) or {"Deleted": True}}
        )
        check_result(call, await getattr(websocket, name)(*positional, **keywords))
        sent = websocket.sent[0]
        assert sent["Operation"] == call["Websocket"]["Operation"]
        assert (sent["Key"], sent["Container"]) == (call.get("Id"), call.get("Container"))
        expected = call["Websocket"].get("Body") or call.get("Request") or {}
        assert {field: (sent["Body"] or {}).get(field) for field in expected} == expected

    asyncio.run(run())
    assert len(seen) == 2
    for request in seen:
        check_rest(call, request)


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_missing_records(call: dict[str, Any]) -> None:
    """Reads return None and deletes return False for a 404; every other call raises it."""
    positional, keywords = arguments(call)
    name = snake(call["Name"])

    async def run() -> None:
        websocket = ScriptedWebsocketClient(failed(NOT_FOUND))
        with sync_client(lambda request: httpx.Response(404, json=NOT_FOUND)) as client:
            if "MissingIsNull" in call or "MissingIsFalse" in call:
                expected = None if "MissingIsNull" in call else False
                assert getattr(client, name)(*positional, **keywords) is expected
                assert await getattr(websocket, name)(*positional, **keywords) is expected
                return
            with pytest.raises(PepperXError) as caught:
                getattr(client, name)(*positional, **keywords)
            assert caught.value.error_type is ApiError.NOT_FOUND
            with pytest.raises(PepperXError):
                await getattr(websocket, name)(*positional, **keywords)

    asyncio.run(run())


def test_requests_leave_out_what_is_not_set() -> None:
    assert ProtectionPolicyRequest(copies=2, failure_domain_level=FailureDomainLevel.ZONE).to_wire() == {
        "Copies": 2,
        "FailureDomainLevel": "Zone",
    }
    assert ContainerProtectionRequest().to_wire() == {"PolicyId": None, "Volatile": False, "Reprotect": False}
    assert OrphanPurgeRequest(older_than_hours=24).to_wire() == {"OlderThanHours": 24, "Confirm": False}
    assert "State" not in StorageNodeQuery().to_wire()
    with pytest.raises(ValueError):
        sync_client(lambda request: httpx.Response(500)).read_storage_node("")


def test_container_protection_fields() -> None:
    container = Container.from_wire({"Name": "c", "ProtectionPolicyId": "pol_x", "Volatile": True})
    assert (container.protection_policy_id, container.volatile) == ("pol_x", True)
    plain = Container.from_wire({"Name": "c"})
    assert (plain.protection_policy_id, plain.volatile) == (None, False)

    bodies: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        bodies.append(json.loads(request.content))
        return httpx.Response(201, json={"Name": "c"})

    async def run() -> None:
        with sync_client(handler) as client:
            client.create_container("c", protection_policy_id="pol_x", volatile=True)
            client.create_container("c")
        async with async_client(handler) as rest:
            await rest.create_container("c", protection_policy_id="pol_x", volatile=True)
        websocket = ScriptedWebsocketClient({"Success": True, "Result": {"Name": "c"}})
        await websocket.create_container("c", protection_policy_id="pol_x", volatile=True)
        bodies.append(websocket.sent[0]["Body"])

    asyncio.run(run())
    full = {"Name": "c", "ProtectionPolicyId": "pol_x", "Volatile": True}
    assert bodies == [full, {"Name": "c"}, full, full]


# ------------------------------------------------------------------------------------------ errors


def test_storage_errors() -> None:
    body = FIXTURE["PolicyUnsatisfiable"]

    async def run() -> None:
        with sync_client(lambda request: httpx.Response(409, json=body)) as client:
            with pytest.raises(PolicyUnsatisfiableError) as rest:
                client.create_protection_policy(ProtectionPolicyRequest(name="archive"))
        with pytest.raises(PolicyUnsatisfiableError) as websocket:
            await ScriptedWebsocketClient(failed(body)).drain_storage_node("stn_x")
        for error in (rest.value, websocket.value):
            assert error.policy_name == "archive"
            assert error.failure_domain_level is FailureDomainLevel.HOST
            assert (error.required_domains, error.available_domains) == (6, 5)

    asyncio.run(run())
    bare = create_error(ApiError.POLICY_UNSATISFIABLE, 409, "x")
    assert isinstance(bare, PolicyUnsatisfiableError) and bare.required_domains is None
    assert isinstance(create_error(ApiError.POLICY_UNSATISFIABLE, 409, "x", "not json"), PolicyUnsatisfiableError)
    assert isinstance(create_error(classify_error("StorageUnavailable", 503), 503, "x"), StorageUnavailableError)
    assert classify_error("BackendUnavailable", 503) is ApiError.INTERNAL_ERROR
    assert classify_error(None, 503) is ApiError.INTERNAL_ERROR


# ---------------------------------------------------------------------------------- waiting, paging


def job_answers(*states: str) -> Any:
    """A handler that answers with a job in each state in turn, and then stays in the last one."""
    left = list(states)

    def handler(request: httpx.Request) -> httpx.Response:
        state = left.pop(0) if len(left) > 1 else left[0]
        return httpx.Response(200, json={**RECORDS["StorageJob"], "State": state})

    return handler


@pytest.mark.parametrize("end", ["Completed", "Failed", "Cancelled"])
def test_wait_returns_the_ended_job(end: str) -> None:
    seen: list[StorageJobState] = []
    with sync_client(job_answers("Queued", "Running", end)) as client:
        job = client.wait_for_storage_job(JOB_ID, poll_interval=0.001, on_progress=lambda j: seen.append(j.state))
    assert job.state.value == end and [s.value for s in seen] == ["Queued", "Running", end]

    async def run() -> None:
        awaited: list[str] = []

        async def progress(job: StorageJob) -> None:
            awaited.append(job.state.value)

        async with async_client(job_answers("Running", end)) as rest:
            job = await rest.wait_for_storage_job(JOB_ID, poll_interval=0.001, on_progress=progress)
        assert job.state.value == end and awaited == ["Running", end]

    asyncio.run(run())


def test_wait_times_out_and_misses() -> None:
    with sync_client(job_answers("Running")) as client:
        with pytest.raises(TimeoutError, match="still Running"):
            client.wait_for_storage_job(JOB_ID, timeout=0.02, poll_interval=0.005)
        with pytest.raises(ValueError):
            client.wait_for_storage_job(JOB_ID, poll_interval=0)
    with sync_client(lambda request: httpx.Response(404, json=NOT_FOUND)) as client:
        with pytest.raises(PepperXError) as caught:
            client.wait_for_storage_job(JOB_ID)
        assert caught.value.status_code == 404


def test_iterate_follows_tokens_then_skips() -> None:
    """Pages follow the continuation token, or ``Skip`` when there is none, and the query stays as it was."""
    bodies: list[dict[str, Any]] = []
    with_token = True

    def handler(request: httpx.Request) -> httpx.Response:
        body = json.loads(request.content)
        bodies.append(body)
        number = len(bodies)
        return httpx.Response(
            200,
            json={
                "EndOfResults": number == 3,
                "ContinuationToken": f"t{number}" if with_token and number < 3 else None,
                "Objects": [{"Id": f"vol_{number}a"}, {"Id": f"vol_{number}b"}],
            },
        )

    query = StorageVolumeQuery(max_results=2, skip=1)
    with sync_client(handler) as client:
        ids = [volume.id for volume in client.iterate_storage_volumes(query)]
    assert ids == ["vol_1a", "vol_1b", "vol_2a", "vol_2b", "vol_3a", "vol_3b"]
    assert [(b["Skip"], b.get("ContinuationToken")) for b in bodies] == [(1, None), (0, "t1"), (0, "t2")]

    bodies.clear()
    with_token = False
    query.fullest_first = True

    async def run() -> None:
        async with async_client(handler) as rest:
            assert len([volume async for volume in rest.iterate_storage_volumes(query)]) == 6

    asyncio.run(run())
    assert [(b["Skip"], b.get("ContinuationToken")) for b in bodies] == [(1, None), (3, None), (5, None)]
    assert (query.skip, query.continuation_token) == (1, None)


# -------------------------------------------------------------------------------------------- live

requires_node = pytest.mark.skipif(live_skip_reason() is not None, reason=str(live_skip_reason()))
requires_cluster = pytest.mark.skipif(
    os.environ.get("PEPPERX_STORAGE_CLUSTER") != "1",
    reason="PEPPERX_STORAGE_CLUSTER is not 1: a Durable node with four or more storage nodes whose data may be lost",
)


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with new_live_client() as live:
        yield live


@requires_node
def test_live_reads(client: PepperXClient) -> None:
    """Health, members, storage nodes, and volumes agree with one another."""
    health = client.storage_health()
    assert health.summary and isinstance(health.status, StorageHealthStatus)
    members = client.enumerate_cluster().objects
    assert any(member.role is NodeRole.CONTROLLER and member.controller for member in members)
    nodes = list(client.iterate_storage_nodes(StorageNodeQuery(max_results=1)))
    if health.mode is ServerMode.MEMORY:
        with pytest.raises(NotSupportedInModeError):
            client.create_protection_policy(ProtectionPolicyRequest(name="x", copies=1))
        return
    assert nodes and client.read_storage_node(nodes[0].id).id == nodes[0].id  # type: ignore[union-attr]
    assert len(client.enumerate_cluster(ClusterQuery(role=NodeRole.STORAGE_NODE)).objects) == len(nodes)
    volumes = list(client.iterate_storage_volumes(StorageVolumeQuery(max_results=1, fullest_first=True)))
    assert {volume.storage_node_id for volume in volumes} <= {node.id for node in nodes}
    assert client.read_storage_volume(volumes[0].id) is not None
    assert client.read_storage_node("stn_missing") is None and client.read_storage_job("job_missing") is None
    assert client.enumerate_protection_policies(ProtectionPolicyQuery(is_default=True)).total_records == 1


@requires_node
def test_live_policy_lifecycle(client: PepperXClient) -> None:
    if client.storage_health().mode is ServerMode.MEMORY:
        pytest.skip("policies need Durable mode")
    name = "py" + uuid.uuid4().hex[:12]
    policy = client.create_protection_policy(
        ProtectionPolicyRequest(name=name, scheme=ProtectionScheme.REPLICATION, copies=1)
    )
    try:
        container = client.create_container(name, protection_policy_id=policy.id)
        assert container.protection_policy_id == policy.id and not container.volatile
        protection = client.read_container_protection(name)
        assert protection is not None and protection.policy_name == name and not protection.is_inherited
        client.write_object(name, "a", b"one")
        changed = client.set_container_protection(name, ContainerProtectionRequest(reprotect=True))
        assert changed.is_inherited
        if changed.reprotect_job_id:
            job = client.wait_for_storage_job(changed.reprotect_job_id, timeout=60, poll_interval=0.2)
            assert job.state is StorageJobState.COMPLETED and job.kind is StorageJobKind.REPROTECT
        assert client.read_object(name, "a").data == b"one"  # type: ignore[union-attr]
        assert client.update_protection_policy(policy.id, ProtectionPolicyRequest(chunk_bytes=65536)).copies == 1
        with pytest.raises(PolicyUnsatisfiableError) as caught:
            client.create_protection_policy(
                ProtectionPolicyRequest(
                    name=name + "x", scheme=ProtectionScheme.ERASURE_CODING, data_shards=16, parity_shards=4
                )
            )
        assert caught.value.required_domains == 20 and caught.value.failure_domain_level is FailureDomainLevel.HOST
    finally:
        client.delete_container(name, force=True)
        assert client.delete_protection_policy(policy.id)
    assert not client.delete_protection_policy(policy.id) and client.read_protection_policy(policy.id) is None


@requires_node
def test_live_websocket() -> None:
    async def run() -> None:
        async with live_ws() as ws:
            health = await ws.storage_health()
            assert (await ws.enumerate_cluster()).objects
            assert await ws.read_protection_policy("pol_missing") is None
            if health.mode is ServerMode.MEMORY:
                return
            name = "py" + uuid.uuid4().hex[:12]
            policy = await ws.create_protection_policy(ProtectionPolicyRequest(name=name, copies=1))
            assert (await ws.read_protection_policy(policy.id)).name == name  # type: ignore[union-attr]
            assert [p.id async for p in _policies(ws, name)] == [policy.id]
            assert await ws.delete_protection_policy(policy.id)
            assert not await ws.delete_protection_policy(policy.id)
            with pytest.raises(PolicyUnsatisfiableError):
                await ws.create_protection_policy(
                    ProtectionPolicyRequest(
                        name=name, scheme=ProtectionScheme.ERASURE_CODING, data_shards=16, parity_shards=4
                    )
                )

    async def _policies(ws: AsyncPepperXWebsocketClient, name: str) -> Any:
        for policy in (await ws.enumerate_protection_policies(ProtectionPolicyQuery(prefix=name))).objects:
            yield policy

    asyncio.run(run())


@requires_node
@requires_cluster
def test_live_drain_undrain_and_rebalance(client: PepperXClient) -> None:
    """Drain a storage node to the end, take it back, refuse to retire one in use, and plan a rebalance."""
    node = client.enumerate_storage_nodes(StorageNodeQuery(state=StorageNodeState.HEALTHY)).objects[0]
    drain = client.drain_storage_node(node.id)
    assert drain.kind is StorageJobKind.DRAIN and drain.storage_node_id == node.id
    done = client.wait_for_storage_job(drain.id, timeout=60, poll_interval=0.2)
    assert done.state is StorageJobState.COMPLETED
    assert client.undrain_storage_node(node.id).state is StorageNodeState.HEALTHY
    with pytest.raises(PepperXError) as caught:
        client.retire_storage_node(node.id)
    assert caught.value.status_code == 409

    plan = client.create_rebalance_plan(5)
    deadline = datetime.now(timezone.utc).timestamp() + 30
    while plan.state is RebalancePlanState.PLANNING and datetime.now(timezone.utc).timestamp() < deadline:
        plan = client.read_rebalance_plan(plan.id) or plan
    assert plan.state is not RebalancePlanState.PLANNING
    assert len(list(client.iterate_rebalance_moves(plan.id))) == plan.total_moves
    if plan.state is RebalancePlanState.READY:
        assert client.cancel_rebalance_plan(plan.id).state is RebalancePlanState.CANCELLED

    try:
        client.purge_orphan_shards(OrphanPurgeRequest(older_than_hours=24))
    except DataLossConfirmationRequiredError as refused:
        assert refused.status_code == 409


def test_distributed_settings_round_trip() -> None:
    """The ``Distributed`` block is read, and only the fields that are set are sent."""
    settings = ServerSettings.from_wire(
        {
            "Distributed": {
                "Seeds": ["storage-1"],
                "ClusterKeySet": True,
                "RepairConcurrency": 9,
                "RunBackgroundJobs": True,
            }
        }
    )
    assert settings.distributed.seeds == ["storage-1"]
    assert settings.distributed.cluster_key_set
    assert settings.distributed.repair_concurrency == 9
    assert settings.distributed.run_background_jobs
    update = SettingsUpdateRequest(distributed_repair_concurrency=8, distributed_scrub_interval_hours=24)
    assert update.to_wire() == {"DistributedRepairConcurrency": 8, "DistributedScrubIntervalHours": 24}


# ------------------------------------------------------------------------------------------- renamed events

RENAMED_EVENTS = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "objects" / "events-renamed.json").read_text(encoding="utf-8")
)["Events"]


@pytest.mark.parametrize("item", RENAMED_EVENTS, ids=lambda item: item["Name"])
def test_renamed_events(item: dict[str, Any]) -> None:
    """A Renamed event carries the old key in previous_key and previous_key_bytes; other events carry none."""
    event = pepperx.ObjectEvent.from_wire(item["Event"])
    expected_type = item["Event"]["EventType"]
    assert (event.event_type.value if isinstance(event.event_type, Enum) else event.event_type) == expected_type
    if expected_type == "Renamed":
        assert event.event_type is pepperx.ObjectEventType.RENAMED
    assert event.key_bytes is not None and event.key_bytes.hex() == item["ExpectedKeyHex"]
    assert event.object_id == item["Event"].get("ObjectId")
    assert event.previous_key == item["ExpectedPreviousKey"]
    hex_bytes = None if event.previous_key_bytes is None else event.previous_key_bytes.hex()
    assert hex_bytes == item["ExpectedPreviousKeyHex"]
