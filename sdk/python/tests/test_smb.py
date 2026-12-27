"""Tests for SMB shares and accounts in the Python SDK.

The unit tests need no node: they run every method of ``sdk/fixtures/files/smb.json`` over an ``httpx.MockTransport``
on the synchronous and asynchronous REST clients and over a scripted WebSocket client. The live tests run against
``PEPPERX_URL`` and ``PEPPERX_WS_URL`` on a bare node that serves node administration; SMB itself may be off.
"""

from __future__ import annotations

import asyncio
import json
import uuid
from collections.abc import Iterator
from datetime import datetime
from enum import Enum
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client as new_live_client
from live import live_skip_reason, live_ws, node_admin_skip_reason

import pepperx
from pepperx import (
    ApiError,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    EnumerationOrder,
    PepperXClient,
    PepperXError,
    SmbAccountQuery,
    SmbAccountRequest,
    SmbAccountSource,
    SmbEncryption,
    SmbGuestAccess,
    SmbShareQuery,
    SmbShareRequest,
)
from pepperx.models import ServerSettings, SettingsUpdateRequest

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "files" / "smb.json").read_text(encoding="utf-8")
)
CALLS: list[dict[str, Any]] = FIXTURE["Calls"]
RECORDS: dict[str, Any] = FIXTURE["Records"]
NOT_FOUND = {"Error": "NotFound", "Message": "No such thing.", "StatusCode": 404}
ENUMS: dict[str, type[Enum]] = {
    "ordering": EnumerationOrder,
    "guest_access": SmbGuestAccess,
    "encryption": SmbEncryption,
    "source": SmbAccountSource,
}


def snake(name: str) -> str:
    """``FolderObjectId`` as ``folder_object_id``."""
    return "".join("_" + c.lower() if c.isupper() else c for c in name).lstrip("_")


def arguments(call: dict[str, Any]) -> list[Any]:
    """The arguments of the SDK method behind a fixture call."""
    positional: list[Any] = [call["Id"]] if "Id" in call else []
    if "Type" in call:
        fields = {snake(name): value for name, value in call["Request"].items()}
        for name, enum in ENUMS.items():
            if name in fields:
                fields[name] = enum(fields[name])
        positional.append(getattr(pepperx, call["Type"])(**fields))
    if "Password" in call:
        positional.append(call["Password"])
    return positional


def answer(call: dict[str, Any]) -> Any:
    """The result that the server gives for a fixture call."""
    if "Returns" not in call:
        return None
    record = RECORDS[call["Returns"]]
    if not call["Page"]:
        return record
    return {"Success": True, "MaxResults": 25, "EndOfResults": True, "TotalRecords": 1, "Objects": [record]}


def check_record(value: Any, record: dict[str, Any]) -> None:
    """Every field of the wire record is on the model, under its Python name; the others are None."""
    names = {snake(name) for name in record}
    for name in vars(value):
        if name not in names:
            assert getattr(value, name) is None, name
    for name, expected in record.items():
        actual = getattr(value, snake(name))
        if isinstance(actual, Enum):
            assert actual.value == expected, name
        elif isinstance(actual, datetime):
            assert actual == datetime.fromisoformat(expected.replace("Z", "+00:00")), name
        else:
            assert actual == expected, name


def check_result(call: dict[str, Any], result: Any) -> None:
    if "Returns" not in call:
        assert result is True
        return
    check_record(result.objects[0] if call["Page"] else result, RECORDS[call["Returns"]])


def check_rest(call: dict[str, Any], request: httpx.Request) -> None:
    assert (request.method, request.url.raw_path.decode()) == (call["Rest"]["Method"], call["Rest"]["Path"])
    body = json.loads(request.content) if request.content else None
    expected = call.get("Request")
    if expected is None:
        assert body is None
    elif call.get("Type", "").endswith("Query"):
        assert {name: body.get(name) for name in expected} == expected
    else:
        assert body == expected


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


# ------------------------------------------------------------------------------------------- calls


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_every_call(call: dict[str, Any]) -> None:
    """Each method sends the request of the fixture on the three clients, and maps every field of the answer."""
    positional = arguments(call)
    name = snake(call["Name"])
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        result = answer(call)
        return httpx.Response(call["Status"]) if result is None else httpx.Response(call["Status"], json=result)

    with sync_client(handler) as client:
        check_result(call, getattr(client, name)(*positional))

    async def run() -> None:
        async with async_client(handler) as rest:
            check_result(call, await getattr(rest, name)(*positional))
        websocket = ScriptedWebsocketClient(
            {"Success": True, "StatusCode": call["Status"], "Result": answer(call) or {"Deleted": True}}
        )
        check_result(call, await getattr(websocket, name)(*positional))
        sent = websocket.sent[0]
        assert sent["Operation"] == call["Websocket"]["Operation"]
        assert (sent["Key"], sent["Container"]) == (call.get("Id"), None)
        expected = call["Websocket"].get("Body") or call.get("Request") or {}
        assert {field: (sent["Body"] or {}).get(field) for field in expected} == expected

    asyncio.run(run())
    assert len(seen) == 2
    for request in seen:
        check_rest(call, request)


@pytest.mark.parametrize("call", CALLS, ids=lambda call: call["Name"])
def test_missing_records(call: dict[str, Any]) -> None:
    """Reads return None and deletes return False for a 404; every other call raises it."""
    positional = arguments(call)
    name = snake(call["Name"])

    async def run() -> None:
        websocket = ScriptedWebsocketClient(failed(NOT_FOUND))
        with sync_client(lambda request: httpx.Response(404, json=NOT_FOUND)) as client:
            if "MissingIsNull" in call or "MissingIsFalse" in call:
                expected = None if "MissingIsNull" in call else False
                assert getattr(client, name)(*positional) is expected
                assert await getattr(websocket, name)(*positional) is expected
                return
            with pytest.raises(PepperXError) as caught:
                getattr(client, name)(*positional)
            assert caught.value.error_type is ApiError.NOT_FOUND
            with pytest.raises(PepperXError):
                await getattr(websocket, name)(*positional)

    asyncio.run(run())


def test_settings_account_refused() -> None:
    """Changing an account from ``Smb.Accounts`` raises a 409 Conflict on every client."""
    error = FIXTURE["SettingsAccount"]

    async def run() -> None:
        websocket = ScriptedWebsocketClient(failed(error), failed(error))
        for attempt in (
            websocket.delete_smb_account("backup"),
            websocket.update_smb_account("backup", SmbAccountRequest(uid=1)),
        ):
            with pytest.raises(PepperXError) as caught:
                await attempt
            assert caught.value.status_code == 409

    with sync_client(lambda request: httpx.Response(409, json=error)) as client:
        for action in (
            lambda: client.delete_smb_account("backup"),
            lambda: client.generate_smb_account_password("backup"),
        ):
            with pytest.raises(PepperXError) as caught:
                action()
            assert caught.value.error_type is ApiError.CONFLICT
            assert caught.value.status_code == 409
            assert str(caught.value.message) == error["Message"]
    asyncio.run(run())


def test_requests_send_defaults_and_leave_out_what_is_not_set() -> None:
    assert SmbShareRequest(container_name="shop", client_networks=["10.0.4.0/24"]).to_wire() == {
        "ContainerName": "shop",
        "ClientNetworks": ["10.0.4.0/24"],
        "ReadOnly": False,
        "GuestAccess": "ReadWrite",
        "Encryption": "Preferred",
        "WriteThroughAlways": False,
    }
    assert SmbAccountRequest(name="bob").to_wire() == {"Name": "bob"}
    assert "Container" not in SmbShareQuery().to_wire()
    assert SmbAccountQuery(source=SmbAccountSource.SETTINGS).to_wire()["Source"] == "Settings"
    with pytest.raises(ValueError):
        sync_client(lambda request: httpx.Response(500)).read_smb_share("")
    with pytest.raises(ValueError):
        sync_client(lambda request: httpx.Response(500)).delete_smb_account("")


def test_iterate_follows_tokens_and_keeps_the_query() -> None:
    bodies: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        bodies.append(json.loads(request.content))
        n = len(bodies)
        return httpx.Response(
            200,
            json={
                "EndOfResults": n == 3,
                "ContinuationToken": f"t{n}" if n < 3 else None,
                "Objects": [{"Id": f"shr_{n}"}],
            },
        )

    query = SmbShareQuery(max_results=1, container="shop")
    with sync_client(handler) as client:
        assert [share.id for share in client.iterate_smb_shares(query)] == ["shr_1", "shr_2", "shr_3"]
    assert [(b["Container"], b.get("ContinuationToken")) for b in bodies] == [
        ("shop", None),
        ("shop", "t1"),
        ("shop", "t2"),
    ]
    assert query.continuation_token is None

    def accounts(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"EndOfResults": True, "Objects": [{"Name": "backup", "Source": "Settings"}]})

    async def run() -> None:
        async with async_client(accounts) as rest:
            found = [a async for a in rest.iterate_smb_accounts(SmbAccountQuery(source=SmbAccountSource.SETTINGS))]
            assert [(a.name, a.source) for a in found] == [("backup", SmbAccountSource.SETTINGS)]

    asyncio.run(run())


def test_smb_settings_round_trip() -> None:
    settings = ServerSettings.from_wire(FIXTURE["Settings"])
    smb = next(p for p in settings.protocols if p.name == "SMB")
    assert (smb.scheme, smb.port, smb.public_port, smb.enabled, smb.running) == ("smb", 445, 10445, True, False)
    for name, expected in FIXTURE["Settings"]["Smb"].items():
        assert getattr(settings.smb, snake(name)) == expected, name
    assert ServerSettings.from_wire({}).smb.port == 445
    update = SettingsUpdateRequest(**{snake(name): value for name, value in FIXTURE["SettingsUpdate"].items()})
    assert update.to_wire() == FIXTURE["SettingsUpdate"]


# -------------------------------------------------------------------------------------------- live

requires_node = pytest.mark.skipif(
    live_skip_reason() is not None or node_admin_skip_reason() is not None,
    reason=str(live_skip_reason() or node_admin_skip_reason()),
)


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with new_live_client() as live:
        yield live


def _name() -> str:
    return "py" + uuid.uuid4().hex[:12]


@requires_node
def test_live_settings(client: PepperXClient) -> None:
    settings = client.read_settings()
    smb = next(p for p in settings.protocols if p.name == "SMB")
    assert smb.scheme == "smb"
    assert (smb.enabled, smb.port) == (settings.smb.enabled, settings.smb.port)
    assert settings.smb.min_account_password_length >= 8


@requires_node
def test_live_lifecycle(client: PepperXClient) -> None:
    """Account and share create, read, list, update, password, refuse, and delete over REST."""
    container, account = _name(), _name()
    password = "p" * max(12, client.read_settings().smb.min_account_password_length)
    client.create_container(container)
    try:
        created = client.create_smb_account(
            SmbAccountRequest(name=account, uid=1000, gid=1001, groups=[2000], password=password)
        )
        assert (created.name, created.has_password, created.source) == (account, True, SmbAccountSource.API)
        assert client.read_smb_account(account.upper()).gid == 1001  # type: ignore[union-attr]
        updated = client.update_smb_account(account, SmbAccountRequest(uid=1002, gid=1003))
        assert updated.uid == 1002 and updated.has_password
        assert client.set_smb_account_password(account, password + "x").password is None
        assert client.generate_smb_account_password(account).password
        with pytest.raises(PepperXError) as short:
            client.set_smb_account_password(account, "short")
        assert short.value.status_code == 400
        assert [a.name for a in client.iterate_smb_accounts(SmbAccountQuery(prefix=account))] == [account]

        share = client.create_smb_share(
            SmbShareRequest(
                name=container, container_name=container, client_networks=["127.0.0.0/8"], accounts=[account]
            )
        )
        assert share.id.startswith("shr_")
        assert share.encryption is SmbEncryption.PREFERRED
        assert client.read_smb_share(share.id).accounts == [account]  # type: ignore[union-attr]
        changed = client.update_smb_share(
            share.id,
            SmbShareRequest(
                name=container,
                container_name=container,
                client_networks=["127.0.0.0/8"],
                read_only=True,
                guest_access=SmbGuestAccess.READ_ONLY,
            ),
        )
        assert changed.read_only and changed.accounts is None
        assert len(client.enumerate_smb_shares(SmbShareQuery(container=container)).objects) == 1
        with pytest.raises(PepperXError) as duplicate:
            client.create_smb_share(
                SmbShareRequest(name=container.upper(), container_name=container, client_networks=["127.0.0.0/8"])
            )
        assert duplicate.value.status_code == 409

        assert client.delete_smb_share(share.id)
        assert not client.delete_smb_share(share.id)
        assert client.read_smb_share(share.id) is None
        assert client.delete_smb_account(account)
        assert not client.delete_smb_account(account)
        assert client.read_smb_account(account) is None
    finally:
        client.delete_smb_account(account)
        client.delete_container(container, force=True)


@requires_node
def test_live_websocket(client: PepperXClient) -> None:
    container, account = _name(), _name()
    client.create_container(container)

    async def run() -> None:
        async with live_ws() as ws:
            assert (await ws.create_smb_account(SmbAccountRequest(name=account))).uid == 65534
            assert (await ws.generate_smb_account_password(account)).password
            assert (await ws.read_smb_account(account)).has_password  # type: ignore[union-attr]
            assert (await ws.update_smb_account(account, SmbAccountRequest(groups=[5, 6]))).groups == [5, 6]
            assert (await ws.set_smb_account_password(account, "correct horse battery staple")).password is None
            share = await ws.create_smb_share(SmbShareRequest(container_name=container, client_networks=["10.0.0.0/8"]))
            assert share.name == container
            changed = await ws.update_smb_share(
                share.id,
                SmbShareRequest(container_name=container, client_networks=["10.0.0.0/8"], write_through_always=True),
            )
            assert changed.write_through_always
            assert [s.id async for s in ws.iterate_smb_shares(SmbShareQuery(container=container, max_results=1))] == [
                share.id
            ]
            assert await ws.delete_smb_share(share.id)
            assert not await ws.delete_smb_share(share.id)
            assert await ws.read_smb_share(share.id) is None
            assert await ws.delete_smb_account(account)
            assert await ws.read_smb_account(account) is None

    try:
        asyncio.run(run())
    finally:
        client.delete_smb_account(account)
        client.delete_container(container, force=True)
