"""Clients for PepperX.Warden's management API.

Two clients are provided with the same surface: :class:`WardenManagementClient` (synchronous) and
:class:`AsyncWardenManagementClient`. Both build every request with the same code (a :class:`_Call` per operation) and
differ only in how they send it. Collections hang off the client (``accounts``, ``administrators``, ``tenants``,
``audit``, ``request_history``) and off a tenant scope (``client.tenant(tenant_id).users`` and so on).

Example:
    >>> from pepperx import WardenManagementClient, WardenTenantRequest
    >>> with WardenManagementClient("http://127.0.0.1:9000", api_key=admin_key) as warden:
    ...     tenant = warden.tenants.create(WardenTenantRequest(name="acme"))
    ...     for user in warden.tenant(tenant.id).users.all():
    ...         print(user.email)
"""

from __future__ import annotations

import base64
import dataclasses
import json
from collections.abc import AsyncIterator, Generator, Iterator, Mapping
from dataclasses import dataclass
from datetime import datetime
from typing import Any, Callable, Generic, TypeVar, cast
from urllib.parse import quote

import httpx

from .auth import (
    DETAILS_PATH,
    REFRESH_PATH,
    TOKEN_PATH,
    WHOAMI_PATH,
    AuthLike,
    PepperXAuth,
    TokenDetails,
    TokenResult,
    build_auth,
    token_issue_request,
    token_request,
)
from .errors import PepperXError, WardenError, error_type_for_status
from .models import ApiError
from .warden_models import (
    WardenAccount,
    WardenAccountRequest,
    WardenAdministrator,
    WardenAdministratorRequest,
    WardenAuditQuery,
    WardenAuditRecord,
    WardenClientCertificate,
    WardenClientCertificateRequest,
    WardenContainer,
    WardenCredential,
    WardenCredentialRequest,
    WardenCredentialScopeAssignment,
    WardenCredentialScopeAssignmentRequest,
    WardenCredentialSecret,
    WardenEffectivePermissions,
    WardenEnumerationQuery,
    WardenEnumerationResult,
    WardenFileHold,
    WardenFileHoldQuery,
    WardenFileHoldReleaseRequest,
    WardenFileHoldReleaseResult,
    WardenFileProtocolsConnect,
    WardenFilesSettings,
    WardenHealth,
    WardenKerberosPrincipalMap,
    WardenKerberosPrincipalMapRequest,
    WardenKerberosRealm,
    WardenKerberosRealmRequest,
    WardenNfsListenerSettings,
    WardenPermission,
    WardenPermissionRequest,
    WardenProtectionPolicyPublication,
    WardenProtectionPolicyPublicationRequest,
    WardenReadiness,
    WardenReconcileFinding,
    WardenRequestHistoryEntry,
    WardenRequestHistoryQuery,
    WardenRequestHistorySummary,
    WardenRole,
    WardenRolePermissionMap,
    WardenRolePermissionMapRequest,
    WardenRoleRequest,
    WardenS3ProtocolSettings,
    WardenSession,
    WardenSettingsUpdateResult,
    WardenSmbListenerSettings,
    WardenTenant,
    WardenTenantFileProtocols,
    WardenTenantFileProtocolsRequest,
    WardenTenantNukeResult,
    WardenTenantProtectionPolicy,
    WardenTenantRequest,
    WardenUser,
    WardenUserNukeResult,
    WardenUserRequest,
    WardenUserRoleAssignment,
    WardenUserRoleAssignmentRequest,
    WardenUserRoleMap,
    WardenUserRoleMapRequest,
    format_utc,
)

T = TypeVar("T")
R = TypeVar("R")
QT = TypeVar("QT", WardenEnumerationQuery, WardenAuditQuery, WardenRequestHistoryQuery, WardenFileHoldQuery)


_DEFAULT_TIMEOUT = 100.0
API_KEY_HEADER = "x-api-key"
"""The header that carries a Warden admin API key (management port only)."""


# ------------------------------------------------------------------------------------------- shared request building


@dataclass
class _Call(Generic[T]):
    """One management API operation: what to send and how to read the answer."""

    method: str
    path: str
    parse: Callable[[httpx.Response], T]
    params: dict[str, str] | None = None
    body: Any = None
    authenticated: bool = True
    none_on_404: bool = False
    accept: tuple[int, ...] = ()
    request: httpx.Request | None = None

    def finish(self, response: httpx.Response) -> T:
        """Turn the response into the result, raising :class:`~pepperx.WardenError` for an error."""
        if self.none_on_404 and response.status_code == 404:
            return cast(T, None)
        if not response.is_success and response.status_code not in self.accept:
            raise warden_error(response)
        return self.parse(response)


def warden_error(response: httpx.Response) -> WardenError:
    """Build a :class:`~pepperx.WardenError` from an error response (``{error, message, requestId, ...}``)."""
    body = response.text
    payload: Any = None
    if body:
        try:
            payload = json.loads(body)
        except ValueError:
            payload = None
    if not isinstance(payload, Mapping):
        payload = {}
    code = payload.get("error") or payload.get("Error") or error_type_for_status(response.status_code).value
    message = payload.get("message") or payload.get("Message") or f"Request failed with status {response.status_code}."
    return WardenError(
        response.status_code,
        str(code),
        str(message),
        request_id=payload.get("requestId") or response.headers.get("x-request-id"),
        trace_id=payload.get("traceId"),
        details=payload.get("details"),
        body=body or None,
    )


def _segment(value: str) -> str:
    if not value:
        raise ValueError("An ID is required.")
    return quote(value, safe="")


def _none(response: httpx.Response) -> None:
    return None


def _json(response: httpx.Response) -> Any:
    return response.json()


def _record(parse: Callable[[Mapping[str, Any]], T]) -> Callable[[httpx.Response], T]:
    return lambda response: parse(response.json())


def _page(parse: Callable[[Mapping[str, Any]], T]) -> Callable[[httpx.Response], WardenEnumerationResult[T]]:
    return lambda response: WardenEnumerationResult.parse(response.json(), parse)


def _deleted_count(response: httpx.Response) -> int:
    payload = response.json()
    return int(payload.get("deletedCount", payload.get("DeletedCount", 0)) or 0)


def _token_result(response: httpx.Response) -> TokenResult:
    result = TokenResult.from_wire(response.json())
    if not result.token:
        raise PepperXError(
            ApiError.INTERNAL_ERROR, response.status_code, "The token response carried no token.", response.text
        )
    return result


def _next_query(query: QT, page: WardenEnumerationResult[Any]) -> QT | None:
    """The query for the page after ``page``, or None when there is none (end, no token, empty, or a repeat)."""
    token = page.continuation_token
    if page.end_of_results or not token or not page.objects or token == query.continuation_token:
        return None
    return dataclasses.replace(query, continuation_token=token, skip=None)


class _Ops(Generic[T, QT]):
    """Request building for one collection at ``path`` whose records parse with ``parse``."""

    def __init__(self, path: str, parse: Callable[[Mapping[str, Any]], T], query_type: type[QT]) -> None:
        self.path = path
        self.parse = parse
        self.query_type: type[QT] = query_type

    def item(self, record_id: str, suffix: str = "") -> str:
        return f"{self.path}/{_segment(record_id)}{suffix}"

    def list(self, query: QT | None) -> _Call[WardenEnumerationResult[T]]:
        params = query.to_params() if query is not None else None
        return _Call("GET", self.path, _page(self.parse), params=params)

    def enumerate(self, query: QT | None) -> _Call[WardenEnumerationResult[T]]:
        body = query.to_wire() if query is not None else {}
        return _Call("POST", self.path + "/enumerate", _page(self.parse), body=body)

    def read(self, record_id: str) -> _Call[T | None]:
        return _Call("GET", self.item(record_id), _record(self.parse), none_on_404=True)

    def create(self, request: Any) -> _Call[T]:
        return _Call("PUT", self.path, _record(self.parse), body=request.to_wire())

    def update(self, record_id: str, request: Any) -> _Call[T]:
        return _Call("PUT", self.item(record_id), _record(self.parse), body=request.to_wire())

    def delete(self, record_id: str) -> _Call[None]:
        return _Call("DELETE", self.item(record_id), _none)

    def first_query(self, query: QT | None) -> QT:
        return dataclasses.replace(query) if query is not None else self.query_type()


def _tenant_path(tenant_id: str, collection: str) -> str:
    return f"/v1.0/tenants/{_segment(tenant_id)}/{collection}"


def _effective(path: str) -> _Call[WardenEffectivePermissions]:
    return _Call("GET", path, _record(WardenEffectivePermissions.from_wire))


def _nuke_tenant(tenant_id: str, confirm: str) -> _Call[WardenTenantNukeResult]:
    if not confirm:
        raise ValueError("confirm is required: pass the tenant ID again to confirm the nuke.")
    return _Call(
        "DELETE",
        f"/v1.0/tenants/{_segment(tenant_id)}/nuke",
        _record(WardenTenantNukeResult.from_wire),
        params={"confirm": confirm},
    )


def _summary_call(
    bucket_minutes: int, from_utc: datetime, to_utc: datetime, query: WardenRequestHistoryQuery | None
) -> _Call[WardenRequestHistorySummary]:
    params = query.filter_params() if query is not None else {}
    params.update(
        {"bucketMinutes": str(int(bucket_minutes)), "fromUtc": format_utc(from_utc), "toUtc": format_utc(to_utc)}
    )
    return _Call(
        "GET", REQUEST_HISTORY_PATH + "/summary", _record(WardenRequestHistorySummary.from_wire), params=params
    )


def _findings_call(
    query: WardenEnumerationQuery | None, refresh: bool | None
) -> _Call[WardenEnumerationResult[WardenReconcileFinding]]:
    params = query.to_params() if query is not None else {}
    if refresh is not None:
        params["refresh"] = "true" if refresh else "false"
    return _Call("GET", "/v1.0/containers/findings", _page(WardenReconcileFinding.from_wire), params=params)


def _publication_call(
    method: str, policy_id: str, request: WardenProtectionPolicyPublicationRequest | None = None
) -> _Call[WardenProtectionPolicyPublication]:
    if not policy_id:
        raise ValueError("policy_id is required.")
    path = f"/v1.0/protection-policies/{quote(policy_id, safe='')}/publication"
    body = request.to_wire() if request is not None else None
    return _Call(method, path, _record(WardenProtectionPolicyPublication.from_wire), body=body)


REQUEST_HISTORY_PATH = "/v1.0/api/request-history"

_ACCOUNTS = _Ops("/v1.0/accounts", WardenAccount.from_wire, WardenEnumerationQuery)
_ADMINS = _Ops("/v1.0/admins", WardenAdministrator.from_wire, WardenEnumerationQuery)
_TENANTS = _Ops("/v1.0/tenants", WardenTenant.from_wire, WardenEnumerationQuery)
_AUDIT = _Ops("/v1.0/audit", WardenAuditRecord.from_wire, WardenAuditQuery)
_HISTORY = _Ops(REQUEST_HISTORY_PATH, WardenRequestHistoryEntry.from_wire, WardenRequestHistoryQuery)


def _tenant_ops(
    tenant_id: str, collection: str, parse: Callable[[Mapping[str, Any]], T]
) -> _Ops[T, WardenEnumerationQuery]:
    return _Ops(_tenant_path(tenant_id, collection), parse, WardenEnumerationQuery)


def _audit_ops(tenant_id: str | None) -> _Ops[WardenAuditRecord, WardenAuditQuery]:
    if tenant_id is None:
        return _AUDIT
    return _Ops(_tenant_path(tenant_id, "audit"), WardenAuditRecord.from_wire, WardenAuditQuery)


def _certificate_ops(
    credentials: _Ops[Any, WardenEnumerationQuery], credential_id: str
) -> _Ops[WardenClientCertificate, WardenEnumerationQuery]:
    return _Ops(
        credentials.item(credential_id, "/certificates"), WardenClientCertificate.from_wire, WardenEnumerationQuery
    )


def _principal_ops(
    realms: _Ops[Any, WardenEnumerationQuery], realm_id: str
) -> _Ops[WardenKerberosPrincipalMap, WardenEnumerationQuery]:
    return _Ops(realms.item(realm_id, "/principals"), WardenKerberosPrincipalMap.from_wire, WardenEnumerationQuery)


def _keytab_call(realms: _Ops[Any, WardenEnumerationQuery], realm_id: str, keytab_base64: str) -> _Call[Any]:
    if not keytab_base64:
        raise ValueError("A keytab is required.")
    body = {"keytabBase64": keytab_base64}
    return _Call("PUT", realms.item(realm_id, "/keytab"), _record(WardenKerberosRealm.from_wire), body=body)


def _smb_password_call(path: str, password: str) -> _Call[WardenUser]:
    if not password:
        raise ValueError("A password is required.")
    return _Call("PUT", path, _record(WardenUser.from_wire), body={"password": password})


def _keytab_base64(keytab: bytes) -> str:
    if not keytab:
        raise ValueError("A keytab is required.")
    return base64.b64encode(bytes(keytab)).decode("ascii")


def _file_protocols_path(tenant_id: str) -> str:
    return _tenant_path(tenant_id, "file-protocols")


def _get_file_protocols(tenant_id: str) -> _Call[WardenTenantFileProtocols]:
    return _Call("GET", _file_protocols_path(tenant_id), _record(WardenTenantFileProtocols.from_wire))


def _get_file_protocols_connect(tenant_id: str) -> _Call[WardenFileProtocolsConnect]:
    path = _file_protocols_path(tenant_id) + "/connect"
    return _Call("GET", path, _record(WardenFileProtocolsConnect.from_wire))


def _set_file_access(path: str, nfs: bool | None, smb: bool | None, read_only: bool | None) -> _Call[WardenContainer]:
    fields = {"nfs": nfs, "smb": smb, "readOnly": read_only}
    body = {name: value for name, value in fields.items() if value is not None}
    return _Call("PUT", path, _record(WardenContainer.from_wire), body=body)


def _update_file_protocols(
    tenant_id: str, request: WardenTenantFileProtocolsRequest
) -> _Call[WardenTenantFileProtocols]:
    path = _file_protocols_path(tenant_id)
    return _Call("PUT", path, _record(WardenTenantFileProtocols.from_wire), body=request.to_wire())


def _file_hold_ops(tenant_id: str) -> _Ops[WardenFileHold, WardenFileHoldQuery]:
    return _Ops(_file_protocols_path(tenant_id) + "/holds", WardenFileHold.from_wire, WardenFileHoldQuery)


def _release_file_holds(
    holds: _Ops[WardenFileHold, WardenFileHoldQuery], request: WardenFileHoldReleaseRequest
) -> _Call[WardenFileHoldReleaseResult]:
    parse = _record(WardenFileHoldReleaseResult.from_wire)
    return _Call("POST", holds.path + "/release", parse, body=request.to_wire())


class _ApiKeyAuth(httpx.Auth):
    """Sends a Warden admin API key."""

    def __init__(self, api_key: str) -> None:
        self.api_key = api_key

    def auth_flow(self, request: httpx.Request) -> Generator[httpx.Request, httpx.Response, None]:
        request.headers[API_KEY_HEADER] = self.api_key
        yield request


def _client_auth(
    auth: AuthLike | None, api_key: str | None, base_url: str
) -> tuple[PepperXAuth | None, httpx.Auth | None]:
    if auth is not None and api_key:
        raise ValueError("Pass auth or api_key, not both.")
    if api_key:
        return None, _ApiKeyAuth(api_key)
    built = build_auth(auth, base_url)
    return built, built


# ------------------------------------------------------------------------------------------- synchronous


class WardenListCollection(Generic[T, QT]):
    """A collection that can be listed and enumerated, page by page or all at once."""

    def __init__(self, client: WardenManagementClient, ops: _Ops[T, QT]) -> None:
        self._client = client
        self._ops: _Ops[T, QT] = ops

    def list(self, query: QT | None = None) -> WardenEnumerationResult[T]:
        """One page through ``GET <collection>`` with the query as query parameters."""
        return self._client._run(self._ops.list(query))

    def enumerate(self, query: QT | None = None) -> WardenEnumerationResult[T]:
        """One page through ``POST <collection>/enumerate`` with the query as the body."""
        return self._client._run(self._ops.enumerate(query))

    def all(self, query: QT | None = None) -> Iterator[T]:
        """Every record, following continuation tokens through ``enumerate``; stops at the end, a missing token, or
        an empty page."""
        current: QT | None = self._ops.first_query(query)
        while current is not None:
            page = self.enumerate(current)
            yield from page.objects
            current = _next_query(current, page)


class WardenReadCollection(WardenListCollection[T, QT]):
    """A collection whose records can also be read by ID."""

    def read(self, record_id: str) -> T | None:
        """Read one record, or None when it does not exist (404)."""
        return self._client._run(self._ops.read(record_id))


class WardenCollection(WardenReadCollection[T, WardenEnumerationQuery], Generic[T, R]):
    """A collection with create (``PUT``), update (``PUT <id>``), and delete (``DELETE <id>``)."""

    def create(self, request: R) -> T:
        """Create a record."""
        return self._client._run(self._ops.create(request))

    def update(self, record_id: str, request: R) -> T:
        """Update a record; fields left as None keep their values."""
        return self._client._run(self._ops.update(record_id, request))

    def delete(self, record_id: str) -> None:
        """Delete a record. Raises :class:`~pepperx.WardenError` (``NotFound``) when it does not exist."""
        self._client._run(self._ops.delete(record_id))


class WardenTenantCollection(WardenCollection[WardenTenant, WardenTenantRequest]):
    """Tenants (system administrators)."""

    def nuke(self, tenant_id: str, confirm: str) -> WardenTenantNukeResult:
        """Delete a tenant and everything in it: containers, users, credentials, roles, history, and audit.

        ``confirm`` must repeat the tenant ID; it is sent as the ``confirm`` query parameter and never filled in for
        you. A partial nuke raises :class:`~pepperx.WardenError` with code ``TenantNukeIncomplete`` and the partial
        result in ``nuke_result``.
        """
        return self._client._run(_nuke_tenant(tenant_id, confirm))


class WardenUserCollection(WardenCollection[WardenUser, WardenUserRequest]):
    """A tenant's users."""

    def nuke(self, user_id: str) -> WardenUserNukeResult:
        """Delete a user with its credentials, sessions, assignments, and request history."""
        return self._client._run(
            _Call("DELETE", self._ops.item(user_id, "/nuke"), _record(WardenUserNukeResult.from_wire))
        )

    def set_smb_password(self, user_id: str, password: str) -> WardenUser:
        """Set or replace a user's SMB password (12 to 256 characters, not the login password). It is never returned;
        SMB sessions made with the password before it end."""
        return self._client._run(_smb_password_call(self._ops.item(user_id, "/smb-password"), password))

    def remove_smb_password(self, user_id: str) -> None:
        """Remove a user's SMB password. SMB sessions made with it end."""
        self._client._run(_Call("DELETE", self._ops.item(user_id, "/smb-password"), _none))

    def revoke_sessions(self, user_id: str) -> None:
        """Revoke every session of a user."""
        self._client._run(_Call("DELETE", self._ops.item(user_id, "/sessions"), _none))

    def permissions(self, user_id: str) -> WardenEffectivePermissions:
        """A user's effective permissions."""
        return self._client._run(_effective(self._ops.item(user_id, "/permissions")))


class WardenCredentialCollection(WardenReadCollection[WardenCredential, WardenEnumerationQuery]):
    """A tenant's credentials. The secret key is returned only by :meth:`create` and :meth:`rotate`."""

    def create(self, request: WardenCredentialRequest) -> WardenCredentialSecret:
        """Create a credential; the answer carries the secret key, which is never shown again."""
        call = self._ops.create(request)
        return self._client._run(
            _Call(call.method, call.path, _record(WardenCredentialSecret.from_wire), body=call.body)
        )

    def update(self, credential_id: str, request: WardenCredentialRequest) -> WardenCredential:
        """Update a credential; fields left as None keep their values."""
        return self._client._run(self._ops.update(credential_id, request))

    def delete(self, credential_id: str) -> None:
        """Delete a credential."""
        self._client._run(self._ops.delete(credential_id))

    def rotate(self, credential_id: str) -> WardenCredentialSecret:
        """Issue a new secret key; the old one stops working."""
        path = self._ops.item(credential_id, "/rotate")
        return self._client._run(_Call("POST", path, _record(WardenCredentialSecret.from_wire)))

    def permissions(self, credential_id: str) -> WardenEffectivePermissions:
        """A credential's effective permissions."""
        return self._client._run(_effective(self._ops.item(credential_id, "/permissions")))

    def certificates(
        self, credential_id: str
    ) -> WardenCollection[WardenClientCertificate, WardenClientCertificateRequest]:
        """The TLS client certificates registered on a credential, for NFS over mutual TLS
        (``.../credentials/{credential_id}/certificates``). ``create`` registers one (``certificate_pem`` required);
        ``update`` changes only ``name`` and ``active``. Sends no request by itself."""
        return WardenCollection(self._client, _certificate_ops(self._ops, credential_id))


class WardenSessionCollection(WardenListCollection[WardenSession, WardenEnumerationQuery]):
    """A tenant's sessions."""

    def revoke(self, session_id: str) -> None:
        """Revoke one session."""
        self._client._run(self._ops.delete(session_id))


class WardenRoleCollection(WardenCollection[WardenRole, WardenRoleRequest]):
    """A tenant's roles."""

    def built_in(self) -> list[WardenRole]:
        """The built-in roles (``TenantAdmin``, ``Editor``, ``Viewer``, and the rest)."""
        call = _Call("GET", self._ops.path + "/builtin", _role_list)
        return self._client._run(call)

    def clone(self, role_id: str, request: WardenRoleRequest) -> WardenRole:
        """Copy a role, with its permissions, into a new role."""
        path = self._ops.item(role_id, "/clone")
        return self._client._run(_Call("POST", path, _record(WardenRole.from_wire), body=request.to_wire()))


def _role_list(response: httpx.Response) -> list[WardenRole]:
    payload = response.json()
    items = payload if isinstance(payload, list) else [payload]
    return [WardenRole.from_wire(item) for item in items if isinstance(item, Mapping)]


class WardenContainerCollection(WardenReadCollection[WardenContainer, WardenEnumerationQuery]):
    """A tenant's containers in Warden's registry."""

    def adopt(self, backend_name: str, name: str) -> WardenContainer:
        """Register an existing backend container under ``name`` in this tenant."""
        body = {"backendName": backend_name, "name": name}
        return self._client._run(
            _Call("POST", self._ops.path + "/adopt", _record(WardenContainer.from_wire), body=body)
        )

    def release(self, container_id: str) -> None:
        """Remove a container from the registry without deleting its data."""
        self._client._run(_Call("POST", self._ops.item(container_id, "/release"), _none))

    def set_resp_index(self, container_id: str, index: int | None) -> WardenContainer:
        """Set (or clear, with None) the RESP database index of a container."""
        path = self._ops.item(container_id, "/resp-index")
        return self._client._run(_Call("PUT", path, _record(WardenContainer.from_wire), body={"index": index}))

    def set_file_access(
        self, container_id: str, *, nfs: bool | None = None, smb: bool | None = None, read_only: bool | None = None
    ) -> WardenContainer:
        """Offer a container to NFS and SMB clients, withdraw it, or let them only read. Fields left None keep their
        values; at least one is needed. Connected clients follow. Needs Update on the container."""
        path = self._ops.item(container_id, "/file-access")
        return self._client._run(_set_file_access(path, nfs, smb, read_only))


class WardenAuditCollection(WardenReadCollection[WardenAuditRecord, WardenAuditQuery]):
    """Audit records, system-wide (``client.audit``) or for one tenant (``client.tenant(t).audit``)."""

    def delete(self, audit_id: str) -> None:
        """Delete one audit record."""
        self._client._run(self._ops.delete(audit_id))

    def delete_matching(self, query: WardenAuditQuery) -> int:
        """Delete every record that matches ``query``; returns how many were deleted."""
        return self._client._run(_Call("POST", self._ops.path + "/delete", _deleted_count, body=query.to_wire()))

    def prune(self, older_than_utc: datetime) -> int:
        """Delete every record created before ``older_than_utc``; returns how many were deleted."""
        body = {"olderThanUtc": format_utc(older_than_utc)}
        return self._client._run(_Call("POST", self._ops.path + "/prune", _deleted_count, body=body))


class WardenRequestHistoryCollection(WardenReadCollection[WardenRequestHistoryEntry, WardenRequestHistoryQuery]):
    """Captured requests (``/v1.0/api/request-history``)."""

    def delete(self, entry_id: str) -> None:
        """Delete one entry."""
        self._client._run(self._ops.delete(entry_id))

    def delete_matching(self, query: WardenRequestHistoryQuery | None = None) -> int:
        """Delete every entry that matches the filters in ``query``; returns how many were deleted."""
        params = query.filter_params() if query is not None else {}
        return self._client._run(_Call("DELETE", self._ops.path, _deleted_count, params=params))

    def summary(
        self,
        bucket_minutes: int,
        from_utc: datetime,
        to_utc: datetime,
        query: WardenRequestHistoryQuery | None = None,
    ) -> WardenRequestHistorySummary:
        """Time-bucketed success and failure counts between ``from_utc`` and ``to_utc``, filtered by ``query``."""
        return self._client._run(_summary_call(bucket_minutes, from_utc, to_utc, query))


class WardenKerberosPrincipalCollection(WardenReadCollection[WardenKerberosPrincipalMap, WardenEnumerationQuery]):
    """The principals mapped to users in one Kerberos realm (``.../kerberos-realms/{realm_id}/principals``). A
    mapping cannot be updated: delete it and create another."""

    def create(self, request: WardenKerberosPrincipalMapRequest) -> WardenKerberosPrincipalMap:
        """Map a principal (without its realm) to a user."""
        return self._client._run(self._ops.create(request))

    def delete(self, map_id: str) -> None:
        """Remove a principal mapping."""
        self._client._run(self._ops.delete(map_id))


class WardenKerberosRealmCollection(WardenCollection[WardenKerberosRealm, WardenKerberosRealmRequest]):
    """A tenant's Kerberos realms for NFS (``/v1.0/tenants/{tenant_id}/kerberos-realms``), with their service keytab
    and principal mappings. The keytab is never returned."""

    def upload_keytab(self, realm_id: str, keytab: bytes) -> WardenKerberosRealm:
        """Upload the realm's service keytab (an MIT keytab of at most 1 MiB holding an AES key of an ``nfs/`` or ``cifs/``
        principal of the realm), replacing any earlier one. The bytes are sent base64 encoded."""
        return self.upload_keytab_base64(realm_id, _keytab_base64(keytab))

    def upload_keytab_base64(self, realm_id: str, keytab_base64: str) -> WardenKerberosRealm:
        """Upload the realm's service keytab, already base64 encoded."""
        return self._client._run(_keytab_call(self._ops, realm_id, keytab_base64))

    def remove_keytab(self, realm_id: str) -> None:
        """Remove the realm's service keytab."""
        self._client._run(_Call("DELETE", self._ops.item(realm_id, "/keytab"), _none))

    def principals(self, realm_id: str) -> WardenKerberosPrincipalCollection:
        """The principal mappings of a realm. Sends no request by itself."""
        return WardenKerberosPrincipalCollection(self._client, _principal_ops(self._ops, realm_id))


class WardenFileHoldCollection(WardenListCollection[WardenFileHold, WardenFileHoldQuery]):
    """The files that NFS and SMB clients have open in a tenant's containers and the byte ranges they have locked
    (``/v1.0/tenants/{tenant_id}/file-protocols/holds``), the oldest first, and their release. Container names are the
    tenant's; what a client holds elsewhere is neither listed nor released. Needs Admin on Tenant."""

    def release(self, request: WardenFileHoldReleaseRequest) -> WardenFileHoldReleaseResult:
        """Release one open file or lock (``id``), or everything a client holds in the tenant's containers
        (``client_id``).

        Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its
        lock or open file without being asked, and another client may change the file. An open takes its locks along.
        The call takes up to about 10 seconds; what the server that serves the client has not answered by then is
        ``PENDING``, and that server does it when it can. Audited as ``FILE_HOLDS_RELEASED``. Raises
        :class:`~pepperx.WardenError` when the request names neither or both of the two, or the client ID of 32 zeros
        (400), when nothing in the tenant's containers matches any more (404), and when no node answered (503): then the
        release may have been done."""
        return self._client._run(_release_file_holds(self._ops, request))


class WardenFileProtocols:
    """A tenant's file-protocol settings (``/v1.0/tenants/{tenant_id}/file-protocols``): whether it offers NFS and
    with which methods."""

    def __init__(self, client: WardenManagementClient, tenant_id: str) -> None:
        self._client = client
        self._tenant_id = tenant_id
        self.holds = WardenFileHoldCollection(client, _file_hold_ops(tenant_id))
        """Open files and locks of NFS and SMB clients in the tenant's containers."""

    def get(self) -> WardenTenantFileProtocols:
        """The tenant's settings and what the system allows."""
        return self._client._run(_get_file_protocols(self._tenant_id))

    def get_connect(self) -> WardenFileProtocolsConnect:
        """What connecting needs: the methods in force, host names, ports, and SMB encryption. Any principal of the
        tenant may read it, whatever its roles."""
        return self._client._run(_get_file_protocols_connect(self._tenant_id))

    def update(self, request: WardenTenantFileProtocolsRequest) -> WardenTenantFileProtocols:
        """Change the tenant's settings; fields left None keep their values. A refused combination (NFS on with
        neither method, or a method the system does not allow) raises :class:`~pepperx.WardenError` (400)."""
        return self._client._run(_update_file_protocols(self._tenant_id, request))


class WardenTenantScope:
    """The management collections of one tenant (``/v1.0/tenants/{tenant_id}/...``)."""

    def __init__(self, client: WardenManagementClient, tenant_id: str) -> None:
        if not tenant_id:
            raise ValueError("tenant_id is required.")
        self.tenant_id = tenant_id
        t = tenant_id
        self.users = WardenUserCollection(client, _tenant_ops(t, "users", WardenUser.from_wire))
        self.credentials = WardenCredentialCollection(client, _tenant_ops(t, "credentials", WardenCredential.from_wire))
        self.sessions = WardenSessionCollection(client, _tenant_ops(t, "sessions", WardenSession.from_wire))
        self.roles = WardenRoleCollection(client, _tenant_ops(t, "roles", WardenRole.from_wire))
        self.permissions: WardenCollection[WardenPermission, WardenPermissionRequest] = WardenCollection(
            client, _tenant_ops(t, "permissions", WardenPermission.from_wire)
        )
        self.role_permission_maps: WardenCollection[WardenRolePermissionMap, WardenRolePermissionMapRequest] = (
            WardenCollection(client, _tenant_ops(t, "rolepermissionmaps", WardenRolePermissionMap.from_wire))
        )
        self.user_role_assignments: WardenCollection[WardenUserRoleAssignment, WardenUserRoleAssignmentRequest] = (
            WardenCollection(client, _tenant_ops(t, "userroleassignments", WardenUserRoleAssignment.from_wire))
        )
        self.user_role_maps: WardenCollection[WardenUserRoleMap, WardenUserRoleMapRequest] = WardenCollection(
            client, _tenant_ops(t, "userrolemaps", WardenUserRoleMap.from_wire)
        )
        self.credential_scope_assignments: WardenCollection[
            WardenCredentialScopeAssignment, WardenCredentialScopeAssignmentRequest
        ] = WardenCollection(
            client, _tenant_ops(t, "credentialscopeassignments", WardenCredentialScopeAssignment.from_wire)
        )
        self.audit = WardenAuditCollection(client, _audit_ops(t))
        self.containers = WardenContainerCollection(client, _tenant_ops(t, "containers", WardenContainer.from_wire))
        self.protection_policies: WardenListCollection[WardenTenantProtectionPolicy, WardenEnumerationQuery] = (
            WardenListCollection(client, _tenant_ops(t, "protection-policies", WardenTenantProtectionPolicy.from_wire))
        )
        self.kerberos_realms = WardenKerberosRealmCollection(
            client, _tenant_ops(t, "kerberos-realms", WardenKerberosRealm.from_wire)
        )
        self.file_protocols = WardenFileProtocols(client, t)


class WardenManagementClient:
    """Synchronous client for PepperX.Warden's management API.

    Use as a context manager, or call :meth:`close` when finished.
    """

    def __init__(
        self,
        base_url: str,
        auth: AuthLike | None = None,
        *,
        api_key: str | None = None,
        timeout: float = _DEFAULT_TIMEOUT,
    ) -> None:
        """Create a client.

        Args:
            base_url: Base URL of Warden's management port, for example ``http://127.0.0.1:9000``.
            auth: A :class:`~pepperx.PepperXAuth` (which may be shared with other clients) or the keyword arguments to
                build one. Its token routes go to ``base_url`` unless it already names another URL. An
                administrator signs in with ``email`` and ``password`` and no ``tenant_id``.
            api_key: A Warden admin API key, sent as ``x-api-key`` (a system administrator). Not with ``auth``.
            timeout: Request timeout in seconds.
        """
        if not base_url:
            raise ValueError("base_url is required.")
        self.base_url = base_url.rstrip("/")
        self.auth, http_auth = _client_auth(auth, api_key, self.base_url)
        self._http = httpx.Client(base_url=self.base_url, timeout=timeout, auth=http_auth)
        self.accounts: WardenCollection[WardenAccount, WardenAccountRequest] = WardenCollection(self, _ACCOUNTS)
        self.administrators: WardenCollection[WardenAdministrator, WardenAdministratorRequest] = WardenCollection(
            self, _ADMINS
        )
        self.tenants = WardenTenantCollection(self, _TENANTS)
        self.audit = WardenAuditCollection(self, _audit_ops(None))
        self.request_history = WardenRequestHistoryCollection(self, _HISTORY)

    def __enter__(self) -> WardenManagementClient:
        return self

    def __exit__(self, *args: Any) -> None:
        self.close()

    def close(self) -> None:
        """Close the underlying HTTP connection pool."""
        self._http.close()

    def _run(self, call: _Call[T]) -> T:
        if call.request is not None:
            response = self._http.send(call.request, auth=None)
        elif call.authenticated:
            response = self._http.request(call.method, call.path, params=call.params, json=call.body)
        else:
            response = self._http.request(call.method, call.path, params=call.params, json=call.body, auth=None)
        return call.finish(response)

    def tenant(self, tenant_id: str) -> WardenTenantScope:
        """The collections of one tenant."""
        return WardenTenantScope(self, tenant_id)

    # ------------------------------------------------------------------ health

    def health(self) -> WardenHealth:
        """``GET /v1.0/api/health`` (no authentication)."""
        return self._run(_HEALTH)

    def ready(self) -> WardenReadiness:
        """``GET /v1.0/api/ready`` (no authentication); returns the body on 503 too, with ``ready`` False."""
        return self._run(_READY)

    def open_api(self) -> dict[str, Any]:
        """The OpenAPI document as raw JSON."""
        return cast(dict[str, Any], self._run(_OPENAPI))

    # ------------------------------------------------------------------ tokens

    def issue_token(self, email: str, password: str, tenant_id: str | None = None) -> TokenResult:
        """Issue a session token with an email and password; omit ``tenant_id`` for an administrator."""
        return self._run(_issue(self.base_url, email=email, password=password, tenant_id=tenant_id))

    def issue_credential_token(self, access_key: str, secret_key: str, tenant_id: str | None = None) -> TokenResult:
        """Exchange a ``sessionExchange`` or ``hybrid`` credential's keys for a session token."""
        return self._run(_issue(self.base_url, access_key=access_key, secret_key=secret_key, tenant_id=tenant_id))

    def refresh_token(self, token: str) -> TokenResult:
        """Refresh a session token; the old token stops working."""
        return self._run(_token_call(self.base_url, "POST", REFRESH_PATH, token, _token_result))

    def revoke_token(self, token: str) -> None:
        """Revoke a session token's session."""
        self._run(_token_call(self.base_url, "DELETE", TOKEN_PATH, token, _none))

    def validate_token(self, token: str) -> bool:
        """True when the token is valid, False on 401."""
        return self._run(_validate(self.base_url, token))

    def token_details(self, token: str) -> TokenDetails:
        """Describe a session token's principal, tenant, and expiry."""
        return self._run(_token_call(self.base_url, "GET", DETAILS_PATH, token, _record(TokenDetails.from_wire)))

    def who_am_i(self) -> TokenDetails:
        """Describe the caller as this client authenticates (``GET /v1.0/whoami``)."""
        return self._run(_WHOAMI)

    def logout(self) -> None:
        """Revoke this client's managed session, if any, and forget its token."""
        if self.auth is not None:
            self.auth.sign_out(self._http)

    # ------------------------------------------------------------------ system

    def policy_publication(self, policy_id: str) -> WardenProtectionPolicyPublication:
        """Which tenants may choose a protection policy (system administrators)."""
        return self._run(_publication_call("GET", policy_id))

    def publish_policy(
        self, policy_id: str, request: WardenProtectionPolicyPublicationRequest
    ) -> WardenProtectionPolicyPublication:
        """Replace which tenants may choose a policy (system administrators); containers that follow it keep it."""
        return self._run(_publication_call("PUT", policy_id, request))

    def container_findings(
        self, query: WardenEnumerationQuery | None = None, refresh: bool | None = None
    ) -> WardenEnumerationResult[WardenReconcileFinding]:
        """One page of container reconciler findings; ``refresh=True`` runs a reconcile pass first."""
        return self._run(_findings_call(query, refresh))

    def all_container_findings(
        self, query: WardenEnumerationQuery | None = None, refresh: bool | None = None
    ) -> Iterator[WardenReconcileFinding]:
        """Every container reconciler finding, following continuation tokens."""
        current: WardenEnumerationQuery | None = dataclasses.replace(query) if query else WardenEnumerationQuery()
        while current is not None:
            page = self.container_findings(current, refresh)
            yield from page.objects
            current = _next_query(current, page)
            refresh = None

    def get_settings(self) -> dict[str, Any]:
        """Warden's settings as a raw JSON object (secrets masked)."""
        return cast(dict[str, Any], self._run(_GET_SETTINGS))

    def update_settings(self, settings: Mapping[str, Any]) -> WardenSettingsUpdateResult:
        """Change some settings; send only the fields to change, in Warden's camelCase JSON shape."""
        return self._run(_update_settings(settings))

    def get_overridden_fields(self) -> list[str]:
        """The settings an environment variable overrides (``overriddenFields`` of ``GET /v1.0/settings``), for
        example ``DataPlane.S3Protocol.BaseDomains``; saving a new value for one of them has no effect until the
        variable is removed."""
        return _overridden_fields(self.get_settings())

    def get_s3_settings(self) -> WardenS3ProtocolSettings:
        """The S3 data plane's settings (``dataPlane.s3Protocol`` of ``GET /v1.0/settings``)."""
        return _s3_settings(self.get_settings())

    def update_s3_settings(self, settings: WardenS3ProtocolSettings) -> WardenSettingsUpdateResult:
        """Change S3 data plane settings: sends ``{"dataPlane": {"s3Protocol": {...}}}`` with only the fields set.
        The section applies live (``applied_live``). A refused value raises :class:`~pepperx.WardenError`
        ``InvalidSettings`` (400); its ``field_errors`` name the field, for example
        ``DataPlane.S3Protocol.BaseDomains``."""
        return self._run(_update_s3_settings(settings))

    def get_files_settings(self) -> WardenFilesSettings:
        """File-protocol settings (``files`` of ``GET /v1.0/settings``)."""
        return _files_settings(self.get_settings())

    def update_files_settings(self, settings: WardenFilesSettings) -> WardenSettingsUpdateResult:
        """Change file-protocol settings: sends ``{"files": {...}}`` with only the fields set. Applies live."""
        return self._run(_update_files_settings(settings))

    def get_nfs_settings(self) -> WardenNfsListenerSettings:
        """The NFS data plane's settings (``dataPlane.nfs`` of ``GET /v1.0/settings``)."""
        return _nfs_settings(self.get_settings())

    def update_nfs_settings(self, settings: WardenNfsListenerSettings) -> WardenSettingsUpdateResult:
        """Change NFS data plane settings: sends ``{"dataPlane": {"nfs": {...}}}`` with only the fields set. Every
        field but ``server_hostnames`` needs a restart (``restart_required``)."""
        return self._run(_update_nfs_settings(settings))

    def get_smb_settings(self) -> WardenSmbListenerSettings:
        """The SMB data plane's settings (``dataPlane.smb`` of ``GET /v1.0/settings``)."""
        return _smb_settings(self.get_settings())

    def update_smb_settings(self, settings: WardenSmbListenerSettings) -> WardenSettingsUpdateResult:
        """Change SMB data plane settings: sends ``{"dataPlane": {"smb": {...}}}`` with only the fields set. Every
        field but ``server_hostnames`` needs a restart (``restart_required``)."""
        return self._run(_update_smb_settings(settings))

    def restart(self) -> None:
        """Ask Warden to drain and exit (202); a supervisor is expected to start it again."""
        self._run(_RESTART)


# ------------------------------------------------------------------------------------------- shared calls

_HEALTH = _Call("GET", "/v1.0/api/health", _record(WardenHealth.from_wire), authenticated=False)
_READY = _Call("GET", "/v1.0/api/ready", _record(WardenReadiness.from_wire), authenticated=False, accept=(503,))
_OPENAPI: _Call[Any] = _Call("GET", "/openapi.json", _json, authenticated=False)
_WHOAMI = _Call("GET", WHOAMI_PATH, _record(TokenDetails.from_wire))
_GET_SETTINGS: _Call[Any] = _Call("GET", "/v1.0/settings", _json)
_RESTART = _Call("POST", "/v1.0/restart", _none)


def _update_settings(settings: Mapping[str, Any]) -> _Call[WardenSettingsUpdateResult]:
    return _Call("PUT", "/v1.0/settings", _record(WardenSettingsUpdateResult.from_wire), body=dict(settings))


def _update_s3_settings(settings: WardenS3ProtocolSettings) -> _Call[WardenSettingsUpdateResult]:
    return _update_settings({"dataPlane": {"s3Protocol": settings.to_wire()}})


def _s3_settings(settings: Mapping[str, Any]) -> WardenS3ProtocolSettings:
    data_plane = settings.get("dataPlane")
    section = data_plane.get("s3Protocol") if isinstance(data_plane, Mapping) else None
    return WardenS3ProtocolSettings.from_wire(section if isinstance(section, Mapping) else {})


def _update_files_settings(settings: WardenFilesSettings) -> _Call[WardenSettingsUpdateResult]:
    return _update_settings({"files": settings.to_wire()})


def _update_nfs_settings(settings: WardenNfsListenerSettings) -> _Call[WardenSettingsUpdateResult]:
    return _update_settings({"dataPlane": {"nfs": settings.to_wire()}})


def _update_smb_settings(settings: WardenSmbListenerSettings) -> _Call[WardenSettingsUpdateResult]:
    return _update_settings({"dataPlane": {"smb": settings.to_wire()}})


def _files_settings(settings: Mapping[str, Any]) -> WardenFilesSettings:
    section = settings.get("files")
    return WardenFilesSettings.from_wire(section if isinstance(section, Mapping) else {})


def _nfs_settings(settings: Mapping[str, Any]) -> WardenNfsListenerSettings:
    data_plane = settings.get("dataPlane")
    section = data_plane.get("nfs") if isinstance(data_plane, Mapping) else None
    return WardenNfsListenerSettings.from_wire(section if isinstance(section, Mapping) else {})


def _smb_settings(settings: Mapping[str, Any]) -> WardenSmbListenerSettings:
    data_plane = settings.get("dataPlane")
    section = data_plane.get("smb") if isinstance(data_plane, Mapping) else None
    return WardenSmbListenerSettings.from_wire(section if isinstance(section, Mapping) else {})


def _overridden_fields(settings: Mapping[str, Any]) -> list[str]:
    fields = settings.get("overriddenFields")
    return [str(f) for f in fields] if isinstance(fields, list) else []


def _issue(base_url: str, **kwargs: Any) -> _Call[TokenResult]:
    request = token_issue_request(base_url, **kwargs)
    return _Call(request.method, TOKEN_PATH, _token_result, request=request)


def _token_call(base_url: str, method: str, path: str, token: str, parse: Callable[[httpx.Response], T]) -> _Call[T]:
    return _Call(method, path, parse, request=token_request(base_url, method, path, token))


def _validate(base_url: str, token: str) -> _Call[bool]:
    call = _token_call(base_url, "GET", TOKEN_PATH, token, lambda response: response.status_code != 401)
    call.accept = (401,)
    return call


# ------------------------------------------------------------------------------------------- asynchronous


class AsyncWardenListCollection(Generic[T, QT]):
    """A collection that can be listed and enumerated, page by page or all at once (asynchronous)."""

    def __init__(self, client: AsyncWardenManagementClient, ops: _Ops[T, QT]) -> None:
        self._client = client
        self._ops: _Ops[T, QT] = ops

    async def list(self, query: QT | None = None) -> WardenEnumerationResult[T]:
        """One page through ``GET <collection>`` with the query as query parameters."""
        return await self._client._run(self._ops.list(query))

    async def enumerate(self, query: QT | None = None) -> WardenEnumerationResult[T]:
        """One page through ``POST <collection>/enumerate`` with the query as the body."""
        return await self._client._run(self._ops.enumerate(query))

    async def all(self, query: QT | None = None) -> AsyncIterator[T]:
        """Every record, following continuation tokens through ``enumerate``; stops at the end, a missing token, or
        an empty page."""
        current: QT | None = self._ops.first_query(query)
        while current is not None:
            page = await self.enumerate(current)
            for record in page.objects:
                yield record
            current = _next_query(current, page)


class AsyncWardenReadCollection(AsyncWardenListCollection[T, QT]):
    """A collection whose records can also be read by ID (asynchronous)."""

    async def read(self, record_id: str) -> T | None:
        """Read one record, or None when it does not exist (404)."""
        return await self._client._run(self._ops.read(record_id))


class AsyncWardenCollection(AsyncWardenReadCollection[T, WardenEnumerationQuery], Generic[T, R]):
    """A collection with create, update, and delete (asynchronous)."""

    async def create(self, request: R) -> T:
        """Create a record."""
        return await self._client._run(self._ops.create(request))

    async def update(self, record_id: str, request: R) -> T:
        """Update a record; fields left as None keep their values."""
        return await self._client._run(self._ops.update(record_id, request))

    async def delete(self, record_id: str) -> None:
        """Delete a record. Raises :class:`~pepperx.WardenError` (``NotFound``) when it does not exist."""
        await self._client._run(self._ops.delete(record_id))


class AsyncWardenTenantCollection(AsyncWardenCollection[WardenTenant, WardenTenantRequest]):
    """Tenants (system administrators, asynchronous)."""

    async def nuke(self, tenant_id: str, confirm: str) -> WardenTenantNukeResult:
        """Delete a tenant and everything in it; ``confirm`` must repeat the tenant ID (see the sync client)."""
        return await self._client._run(_nuke_tenant(tenant_id, confirm))


class AsyncWardenUserCollection(AsyncWardenCollection[WardenUser, WardenUserRequest]):
    """A tenant's users (asynchronous)."""

    async def nuke(self, user_id: str) -> WardenUserNukeResult:
        """Delete a user with its credentials, sessions, assignments, and request history."""
        path = self._ops.item(user_id, "/nuke")
        return await self._client._run(_Call("DELETE", path, _record(WardenUserNukeResult.from_wire)))

    async def set_smb_password(self, user_id: str, password: str) -> WardenUser:
        """Set or replace a user's SMB password (12 to 256 characters, not the login password). It is never returned;
        SMB sessions made with the password before it end."""
        return await self._client._run(_smb_password_call(self._ops.item(user_id, "/smb-password"), password))

    async def remove_smb_password(self, user_id: str) -> None:
        """Remove a user's SMB password. SMB sessions made with it end."""
        await self._client._run(_Call("DELETE", self._ops.item(user_id, "/smb-password"), _none))

    async def revoke_sessions(self, user_id: str) -> None:
        """Revoke every session of a user."""
        await self._client._run(_Call("DELETE", self._ops.item(user_id, "/sessions"), _none))

    async def permissions(self, user_id: str) -> WardenEffectivePermissions:
        """A user's effective permissions."""
        return await self._client._run(_effective(self._ops.item(user_id, "/permissions")))


class AsyncWardenCredentialCollection(AsyncWardenReadCollection[WardenCredential, WardenEnumerationQuery]):
    """A tenant's credentials (asynchronous). The secret key is returned only by create and rotate."""

    async def create(self, request: WardenCredentialRequest) -> WardenCredentialSecret:
        """Create a credential; the answer carries the secret key, which is never shown again."""
        call = self._ops.create(request)
        return await self._client._run(
            _Call(call.method, call.path, _record(WardenCredentialSecret.from_wire), body=call.body)
        )

    async def update(self, credential_id: str, request: WardenCredentialRequest) -> WardenCredential:
        """Update a credential; fields left as None keep their values."""
        return await self._client._run(self._ops.update(credential_id, request))

    async def delete(self, credential_id: str) -> None:
        """Delete a credential."""
        await self._client._run(self._ops.delete(credential_id))

    async def rotate(self, credential_id: str) -> WardenCredentialSecret:
        """Issue a new secret key; the old one stops working."""
        path = self._ops.item(credential_id, "/rotate")
        return await self._client._run(_Call("POST", path, _record(WardenCredentialSecret.from_wire)))

    async def permissions(self, credential_id: str) -> WardenEffectivePermissions:
        """A credential's effective permissions."""
        return await self._client._run(_effective(self._ops.item(credential_id, "/permissions")))

    def certificates(
        self, credential_id: str
    ) -> AsyncWardenCollection[WardenClientCertificate, WardenClientCertificateRequest]:
        """The TLS client certificates registered on a credential, for NFS over mutual TLS. Sends no request by
        itself."""
        return AsyncWardenCollection(self._client, _certificate_ops(self._ops, credential_id))


class AsyncWardenSessionCollection(AsyncWardenListCollection[WardenSession, WardenEnumerationQuery]):
    """A tenant's sessions (asynchronous)."""

    async def revoke(self, session_id: str) -> None:
        """Revoke one session."""
        await self._client._run(self._ops.delete(session_id))


class AsyncWardenRoleCollection(AsyncWardenCollection[WardenRole, WardenRoleRequest]):
    """A tenant's roles (asynchronous)."""

    async def built_in(self) -> list[WardenRole]:
        """The built-in roles."""
        return await self._client._run(_Call("GET", self._ops.path + "/builtin", _role_list))

    async def clone(self, role_id: str, request: WardenRoleRequest) -> WardenRole:
        """Copy a role, with its permissions, into a new role."""
        path = self._ops.item(role_id, "/clone")
        return await self._client._run(_Call("POST", path, _record(WardenRole.from_wire), body=request.to_wire()))


class AsyncWardenContainerCollection(AsyncWardenReadCollection[WardenContainer, WardenEnumerationQuery]):
    """A tenant's containers in Warden's registry (asynchronous)."""

    async def adopt(self, backend_name: str, name: str) -> WardenContainer:
        """Register an existing backend container under ``name`` in this tenant."""
        body = {"backendName": backend_name, "name": name}
        path = self._ops.path + "/adopt"
        return await self._client._run(_Call("POST", path, _record(WardenContainer.from_wire), body=body))

    async def release(self, container_id: str) -> None:
        """Remove a container from the registry without deleting its data."""
        await self._client._run(_Call("POST", self._ops.item(container_id, "/release"), _none))

    async def set_resp_index(self, container_id: str, index: int | None) -> WardenContainer:
        """Set (or clear, with None) the RESP database index of a container."""
        path = self._ops.item(container_id, "/resp-index")
        return await self._client._run(_Call("PUT", path, _record(WardenContainer.from_wire), body={"index": index}))

    async def set_file_access(
        self, container_id: str, *, nfs: bool | None = None, smb: bool | None = None, read_only: bool | None = None
    ) -> WardenContainer:
        """Offer a container to NFS and SMB clients, withdraw it, or let them only read."""
        path = self._ops.item(container_id, "/file-access")
        return await self._client._run(_set_file_access(path, nfs, smb, read_only))


class AsyncWardenAuditCollection(AsyncWardenReadCollection[WardenAuditRecord, WardenAuditQuery]):
    """Audit records, system-wide or for one tenant (asynchronous)."""

    async def delete(self, audit_id: str) -> None:
        """Delete one audit record."""
        await self._client._run(self._ops.delete(audit_id))

    async def delete_matching(self, query: WardenAuditQuery) -> int:
        """Delete every record that matches ``query``; returns how many were deleted."""
        return await self._client._run(_Call("POST", self._ops.path + "/delete", _deleted_count, body=query.to_wire()))

    async def prune(self, older_than_utc: datetime) -> int:
        """Delete every record created before ``older_than_utc``; returns how many were deleted."""
        body = {"olderThanUtc": format_utc(older_than_utc)}
        return await self._client._run(_Call("POST", self._ops.path + "/prune", _deleted_count, body=body))


class AsyncWardenRequestHistoryCollection(
    AsyncWardenReadCollection[WardenRequestHistoryEntry, WardenRequestHistoryQuery]
):
    """Captured requests (asynchronous)."""

    async def delete(self, entry_id: str) -> None:
        """Delete one entry."""
        await self._client._run(self._ops.delete(entry_id))

    async def delete_matching(self, query: WardenRequestHistoryQuery | None = None) -> int:
        """Delete every entry that matches the filters in ``query``; returns how many were deleted."""
        params = query.filter_params() if query is not None else {}
        return await self._client._run(_Call("DELETE", self._ops.path, _deleted_count, params=params))

    async def summary(
        self,
        bucket_minutes: int,
        from_utc: datetime,
        to_utc: datetime,
        query: WardenRequestHistoryQuery | None = None,
    ) -> WardenRequestHistorySummary:
        """Time-bucketed success and failure counts between ``from_utc`` and ``to_utc``, filtered by ``query``."""
        return await self._client._run(_summary_call(bucket_minutes, from_utc, to_utc, query))


class AsyncWardenKerberosPrincipalCollection(
    AsyncWardenReadCollection[WardenKerberosPrincipalMap, WardenEnumerationQuery]
):
    """The principals mapped to users in one Kerberos realm (asynchronous). A mapping cannot be updated."""

    async def create(self, request: WardenKerberosPrincipalMapRequest) -> WardenKerberosPrincipalMap:
        """Map a principal (without its realm) to a user."""
        return await self._client._run(self._ops.create(request))

    async def delete(self, map_id: str) -> None:
        """Remove a principal mapping."""
        await self._client._run(self._ops.delete(map_id))


class AsyncWardenKerberosRealmCollection(AsyncWardenCollection[WardenKerberosRealm, WardenKerberosRealmRequest]):
    """A tenant's Kerberos realms for NFS, with their service keytab and principal mappings (asynchronous)."""

    async def upload_keytab(self, realm_id: str, keytab: bytes) -> WardenKerberosRealm:
        """Upload the realm's service keytab; the bytes are sent base64 encoded."""
        return await self.upload_keytab_base64(realm_id, _keytab_base64(keytab))

    async def upload_keytab_base64(self, realm_id: str, keytab_base64: str) -> WardenKerberosRealm:
        """Upload the realm's service keytab, already base64 encoded."""
        return await self._client._run(_keytab_call(self._ops, realm_id, keytab_base64))

    async def remove_keytab(self, realm_id: str) -> None:
        """Remove the realm's service keytab."""
        await self._client._run(_Call("DELETE", self._ops.item(realm_id, "/keytab"), _none))

    def principals(self, realm_id: str) -> AsyncWardenKerberosPrincipalCollection:
        """The principal mappings of a realm. Sends no request by itself."""
        return AsyncWardenKerberosPrincipalCollection(self._client, _principal_ops(self._ops, realm_id))


class AsyncWardenFileHoldCollection(AsyncWardenListCollection[WardenFileHold, WardenFileHoldQuery]):
    """The open files and locks of NFS and SMB clients in a tenant's containers (asynchronous)."""

    async def release(self, request: WardenFileHoldReleaseRequest) -> WardenFileHoldReleaseResult:
        """Release one open file or lock, or everything a client holds in the tenant's containers. Meant for a client
        that is known to be gone: nothing checks that it is, and a client that is still there loses its lock or open
        file without being asked. As :meth:`WardenFileHoldCollection.release`."""
        return await self._client._run(_release_file_holds(self._ops, request))


class AsyncWardenFileProtocols:
    """A tenant's file-protocol settings (asynchronous)."""

    def __init__(self, client: AsyncWardenManagementClient, tenant_id: str) -> None:
        self._client = client
        self._tenant_id = tenant_id
        self.holds = AsyncWardenFileHoldCollection(client, _file_hold_ops(tenant_id))
        """Open files and locks of NFS and SMB clients in the tenant's containers."""

    async def get(self) -> WardenTenantFileProtocols:
        """The tenant's settings and what the system allows."""
        return await self._client._run(_get_file_protocols(self._tenant_id))

    async def get_connect(self) -> WardenFileProtocolsConnect:
        """What connecting needs. Any principal of the tenant may read it."""
        return await self._client._run(_get_file_protocols_connect(self._tenant_id))

    async def update(self, request: WardenTenantFileProtocolsRequest) -> WardenTenantFileProtocols:
        """Change the tenant's settings; fields left None keep their values."""
        return await self._client._run(_update_file_protocols(self._tenant_id, request))


class AsyncWardenTenantScope:
    """The management collections of one tenant (asynchronous)."""

    def __init__(self, client: AsyncWardenManagementClient, tenant_id: str) -> None:
        if not tenant_id:
            raise ValueError("tenant_id is required.")
        self.tenant_id = tenant_id
        t = tenant_id
        self.users = AsyncWardenUserCollection(client, _tenant_ops(t, "users", WardenUser.from_wire))
        self.credentials = AsyncWardenCredentialCollection(
            client, _tenant_ops(t, "credentials", WardenCredential.from_wire)
        )
        self.sessions = AsyncWardenSessionCollection(client, _tenant_ops(t, "sessions", WardenSession.from_wire))
        self.roles = AsyncWardenRoleCollection(client, _tenant_ops(t, "roles", WardenRole.from_wire))
        self.permissions: AsyncWardenCollection[WardenPermission, WardenPermissionRequest] = AsyncWardenCollection(
            client, _tenant_ops(t, "permissions", WardenPermission.from_wire)
        )
        self.role_permission_maps: AsyncWardenCollection[WardenRolePermissionMap, WardenRolePermissionMapRequest] = (
            AsyncWardenCollection(client, _tenant_ops(t, "rolepermissionmaps", WardenRolePermissionMap.from_wire))
        )
        self.user_role_assignments: AsyncWardenCollection[WardenUserRoleAssignment, WardenUserRoleAssignmentRequest] = (
            AsyncWardenCollection(client, _tenant_ops(t, "userroleassignments", WardenUserRoleAssignment.from_wire))
        )
        self.user_role_maps: AsyncWardenCollection[WardenUserRoleMap, WardenUserRoleMapRequest] = AsyncWardenCollection(
            client, _tenant_ops(t, "userrolemaps", WardenUserRoleMap.from_wire)
        )
        self.credential_scope_assignments: AsyncWardenCollection[
            WardenCredentialScopeAssignment, WardenCredentialScopeAssignmentRequest
        ] = AsyncWardenCollection(
            client, _tenant_ops(t, "credentialscopeassignments", WardenCredentialScopeAssignment.from_wire)
        )
        self.audit = AsyncWardenAuditCollection(client, _audit_ops(t))
        self.containers = AsyncWardenContainerCollection(
            client, _tenant_ops(t, "containers", WardenContainer.from_wire)
        )
        self.protection_policies: AsyncWardenListCollection[WardenTenantProtectionPolicy, WardenEnumerationQuery] = (
            AsyncWardenListCollection(
                client, _tenant_ops(t, "protection-policies", WardenTenantProtectionPolicy.from_wire)
            )
        )
        self.kerberos_realms = AsyncWardenKerberosRealmCollection(
            client, _tenant_ops(t, "kerberos-realms", WardenKerberosRealm.from_wire)
        )
        self.file_protocols = AsyncWardenFileProtocols(client, t)


class AsyncWardenManagementClient:
    """Asynchronous client for PepperX.Warden's management API; the same surface as
    :class:`WardenManagementClient`, with ``await`` and ``async for``.

    Use as an async context manager, or await :meth:`close` when finished.
    """

    def __init__(
        self,
        base_url: str,
        auth: AuthLike | None = None,
        *,
        api_key: str | None = None,
        timeout: float = _DEFAULT_TIMEOUT,
    ) -> None:
        """Create a client; the arguments are as for :class:`WardenManagementClient`."""
        if not base_url:
            raise ValueError("base_url is required.")
        self.base_url = base_url.rstrip("/")
        self.auth, http_auth = _client_auth(auth, api_key, self.base_url)
        self._http = httpx.AsyncClient(base_url=self.base_url, timeout=timeout, auth=http_auth)
        self.accounts: AsyncWardenCollection[WardenAccount, WardenAccountRequest] = AsyncWardenCollection(
            self, _ACCOUNTS
        )
        self.administrators: AsyncWardenCollection[WardenAdministrator, WardenAdministratorRequest] = (
            AsyncWardenCollection(self, _ADMINS)
        )
        self.tenants = AsyncWardenTenantCollection(self, _TENANTS)
        self.audit = AsyncWardenAuditCollection(self, _audit_ops(None))
        self.request_history = AsyncWardenRequestHistoryCollection(self, _HISTORY)

    async def __aenter__(self) -> AsyncWardenManagementClient:
        return self

    async def __aexit__(self, *args: Any) -> None:
        await self.close()

    async def close(self) -> None:
        """Close the underlying HTTP connection pool."""
        await self._http.aclose()

    async def _run(self, call: _Call[T]) -> T:
        if call.request is not None:
            response = await self._http.send(call.request, auth=None)
        elif call.authenticated:
            response = await self._http.request(call.method, call.path, params=call.params, json=call.body)
        else:
            response = await self._http.request(call.method, call.path, params=call.params, json=call.body, auth=None)
        return call.finish(response)

    def tenant(self, tenant_id: str) -> AsyncWardenTenantScope:
        """The collections of one tenant."""
        return AsyncWardenTenantScope(self, tenant_id)

    async def health(self) -> WardenHealth:
        """``GET /v1.0/api/health`` (no authentication)."""
        return await self._run(_HEALTH)

    async def ready(self) -> WardenReadiness:
        """``GET /v1.0/api/ready`` (no authentication); returns the body on 503 too, with ``ready`` False."""
        return await self._run(_READY)

    async def open_api(self) -> dict[str, Any]:
        """The OpenAPI document as raw JSON."""
        return cast(dict[str, Any], await self._run(_OPENAPI))

    async def issue_token(self, email: str, password: str, tenant_id: str | None = None) -> TokenResult:
        """Issue a session token with an email and password; omit ``tenant_id`` for an administrator."""
        return await self._run(_issue(self.base_url, email=email, password=password, tenant_id=tenant_id))

    async def issue_credential_token(
        self, access_key: str, secret_key: str, tenant_id: str | None = None
    ) -> TokenResult:
        """Exchange a ``sessionExchange`` or ``hybrid`` credential's keys for a session token."""
        return await self._run(_issue(self.base_url, access_key=access_key, secret_key=secret_key, tenant_id=tenant_id))

    async def refresh_token(self, token: str) -> TokenResult:
        """Refresh a session token; the old token stops working."""
        return await self._run(_token_call(self.base_url, "POST", REFRESH_PATH, token, _token_result))

    async def revoke_token(self, token: str) -> None:
        """Revoke a session token's session."""
        await self._run(_token_call(self.base_url, "DELETE", TOKEN_PATH, token, _none))

    async def validate_token(self, token: str) -> bool:
        """True when the token is valid, False on 401."""
        return await self._run(_validate(self.base_url, token))

    async def token_details(self, token: str) -> TokenDetails:
        """Describe a session token's principal, tenant, and expiry."""
        return await self._run(_token_call(self.base_url, "GET", DETAILS_PATH, token, _record(TokenDetails.from_wire)))

    async def who_am_i(self) -> TokenDetails:
        """Describe the caller as this client authenticates (``GET /v1.0/whoami``)."""
        return await self._run(_WHOAMI)

    async def logout(self) -> None:
        """Revoke this client's managed session, if any, and forget its token."""
        if self.auth is not None:
            await self.auth.sign_out_async(self._http)

    async def policy_publication(self, policy_id: str) -> WardenProtectionPolicyPublication:
        """Which tenants may choose a protection policy (system administrators)."""
        return await self._run(_publication_call("GET", policy_id))

    async def publish_policy(
        self, policy_id: str, request: WardenProtectionPolicyPublicationRequest
    ) -> WardenProtectionPolicyPublication:
        """Replace which tenants may choose a policy (system administrators); containers that follow it keep it."""
        return await self._run(_publication_call("PUT", policy_id, request))

    async def container_findings(
        self, query: WardenEnumerationQuery | None = None, refresh: bool | None = None
    ) -> WardenEnumerationResult[WardenReconcileFinding]:
        """One page of container reconciler findings; ``refresh=True`` runs a reconcile pass first."""
        return await self._run(_findings_call(query, refresh))

    async def all_container_findings(
        self, query: WardenEnumerationQuery | None = None, refresh: bool | None = None
    ) -> AsyncIterator[WardenReconcileFinding]:
        """Every container reconciler finding, following continuation tokens."""
        current: WardenEnumerationQuery | None = dataclasses.replace(query) if query else WardenEnumerationQuery()
        while current is not None:
            page = await self.container_findings(current, refresh)
            for finding in page.objects:
                yield finding
            current = _next_query(current, page)
            refresh = None

    async def get_settings(self) -> dict[str, Any]:
        """Warden's settings as a raw JSON object (secrets masked)."""
        return cast(dict[str, Any], await self._run(_GET_SETTINGS))

    async def update_settings(self, settings: Mapping[str, Any]) -> WardenSettingsUpdateResult:
        """Change some settings; send only the fields to change, in Warden's camelCase JSON shape."""
        return await self._run(_update_settings(settings))

    async def get_overridden_fields(self) -> list[str]:
        """The settings an environment variable overrides (``overriddenFields`` of ``GET /v1.0/settings``)."""
        return _overridden_fields(await self.get_settings())

    async def get_s3_settings(self) -> WardenS3ProtocolSettings:
        """The S3 data plane's settings (``dataPlane.s3Protocol`` of ``GET /v1.0/settings``)."""
        return _s3_settings(await self.get_settings())

    async def update_s3_settings(self, settings: WardenS3ProtocolSettings) -> WardenSettingsUpdateResult:
        """Change S3 data plane settings, sending only the fields set; behaves as
        :meth:`WardenManagementClient.update_s3_settings`."""
        return await self._run(_update_s3_settings(settings))

    async def get_files_settings(self) -> WardenFilesSettings:
        """File-protocol settings (``files`` of ``GET /v1.0/settings``)."""
        return _files_settings(await self.get_settings())

    async def update_files_settings(self, settings: WardenFilesSettings) -> WardenSettingsUpdateResult:
        """Change file-protocol settings: sends ``{"files": {...}}`` with only the fields set. Applies live."""
        return await self._run(_update_files_settings(settings))

    async def get_nfs_settings(self) -> WardenNfsListenerSettings:
        """The NFS data plane's settings (``dataPlane.nfs`` of ``GET /v1.0/settings``)."""
        return _nfs_settings(await self.get_settings())

    async def update_nfs_settings(self, settings: WardenNfsListenerSettings) -> WardenSettingsUpdateResult:
        """Change NFS data plane settings: sends ``{"dataPlane": {"nfs": {...}}}`` with only the fields set."""
        return await self._run(_update_nfs_settings(settings))

    async def get_smb_settings(self) -> WardenSmbListenerSettings:
        """The SMB data plane's settings (``dataPlane.smb`` of ``GET /v1.0/settings``)."""
        return _smb_settings(await self.get_settings())

    async def update_smb_settings(self, settings: WardenSmbListenerSettings) -> WardenSettingsUpdateResult:
        """Change SMB data plane settings: sends ``{"dataPlane": {"smb": {...}}}`` with only the fields set."""
        return await self._run(_update_smb_settings(settings))

    async def restart(self) -> None:
        """Ask Warden to drain and exit (202); a supervisor is expected to start it again."""
        await self._run(_RESTART)
