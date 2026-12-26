"""Tests for the open files and locks of NFS and SMB clients in the Python SDK.

The unit tests need no node: they run every call of ``sdk/fixtures/files/file-holds.json`` over an
``httpx.MockTransport`` on the REST clients, over a scripted WebSocket client, and on Warden's management clients. The
live tests run against ``PEPPERX_URL`` and ``PEPPERX_WS_URL`` on a bare node that serves node administration; they open
a file through the internal state routes, so NFS and SMB may be off.
"""

from __future__ import annotations

import asyncio
import json
import uuid
from datetime import datetime
from enum import Enum
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client as new_live_client
from live import live_skip_reason, live_ws, node_admin_skip_reason

from pepperx import (
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    AsyncWardenManagementClient,
    EnumerationOrder,
    FileHold,
    FileHoldKind,
    FileHoldQuery,
    FileHoldReleaseOutcome,
    FileHoldReleaseRequest,
    FileShareMode,
    FileStateProtocol,
    PepperXClient,
    PepperXError,
    WardenError,
    WardenFileHoldKind,
    WardenFileHoldQuery,
    WardenFileHoldReleaseRequest,
    WardenFileStateProtocol,
    WardenManagementClient,
)

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "files" / "file-holds.json").read_text(encoding="utf-8")
)
CALLS: list[dict[str, Any]] = FIXTURE["Calls"]
REFUSALS: list[dict[str, Any]] = FIXTURE["Refusals"]
WARDEN_CALLS: list[dict[str, Any]] = FIXTURE["WardenCalls"]
ENUMS: dict[str, type[Enum]] = {"ordering": EnumerationOrder, "kind": FileHoldKind, "protocol": FileStateProtocol}


def snake(name: str) -> str:
    """``ClientId`` and ``clientId`` as ``client_id``."""
    return "".join("_" + c.lower() if c.isupper() else c for c in name).lstrip("_")


def argument(call: dict[str, Any]) -> Any:
    """The query or request behind a fixture call."""
    fields = {snake(name): value for name, value in call["Request"].items()}
    if call["Type"] == "FileHoldReleaseRequest":
        return FileHoldReleaseRequest(**fields)
    return FileHoldQuery(**{name: ENUMS[name](value) if name in ENUMS else value for name, value in fields.items()})


def check(value: Any, wire: Any, name: str = "") -> None:
    """Every field of the wire form is on the model, under its Python name; the others are None."""
    if isinstance(wire, dict):
        names = {snake(field) for field in wire}
        for field in vars(value):
            if field not in names and field != "raw":
                assert getattr(value, field) is None, field
        for field, expected in wire.items():
            check(getattr(value, snake(field)), expected, field)
    elif isinstance(wire, list):
        assert len(value) == len(wire), name
        for actual, expected in zip(value, wire):
            check(actual, expected, name)
    elif isinstance(value, Enum):
        assert value.value == wire, name
    elif isinstance(value, datetime):
        assert value == datetime.fromisoformat(wire.replace("Z", "+00:00")), name
    else:
        assert value == wire and type(value) is type(wire), name


def check_result(result: Any, answer: dict[str, Any]) -> None:
    if "Objects" in answer or "objects" in answer:
        assert result.total_records == 53
        check(result.objects, answer.get("Objects") or answer.get("objects"))
    else:
        check(result, answer)


def sync_client(handler: Any) -> PepperXClient:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_client(handler: Any) -> AsyncPepperXClient:
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def warden_client(handler: Any) -> WardenManagementClient:
    client = WardenManagementClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_warden_client(handler: Any) -> AsyncWardenManagementClient:
    client = AsyncWardenManagementClient("http://test")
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


# ------------------------------------------------------------------------------------------- calls


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Case"])
def test_every_call(call: dict[str, Any]) -> None:
    """Each call sends the request of the fixture on the three clients, and maps every field of the answer."""
    name = snake(call["Name"])
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(call["Status"], json=call["Answer"])

    with sync_client(handler) as client:
        check_result(getattr(client, name)(argument(call)), call["Answer"])

    async def run() -> None:
        async with async_client(handler) as rest:
            check_result(await getattr(rest, name)(argument(call)), call["Answer"])
        websocket = ScriptedWebsocketClient({"Success": True, "StatusCode": 200, "Result": call["Answer"]})
        check_result(await getattr(websocket, name)(argument(call)), call["Answer"])
        assert websocket.sent == [
            {"Operation": call["Websocket"]["Operation"], "Container": None, "Key": None, "Body": call["Request"]}
        ]

    asyncio.run(run())
    assert len(seen) == 2
    for request in seen:
        assert (request.method, request.url.path) == (call["Rest"]["Method"], call["Rest"]["Path"])
        assert json.loads(request.content) == call["Request"]


@pytest.mark.parametrize("refusal", REFUSALS, ids=lambda refusal: refusal["Case"])
def test_refusals(refusal: dict[str, Any]) -> None:
    """A refused release raises on every client, a 404 too."""
    error = refusal["Error"]
    fields = {snake(name): value for name, value in refusal["Request"].items()}
    warden_error = {"error": error["Error"], "message": error["Message"]}

    with sync_client(lambda request: httpx.Response(refusal["Status"], json=error)) as client:
        with pytest.raises(PepperXError) as caught:
            client.release_file_holds(FileHoldReleaseRequest(**fields))
        assert (caught.value.status_code, caught.value.error_type.value) == (refusal["Status"], error["Error"])
        assert str(caught.value.message) == error["Message"]

    async def run() -> None:
        websocket = ScriptedWebsocketClient({"Success": False, "StatusCode": refusal["Status"], "Error": error})
        with pytest.raises(PepperXError) as caught:
            await websocket.release_file_holds(FileHoldReleaseRequest(**fields))
        assert caught.value.status_code == refusal["Status"]

    asyncio.run(run())
    with warden_client(lambda request: httpx.Response(refusal["Status"], json=warden_error)) as warden:
        with pytest.raises(WardenError) as refused:
            warden.tenant("ten_1").file_protocols.holds.release(WardenFileHoldReleaseRequest(**fields))
        assert refused.value.status_code == refusal["Status"]


@pytest.mark.parametrize("call", WARDEN_CALLS, ids=lambda call: call["Case"])
def test_warden_calls(call: dict[str, Any]) -> None:
    """Warden's routes for one tenant: camelCase both ways, and the query string of the ``GET`` list."""
    model = WardenFileHoldReleaseRequest if call["Method"] == "release" else WardenFileHoldQuery
    request = model(**{snake(name): value for name, value in call["Request"].items()})
    seen: list[httpx.Request] = []

    def handler(sent: httpx.Request) -> httpx.Response:
        seen.append(sent)
        return httpx.Response(call["Status"], json=call["Answer"])

    with warden_client(handler) as client:
        check_result(getattr(client.tenant("ten_1").file_protocols.holds, call["Method"])(request), call["Answer"])

    async def run() -> None:
        async with async_warden_client(handler) as client:
            holds = client.tenant("ten_1").file_protocols.holds
            check_result(await getattr(holds, call["Method"])(request), call["Answer"])

    asyncio.run(run())
    assert len(seen) == 2
    for sent in seen:
        assert (sent.method, sent.url.path) == (call["Rest"]["Method"], call["Rest"]["Path"])
        if "Query" in call["Rest"]:
            assert dict(sent.url.params) == call["Rest"]["Query"]
        else:
            assert json.loads(sent.content) == call["Request"]


def test_optional_fields_are_none() -> None:
    lock, opened, bare = (FileHold.from_wire(record) for record in CALLS[0]["Answer"]["Objects"])
    assert (bare.client_name, bare.container, bare.object_id, bare.path, bare.owner) == (None,) * 5
    assert bare.last_seen_utc is None and bare.expires_utc is None and bare.ranges == []
    assert lock.ranges[1].offset == 2**64 - 2
    assert (opened.access, opened.deny, opened.detached) == (FileShareMode.BOTH, FileShareMode.WRITE, True)
    assert FileHold.from_wire({"Kind": "Lease"}).kind == "Lease"


def test_requests_leave_out_what_is_not_set() -> None:
    assert FileHoldReleaseRequest(id="a").to_wire() == {"Id": "a"}
    # Left out, it would mean every container.
    assert FileHoldReleaseRequest(client_id="c", containers=[]).to_wire() == {"ClientId": "c", "Containers": []}
    assert WardenFileHoldReleaseRequest(client_id="c", containers=[]).to_wire() == {"clientId": "c", "containers": []}
    assert "Kind" not in FileHoldQuery().to_wire()
    typed = WardenFileHoldQuery(kind=WardenFileHoldKind.LOCK, protocol=WardenFileStateProtocol.SMB)
    assert typed.to_wire() == typed.to_params() == {"kind": "lock", "protocol": "smb"}
    with pytest.raises(ValueError):
        WardenFileHoldQuery(containers=["a", "b"]).to_params()


def test_iterate_follows_tokens_and_keeps_the_query() -> None:
    bodies: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        bodies.append(json.loads(request.content))
        n = len(bodies)
        page = {"EndOfResults": n == 3, "ContinuationToken": f"t{n}" if n < 3 else None, "Objects": [{"Id": f"h{n}"}]}
        return httpx.Response(200, json=page)

    query = FileHoldQuery(max_results=1, kind=FileHoldKind.LOCK)
    with sync_client(handler) as client:
        assert [hold.id for hold in client.iterate_file_holds(query)] == ["h1", "h2", "h3"]
    assert [(b["Kind"], b.get("ContinuationToken")) for b in bodies] == [("Lock", None), ("Lock", "t1"), ("Lock", "t2")]
    assert query.continuation_token is None

    async def run() -> None:
        bodies.clear()
        async with async_client(handler) as rest:
            assert [hold.id async for hold in rest.iterate_file_holds()] == ["h1", "h2", "h3"]

    asyncio.run(run())
    sent: list[dict[str, Any]] = []

    def warden(request: httpx.Request) -> httpx.Response:
        sent.append(json.loads(request.content))
        n = len(sent)
        token = "t1" if n == 1 else None
        return httpx.Response(200, json={"endOfResults": n == 2, "continuationToken": token, "objects": [{"id": n}]})

    with warden_client(warden) as client:
        holds = client.tenant("ten_1").file_protocols.holds
        assert len(list(holds.all(WardenFileHoldQuery(client_id="c")))) == 2
    assert sent == [{"clientId": "c"}, {"clientId": "c", "continuationToken": "t1"}]


# -------------------------------------------------------------------------------------------- live

requires_node = pytest.mark.skipif(
    live_skip_reason() is not None or node_admin_skip_reason() is not None,
    reason=str(live_skip_reason() or node_admin_skip_reason()),
)


def _open(client: PepperXClient, container: str, client_id: str) -> None:
    """Open ``a.txt`` as a client of the internal state routes, which stands in for an NFS or SMB client. The SDK does
    not offer these routes."""
    file = client.resolve_path(container, "a.txt")
    assert file is not None and file.object is not None
    state = f"/v1.0/containers/{container}/fs/state"
    registered = client._http.post(f"{state}/clients", json={"ClientId": client_id, "Protocol": "Sdk"})
    assert registered.status_code == 201, registered.text
    body = {"ObjectId": file.object.object_id, "ClientId": client_id, "Access": "Read", "Deny": "Write"}
    opened = client._http.post(f"{state}/opens", json=body)
    assert opened.status_code == 201, opened.text


@requires_node
def test_live_rest_and_websocket() -> None:
    """An open file is listed, released by ID, gone, and released by client, over REST and WebSockets."""
    container, client_id = "py" + uuid.uuid4().hex[:12], "sdk-" + uuid.uuid4().hex
    query = FileHoldQuery(containers=[container], client_id=client_id, protocol=FileStateProtocol.NFS)
    by_client = FileHoldReleaseRequest(client_id=client_id, containers=[container], reason="SDK test")

    async def over_websocket(client: PepperXClient) -> None:
        async with live_ws() as ws:
            _open(client, container, client_id)
            holds = [hold async for hold in ws.iterate_file_holds(query)]
            assert [hold.path for hold in holds] == ["a.txt"]
            assert (await ws.release_file_holds(FileHoldReleaseRequest(id=holds[0].id))).released == 1
            with pytest.raises(PepperXError) as gone:
                await ws.release_file_holds(by_client)
            assert gone.value.status_code == 404

    with new_live_client() as client:
        client.create_container(container)
        try:
            client.write_file_by_path(container, "a.txt", b"abc")
            _open(client, container, client_id)
            holds = client.enumerate_file_holds(query).objects
            assert [(h.container, h.path, h.kind) for h in holds] == [(container, "a.txt", FileHoldKind.OPEN)]
            assert (holds[0].access, holds[0].deny) == (FileShareMode.READ, FileShareMode.WRITE)
            result = client.release_file_holds(FileHoldReleaseRequest(id=holds[0].id))
            assert (result.released, result.items[0].outcome) == (1, FileHoldReleaseOutcome.RELEASED)
            for request, status in (
                (FileHoldReleaseRequest(id=holds[0].id), 404),
                (FileHoldReleaseRequest(), 400),
                (FileHoldReleaseRequest(client_id="0" * 32), 400),
            ):
                with pytest.raises(PepperXError) as caught:
                    client.release_file_holds(request)
                assert caught.value.status_code == status
            _open(client, container, client_id)
            assert client.release_file_holds(by_client).released == 1
            assert client.enumerate_file_holds(query).objects == []
            asyncio.run(over_websocket(client))
        finally:
            client.delete_container(container, force=True)
