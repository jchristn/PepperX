"""Unit tests for the authentication options (W18.1).

They check the cross-SDK signing vectors generated from Warden's own signer
(``sdk/fixtures/auth/signing-vectors.json``), the headers each mode sends, session issue and refresh, the
token helpers, and the WebSocket upgrade. No node is needed.
"""

from __future__ import annotations

import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import httpx
import pytest

import pepperx.auth as auth_module
import pepperx.websocket as websocket_module
from pepperx import (
    UNSIGNED_PAYLOAD,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    AuthMode,
    PepperXAuth,
    PepperXClient,
    PepperXError,
    WardenAuthScheme,
    WardenOperationType,
    WardenPermissionType,
    WardenPrincipalType,
    WardenResourceScope,
    WardenResourceType,
    canonical_for_url,
    format_signing_date,
    new_nonce,
    sha256_hex,
    sign_canonical,
)

FIXTURE = Path(__file__).resolve().parents[2] / "fixtures" / "auth" / "signing-vectors.json"
VECTORS = json.loads(FIXTURE.read_text(encoding="utf-8"))["vectors"]


class Clock:
    """A settable clock standing in for ``time``."""

    def __init__(self) -> None:
        self.now = 1_800_000_000.0

    def time(self) -> float:
        return self.now


class FakeWarden:
    """Records requests and answers Warden's token routes and a few PepperX routes."""

    def __init__(self, clock: Clock | None = None) -> None:
        self.clock = clock
        self.requests: list[httpx.Request] = []
        self.lifetime = 600.0
        self.cap_refresh = False
        self.reject_token: str | None = None
        self._issued = 0
        self._last_expiry = 0.0

    def now(self) -> float:
        return self.clock.now if self.clock else datetime.now(timezone.utc).timestamp()

    def handler(self, request: httpx.Request) -> httpx.Response:
        request.read()
        self.requests.append(request)
        auth = request.headers.get("authorization", "")
        presented = auth[7:] if auth.startswith("Bearer ") else request.headers.get("x-token")
        if presented and presented == self.reject_token:
            return httpx.Response(401, json={"error": "NotAuthorized", "message": "Authentication failed."})
        path = request.url.path
        if path == "/v1.0/token" and request.method == "POST":
            return self._issue(request.headers.get("x-tenant-guid"), None)
        if path == "/v1.0/token/refresh":
            return self._issue(None, self._last_expiry if self.cap_refresh else None)
        if path == "/v1.0/token" and request.method == "DELETE":
            return httpx.Response(204)
        if path == "/v1.0/token":
            return httpx.Response(200, json={"valid": True})
        if path == "/v1.0/token/details":
            return httpx.Response(
                200, json={"principalType": "user", "tenantId": "ten_1", "expiresUtc": "2026-12-09T16:00:00.1234567"}
            )
        if path == "/v1.0/whoami":
            return httpx.Response(
                200,
                json={
                    "principalType": "credential",
                    "scheme": "accessKeySecret",
                    "tenantId": "ten_1",
                    "roles": ["reader"],
                    "permissions": [
                        {
                            "name": "read",
                            "type": "permit",
                            "resourceTypes": ["object", "spaceship"],
                            "operationTypes": ["read"],
                            "scope": "tenant",
                        }
                    ],
                },
            )
        if path.endswith("/object"):
            return httpx.Response(200, json={"Key": "k", "Version": 1})
        if path == "/v1.0/containers/enumerate":
            return httpx.Response(200, json={"Objects": [], "TotalRecords": 0})
        return httpx.Response(404, json={"Error": "NotFound", "Message": "missing"})

    def last(self, path: str) -> httpx.Request:
        for request in reversed(self.requests):
            if request.url.path == path:
                return request
        raise AssertionError("No request to " + path)

    def count(self, method: str, path: str) -> int:
        return sum(1 for r in self.requests if r.method == method and r.url.path == path)

    def _issue(self, tenant: str | None, fixed: float | None) -> httpx.Response:
        self._issued += 1
        self._last_expiry = fixed if fixed is not None else self.now() + self.lifetime
        expires = datetime.fromtimestamp(self._last_expiry, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")
        body = {"token": f"t{self._issued}", "expiresUtc": expires, "sessionId": "ses_1", "principalType": "User"}
        body["tenantId"] = tenant
        return httpx.Response(200, json=body)


def sync_client(warden: FakeWarden, base: str = "http://127.0.0.1:8000", **kwargs: Any) -> PepperXClient:
    client = PepperXClient(base, **kwargs)
    transport = httpx.MockTransport(warden.handler)
    client._http = httpx.Client(base_url=client.base_url, auth=client.auth, transport=transport)
    return client


# ------------------------------------------------------------------------------------- vectors


def test_fixture_has_vectors() -> None:
    assert len(VECTORS) >= 10


@pytest.mark.parametrize("vector", VECTORS, ids=[v["name"] for v in VECTORS])
def test_signing_vectors_match_warden(vector: dict[str, Any]) -> None:
    sha = UNSIGNED_PAYLOAD if vector["unsignedPayload"] else sha256_hex(vector["body"])
    assert sha == vector["expected"]["contentSha256"]
    canonical = canonical_for_url(
        vector["method"], vector["url"], vector["host"], vector["date"], vector["nonce"], vector["tenantId"], sha
    )
    assert canonical == vector["expected"]["canonical"]
    assert sign_canonical(canonical, vector["secretKey"]) == vector["expected"]["signature"]


def test_date_and_nonce() -> None:
    when = datetime(2026, 12, 9, 15, 4, 5, 999000, tzinfo=timezone.utc)
    assert format_signing_date(when) == "2026-12-09T15:04:05Z"
    assert format_signing_date(when.astimezone(timezone(timedelta(hours=-5)))) == "2026-12-09T15:04:05Z"
    nonce = new_nonce()
    assert len(nonce) == 32 and int(nonce, 16) >= 0
    assert nonce != new_nonce()


# ------------------------------------------------------------------------------------- headers


def test_no_credentials_by_default() -> None:
    warden = FakeWarden()
    client = sync_client(warden)
    client.read_container("orders")
    sent = warden.last("/v1.0/containers/orders")
    for name in ("authorization", "x-token", "x-access-key", "x-secret-key", "x-signature", "x-tenant-guid"):
        assert name not in sent.headers
    assert client.auth is None
    assert PepperXClient("http://127.0.0.1:8000", auth={}).auth is None


def test_bearer_and_x_token() -> None:
    warden = FakeWarden()
    client = sync_client(warden, auth={"token": "tok_1", "tenant_id": "ten_1"})
    client.read_container("orders")
    sent = warden.last("/v1.0/containers/orders")
    assert sent.headers["authorization"] == "Bearer tok_1"
    assert sent.headers["x-tenant-guid"] == "ten_1"

    client = sync_client(warden, auth=PepperXAuth(token="tok_2", use_x_token_header=True))
    client.read_container("other")
    sent = warden.last("/v1.0/containers/other")
    assert sent.headers["x-token"] == "tok_2"
    assert "authorization" not in sent.headers
    assert "x-tenant-guid" not in sent.headers


def test_access_keys() -> None:
    warden = FakeWarden()
    client = sync_client(warden, auth={"access_key": "ak_1", "secret_key": "sk_1", "tenant_id": "ten_1"})
    assert client.auth is not None and client.auth.mode == AuthMode.ACCESS_KEY
    client.read_container("orders")
    sent = warden.last("/v1.0/containers/orders")
    assert sent.headers["x-access-key"] == "ak_1"
    assert sent.headers["x-secret-key"] == "sk_1"
    assert sent.headers["x-tenant-guid"] == "ten_1"
    assert "x-signature" not in sent.headers


def _verify_signed(request: httpx.Request, secret: str) -> None:
    sha = request.headers["x-content-sha256"]
    assert sha == sha256_hex(request.content)
    canonical = canonical_for_url(
        request.method,
        request.url.raw_path.decode("ascii"),
        request.headers["host"],
        request.headers["x-date"],
        request.headers["x-nonce"],
        request.headers["x-tenant-guid"],
        sha,
    )
    assert request.headers["x-signature"] == sign_canonical(canonical, secret)
    assert "x-secret-key" not in request.headers


def test_signed_requests_verify_like_warden() -> None:
    warden = FakeWarden()
    options = {"mode": "signedRequest", "access_key": "ak_1", "secret_key": "sk_s3cret", "tenant_id": "ten_1"}
    client = sync_client(warden, base="http://Pepper.Example:8000", auth=options)
    client.write_object("my orders", "a/b c'✓", b"hello world")
    client.enumerate_containers()
    client.read_container("orders")
    assert len(warden.requests) == 3
    for request in warden.requests:
        _verify_signed(request, "sk_s3cret")
        assert request.headers["x-access-key"] == "ak_1"

    unsigned = sync_client(warden, auth={**options, "sign_payload": False})
    unsigned.write_object("orders", "k", b"payload")
    assert warden.last("/v1.0/containers/orders/object").headers["x-content-sha256"] == UNSIGNED_PAYLOAD

    streamed = sync_client(warden, auth=options)
    streamed.write_object_stream("orders", "k", iter([b"a", b"b"]))
    assert warden.last("/v1.0/containers/orders/object").headers["x-content-sha256"] == UNSIGNED_PAYLOAD


def test_incomplete_options_are_refused() -> None:
    with pytest.raises(ValueError):
        PepperXAuth(mode="signedRequest", access_key="a", secret_key="s")
    with pytest.raises(ValueError):
        PepperXAuth(mode="sessionToken")


# ------------------------------------------------------------------------------------- sessions


def test_session_signs_in_refreshes_and_signs_in_again(monkeypatch: pytest.MonkeyPatch) -> None:
    clock = Clock()
    monkeypatch.setattr(auth_module, "time", clock)
    warden = FakeWarden(clock)
    warden.lifetime = 3.0
    client = sync_client(warden, auth={"email": "ada@example.com", "password": "pw", "tenant_id": "ten_1"})
    client.read_container("a")
    client.read_container("b")
    assert warden.count("POST", "/v1.0/token") == 1
    issue = warden.last("/v1.0/token")
    assert issue.headers["x-email"] == "ada@example.com"
    assert issue.headers["x-password"] == "pw"
    assert issue.headers["x-tenant-guid"] == "ten_1"
    assert warden.last("/v1.0/containers/b").headers["authorization"] == "Bearer t1"

    clock.now += 1.8
    client.read_container("c")
    assert warden.count("POST", "/v1.0/token/refresh") == 1
    assert warden.last("/v1.0/token/refresh").headers["authorization"] == "Bearer t1"
    assert warden.last("/v1.0/containers/c").headers["authorization"] == "Bearer t2"

    warden.cap_refresh = True
    clock.now += 1.8
    client.read_container("d")
    assert warden.count("POST", "/v1.0/token/refresh") == 2
    assert warden.count("POST", "/v1.0/token") == 2
    assert warden.last("/v1.0/containers/d").headers["authorization"] == "Bearer t4"


def test_rejected_token_signs_in_again_and_logout() -> None:
    warden = FakeWarden()
    client = sync_client(warden, auth={"access_key": "ak_1", "secret_key": "sk_1", "exchange": True})
    assert client.auth is not None and client.auth.mode == AuthMode.SESSION_TOKEN
    client.read_container("a")
    assert warden.last("/v1.0/token").headers["x-access-key"] == "ak_1"
    warden.reject_token = "t1"
    with pytest.raises(PepperXError) as caught:
        client.read_container("b")
    assert caught.value.status_code == 401
    assert caught.value.error_type.value == "NotAuthorized"
    client.read_container("c")
    assert warden.count("POST", "/v1.0/token") == 2
    assert warden.last("/v1.0/containers/c").headers["authorization"] == "Bearer t2"
    client.logout()
    assert warden.count("DELETE", "/v1.0/token") == 1
    assert client.auth.token is None


def test_seeded_session_refreshes_without_credentials() -> None:
    warden = FakeWarden()
    expires = datetime.now(timezone.utc) + timedelta(seconds=5)
    client = sync_client(warden, auth={"token": "seed", "token_expires_utc": expires, "refresh_before_expiry": 30})
    client.read_container("a")
    assert warden.last("/v1.0/token/refresh").headers["authorization"] == "Bearer seed"
    assert warden.last("/v1.0/containers/a").headers["authorization"] == "Bearer t1"


async def test_async_session_and_helpers() -> None:
    warden = FakeWarden()
    client = AsyncPepperXClient("http://127.0.0.1:8000", auth={"email": "a@example.com", "password": "pw"})
    client._http = httpx.AsyncClient(
        base_url=client.base_url, auth=client.auth, transport=httpx.MockTransport(warden.handler)
    )
    await client.read_container("a")
    await client.read_container("b")
    assert warden.count("POST", "/v1.0/token") == 1
    assert "x-tenant-guid" not in warden.last("/v1.0/token").headers
    assert warden.last("/v1.0/containers/b").headers["authorization"] == "Bearer t1"
    issued = await client.issue_token("root@example.com", "pw")
    assert issued.token == "t2"
    assert (await client.refresh_token("t2")).token == "t3"
    assert await client.validate_token("t3")
    await client.logout()
    assert client.auth is not None and client.auth.token is None
    await client.close()


# ------------------------------------------------------------------------------------- helpers


def test_token_helpers() -> None:
    warden = FakeWarden()
    client = sync_client(warden)
    issued = client.issue_token("root@example.com", "pw")
    assert issued.token == "t1"
    # The mock answers PascalCase "User" here; enum values parse without regard to case.
    assert issued.principal_type == WardenPrincipalType.USER
    assert issued.expires_utc.tzinfo is not None
    assert "x-tenant-guid" not in warden.last("/v1.0/token").headers
    assert client.issue_credential_token("ak", "sk", "ten_1").tenant_id == "ten_1"
    assert client.refresh_token("t1").token == "t3"
    assert client.validate_token("t3")
    warden.reject_token = "bad"
    assert not client.validate_token("bad")
    details = client.token_details("t3")
    assert details.principal_type == WardenPrincipalType.USER and details.principal_type == "user"
    assert details.expires_utc == datetime(2026, 12, 9, 16, 0, 0, 123456, tzinfo=timezone.utc)
    client.revoke_token("t3")
    assert warden.last("/v1.0/token").headers["authorization"] == "Bearer t3"
    with pytest.raises(PepperXError):
        client.refresh_token("bad")

    keyed = sync_client(warden, auth={"access_key": "ak", "secret_key": "sk"})
    me = keyed.who_am_i()
    assert warden.last("/v1.0/whoami").headers["x-access-key"] == "ak"
    assert me.roles == ["reader"]
    assert me.principal_type == WardenPrincipalType.CREDENTIAL and me.scheme == WardenAuthScheme.ACCESS_KEY_SECRET
    grant = me.permissions[0]
    assert grant.type == WardenPermissionType.PERMIT and grant.scope == WardenResourceScope.TENANT
    assert grant.operation_types == [WardenOperationType.READ]
    # A value the SDK does not know stays the raw string.
    assert grant.resource_types == [WardenResourceType.OBJECT, "spaceship"]


# ------------------------------------------------------------------------------------- websockets


class Captured(Exception):
    pass


def _capture_connect(monkeypatch: pytest.MonkeyPatch, seen: dict[str, Any]) -> None:
    async def fake_connect(url: str, **kwargs: Any) -> Any:
        seen["url"] = url
        seen["kwargs"] = kwargs
        raise Captured()

    monkeypatch.setattr(websocket_module.websockets, "connect", fake_connect)


async def test_websocket_upgrade_is_signed(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: dict[str, Any] = {}
    _capture_connect(monkeypatch, seen)
    options = {"access_key": "ak_ws", "secret_key": "sk_ws", "tenant_id": "ten_ws", "sign": True}
    ws = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/?x=1", auth=options)
    with pytest.raises(Captured):
        await ws.connect()
    headers = seen["kwargs"].get("additional_headers") or seen["kwargs"].get("extra_headers")
    canonical = canonical_for_url(
        "GET",
        "/?x=1",
        "127.0.0.1:8002",
        headers["x-date"],
        headers["x-nonce"],
        headers["x-tenant-guid"],
        headers["x-content-sha256"],
    )
    assert headers["x-signature"] == sign_canonical(canonical, "sk_ws")


async def test_websocket_shares_session_in_header_or_query(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: dict[str, Any] = {}
    _capture_connect(monkeypatch, seen)
    warden = FakeWarden()
    login = {"email": "a@example.com", "password": "pw", "tenant_id": "t"}
    rest = AsyncPepperXClient("http://127.0.0.1:8000", auth=login)
    transport = httpx.MockTransport(warden.handler)
    rest._http = httpx.AsyncClient(base_url=rest.base_url, auth=rest.auth, transport=transport)
    await rest.read_container("a")

    ws = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/", auth=rest.auth)
    with pytest.raises(Captured):
        await ws.connect()
    headers = seen["kwargs"].get("additional_headers") or seen["kwargs"].get("extra_headers")
    assert headers["Authorization"] == "Bearer t1"
    assert headers["x-tenant-guid"] == "t"

    browser = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/", auth=rest.auth, token_in_query=True)
    with pytest.raises(Captured):
        await browser.connect()
    assert seen["url"] == "ws://127.0.0.1:8002/?access_token=t1"
    assert "additional_headers" not in seen["kwargs"] and "extra_headers" not in seen["kwargs"]
    assert warden.count("POST", "/v1.0/token") == 1
    await rest.close()


async def test_websocket_sends_nothing_by_default(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: dict[str, Any] = {}
    _capture_connect(monkeypatch, seen)
    ws = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/")
    with pytest.raises(Captured):
        await ws.connect()
    assert seen["kwargs"] == {"max_size": None}


async def test_websocket_session_needs_token_base_url() -> None:
    ws = AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/", auth={"email": "a@example.com", "password": "pw"})
    with pytest.raises(RuntimeError, match="token_base_url"):
        await ws.connect()
