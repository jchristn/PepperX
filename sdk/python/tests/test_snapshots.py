"""Unit tests for container snapshots and clones in the Python SDK.

They need no node: they run every method of ``sdk/fixtures/snapshots/snapshots.json`` over an ``httpx.MockTransport``
and, for the five operations WebSockets has, over a scripted WebSocket client. The live test is in
``test_datatypes.py``, next to the one for backups.
"""

from __future__ import annotations

import asyncio
import json
from datetime import datetime
from enum import Enum
from pathlib import Path
from typing import Any

import httpx
import pytest

import pepperx
from pepperx import (
    ApiError,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    CloneCreateRequest,
    CloneFailedError,
    CloneState,
    CloneWaitTimeoutError,
    ObjectEvent,
    ObjectEventType,
    PepperXClient,
    PepperXError,
    SnapshotCreateRequest,
    SnapshotKind,
    SnapshotListRequest,
    SnapshotObjectListRequest,
    SnapshotRestoreRequest,
    SnapshotRollbackRequest,
    SnapshotScheduleRequest,
    SnapshotState,
    Statistics,
    ValueType,
)

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "snapshots" / "snapshots.json").read_text(encoding="utf-8")
)
CALLS: list[dict[str, Any]] = FIXTURE["Calls"]
RECORDS: dict[str, Any] = FIXTURE["Records"]
WEBSOCKET_CALLS = [call for call in CALLS if "Websocket" in call]
READ = FIXTURE["ObjectRead"]
NOT_FOUND = {"Error": "SnapshotNotFound", "Message": "No such snapshot.", "StatusCode": 404}


def snake(name: str) -> str:
    """``SafetySnapshotName`` as ``safety_snapshot_name``."""
    return "".join("_" + c.lower() if c.isupper() else c for c in name).lstrip("_")


def arguments(call: dict[str, Any]) -> tuple[list[Any], dict[str, Any]]:
    """The arguments of the SDK method behind a fixture call."""
    positional = [call[name] for name in ("Container", "Snapshot", "Schedule", "Id", "Key") if name in call]
    keywords: dict[str, Any] = {}
    if "VersionId" in call:
        keywords["version_id"] = call["VersionId"]
    if "Type" in call:
        fields = {snake(name): value for name, value in call["Request"].items()}
        positional.append(getattr(pepperx, call["Type"])(**fields))
    if "Containers" in call:
        keywords["containers"] = call["Containers"]
    return positional, keywords


def answer(call: dict[str, Any]) -> Any:
    """The result that the server gives for a fixture call."""
    if "Returns" not in call:
        return None
    record = RECORDS[call["Returns"]]
    if not call["Page"]:
        return record
    return {"Success": True, "MaxResults": 25, "EndOfResults": True, "TotalRecords": 1, "Objects": [record]}


def check_value(actual: Any, expected: Any, name: str) -> None:
    if isinstance(actual, Enum):
        assert actual.value == expected, name
    elif isinstance(actual, datetime):
        assert actual == datetime.fromisoformat(expected.replace("Z", "+00:00")), name
    elif isinstance(expected, dict) and not isinstance(actual, dict):
        check_record(actual, expected)
    elif isinstance(expected, list) and expected and isinstance(expected[0], dict):
        assert len(actual) == len(expected), name
        for item, wire in zip(actual, expected):
            check_record(item, wire)
    else:
        assert actual == expected, name


def check_record(value: Any, record: dict[str, Any]) -> None:
    """Every field of the wire record is on the model, under its Python name."""
    for name, expected in record.items():
        check_value(getattr(value, snake(name)), expected, name)


def check_result(call: dict[str, Any], result: Any) -> None:
    if "Returns" not in call:
        assert result is True
        return
    value = result.objects[0] if call["Page"] else result
    assert type(value).__name__ == call["Returns"]
    check_record(value, RECORDS[call["Returns"]])


def expected_body(call: dict[str, Any]) -> dict[str, Any]:
    """The JSON body that REST sends: none for a call whose request travels in the query string."""
    return {} if call.get("Query") else call.get("Request", {})


def check_rest(call: dict[str, Any], request: httpx.Request) -> None:
    assert (request.method, request.url.raw_path.decode()) == (call["Rest"]["Method"], call["Rest"]["Path"])
    body = json.loads(request.content) if request.content else {}
    expected = expected_body(call)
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
        self,
        operation: str,
        container: Any = None,
        key: Any = None,
        body: Any = None,
        version_id: Any = None,
        snapshot: Any = None,
    ) -> dict[str, Any]:
        self.sent.append(
            {
                "Operation": operation,
                "Container": container,
                "Snapshot": snapshot,
                "Key": key,
                "VersionId": version_id,
                "Body": body,
            }
        )
        return self.answers.pop(0)


def failed(error: dict[str, Any]) -> dict[str, Any]:
    """A WebSocket answer with an error."""
    return {"Success": False, "StatusCode": error["StatusCode"], "Error": error}


# ------------------------------------------------------------------------------------------- calls


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_every_call_over_rest(call: dict[str, Any]) -> None:
    """Each method sends the request of the fixture on both REST clients, and maps every field of the answer."""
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

    asyncio.run(run())
    assert len(seen) == 2
    for request in seen:
        check_rest(call, request)


@pytest.mark.parametrize("call", WEBSOCKET_CALLS, ids=lambda call: call["Name"])
def test_every_call_over_websockets(call: dict[str, Any]) -> None:
    """The five WebSocket operations send the fixture's envelope and map every field of the answer."""
    positional, keywords = arguments(call)

    async def run() -> None:
        websocket = ScriptedWebsocketClient({"Success": True, "StatusCode": call["Status"], "Result": answer(call)})
        check_result(call, await getattr(websocket, snake(call["Name"]))(*positional, **keywords))
        sent = websocket.sent[0]
        assert sent["Operation"] == call["Websocket"]["Operation"]
        assert (sent["Container"], sent["Snapshot"]) == (call.get("Container"), call.get("Snapshot"))
        expected = call.get("Request") or {}
        assert {field: (sent["Body"] or {}).get(field) for field in expected} == expected

    asyncio.run(run())


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_missing_records(call: dict[str, Any]) -> None:
    """Reads return None and deletes return False for a 404; every other call raises it."""
    positional, keywords = arguments(call)
    name = snake(call["Name"])

    async def run() -> None:
        with sync_client(lambda request: httpx.Response(404, json=NOT_FOUND)) as client:
            websocket = ScriptedWebsocketClient(failed(NOT_FOUND))
            on_websocket = "Websocket" in call
            if "MissingIsNull" in call or "MissingIsFalse" in call:
                expected = None if "MissingIsNull" in call else False
                assert getattr(client, name)(*positional, **keywords) is expected
                if on_websocket:
                    assert await getattr(websocket, name)(*positional, **keywords) is expected
                return
            with pytest.raises(PepperXError) as caught:
                getattr(client, name)(*positional, **keywords)
            assert caught.value.error_type is ApiError.SNAPSHOT_NOT_FOUND
            if on_websocket:
                with pytest.raises(PepperXError) as over_websocket:
                    await getattr(websocket, name)(*positional, **keywords)
                assert over_websocket.value.error_type is ApiError.SNAPSHOT_NOT_FOUND

    asyncio.run(run())


# -------------------------------------------------------------------------------------- object read


def test_read_snapshot_object() -> None:
    """A string object read from a snapshot comes back with its bytes and headers, over REST and WebSockets."""
    rest = READ["Rest"]
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(rest["Status"], headers=rest["Headers"], content=rest["Body"].encode())

    args = (READ["Container"], READ["Snapshot"], READ["Key"])
    with sync_client(handler) as client:
        result = client.read_snapshot_object(*args, version_id=READ["VersionId"])
    assert result is not None
    assert (result.data, result.content_type, result.version_id) == (b"hello", "text/plain", READ["VersionId"])
    assert result.etag == rest["Headers"]["ETag"]

    async def run() -> None:
        async with async_client(handler) as client:
            again = await client.read_snapshot_object(*args, version_id=READ["VersionId"])
        assert again is not None and again.data == b"hello"

        socket = READ["Websocket"]
        websocket = ScriptedWebsocketClient(
            {"Success": True, "StatusCode": 200, "Result": socket["Result"], "DataBase64": socket["DataBase64"]},
            failed(NOT_FOUND),
        )
        read = await websocket.read_snapshot_object(*args, version_id=READ["VersionId"])
        assert read is not None
        assert (read.data, read.value_type, read.version, read.sha256) == (
            b"hello",
            ValueType.STRING,
            3,
            socket["Result"]["Sha256"],
        )
        sent = websocket.sent[0]
        assert (sent["Operation"], sent["Container"], sent["Snapshot"], sent["Key"], sent["VersionId"]) == (
            socket["Operation"],
            READ["Container"],
            READ["Snapshot"],
            READ["Key"],
            READ["VersionId"],
        )
        assert await websocket.read_snapshot_object(*args) is None

    asyncio.run(run())
    for request in seen:
        assert (request.method, request.url.raw_path.decode()) == (rest["Method"], rest["Path"])
    with sync_client(lambda request: httpx.Response(404, json=NOT_FOUND)) as client:
        assert client.read_snapshot_object(*args) is None


def test_structured_object_over_websockets() -> None:
    """A structured value read over WebSockets gives its value envelope as data."""
    envelope = {"Type": "Hash", "Fields": {"f": "1"}}
    result = {"Key": "h", "ValueType": "Hash", "Version": 2, "MemberCount": 1, "Value": envelope}

    async def run() -> None:
        websocket = ScriptedWebsocketClient({"Success": True, "StatusCode": 200, "Result": result})
        read = await websocket.read_snapshot_object("c", "s", "h")
        assert read is not None
        assert (json.loads(read.data), read.value_type, read.member_count) == (envelope, ValueType.HASH, 1)

    asyncio.run(run())


# ------------------------------------------------------------------------------------------ errors


@pytest.mark.parametrize("error", FIXTURE["Errors"], ids=lambda error: error["Error"])
def test_snapshot_errors(error: dict[str, Any]) -> None:
    """Each snapshot error code is classified on both transports, with its status and message."""

    async def run() -> None:
        with sync_client(lambda request: httpx.Response(error["StatusCode"], json=error)) as client:
            with pytest.raises(PepperXError) as rest:
                client.create_snapshot("reports")
        with pytest.raises(PepperXError) as websocket:
            await ScriptedWebsocketClient(failed(error)).create_snapshot("reports")
        for caught in (rest.value, websocket.value):
            assert caught.error_type is ApiError(error["Error"])
            assert caught.status_code == error["StatusCode"]
            assert caught.message == error["Message"]

    asyncio.run(run())


# ------------------------------------------------------------------------------- requests, statistics


def test_requests_leave_out_what_is_not_set() -> None:
    assert SnapshotCreateRequest().to_wire() == {}
    assert SnapshotCreateRequest(expires_utc="2027-01-01T00:00:00Z").to_wire() == {"ExpiresUtc": "2027-01-01T00:00:00Z"}
    assert SnapshotListRequest().to_params() == [("maxResults", "100")]
    assert SnapshotListRequest(kind=SnapshotKind.SAFETY).to_params() == [("maxResults", "100"), ("kind", "Safety")]
    assert SnapshotObjectListRequest().to_params() == [("maxResults", "100")]
    assert SnapshotRollbackRequest().to_wire() == {"PreserveCurrent": True}
    assert SnapshotRestoreRequest().to_wire() == {"Overwrite": True}
    assert SnapshotRestoreRequest(keys_base64=["/w=="]).to_wire() == {"Overwrite": True, "KeysBase64": ["/w=="]}
    assert SnapshotRestoreRequest(all=True).to_wire() == {"Overwrite": True, "All": True}
    assert CloneCreateRequest(name="c").to_wire() == {"Name": "c", "KeepSnapshot": False, "Wait": False}
    assert SnapshotScheduleRequest(cron="@daily").to_wire() == {"Cron": "@daily", "Enabled": True}
    with pytest.raises(ValueError):
        sync_client(lambda request: httpx.Response(500)).read_snapshot("reports", "")


def test_list_all_without_containers() -> None:
    seen: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.url.raw_path.decode())
        return httpx.Response(200, json={"Objects": []})

    with sync_client(handler) as client:
        client.list_all_snapshots()
        client.list_all_snapshots(containers=[])
    assert seen == ["/v1.0/snapshots?maxResults=100", "/v1.0/snapshots?maxResults=100"]


def test_unknown_states_stay_strings() -> None:
    snapshot = pepperx.Snapshot.from_wire({"Id": "snp_x", "State": "Thawing"})
    assert snapshot.state == "Thawing"
    assert pepperx.Snapshot.from_wire({"Id": "snp_x", "State": "ready"}).state is SnapshotState.READY


def test_statistics_container_snapshots() -> None:
    wire = {
        "Applicable": True,
        "SnapshotCount": 4,
        "ReadySnapshots": 3,
        "ExclusiveBytes": 1024,
        "ReferencedExtents": 12,
        "ClonesCopying": 1,
        "EnabledSchedules": 2,
    }
    stats = Statistics.from_wire({"ContainerSnapshots": wire})
    assert stats.container_snapshots is not None
    check_record(stats.container_snapshots, wire)
    assert Statistics.from_wire({}).container_snapshots is None


# ------------------------------------------------------------------------------------- wait for clone


def clone_wire(state: str, error: str | None = None) -> dict[str, Any]:
    return {**RECORDS["CloneRecord"], "State": state, "Error": error}


def test_wait_for_clone_returns_the_ready_record() -> None:
    """Copying, Copying, then Ready: the record comes back after three reads, on both REST clients."""
    states = ["Copying", "Copying", "Ready"]
    seen: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(f"{request.method} {request.url.raw_path.decode()}")
        return httpx.Response(200, json=clone_wire(states[min((len(seen) - 1) % 3, 2)]))

    with sync_client(handler) as client:
        record = client.wait_for_clone("reports-dev", poll_seconds=0.005, timeout_seconds=30)
    assert (record.state, record.container_name, record.percent_complete) == (CloneState.READY, "reports-dev", 42.5)

    async def run() -> None:
        async with async_client(handler) as rest:
            again = await rest.wait_for_clone("reports-dev", poll_seconds=0.005)
        assert again.state == CloneState.READY

    asyncio.run(run())
    assert seen == ["GET /v1.0/containers/reports-dev/clone"] * 6


def test_wait_for_clone_raises_when_the_copy_failed() -> None:
    seen: list[int] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(1)
        return httpx.Response(200, json=clone_wire("Copying") if len(seen) == 1 else clone_wire("Failed", "Disk full"))

    with sync_client(handler) as client:
        with pytest.raises(CloneFailedError) as caught:
            client.wait_for_clone("reports-dev", poll_seconds=0.005)
    error = caught.value
    assert isinstance(error, PepperXError) and error.error_type is ApiError.CLONE_FAILED
    assert error.clone is not None and error.clone.state == CloneState.FAILED
    assert error.clone_error == "Disk full"
    assert "Disk full" in error.message and "delete it" in error.message
    assert len(seen) == 2


def test_wait_for_clone_times_out() -> None:
    seen: list[int] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(1)
        return httpx.Response(200, json=clone_wire("Copying"))

    with sync_client(handler) as client:
        with pytest.raises(CloneWaitTimeoutError) as caught:
            client.wait_for_clone("reports-dev", poll_seconds=0.01, timeout_seconds=0.06)
        with pytest.raises(ValueError):
            client.wait_for_clone("reports-dev", poll_seconds=0)
    error = caught.value
    assert isinstance(error, TimeoutError)
    assert (error.container, error.clone.state, error.timeout_seconds) == ("reports-dev", CloneState.COPYING, 0.06)
    assert "reports-dev" in str(error) and "Copying" in str(error)
    assert len(seen) > 1

    async def run() -> None:
        async with async_client(handler) as rest:
            with pytest.raises(CloneWaitTimeoutError):
                await rest.wait_for_clone("reports-dev", poll_seconds=0.01, timeout_seconds=0.03)

    asyncio.run(run())


def test_wait_for_clone_of_a_missing_container() -> None:
    missing = {"Error": "NotFound", "Message": "No such container.", "StatusCode": 404}
    with sync_client(lambda request: httpx.Response(404, json=missing)) as client:
        with pytest.raises(PepperXError) as caught:
            client.wait_for_clone("nope", poll_seconds=0.005)
    assert (caught.value.error_type, caught.value.status_code) == (ApiError.NOT_FOUND, 404)


def test_clone_failed_error_carries_the_record_from_its_context() -> None:
    error = {
        "Error": "CloneFailed",
        "Message": "The copy failed.",
        "StatusCode": 409,
        "Context": {"Clone": clone_wire("Failed", "Disk full")},
    }
    with sync_client(lambda request: httpx.Response(409, json=error)) as client:
        with pytest.raises(CloneFailedError) as caught:
            client.clone_snapshot("reports", "before-migration", CloneCreateRequest(name="reports-dev", wait=True))
    assert caught.value.status_code == 409
    assert caught.value.clone is not None and caught.value.clone.container_name == "reports-dev"
    assert caught.value.clone_error == "Disk full"
    bare = {"Error": "CloneFailed", "Message": "x", "StatusCode": 409}
    with sync_client(lambda request: httpx.Response(409, json=bare)) as client:
        with pytest.raises(CloneFailedError) as without:
            client.clone_container("reports", CloneCreateRequest(name="reports-dev", wait=True))
    assert without.value.clone is None


# ------------------------------------------------------------------------------------------ events


def test_snapshot_event_parses_with_its_snapshot_id() -> None:
    event = ObjectEvent.from_wire(
        {
            "EventType": "SnapshotCreated",
            "ContainerName": "reports",
            "Key": "snp_a",
            "SnapshotId": "snp_a",
            "Reason": "before-migration",
            "SizeBytes": 203,
        }
    )
    assert event.event_type is ObjectEventType.SNAPSHOT_CREATED
    assert (event.snapshot_id, event.reason, event.size_bytes) == ("snp_a", "before-migration", 203)
    assert ObjectEvent.from_wire({"EventType": "CloneFailed"}).event_type is ObjectEventType.CLONE_FAILED
    assert ObjectEvent.from_wire({"EventType": "Written"}).snapshot_id is None


def test_unknown_event_type_parses_without_error() -> None:
    event = ObjectEvent.from_wire({"EventId": "evt_x", "EventType": "EventFromTheFuture", "SnapshotId": "snp_a"})
    assert (event.event_type, event.event_id, event.snapshot_id) == ("EventFromTheFuture", "evt_x", "snp_a")


def test_results_report_succeeded() -> None:
    assert pepperx.SnapshotRestoreResult.from_wire({"Failed": 0, "Succeeded": True}).succeeded is True
    assert pepperx.SnapshotRollbackResult.from_wire({"Failed": 2, "Succeeded": False}).succeeded is False
    assert pepperx.SnapshotRollbackResult.from_wire({"Failed": 2}).succeeded is False
