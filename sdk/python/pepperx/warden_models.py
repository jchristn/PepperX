"""Typed records, requests, and queries for PepperX.Warden's management API.

Every name starts with ``Warden`` so it does not clash with the PepperX data-plane types. Records parse leniently:
missing fields keep their defaults, an enum value the SDK does not know stays the raw string, and the whole JSON
object is kept in ``raw``. Requests and queries leave out every field that is None, so an update changes only the
fields you set.
"""

from __future__ import annotations

import dataclasses
from collections.abc import Mapping
from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Callable, Generic, TypeVar, cast

from .auth import _utc
from .warden_enums import (
    WardenAuditEventType,
    WardenAuthenticationResult,
    WardenAuthMode,
    WardenAuthorizationResult,
    WardenAuthScheme,
    WardenContainerState,
    WardenEnumerationOrder,
    WardenOperationType,
    WardenPermissionType,
    WardenPrincipalType,
    WardenProtocol,
    WardenPublicationScope,
    WardenReconcileFindingKind,
    WardenResourceScope,
    WardenResourceType,
    _enum_list,
    _enum_or_raw,
)

T = TypeVar("T")
M = TypeVar("M", bound="_WireRecord")


# ------------------------------------------------------------------------------------------- wire helpers


def _camel(name: str) -> str:
    head, *rest = name.split("_")
    return head + "".join(part[:1].upper() + part[1:] for part in rest)


def _pick(data: Mapping[str, Any], name: str) -> Any:
    if name in data:
        return data[name]
    return data.get(name[:1].upper() + name[1:])


def format_utc(value: datetime) -> str:
    """Format a datetime as ISO 8601 UTC with a ``Z`` suffix; a naive datetime is taken as UTC."""
    if value.tzinfo is None:
        value = value.replace(tzinfo=timezone.utc)
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def _records(parse: Callable[[Mapping[str, Any]], T]) -> Callable[[Any], list[T]]:
    return lambda values: [parse(v) for v in (values or []) if isinstance(v, Mapping)]


def _parse_with(convert: Callable[[Any], Any]) -> dict[str, Any]:
    return {"parse": convert}


def _wire_value(value: Any) -> Any:
    if isinstance(value, Enum):
        return value.value
    if isinstance(value, datetime):
        return format_utc(value)
    if isinstance(value, (list, tuple)):
        return [_wire_value(v) for v in value]
    if isinstance(value, Mapping):
        return {k: _wire_value(v) for k, v in value.items()}
    return value


def _param_value(value: Any) -> str:
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (list, tuple)):
        return ",".join(_param_value(v) for v in value)
    wired = _wire_value(value)
    return str(wired)


class _WireRecord:
    """Parses a dataclass from Warden's camelCase JSON, field by field."""

    @classmethod
    def from_wire(cls: type[M], data: Mapping[str, Any]) -> M:
        """Build from the server's JSON object."""
        values: dict[str, Any] = {}
        for f in dataclasses.fields(cast(Any, cls)):
            if f.name == "raw":
                continue
            value = _pick(data, f.metadata.get("wire") or _camel(f.name))
            if value is None:
                continue
            convert = f.metadata.get("parse")
            if convert is not None:
                value = convert(value)
            elif f.name.endswith("_utc"):
                value = _utc(value)
            values[f.name] = value
        return cast(Any, cls)(raw=dict(data), **values)


class _WireRequest:
    """Serializes a dataclass to Warden's camelCase JSON, leaving out None fields."""

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON body the server expects; unset (None) fields are left out."""
        body: dict[str, Any] = {}
        for f in dataclasses.fields(cast(Any, self)):
            value = getattr(self, f.name)
            if value is not None:
                body[f.metadata.get("wire") or _camel(f.name)] = _wire_value(value)
        return body


# ------------------------------------------------------------------------------------------- queries


@dataclass
class WardenEnumerationQuery(_WireRequest):
    """Paging and filtering for a management collection; every field is optional.

    ``max_results`` is 1 to 1000 (server default 100). Pass the previous page's ``continuation_token`` to get the next
    page.
    """

    max_results: int | None = None
    skip: int | None = None
    continuation_token: str | None = None
    ordering: WardenEnumerationOrder | str | None = None
    created_after_utc: datetime | None = None
    created_before_utc: datetime | None = None
    search: str | None = None

    def to_params(self) -> dict[str, str]:
        """The query string for a ``GET`` list."""
        return _params(self, ("max_results", "skip", "continuation_token", "ordering", "search"))


def _protocol_filter(value: WardenProtocol | str) -> str:
    """A protocol as the audit filter takes it: ``Management``, ``Rest``, ``S3``, ``WebSocket``, ``McpHttp``,
    ``McpTcp``, or ``Resp`` (records answer them camelCase, which is how :class:`WardenProtocol` spells them)."""
    text = value.value if isinstance(value, WardenProtocol) else str(value)
    return text[:1].upper() + text[1:]


@dataclass
class WardenAuditQuery(_WireRequest):
    """Filters and paging for audit records; every field is optional.

    ``request_type`` matches a record's request type exactly: the logical operation, shared by every protocol (an S3
    ``PutObject`` is ``ObjectWrite``, a bucket created through S3 is ``ContainerCreate``). ``status_code`` matches the
    record's HTTP status, and ``protocol`` the surface the request arrived on.
    """

    tenant_id: str | None = None
    event_types: list[WardenAuditEventType | str] | None = None
    principal_id: str | None = None
    user_id: str | None = None
    credential_id: str | None = None
    session_id: str | None = None
    resource_id: str | None = None
    request_id: str | None = None
    correlation_id: str | None = None
    protocol: WardenProtocol | str | None = None
    request_type: str | None = None
    status_code: int | None = None
    from_utc: datetime | None = None
    to_utc: datetime | None = None
    max_results: int | None = None
    skip: int | None = None
    continuation_token: str | None = None
    ordering: WardenEnumerationOrder | str | None = None
    created_after_utc: datetime | None = None
    created_before_utc: datetime | None = None
    search: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """The ``POST .../enumerate`` body; ``protocol`` is spelled as the filter takes it (``S3``, ``WebSocket``)."""
        body = super().to_wire()
        if self.protocol is not None:
            body["protocol"] = _protocol_filter(self.protocol)
        return body

    def to_params(self) -> dict[str, str]:
        """The query string for a ``GET`` list (``eventType`` is comma-separated)."""
        params = _params(
            self,
            (
                "max_results",
                "skip",
                "continuation_token",
                "ordering",
                "search",
                "tenant_id",
                "principal_id",
                "user_id",
                "credential_id",
                "session_id",
                "resource_id",
                "request_id",
                "correlation_id",
                "request_type",
                "status_code",
                "from_utc",
                "to_utc",
            ),
        )
        if self.event_types:
            params["eventType"] = _param_value(self.event_types)
        if self.protocol is not None:
            params["protocol"] = _protocol_filter(self.protocol)
        return params


_HISTORY_FILTERS = ("tenant_id", "user_id", "method", "status_code", "path_contains", "protocol", "from_utc", "to_utc")


@dataclass
class WardenRequestHistoryQuery(_WireRequest):
    """Filters and paging for request history; every field is optional."""

    tenant_id: str | None = None
    user_id: str | None = None
    method: str | None = None
    status_code: int | None = None
    path_contains: str | None = None
    protocol: WardenProtocol | str | None = None
    from_utc: datetime | None = None
    to_utc: datetime | None = None
    max_results: int | None = None
    skip: int | None = None
    continuation_token: str | None = None
    ordering: WardenEnumerationOrder | str | None = None
    created_after_utc: datetime | None = None
    created_before_utc: datetime | None = None
    search: str | None = None

    def to_params(self) -> dict[str, str]:
        """The query string for a ``GET`` list: the filters and paging."""
        return _params(self, (*_HISTORY_FILTERS, "max_results", "skip", "continuation_token", "ordering"))

    def filter_params(self) -> dict[str, str]:
        """The filters alone, for a delete by filter or a summary."""
        return _params(self, _HISTORY_FILTERS)


def _params(query: Any, names: tuple[str, ...]) -> dict[str, str]:
    params: dict[str, str] = {}
    for name in names:
        value = getattr(query, name)
        if value is not None:
            params[_camel(name)] = _param_value(value)
    return params


Q = TypeVar("Q", WardenEnumerationQuery, WardenAuditQuery, WardenRequestHistoryQuery)


@dataclass
class WardenEnumerationResult(_WireRecord, Generic[T]):
    """One page of a management collection."""

    success: bool = True
    max_results: int = 0
    skip: int = 0
    continuation_token: str | None = None
    end_of_results: bool = True
    total_records: int = 0
    records_remaining: int = 0
    total_ms: float = 0.0
    objects: list[T] = field(default_factory=list)
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    @staticmethod
    def parse(data: Mapping[str, Any], parse: Callable[[Mapping[str, Any]], T]) -> WardenEnumerationResult[T]:
        """Build a page, parsing each object with ``parse``."""
        page: WardenEnumerationResult[T] = WardenEnumerationResult.from_wire(
            {k: v for k, v in data.items() if k not in ("objects", "Objects")}
        )
        page.objects = _records(parse)(_pick(data, "objects"))
        page.raw = dict(data)
        return page


# ------------------------------------------------------------------------------------------- system records


@dataclass
class WardenHealth(_WireRecord):
    """``GET /v1.0/api/health``."""

    status: str = ""
    product: str = ""
    version: str = ""
    start_time_utc: datetime | None = None
    uptime_ms: float = 0.0
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenReadinessCheck(_WireRecord):
    """One readiness check."""

    name: str = ""
    ready: bool = False
    detail: str | None = None
    degraded: bool = False
    duration_ms: float = 0.0
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenReadiness(_WireRecord):
    """``GET /v1.0/api/ready`` (returned for 200 and 503 alike)."""

    ready: bool = False
    draining: bool = False
    timestamp_utc: datetime | None = None
    checks: list[WardenReadinessCheck] = field(
        default_factory=list, metadata=_parse_with(_records(WardenReadinessCheck.from_wire))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenAccount(_WireRecord):
    """An account (a grouping of tenants and administrators)."""

    id: str = ""
    name: str = ""
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenAdministrator(_WireRecord):
    """A system administrator."""

    id: str = ""
    account_id: str | None = None
    first_name: str | None = None
    last_name: str | None = None
    email: str = ""
    telephone: str | None = None
    additional_data: Any = None
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenTenant(_WireRecord):
    """A tenant."""

    id: str = ""
    account_id: str | None = None
    parent_id: str | None = None
    name: str = ""
    region: str | None = None
    s3_base_domain: str | None = None
    rest_base_domain: str | None = None
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenAuditRecord(_WireRecord):
    """An audit record."""

    id: str = ""
    event_type: WardenAuditEventType | str = field(default="", metadata=_parse_with(_enum_or_raw(WardenAuditEventType)))
    request_id: str | None = None
    correlation_id: str | None = None
    trace_id: str | None = None
    protocol: WardenProtocol | str | None = field(default=None, metadata=_parse_with(_enum_or_raw(WardenProtocol)))
    auth_scheme: WardenAuthScheme | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenAuthScheme))
    )
    principal_type: WardenPrincipalType | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenPrincipalType))
    )
    principal_id: str | None = None
    session_id: str | None = None
    tenant_id: str | None = None
    resource_id: str | None = None
    user_id: str | None = None
    credential_id: str | None = None
    request_type: str | None = None
    http_method: str | None = None
    url_path: str | None = None
    source_ip: str | None = None
    authentication_result: WardenAuthenticationResult | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenAuthenticationResult))
    )
    authorization_result: WardenAuthorizationResult | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenAuthorizationResult))
    )
    denial_reason: str | None = None
    bypass_reason: str | None = None
    required_permission: str | None = None
    resource_type: WardenResourceType | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenResourceType))
    )
    status_code: int = 0
    status_description: str | None = None
    details: str | None = None
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenRequestHistoryEntry(_WireRecord):
    """A captured request. Lists leave out headers and bodies; a read includes them when captured."""

    id: str = ""
    tenant_id: str | None = None
    user_id: str | None = None
    principal_name: str | None = None
    protocol: WardenProtocol | str | None = field(default=None, metadata=_parse_with(_enum_or_raw(WardenProtocol)))
    method: str = ""
    path: str = ""
    url: str = ""
    status_code: int = 0
    duration_ms: float = 0.0
    source_ip: str | None = None
    request_headers: dict[str, str] = field(default_factory=dict)
    request_body: str | None = None
    request_body_bytes: int = 0
    request_body_truncated: bool = False
    response_headers: dict[str, str] = field(default_factory=dict)
    response_body: str | None = None
    response_body_bytes: int = 0
    response_body_truncated: bool = False
    created_utc: datetime | None = None
    completed_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenRequestHistoryBucket(_WireRecord):
    """One time bucket of a request history summary."""

    bucket_start_utc: datetime | None = None
    bucket_end_utc: datetime | None = None
    success_count: int = 0
    failure_count: int = 0
    connection_count: int = 0
    """Entries that record a whole connection, included in the success and failure counts."""
    average_duration_ms: float = 0.0
    """Average request latency; connection entries are left out."""
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenRequestHistorySummary(_WireRecord):
    """Time-bucketed request counts."""

    total_count: int = 0
    total_success: int = 0
    total_failure: int = 0
    total_connections: int = 0
    """Entries that record a whole connection (RESP and MCP over TCP ``SESSION``, accepted WebSocket upgrades)."""
    average_duration_ms: float = 0.0
    """Average request latency; connection entries, whose duration is how long they were open, are left out."""
    buckets: list[WardenRequestHistoryBucket] = field(
        default_factory=list, metadata=_parse_with(_records(WardenRequestHistoryBucket.from_wire))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenReconcileFinding(_WireRecord):
    """Something the container reconciler found."""

    kind: WardenReconcileFindingKind | str = field(
        default="", metadata=_parse_with(_enum_or_raw(WardenReconcileFindingKind))
    )
    backend_name: str | None = None
    tenant_id: str | None = None
    container_id: str | None = None
    name: str | None = None
    detected_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenSettingsUpdateResult(_WireRecord):
    """The answer to ``PUT /v1.0/settings``."""

    settings: dict[str, Any] = field(default_factory=dict)
    applied_live: list[str] = field(default_factory=list)
    restart_required: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    persisted: bool = False
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenS3ProtocolSettings(_WireRecord, _WireRequest):
    """The S3 data plane's settings (``dataPlane.s3Protocol``), read and updated with ``get_s3_settings`` and
    ``update_s3_settings``. The whole section applies live.

    Read, every field is filled from the server. To update, set only the fields to change (the rest stay None and are
    not sent). ``base_domains`` are the shared domains for virtual-hosted requests (``{bucket}.{domain}``); an entry
    that is not a domain name raises :class:`~pepperx.WardenError` ``InvalidSettings`` (400) whose ``field_errors``
    names ``DataPlane.S3Protocol.BaseDomains``. ``post_object_enabled`` False refuses browser POST uploads.
    """

    regions: list[str] | None = None
    service: str | None = None
    clock_skew_seconds: int | None = None
    max_presigned_expiry_seconds: int | None = None
    list_buffer_limit_bytes: int | None = None
    error_buffer_limit_bytes: int | None = None
    delete_objects_body_limit_bytes: int | None = None
    base_domains: list[str] | None = None
    post_object_enabled: bool | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    def to_wire(self) -> dict[str, Any]:
        """The fields that are set, in Warden's camelCase JSON (``raw`` is never sent)."""
        body = super().to_wire()
        body.pop("raw", None)
        return body


@dataclass
class WardenNukeRemainingContainer(_WireRecord):
    """A container a tenant nuke could not remove."""

    container_id: str = ""
    name: str = ""
    backend_name: str = ""
    state: WardenContainerState | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenContainerState))
    )
    reason: str | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenTenantNukeResult(_WireRecord):
    """What a tenant nuke removed."""

    tenant_id: str = ""
    tenant_name: str | None = None
    completed: bool = False
    containers_deleted: int = 0
    remaining_containers: list[WardenNukeRemainingContainer] = field(
        default_factory=list, metadata=_parse_with(_records(WardenNukeRemainingContainer.from_wire))
    )
    script_failures: list[str] = field(default_factory=list)
    resp_indexes_deleted: int = 0
    users_deleted: int = 0
    credentials_deleted: int = 0
    sessions_deleted: int = 0
    roles_deleted: int = 0
    permissions_deleted: int = 0
    role_permission_maps_deleted: int = 0
    user_role_assignments_deleted: int = 0
    user_role_maps_deleted: int = 0
    credential_scope_assignments_deleted: int = 0
    request_history_deleted: int = 0
    audit_records_deleted: int = 0
    audit_record_id: str | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenUserNukeResult(_WireRecord):
    """What a user nuke removed."""

    tenant_id: str = ""
    user_id: str = ""
    email: str | None = None
    credentials_deleted: int = 0
    credential_scope_assignments_deleted: int = 0
    sessions_deleted: int = 0
    user_role_assignments_deleted: int = 0
    user_role_maps_deleted: int = 0
    request_history_deleted: int = 0
    audit_record_id: str | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


# ------------------------------------------------------------------------------------------- tenant records


@dataclass
class WardenUser(_WireRecord):
    """A tenant user."""

    id: str = ""
    tenant_id: str = ""
    first_name: str | None = None
    last_name: str | None = None
    email: str = ""
    is_admin: bool = False
    is_tenant_admin: bool = False
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenCredential(_WireRecord):
    """A credential (access key). The secret key is shown only once, in :class:`WardenCredentialSecret`."""

    id: str = ""
    tenant_id: str = ""
    user_id: str = ""
    name: str | None = None
    access_key: str = ""
    secret_key_last4: str | None = None
    auth_mode: WardenAuthMode | str = field(default="", metadata=_parse_with(_enum_or_raw(WardenAuthMode)))
    last_used_utc: datetime | None = None
    expires_utc: datetime | None = None
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenCredentialSecret(_WireRecord):
    """A created or rotated credential with its secret key, which the server never shows again."""

    credential: WardenCredential = field(
        default_factory=WardenCredential, metadata=_parse_with(WardenCredential.from_wire)
    )
    secret_key: str = ""
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenSession(_WireRecord):
    """An authentication session."""

    id: str = ""
    tenant_id: str | None = None
    account_id: str | None = None
    administrator_id: str | None = None
    user_id: str | None = None
    credential_id: str | None = None
    principal_type: WardenPrincipalType | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenPrincipalType))
    )
    auth_scheme: WardenAuthScheme | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenAuthScheme))
    )
    source_ip: str | None = None
    user_agent: str | None = None
    expires_utc: datetime | None = None
    last_used_utc: datetime | None = None
    revoked_utc: datetime | None = None
    revocation_reason: str | None = None
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenRole(_WireRecord):
    """A role (``UserRole``)."""

    id: str = ""
    tenant_id: str | None = None
    name: str = ""
    description: str | None = None
    is_built_in: bool = False
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenPermission(_WireRecord):
    """A permission: resource types and operations to permit or deny."""

    id: str = ""
    tenant_id: str | None = None
    name: str = ""
    permission_type: WardenPermissionType | str = field(
        default="", metadata=_parse_with(_enum_or_raw(WardenPermissionType))
    )
    resource_types: list[WardenResourceType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenResourceType))
    )
    operation_types: list[WardenOperationType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenOperationType))
    )
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenRolePermissionMap(_WireRecord):
    """Maps a permission into a role."""

    id: str = ""
    tenant_id: str | None = None
    role_id: str = ""
    permission_id: str = ""
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenUserRoleAssignment(_WireRecord):
    """Assigns a role to a user over the tenant or one resource."""

    id: str = ""
    tenant_id: str | None = None
    user_id: str = ""
    role_id: str | None = None
    role_name: str | None = None
    resource_scope: WardenResourceScope | str = field(
        default="", metadata=_parse_with(_enum_or_raw(WardenResourceScope))
    )
    resource_id: str | None = None
    inherits_to_children: bool = False
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenUserRoleMap(_WireRecord):
    """Maps a user to a role (tenant-wide)."""

    id: str = ""
    tenant_id: str | None = None
    user_id: str = ""
    role_id: str = ""
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenCredentialScopeAssignment(_WireRecord):
    """Grants a credential a role (or resource and operation types) over the tenant or one resource."""

    id: str = ""
    tenant_id: str | None = None
    credential_id: str = ""
    role_id: str | None = None
    role_name: str | None = None
    resource_scope: WardenResourceScope | str = field(
        default="", metadata=_parse_with(_enum_or_raw(WardenResourceScope))
    )
    resource_id: str | None = None
    resource_types: list[WardenResourceType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenResourceType))
    )
    operation_types: list[WardenOperationType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenOperationType))
    )
    is_protected: bool = False
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenContainer(_WireRecord):
    """A container in Warden's registry."""

    id: str = ""
    tenant_id: str = ""
    name: str = ""
    backend_name: str = ""
    created_by: str | None = None
    state: WardenContainerState | str = field(default="", metadata=_parse_with(_enum_or_raw(WardenContainerState)))
    resp_index: int | None = None
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenTenantProtectionPolicy(_WireRecord):
    """A protection policy that a tenant may choose for its containers.

    ``scheme`` is ``replication`` (with ``copies``) or ``erasureCoding`` (with ``data_shards`` and ``parity_shards``).
    ``storage_overhead`` is the number of bytes stored for each byte of data. ``available`` is False while the storage
    cannot hold the policy.
    """

    id: str = ""
    name: str = ""
    scheme: str = ""
    copies: int | None = None
    data_shards: int | None = None
    parity_shards: int | None = None
    failure_domain_level: str = ""
    storage_overhead: float = 1.0
    is_default: bool = False
    available: bool = True
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenProtectionPolicyPublication(_WireRecord):
    """Which tenants may choose a protection policy; ``tenant_ids`` is filled when ``scope`` is ``tenants``."""

    policy_id: str = ""
    policy_name: str = ""
    scope: WardenPublicationScope | str = field(default="", metadata=_parse_with(_enum_or_raw(WardenPublicationScope)))
    tenant_ids: list[str] = field(default_factory=list)
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenPermissionSummary(_WireRecord):
    """One effective grant."""

    name: str = ""
    type: WardenPermissionType | str = field(default="", metadata=_parse_with(_enum_or_raw(WardenPermissionType)))
    resource_types: list[WardenResourceType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenResourceType))
    )
    operation_types: list[WardenOperationType | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenOperationType))
    )
    scope: str = ""
    resource_id: str | None = None
    role: str | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenEffectivePermissions(_WireRecord):
    """A user's or credential's effective permissions."""

    tenant_id: str | None = None
    principal_type: WardenPrincipalType | str | None = field(
        default=None, metadata=_parse_with(_enum_or_raw(WardenPrincipalType))
    )
    principal_id: str | None = None
    full_access: bool = False
    bypass: str | None = None
    roles: list[str] = field(default_factory=list)
    permissions: list[WardenPermissionSummary] = field(
        default_factory=list, metadata=_parse_with(_records(WardenPermissionSummary.from_wire))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


# ------------------------------------------------------------------------------------------- requests


@dataclass
class WardenAccountRequest(_WireRequest):
    """Create or update an account."""

    name: str | None = None
    active: bool | None = None


@dataclass
class WardenAdministratorRequest(_WireRequest):
    """Create or update a system administrator."""

    account_id: str | None = None
    first_name: str | None = None
    last_name: str | None = None
    email: str | None = None
    password: str | None = None
    telephone: str | None = None
    active: bool | None = None


@dataclass
class WardenTenantRequest(_WireRequest):
    """Create or update a tenant."""

    name: str | None = None
    account_id: str | None = None
    parent_id: str | None = None
    region: str | None = None
    rest_base_domain: str | None = None
    s3_base_domain: str | None = None
    active: bool | None = None


@dataclass
class WardenUserRequest(_WireRequest):
    """Create or update a user. Only system administrators may set ``is_admin``; system administrators and the
    tenant's ``is_tenant_admin`` users may set ``is_tenant_admin``."""

    first_name: str | None = None
    last_name: str | None = None
    email: str | None = None
    password: str | None = None
    is_admin: bool | None = None
    is_tenant_admin: bool | None = None
    active: bool | None = None


@dataclass
class WardenCredentialRequest(_WireRequest):
    """Create or update a credential."""

    user_id: str | None = None
    name: str | None = None
    auth_mode: WardenAuthMode | str | None = None
    expires_utc: datetime | None = None
    active: bool | None = None


@dataclass
class WardenRoleRequest(_WireRequest):
    """Create, update, or clone a role."""

    name: str | None = None
    description: str | None = None
    active: bool | None = None


@dataclass
class WardenProtectionPolicyPublicationRequest(_WireRequest):
    """Replace which tenants may choose a protection policy; ``tenant_ids`` (1 to 1000) goes with ``tenants`` only."""

    scope: WardenPublicationScope | str | None = None
    tenant_ids: list[str] | None = None


@dataclass
class WardenPermissionRequest(_WireRequest):
    """Create or update a permission."""

    name: str | None = None
    permission_type: WardenPermissionType | str | None = None
    resource_types: list[WardenResourceType | str] | None = None
    operation_types: list[WardenOperationType | str] | None = None
    active: bool | None = None


@dataclass
class WardenRolePermissionMapRequest(_WireRequest):
    """Create or update a role-permission map."""

    role_id: str | None = None
    permission_id: str | None = None
    active: bool | None = None


@dataclass
class WardenUserRoleAssignmentRequest(_WireRequest):
    """Create or update a user role assignment; ``role_name`` may name a built-in role instead of ``role_id``."""

    user_id: str | None = None
    role_id: str | None = None
    role_name: str | None = None
    resource_scope: WardenResourceScope | str | None = None
    resource_id: str | None = None
    inherits_to_children: bool | None = None
    active: bool | None = None


@dataclass
class WardenUserRoleMapRequest(_WireRequest):
    """Create or update a user role map."""

    user_id: str | None = None
    role_id: str | None = None
    active: bool | None = None


@dataclass
class WardenCredentialScopeAssignmentRequest(_WireRequest):
    """Create or update a credential scope assignment; ``role_name`` may name a built-in role."""

    credential_id: str | None = None
    role_id: str | None = None
    role_name: str | None = None
    resource_scope: WardenResourceScope | str | None = None
    resource_id: str | None = None
    resource_types: list[WardenResourceType | str] | None = None
    operation_types: list[WardenOperationType | str] | None = None
    active: bool | None = None
