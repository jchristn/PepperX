"""Authentication for PepperX.Warden's data plane.

Everything here is optional and off by default: a client without ``auth`` sends no credentials, which is what a bare
PepperX node expects. With ``auth``, a client can send a fixed bearer token, hold a session token that it issues and
refreshes through Warden's token routes, send a credential's access key and secret key, or sign each request with the
secret key. The signing functions reproduce Warden's ``RequestSigner`` byte for byte.
"""

from __future__ import annotations

import asyncio
import hashlib
import hmac
import json
import secrets
import threading
import time
from collections.abc import AsyncGenerator, Generator, Iterable, Mapping
from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Union
from urllib.parse import quote

import httpx

from .errors import PepperXError, classify_error, create_error, error_type_for_status
from .models import ApiError
from .warden_enums import (
    WardenAuthScheme,
    WardenOperationType,
    WardenPermissionType,
    WardenPrincipalType,
    WardenResourceScope,
    WardenResourceType,
    _enum_list,
    _enum_or_raw,
)

UNSIGNED_PAYLOAD = "UNSIGNED-PAYLOAD"
"""The ``x-content-sha256`` value for a body that is not hashed."""

EMPTY_SHA256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
"""SHA-256 of an empty body, lowercase hex."""

TOKEN_PATH = "/v1.0/token"
REFRESH_PATH = "/v1.0/token/refresh"
DETAILS_PATH = "/v1.0/token/details"
WHOAMI_PATH = "/v1.0/whoami"


class AuthMode(str, Enum):
    """How a client authenticates."""

    NONE = "none"
    BEARER_TOKEN = "bearerToken"
    SESSION_TOKEN = "sessionToken"
    ACCESS_KEY = "accessKey"
    SIGNED_REQUEST = "signedRequest"


# ------------------------------------------------------------------------------------------- signing


def rfc3986(value: str) -> str:
    """RFC 3986 encoding, as .NET's ``Uri.EscapeDataString``: all but ``A-Z a-z 0-9 - . _ ~`` is percent-encoded."""
    return quote(value, safe="-._~")


def parse_signing_query(raw_query: str | None) -> list[tuple[str, str]]:
    """Parse a query string (without ``?``) the way Warden's data plane does.

    Parameters are split on ``&`` and the first ``=`` without decoding; names that differ only in case are merged (the
    first spelling wins) and their values joined with commas; a lone name without ``=`` is left out.
    """
    if not raw_query:
        return []
    groups: dict[str, tuple[str, list[str | None]]] = {}
    for part in raw_query.split("&"):
        if not part:
            continue
        name, sep, value = part.partition("=")
        key = name.lower()
        if key not in groups:
            groups[key] = (name, [])
        groups[key][1].append(value if sep else None)
    result: list[tuple[str, str]] = []
    for name, values in groups.values():
        if len(values) == 1 and values[0] is None:
            continue
        result.append((name, ",".join(v or "" for v in values)))
    return result


def host_without_port(host: str | None) -> str | None:
    """The host Warden signs: the ``Host`` header without the port, and an IPv6 address without brackets."""
    if not host or not host.strip():
        return None
    h = host.strip()
    if h.startswith("["):
        end = h.find("]")
        return h[1:end] if end > 0 else h
    first = h.find(":")
    if first < 0:
        return h
    return h[:first] if first == h.rfind(":") else h


def _ordinal_key(value: str) -> list[int]:
    # .NET's ordinal comparison orders UTF-16 code units.
    data = value.encode("utf-16-be")
    return [int.from_bytes(data[i : i + 2], "big") for i in range(0, len(data), 2)]


def canonical_string(
    method: str,
    path: str,
    query: Mapping[str, str] | Iterable[tuple[str, str]] | None,
    host: str | None,
    date: str,
    nonce: str,
    tenant_id: str,
    content_sha256: str,
) -> str:
    """Build the canonical string from Warden's view of a request (Warden's ``RequestSigner.Canonical``)."""
    items: Iterable[tuple[str, str]] = query.items() if isinstance(query, Mapping) else (query or [])
    pairs = [rfc3986(name) + "=" + rfc3986(value or "") for name, value in items]
    pairs.sort(key=_ordinal_key)
    return "\n".join(
        [
            (method or "").upper(),
            path if path else "/",
            "&".join(pairs),
            (host or "").lower(),
            date,
            nonce,
            tenant_id,
            content_sha256,
        ]
    )


def canonical_for_url(
    method: str,
    path_and_query: str,
    host: str | None,
    date: str,
    nonce: str,
    tenant_id: str,
    content_sha256: str,
) -> str:
    """Build the canonical string for a request as sent: the path and query exactly as on the wire."""
    path, sep, raw_query = path_and_query.partition("?")
    return canonical_string(
        method,
        path,
        parse_signing_query(raw_query if sep else None),
        host_without_port(host),
        date,
        nonce,
        tenant_id,
        content_sha256,
    )


def sign_canonical(canonical: str, secret_key: str) -> str:
    """Lowercase hex HMAC-SHA256 of a canonical string under the UTF-8 secret key."""
    return hmac.new(secret_key.encode("utf-8"), canonical.encode("utf-8"), hashlib.sha256).hexdigest()


def sha256_hex(body: bytes | str | None) -> str:
    """Lowercase hex SHA-256 of a body (a string is hashed as UTF-8)."""
    if body is None:
        return EMPTY_SHA256
    data = body.encode("utf-8") if isinstance(body, str) else body
    return hashlib.sha256(data).hexdigest()


def format_signing_date(when: datetime) -> str:
    """Format an ``x-date`` value: ISO 8601 UTC to the second, for example ``2026-12-09T15:04:05Z``."""
    if when.tzinfo is not None:
        when = when.astimezone(timezone.utc)
    return when.strftime("%Y-%m-%dT%H:%M:%SZ")


def new_nonce() -> str:
    """A new random ``x-nonce``: 32 lowercase hex characters (Warden accepts 16 to 128)."""
    return secrets.token_hex(16)


def signature_headers(
    method: str,
    path_and_query: str,
    host: str | None,
    access_key: str,
    secret_key: str,
    tenant_id: str,
    content_sha256: str,
    when: datetime | None = None,
    nonce: str | None = None,
) -> dict[str, str]:
    """The headers that sign one request.

    Returns ``x-access-key``, ``x-signature``, ``x-date``, ``x-nonce``, ``x-tenant-guid``, and ``x-content-sha256``.
    """
    date = format_signing_date(when or datetime.now(timezone.utc))
    n = nonce or new_nonce()
    canonical = canonical_for_url(method, path_and_query, host, date, n, tenant_id, content_sha256)
    return {
        "x-access-key": access_key,
        "x-signature": sign_canonical(canonical, secret_key),
        "x-date": date,
        "x-nonce": n,
        "x-tenant-guid": tenant_id,
        "x-content-sha256": content_sha256,
    }


# ------------------------------------------------------------------------------------------- tokens


def _utc(value: Any) -> datetime | None:
    if not isinstance(value, str) or not value:
        return None
    text = value.strip()
    if text.endswith(("Z", "z")):
        text = text[:-1] + "+00:00"
    # Python before 3.11 accepts at most six fractional digits.
    if "." in text:
        head, _, rest = text.partition(".")
        digits = ""
        while rest and rest[0].isdigit():
            digits += rest[0]
            rest = rest[1:]
        text = head + "." + digits[:6].ljust(6, "0") + rest
    parsed = datetime.fromisoformat(text)
    return parsed.replace(tzinfo=timezone.utc) if parsed.tzinfo is None else parsed.astimezone(timezone.utc)


def _pick(data: Mapping[str, Any], name: str) -> Any:
    if name in data:
        return data[name]
    return data.get(name[0].upper() + name[1:])


def _optional_enum(cls: Any, value: Any) -> Any:
    """Parse an enum value in any case; an unknown value stays the raw string and an empty one is None."""
    if value is None or value == "":
        return None
    return _enum_or_raw(cls)(value)


@dataclass
class TokenResult:
    """A session token issued or refreshed by Warden."""

    token: str
    expires_utc: datetime
    session_id: str = ""
    principal_type: WardenPrincipalType | str = ""
    tenant_id: str | None = None

    @staticmethod
    def from_wire(data: Mapping[str, Any]) -> TokenResult:
        """Parse a token response."""
        return TokenResult(
            token=_pick(data, "token") or "",
            expires_utc=_utc(_pick(data, "expiresUtc")) or datetime.fromtimestamp(0, timezone.utc),
            session_id=_pick(data, "sessionId") or "",
            principal_type=_optional_enum(WardenPrincipalType, _pick(data, "principalType")) or "",
            tenant_id=_pick(data, "tenantId"),
        )


@dataclass
class TokenPermission:
    """One effective grant in a ``whoami`` answer."""

    name: str = ""
    type: WardenPermissionType | str = ""
    resource_types: list[WardenResourceType | str] = field(default_factory=list)
    operation_types: list[WardenOperationType | str] = field(default_factory=list)
    scope: WardenResourceScope | str = ""
    resource_id: str | None = None
    role: str | None = None


@dataclass
class TokenDetails:
    """The caller as Warden sees it (``GET /v1.0/token/details`` and ``GET /v1.0/whoami``)."""

    principal_type: WardenPrincipalType | str | None = None
    principal_id: str | None = None
    scheme: WardenAuthScheme | str | None = None
    session_id: str | None = None
    user_id: str | None = None
    email: str | None = None
    tenant_id: str | None = None
    tenant_name: str | None = None
    account_id: str | None = None
    is_admin: bool = False
    is_tenant_admin: bool = False
    expires_utc: datetime | None = None
    issued_utc: datetime | None = None
    full_access: bool = False
    roles: list[str] = field(default_factory=list)
    permissions: list[TokenPermission] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Mapping[str, Any]) -> TokenDetails:
        """Parse a token details or whoami response."""
        permissions = [
            TokenPermission(
                name=_pick(p, "name") or "",
                type=_optional_enum(WardenPermissionType, _pick(p, "type")) or "",
                resource_types=_enum_list(WardenResourceType)(_pick(p, "resourceTypes")),
                operation_types=_enum_list(WardenOperationType)(_pick(p, "operationTypes")),
                scope=_optional_enum(WardenResourceScope, _pick(p, "scope")) or "",
                resource_id=_pick(p, "resourceId"),
                role=_pick(p, "role"),
            )
            for p in (_pick(data, "permissions") or [])
        ]
        return TokenDetails(
            principal_type=_optional_enum(WardenPrincipalType, _pick(data, "principalType")),
            principal_id=_pick(data, "principalId"),
            scheme=_optional_enum(WardenAuthScheme, _pick(data, "scheme")),
            session_id=_pick(data, "sessionId"),
            user_id=_pick(data, "userId"),
            email=_pick(data, "email"),
            tenant_id=_pick(data, "tenantId"),
            tenant_name=_pick(data, "tenantName"),
            account_id=_pick(data, "accountId"),
            is_admin=_pick(data, "isAdmin") is True,
            is_tenant_admin=_pick(data, "isTenantAdmin") is True,
            expires_utc=_utc(_pick(data, "expiresUtc")),
            issued_utc=_utc(_pick(data, "issuedUtc")),
            full_access=_pick(data, "fullAccess") is True,
            roles=list(_pick(data, "roles") or []),
            permissions=permissions,
        )


def raise_for_response(response: httpx.Response) -> None:
    """Raise a :class:`PepperXError` for a failed response (Warden's camelCase errors or PepperX's PascalCase ones)."""
    if response.is_success:
        return
    body = response.text
    error_type = error_type_for_status(response.status_code)
    message = f"Request failed with status {response.status_code}."
    if body:
        try:
            payload = json.loads(body)
            error_type = classify_error(payload.get("Error") or payload.get("error"), response.status_code)
            text = payload.get("Message") or payload.get("message")
            if text:
                message = text
        except (ValueError, AttributeError):
            pass
    raise create_error(error_type, response.status_code, message, body)


def token_issue_request(
    base_url: str,
    *,
    email: str | None = None,
    password: str | None = None,
    access_key: str | None = None,
    secret_key: str | None = None,
    tenant_id: str | None = None,
) -> httpx.Request:
    """Build ``POST /v1.0/token`` with an email and password or an access key and secret key."""
    headers: dict[str, str] = {}
    if email is not None and password is not None:
        headers["x-email"] = email
        headers["x-password"] = password
    elif access_key is not None and secret_key is not None:
        headers["x-access-key"] = access_key
        headers["x-secret-key"] = secret_key
    else:
        raise ValueError("Pass email and password, or access_key and secret_key.")
    if tenant_id:
        headers["x-tenant-guid"] = tenant_id
    return httpx.Request("POST", base_url + TOKEN_PATH, headers=headers)


def token_request(base_url: str, method: str, path: str, token: str) -> httpx.Request:
    """Build a token route request that presents ``token`` as a bearer."""
    return httpx.Request(method, base_url + path, headers={"Authorization": f"Bearer {token}"})


def parse_token_response(response: httpx.Response) -> TokenResult:
    """Parse a token issue or refresh response, raising for an error."""
    raise_for_response(response)
    result = TokenResult.from_wire(response.json())
    if not result.token:
        message = "The token response carried no token."
        raise PepperXError(ApiError.INTERNAL_ERROR, response.status_code, message, response.text)
    return result


# ------------------------------------------------------------------------------------------- authenticator


SessionFlow = Generator[httpx.Request, httpx.Response, None]


class PepperXAuth(httpx.Auth):
    """Authentication for PepperX.Warden, usable as an ``httpx`` auth and shared between clients.

    Pass it (or the keyword arguments to build one) as ``auth`` to :class:`~pepperx.PepperXClient`,
    :class:`~pepperx.AsyncPepperXClient`, or :class:`~pepperx.AsyncPepperXWebsocketClient`. A session signs in on
    first use, refreshes its token before it expires, and signs in again (when it holds credentials) once refresh can
    no longer extend the session. Thread-safe and safe across asyncio tasks.

    Args:
        mode: The mode. When omitted it is inferred: ``token`` alone is a bearer token; ``email`` and ``password``
            (or ``token`` with ``token_expires_utc``) is a session; ``access_key`` and ``secret_key`` are sent
            directly, or signed with ``sign=True``, or exchanged for a session with ``exchange=True``.
        token: A fixed bearer token, or a token that seeds a session.
        token_expires_utc: Expiry of a seeding token.
        use_x_token_header: Send the token in ``x-token`` instead of ``Authorization: Bearer``.
        access_key: Credential access key.
        secret_key: Credential secret key; signed requests use it only to compute signatures.
        sign: With keys and no mode, sign requests.
        exchange: With keys and no mode, exchange them for a session token.
        email: Email for a session sign-in.
        password: Password for a session sign-in.
        tenant_id: Tenant GUID, sent as ``x-tenant-guid`` on every request. Required for signed requests; leave
            unset for an administrator's sign-in.
        refresh_before_expiry: Seconds before expiry a session token is refreshed (default 60). When a token's
            lifetime is shorter than twice this, half its lifetime is used.
        sign_payload: Hash bodies into ``x-content-sha256`` when signing (default True). Streamed bodies are always
            ``UNSIGNED-PAYLOAD``.
        signing_host: Host to sign when a proxy changes the ``Host`` header.
        token_base_url: Base URL of Warden's REST data port for the token routes. A REST client supplies its own; a
            WebSocket client with its own session needs it.
    """

    requires_request_body = False
    requires_response_body = False

    def __init__(
        self,
        *,
        mode: AuthMode | str | None = None,
        token: str | None = None,
        token_expires_utc: datetime | None = None,
        use_x_token_header: bool = False,
        access_key: str | None = None,
        secret_key: str | None = None,
        sign: bool = False,
        exchange: bool = False,
        email: str | None = None,
        password: str | None = None,
        tenant_id: str | None = None,
        refresh_before_expiry: float = 60.0,
        sign_payload: bool = True,
        signing_host: str | None = None,
        token_base_url: str | None = None,
    ) -> None:
        self.token_value = token
        self.use_x_token_header = use_x_token_header
        self.access_key = access_key
        self.secret_key = secret_key
        self.email = email
        self.password = password
        self.tenant_id = tenant_id
        self.refresh_before_expiry = max(0.0, min(float(refresh_before_expiry), 3600.0))
        self.sign_payload = sign_payload
        self.signing_host = signing_host
        self.token_base_url = token_base_url.rstrip("/") if token_base_url else None
        self.mode = AuthMode(mode) if mode is not None else self._infer(token_expires_utc, sign, exchange)
        self._validate()

        self._token: str | None = None
        self._expires: float | None = None
        self._lifetime: float | None = None
        self._exhausted = False
        self._thread_lock = threading.Lock()
        self._async_locks: dict[int, asyncio.Lock] = {}
        if self.mode == AuthMode.SESSION_TOKEN and token:
            self._token = token
            self._expires = _timestamp(token_expires_utc) if token_expires_utc is not None else None

    # --------------------------------------------------------------------------------- public

    @property
    def token(self) -> str | None:
        """The current token: the fixed bearer token, the session token, or None."""
        if self.mode == AuthMode.BEARER_TOKEN:
            return self.token_value
        return self._token

    @property
    def token_expires_utc(self) -> datetime | None:
        """Expiry of the session token, or None when unknown."""
        return None if self._expires is None else datetime.fromtimestamp(self._expires, timezone.utc)

    def with_token_base_url(self, base_url: str) -> PepperXAuth:
        """Use ``base_url`` for the token routes unless one is already set. Returns this instance."""
        if not self.token_base_url:
            self.token_base_url = base_url.rstrip("/")
        return self

    def ensure_token(self, http: httpx.Client | None = None) -> str | None:
        """The token to send now, signing in or refreshing first when needed (synchronous)."""
        if self.mode == AuthMode.BEARER_TOKEN:
            return self.token_value
        if self.mode != AuthMode.SESSION_TOKEN:
            return None
        if self._fresh_token() is not None:
            return self._token
        with self._thread_lock:
            owned = http is None
            client = http or httpx.Client(timeout=100.0)
            try:
                flow = self._session_flow()
                try:
                    request = next(flow)
                    while True:
                        response = client.send(request, auth=None)
                        response.read()
                        request = flow.send(response)
                except StopIteration:
                    pass
            finally:
                if owned:
                    client.close()
        return self._token

    async def ensure_token_async(self, http: httpx.AsyncClient | None = None) -> str | None:
        """The token to send now, signing in or refreshing first when needed (asynchronous)."""
        if self.mode == AuthMode.BEARER_TOKEN:
            return self.token_value
        if self.mode != AuthMode.SESSION_TOKEN:
            return None
        if self._fresh_token() is not None:
            return self._token
        async with self._async_lock():
            owned = http is None
            client = http or httpx.AsyncClient(timeout=100.0)
            try:
                flow = self._session_flow()
                try:
                    request = next(flow)
                    while True:
                        response = await client.send(request, auth=None)
                        await response.aread()
                        request = flow.send(response)
                except StopIteration:
                    pass
            finally:
                if owned:
                    await client.aclose()
        return self._token

    def sign_in(self, http: httpx.Client | None = None) -> TokenResult:
        """Sign in now with the configured credentials, replacing any current token."""
        with self._thread_lock:
            return self._send_sync(http, self._issue_request(), refreshed=False)

    async def sign_in_async(self, http: httpx.AsyncClient | None = None) -> TokenResult:
        """Sign in now with the configured credentials, replacing any current token."""
        async with self._async_lock():
            return await self._send_async(http, self._issue_request(), refreshed=False)

    def refresh(self, http: httpx.Client | None = None) -> TokenResult:
        """Refresh the current session token now."""
        with self._thread_lock:
            request = token_request(self._require_base(), "POST", REFRESH_PATH, self._require_token())
            return self._send_sync(http, request, refreshed=True)

    async def refresh_async(self, http: httpx.AsyncClient | None = None) -> TokenResult:
        """Refresh the current session token now."""
        async with self._async_lock():
            request = token_request(self._require_base(), "POST", REFRESH_PATH, self._require_token())
            return await self._send_async(http, request, refreshed=True)

    def sign_out(self, http: httpx.Client | None = None) -> None:
        """Revoke the current session (log out) and forget the token."""
        current = self._token
        if current is None:
            return
        request = token_request(self._require_base(), "DELETE", TOKEN_PATH, current)
        owned = http is None
        client = http or httpx.Client(timeout=100.0)
        try:
            raise_for_response(client.send(request, auth=None))
        finally:
            if owned:
                client.close()
        self._forget(current)

    async def sign_out_async(self, http: httpx.AsyncClient | None = None) -> None:
        """Revoke the current session (log out) and forget the token."""
        current = self._token
        if current is None:
            return
        request = token_request(self._require_base(), "DELETE", TOKEN_PATH, current)
        owned = http is None
        client = http or httpx.AsyncClient(timeout=100.0)
        try:
            response = await client.send(request, auth=None)
            await response.aread()
            raise_for_response(response)
        finally:
            if owned:
                await client.aclose()
        self._forget(current)

    def invalidate(self, rejected: str | None = None) -> None:
        """Forget a token the server rejected (a 401) so the next request signs in again."""
        if self.mode != AuthMode.SESSION_TOKEN or self._token is None:
            return
        if rejected is not None and rejected != self._token:
            return
        if not self._has_credentials():
            return
        self._token = None
        self._expires = None

    def headers_for(
        self,
        method: str,
        url: str,
        body: bytes | None = None,
        token: str | None = None,
        content_sha256: str | None = None,
    ) -> dict[str, str]:
        """The authentication headers for one request.

        Args:
            method: HTTP method.
            url: Absolute URL exactly as sent.
            body: The body to hash for a signed request; None for no body.
            token: The session token to send (from :meth:`ensure_token`); defaults to the current one.
            content_sha256: The ``x-content-sha256`` to sign, overriding the hash of ``body``.
        """
        headers: dict[str, str] = {}
        if self.mode in (AuthMode.BEARER_TOKEN, AuthMode.SESSION_TOKEN):
            value = token or self.token
            if value:
                if self.use_x_token_header:
                    headers["x-token"] = value
                else:
                    headers["Authorization"] = f"Bearer {value}"
        elif self.mode == AuthMode.ACCESS_KEY:
            headers["x-access-key"] = self.access_key or ""
            headers["x-secret-key"] = self.secret_key or ""
        elif self.mode == AuthMode.SIGNED_REQUEST:
            parsed = httpx.URL(url)
            path_and_query = parsed.raw_path.decode("ascii")
            host = self.signing_host or parsed.netloc.decode("ascii")
            if content_sha256 is not None:
                content = content_sha256
            elif body is None:
                content = EMPTY_SHA256
            elif not self.sign_payload:
                content = UNSIGNED_PAYLOAD
            else:
                content = sha256_hex(body)
            headers.update(
                signature_headers(
                    method,
                    path_and_query,
                    host,
                    self.access_key or "",
                    self.secret_key or "",
                    self.tenant_id or "",
                    content,
                )
            )
        else:
            return headers
        if self.tenant_id:
            headers["x-tenant-guid"] = self.tenant_id
        return headers

    # --------------------------------------------------------------------------------- httpx

    def sync_auth_flow(self, request: httpx.Request) -> Generator[httpx.Request, httpx.Response, None]:
        token: str | None = None
        if self.mode == AuthMode.SESSION_TOKEN and self._fresh_token() is None:
            with self._thread_lock:
                flow = self._session_flow()
                try:
                    token_req = next(flow)
                    while True:
                        token_resp = yield token_req
                        token_resp.read()
                        token_req = flow.send(token_resp)
                except StopIteration:
                    pass
        token = self.token
        self._apply(request, token)
        response = yield request
        if response.status_code == 401:
            self.invalidate(token)

    async def async_auth_flow(self, request: httpx.Request) -> AsyncGenerator[httpx.Request, httpx.Response]:
        if self.mode == AuthMode.SESSION_TOKEN and self._fresh_token() is None:
            async with self._async_lock():
                flow = self._session_flow()
                try:
                    token_req = next(flow)
                    while True:
                        token_resp = yield token_req
                        await token_resp.aread()
                        token_req = flow.send(token_resp)
                except StopIteration:
                    pass
        token = self.token
        self._apply(request, token)
        response = yield request
        if response.status_code == 401:
            self.invalidate(token)

    # --------------------------------------------------------------------------------- private

    def _infer(self, expires: datetime | None, sign: bool, exchange: bool) -> AuthMode:
        if self._has_login():
            return AuthMode.SESSION_TOKEN
        if self.access_key and self.secret_key:
            if sign:
                return AuthMode.SIGNED_REQUEST
            return AuthMode.SESSION_TOKEN if exchange else AuthMode.ACCESS_KEY
        if self.token_value:
            return AuthMode.SESSION_TOKEN if expires is not None else AuthMode.BEARER_TOKEN
        return AuthMode.NONE

    def _validate(self) -> None:
        keys = bool(self.access_key and self.secret_key)
        if self.mode == AuthMode.BEARER_TOKEN and not self.token_value:
            raise ValueError("A bearer token mode needs token.")
        if self.mode == AuthMode.SESSION_TOKEN and not (self.token_value or self._has_login() or keys):
            raise ValueError("A session needs email and password, access_key and secret_key, or a token to seed it.")
        if self.mode == AuthMode.ACCESS_KEY and not keys:
            raise ValueError("Access key mode needs access_key and secret_key.")
        if self.mode == AuthMode.SIGNED_REQUEST:
            if not keys:
                raise ValueError("Signed requests need access_key and secret_key.")
            if not self.tenant_id:
                raise ValueError("Signed requests need tenant_id.")

    def _has_login(self) -> bool:
        return bool(self.email and self.password)

    def _has_credentials(self) -> bool:
        return self._has_login() or bool(self.access_key and self.secret_key)

    def _async_lock(self) -> asyncio.Lock:
        loop_id = id(asyncio.get_running_loop())
        lock = self._async_locks.get(loop_id)
        if lock is None:
            lock = asyncio.Lock()
            self._async_locks[loop_id] = lock
        return lock

    def _margin(self) -> float:
        margin = self.refresh_before_expiry
        if self._lifetime is not None:
            margin = min(margin, self._lifetime / 2)
        return margin

    def _fresh_token(self) -> str | None:
        if self._token is None:
            return None
        if self._expires is None:
            return self._token
        remaining = self._expires - time.time()
        if remaining > self._margin():
            return self._token
        if self._exhausted and not self._has_credentials() and remaining > 0:
            return self._token
        return None

    def _session_flow(self) -> SessionFlow:
        if self._fresh_token() is not None:
            return
        current = self._token
        alive = current is not None and (self._expires is None or self._expires > time.time())
        if alive and not self._exhausted and current is not None:
            response = yield token_request(self._require_base(), "POST", REFRESH_PATH, current)
            if response.status_code == 401:
                alive = False
            else:
                self._store(parse_token_response(response), refreshed=True)
                if self._fresh_token() is not None:
                    return
        if self._has_credentials():
            response = yield self._issue_request()
            self._store(parse_token_response(response), refreshed=False)
            return
        if alive and self._token is not None:
            return
        raise RuntimeError("The session token expired and no credentials are configured to sign in again.")

    def _issue_request(self) -> httpx.Request:
        if self._has_login():
            return token_issue_request(
                self._require_base(), email=self.email, password=self.password, tenant_id=self.tenant_id
            )
        if self.access_key and self.secret_key:
            return token_issue_request(
                self._require_base(), access_key=self.access_key, secret_key=self.secret_key, tenant_id=self.tenant_id
            )
        raise RuntimeError("No email and password or access key and secret key are configured to sign in.")

    def _send_sync(self, http: httpx.Client | None, request: httpx.Request, *, refreshed: bool) -> TokenResult:
        owned = http is None
        client = http or httpx.Client(timeout=100.0)
        try:
            response = client.send(request, auth=None)
            response.read()
            result = parse_token_response(response)
        finally:
            if owned:
                client.close()
        self._store(result, refreshed=refreshed)
        return result

    async def _send_async(
        self, http: httpx.AsyncClient | None, request: httpx.Request, *, refreshed: bool
    ) -> TokenResult:
        owned = http is None
        client = http or httpx.AsyncClient(timeout=100.0)
        try:
            response = await client.send(request, auth=None)
            await response.aread()
            result = parse_token_response(response)
        finally:
            if owned:
                await client.aclose()
        self._store(result, refreshed=refreshed)
        return result

    def _store(self, result: TokenResult, *, refreshed: bool) -> None:
        now = time.time()
        expires = result.expires_utc.timestamp()
        if refreshed:
            # Refresh never passes the session's maximum lifetime; once it stops extending the expiry, signing in
            # again is the only way to keep going.
            self._exhausted = self._expires is not None and expires <= self._expires + 1.0
            if self._lifetime is None and not self._exhausted:
                self._lifetime = expires - now
        else:
            self._exhausted = False
            self._lifetime = expires - now
        self._token = result.token
        self._expires = expires

    def _forget(self, revoked: str) -> None:
        if self._token == revoked:
            self._token = None
            self._expires = None
            self._lifetime = None
            self._exhausted = False

    def _require_base(self) -> str:
        if not self.token_base_url:
            raise RuntimeError("Set token_base_url to Warden's REST data port to issue or refresh session tokens.")
        return self.token_base_url

    def _require_token(self) -> str:
        if self._token is None:
            raise RuntimeError("There is no session token to refresh.")
        return self._token

    def _apply(self, request: httpx.Request, token: str | None) -> None:
        if self.mode == AuthMode.NONE:
            return
        body: bytes | None = None
        content_sha256: str | None = None
        if self.mode == AuthMode.SIGNED_REQUEST:
            # Only bodies httpx already holds in memory are hashed; a streamed body is sent as UNSIGNED-PAYLOAD.
            try:
                body = request.content or None
            except httpx.RequestNotRead:
                content_sha256 = UNSIGNED_PAYLOAD
        for name, value in self.headers_for(request.method, str(request.url), body, token, content_sha256).items():
            request.headers[name] = value


def _timestamp(value: datetime) -> float:
    if value.tzinfo is None:
        value = value.replace(tzinfo=timezone.utc)
    return value.timestamp()


AuthLike = Union[PepperXAuth, Mapping[str, Any]]
"""What a client's ``auth`` argument accepts: a :class:`PepperXAuth`, or the keyword arguments to build one."""


def build_auth(auth: AuthLike | None, token_base_url: str | None = None) -> PepperXAuth | None:
    """Turn a client's ``auth`` argument into a :class:`PepperXAuth`, or None when it sends no credentials."""
    if auth is None:
        return None
    built = auth if isinstance(auth, PepperXAuth) else PepperXAuth(**dict(auth))
    if built.mode == AuthMode.NONE:
        return None
    if token_base_url:
        built.with_token_base_url(token_base_url)
    return built
