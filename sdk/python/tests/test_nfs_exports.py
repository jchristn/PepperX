"""Tests for NFS export management in the Python SDK.

The unit tests need no node: they run ``sdk/fixtures/files/nfs-exports.json`` over an ``httpx.MockTransport``. The live
test runs against ``PEPPERX_URL`` and creates, lists, reads, replaces, and deletes an export.
"""

from __future__ import annotations

import asyncio
import json
import re
import uuid
from collections.abc import Iterator
from datetime import datetime
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client as new_live_client
from live import live_skip_reason

from pepperx import (
    NFS_MAX_ID,
    ApiError,
    AsyncPepperXClient,
    NfsExport,
    NfsExportQuery,
    NfsExportRequest,
    NfsSquash,
    NotADirectoryError,
    PepperXClient,
    PepperXError,
)

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "files" / "nfs-exports.json").read_text(encoding="utf-8")
)


class Recorder:
    """An ``httpx`` handler that records requests and answers each with a status and body."""

    def __init__(self, status: Any, body: Any) -> None:
        self.status = status
        self.body = body
        self.requests: list[httpx.Request] = []

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        index = len(self.requests) - 1
        status = self.status(index) if callable(self.status) else self.status
        body = self.body(index) if callable(self.body) else self.body
        if body is None:
            return httpx.Response(status)
        return httpx.Response(status, content=json.dumps(body).encode(), headers={"Content-Type": "application/json"})

    def line(self, index: int = 0) -> str:
        request = self.requests[index]
        return f"{request.method} {request.url.raw_path.decode()}"

    def json(self, index: int = 0) -> Any:
        return json.loads(self.requests[index].content) if self.requests[index].content else None


def sync_client(handler: Recorder) -> PepperXClient:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_client(handler: Recorder) -> AsyncPepperXClient:
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def rest_line(call: dict[str, Any]) -> str:
    return f"{call['Rest']['Method']} {call['Rest']['Path']}"


def create_request() -> NfsExportRequest:
    return NfsExportRequest(name="shop", container_name="shop", client_networks=["10.0.4.0/24", "fd00:4::/64"])


def when(text: str | None) -> datetime | None:
    if text is None:
        return None
    return datetime.fromisoformat(re.sub(r"\.(\d{6})\d*", r".\1", text.replace("Z", "+00:00")))


def check_export(actual: NfsExport, wire: dict[str, Any]) -> None:
    assert actual.id == wire["Id"]
    assert actual.name == wire["Name"]
    assert actual.container_name == wire["ContainerName"]
    assert actual.container_id == wire["ContainerId"]
    assert actual.path == wire["Path"]
    assert actual.object_id == wire["ObjectId"]
    assert actual.client_networks == wire["ClientNetworks"]
    assert actual.read_only is wire["ReadOnly"]
    assert actual.squash is NfsSquash(wire["Squash"])
    assert actual.anonymous_uid == wire["AnonymousUid"]
    assert actual.anonymous_gid == wire["AnonymousGid"]
    assert actual.require_tls is wire["RequireTls"]
    assert actual.last_client_address == wire["LastClientAddress"]
    assert actual.last_client_utc == when(wire["LastClientUtc"])
    assert actual.created_utc == when(wire["CreatedUtc"])
    assert actual.last_update_utc == when(wire["LastUpdateUtc"])
    assert actual.warnings == wire.get("Warnings")


def test_create_nfs_export() -> None:
    """Every field of the request is sent, and the export maps with its warnings."""
    call = FIXTURE["Create"]
    handler = Recorder(call["StatusCode"], call["Response"])
    with sync_client(handler) as client:
        created = client.create_nfs_export(create_request())
    assert handler.line() == rest_line(call)
    assert handler.json() == call["Request"]
    check_export(created, call["Response"])
    assert created.warnings is not None and "Nfs.Enabled" in created.warnings[0]


def test_create_nfs_export_async() -> None:
    call = FIXTURE["Create"]
    handler = Recorder(call["StatusCode"], call["Response"])

    async def run() -> NfsExport:
        async with async_client(handler) as client:
            return await client.create_nfs_export(create_request())

    check_export(asyncio.run(run()), call["Response"])
    assert handler.json() == call["Request"]


def test_request_defaults_and_id_range() -> None:
    """A new request sends the documented defaults; an ID outside 0 to 4294967294 is refused."""
    assert NfsExportRequest(name="a", container_name="c", client_networks=["10.0.0.1"]).to_wire() == {
        "Name": "a",
        "ContainerName": "c",
        "Path": "",
        "ClientNetworks": ["10.0.0.1"],
        "ReadOnly": False,
        "Squash": "Root",
        "AnonymousUid": 65534,
        "AnonymousGid": 65534,
        "RequireTls": False,
    }
    edge = NfsExportRequest(name="a", container_name="c", anonymous_uid=0, anonymous_gid=NFS_MAX_ID).to_wire()
    assert (edge["AnonymousUid"], edge["AnonymousGid"]) == (0, 4294967294)
    for uid, gid in ((-1, 0), (0, NFS_MAX_ID + 1), (True, 0)):
        with pytest.raises(ValueError):
            NfsExportRequest(anonymous_uid=uid, anonymous_gid=gid).to_wire()


def test_sparse_export_and_unknown_squash() -> None:
    sparse = NfsExport.from_wire({"Id": "nfx_x", "Squash": "SomethingNew"})
    assert sparse.squash == "SomethingNew"
    assert (sparse.path, sparse.object_id, sparse.client_networks) == ("", 0, [])
    assert (sparse.anonymous_uid, sparse.anonymous_gid) == (65534, 65534)
    assert sparse.last_client_utc is None and sparse.warnings is None
    assert NfsExport.from_wire({}).squash is NfsSquash.ROOT


def test_enumerate_nfs_exports() -> None:
    """The query goes in the body of the enumerate route, and every field of the page is mapped."""
    call = FIXTURE["Enumerate"]
    handler = Recorder(200, FIXTURE["Page"])
    with sync_client(handler) as client:
        page = client.enumerate_nfs_exports(NfsExportQuery(max_results=25, container_name="shop", prefix="shop"))
        client.enumerate_nfs_exports()
    assert handler.line() == rest_line(call)
    assert handler.json() == call["Request"]
    assert handler.json(1) == {"MaxResults": 100, "Skip": 0}
    assert page.total_records == 2 and page.end_of_results
    assert len(page.objects) == 2
    for actual, wire in zip(page.objects, FIXTURE["Page"]["Objects"]):
        check_export(actual, wire)
    assert NfsExportQuery(max_results=5000, continuation_token="t").to_wire() == {
        "MaxResults": 1000,
        "Skip": 0,
        "ContinuationToken": "t",
    }


def page_of(index: int) -> dict[str, Any]:
    return {
        "MaxResults": 1,
        "EndOfResults": index == 2,
        "ContinuationToken": f"t{index}" if index < 2 else None,
        "Objects": [{"Id": f"nfx_{index}", "Name": f"e{index}", "Squash": "All"}],
    }


def test_iterate_nfs_exports() -> None:
    """Every page is read by its token, and the query is not modified."""
    handler = Recorder(200, page_of)
    query = NfsExportQuery(max_results=1, container_name="shop")
    with sync_client(handler) as client:
        ids = [export.id for export in client.iterate_nfs_exports(query)]
    assert ids == ["nfx_0", "nfx_1", "nfx_2"]
    bodies = [handler.json(i) for i in range(len(handler.requests))]
    assert [(b["ContainerName"], b.get("ContinuationToken")) for b in bodies] == [
        ("shop", None),
        ("shop", "t0"),
        ("shop", "t1"),
    ]
    assert (query.skip, query.continuation_token) == (0, None)


def test_iterate_nfs_exports_async() -> None:
    handler = Recorder(200, page_of)

    async def run() -> list[str]:
        async with async_client(handler) as client:
            return [export.id async for export in client.iterate_nfs_exports(NfsExportQuery(max_results=1))]

    assert asyncio.run(run()) == ["nfx_0", "nfx_1", "nfx_2"]


def test_read_nfs_export() -> None:
    """The ID is escaped, the export is mapped, and a 404 is None."""
    wire = FIXTURE["Page"]["Objects"][1]
    handler = Recorder(lambda i: 200 if i < 2 else 404, lambda i: wire if i < 2 else FIXTURE["Errors"][1]["Body"])
    with sync_client(handler) as client:
        found = client.read_nfs_export(wire["Id"])
        client.read_nfs_export("a b/c")
        missing = client.read_nfs_export("nfx_gone")
        with pytest.raises(ValueError):
            client.read_nfs_export("")
    assert handler.line() == rest_line(FIXTURE["Read"])
    assert not handler.requests[0].content
    assert found is not None
    check_export(found, wire)
    assert handler.line(1) == "GET /v1.0/admin/nfs/exports/a%20b%2Fc"
    assert missing is None
    assert len(handler.requests) == 3


def test_update_nfs_export() -> None:
    """The full replacement is sent and the warnings mapped; from_export copies every writable field."""
    call = FIXTURE["Update"]
    current = NfsExport.from_wire(FIXTURE["Create"]["Response"])
    copied = NfsExportRequest.from_export(current)
    assert copied.to_wire() == FIXTURE["Create"]["Request"]
    copied.client_networks.append("x")
    assert len(current.client_networks) == 2

    request = NfsExportRequest.from_export(current)
    request.client_networks = ["0.0.0.0/0"]
    request.squash = NfsSquash.NONE
    request.anonymous_uid = 0
    request.anonymous_gid = NFS_MAX_ID
    handler = Recorder(200, call["Response"])
    with sync_client(handler) as client:
        updated = client.update_nfs_export(call["Id"], request)
    assert handler.line() == rest_line(call)
    assert handler.json() == call["Request"]
    check_export(updated, call["Response"])
    assert updated.warnings is not None and len(updated.warnings) == 2


def test_delete_nfs_export() -> None:
    """A 204 is True, a 404 is False, and another refusal raises."""
    errors = FIXTURE["Errors"]
    handler = Recorder(lambda i: (204, 404, 409)[i], lambda i: (None, errors[1]["Body"], errors[2]["Body"])[i])
    with sync_client(handler) as client:
        assert client.delete_nfs_export("nfx_mz9k2a1b_T4qLw8ZpX2c") is True
        assert client.delete_nfs_export("nfx_mz9k2a1b_T4qLw8ZpX2c") is False
        with pytest.raises(PepperXError) as raised:
            client.delete_nfs_export("nfx_x")
    assert handler.line() == rest_line(FIXTURE["Delete"])
    assert raised.value.status_code == 409


def test_delete_nfs_export_async() -> None:
    handler = Recorder(lambda i: (204, 404)[i], lambda i: (None, FIXTURE["Errors"][1]["Body"])[i])

    async def run() -> tuple[bool, bool]:
        async with async_client(handler) as client:
            return (await client.delete_nfs_export("nfx_a"), await client.delete_nfs_export("nfx_a"))

    assert asyncio.run(run()) == (True, False)


@pytest.mark.parametrize("error", FIXTURE["Errors"], ids=[e["Exception"] for e in FIXTURE["Errors"]])
def test_nfs_export_errors(error: dict[str, Any]) -> None:
    """BadRequest (with Context.Field), NotFound, Conflict, and NotADirectory raise as classified."""
    body = error["Body"]
    with sync_client(Recorder(body["StatusCode"], body)) as client:
        with pytest.raises(PepperXError) as raised:
            client.create_nfs_export(create_request())
    thrown = raised.value
    assert thrown.error_type is ApiError(error["Exception"])
    assert thrown.status_code == body["StatusCode"]
    assert thrown.message == body["Message"]
    if error["Exception"] == "NotADirectory":
        assert isinstance(thrown, NotADirectoryError)
    if error["Exception"] == "BadRequest":
        assert json.loads(thrown.body or "{}")["Context"]["Field"] == "ClientNetworks"


# -------------------------------------------------------------------------------------------- live

requires_node = pytest.mark.skipif(live_skip_reason() is not None, reason=str(live_skip_reason()))


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with new_live_client() as live:
        yield live


@pytest.mark.live
@requires_node
def test_live_nfs_exports(client: PepperXClient) -> None:
    """Create, list by container, read, replace, and delete an export; an invalid CIDR is 400."""
    suffix = uuid.uuid4().hex[:12]
    container = f"pynfs{suffix}"
    name = f"pynfs-{suffix}"
    client.create_container(container)
    leftover: str | None = None
    try:
        created = client.create_nfs_export(
            NfsExportRequest(name=name, container_name=container, client_networks=["10.0.4.0/24"])
        )
        leftover = created.id
        assert created.id.startswith("nfx_")
        assert (created.name, created.container_name, created.path, created.object_id) == (name, container, "", 0)
        assert created.squash is NfsSquash.ROOT and created.anonymous_uid == 65534

        read = client.read_nfs_export(created.id)
        assert read is not None and read.client_networks == ["10.0.4.0/24"]
        assert [e.id for e in client.enumerate_nfs_exports(NfsExportQuery(container_name=container)).objects] == [
            created.id
        ]
        assert [e.id for e in client.iterate_nfs_exports(NfsExportQuery(prefix=name, max_results=1))] == [created.id]

        change = NfsExportRequest.from_export(read)
        change.read_only = True
        change.squash = NfsSquash.ALL
        change.client_networks = ["10.0.4.0/24", "fd00:4::/64"]
        updated = client.update_nfs_export(created.id, change)
        assert updated.read_only and updated.squash is NfsSquash.ALL and len(updated.client_networks) == 2

        with pytest.raises(PepperXError) as raised:
            client.create_nfs_export(
                NfsExportRequest(name=name + "-bad", container_name=container, client_networks=["10.0.4.0/33"])
            )
        assert raised.value.status_code == 400

        assert client.delete_nfs_export(created.id) is True
        leftover = None
        assert client.delete_nfs_export(created.id) is False
        assert client.read_nfs_export(created.id) is None
    finally:
        if leftover:
            client.delete_nfs_export(leftover)
        client.delete_container(container, force=True)
