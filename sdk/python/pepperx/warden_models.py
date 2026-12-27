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
    WardenFileAuthMode,
    WardenFileHoldKind,
    WardenFileHoldReleaseOutcome,
    WardenFileShareMode,
    WardenFileStateProtocol,
    WardenKerberosFlavor,
    WardenNfsAuthMethod,
    WardenOperationType,
    WardenPermissionType,
    WardenPrincipalMappingRule,
    WardenPrincipalType,
    WardenProtocol,
    WardenPublicationScope,
    WardenReconcileFindingKind,
    WardenResourceScope,
    WardenResourceType,
    WardenSmbAuthMethod,
    WardenSmbEncryption,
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
    ``McpTcp``, ``Resp``, ``Nfs``, or ``Smb`` (records answer them camelCase, as :class:`WardenProtocol` spells
    them)."""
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


@dataclass
class WardenFileHoldQuery(_WireRequest):
    """Filters and paging for the open files and locks in a tenant's containers, oldest first; every field is optional.
    ``containers`` holds names in the tenant; the ``GET`` list accepts one, ``enumerate`` more."""

    kind: WardenFileHoldKind | str | None = None
    protocol: WardenFileStateProtocol | str | None = None
    client_id: str | None = None
    node_id: str | None = None
    containers: list[str] | None = None
    max_results: int | None = None
    skip: int | None = None
    continuation_token: str | None = None

    def to_params(self) -> dict[str, str]:
        """The query string for a ``GET`` list. Raises :class:`ValueError` unless ``containers`` is None or holds one
        name."""
        params = _params(
            self, ("max_results", "skip", "continuation_token", "kind", "protocol", "client_id", "node_id")
        )
        if self.containers is not None:
            if len(self.containers) != 1:
                raise ValueError("The GET list accepts one container; use enumerate for more.")
            params["container"] = self.containers[0]
        return params


Q = TypeVar("Q", WardenEnumerationQuery, WardenAuditQuery, WardenRequestHistoryQuery, WardenFileHoldQuery)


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
class WardenFilesSettings(_WireRecord, _WireRequest):
    """File-protocol settings (``files``), read and updated with ``get_files_settings`` and
    ``update_files_settings``. The section applies live.

    ``allowed_nfs_methods`` lists the NFS methods tenants may turn on (``tls``, ``kerberos``; default both), and
    ``allowed_smb_methods`` the SMB sign-in methods (``accessKey``, ``password``; default both).
    ``enforce_mode_bits`` makes NFS honor POSIX mode bits as well as Warden permissions. ``posix_id_first`` and
    ``posix_id_last`` bound the uids and gids allocated to users and credentials (1000 to 2147483646). To update, set
    only the fields to change.
    """

    allowed_nfs_methods: list[WardenNfsAuthMethod | str] | None = field(
        default=None, metadata=_parse_with(_enum_list(WardenNfsAuthMethod))
    )
    allowed_smb_methods: list[WardenSmbAuthMethod | str] | None = field(
        default=None, metadata=_parse_with(_enum_list(WardenSmbAuthMethod))
    )
    enforce_mode_bits: bool | None = None
    posix_id_first: int | None = None
    posix_id_last: int | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    def to_wire(self) -> dict[str, Any]:
        """The fields that are set, in Warden's camelCase JSON (``raw`` is never sent)."""
        body = super().to_wire()
        body.pop("raw", None)
        return body


@dataclass
class WardenProxyProtocolSettings(_WireRecord, _WireRequest):
    """PROXY protocol handling on a listener: whether it is expected, from which proxies, and how long to wait."""

    enabled: bool | None = None
    trusted_proxies: list[str] | None = None
    header_timeout_ms: int | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    def to_wire(self) -> dict[str, Any]:
        """The fields that are set, in Warden's camelCase JSON (``raw`` is never sent)."""
        body = super().to_wire()
        body.pop("raw", None)
        return body


@dataclass
class WardenNfsListenerSettings(_WireRecord, _WireRequest):
    """The NFS data plane's settings (``dataPlane.nfs``), read and updated with ``get_nfs_settings`` and
    ``update_nfs_settings``. Changes need a restart, except ``server_hostnames`` (the host names clients mount),
    which applies live. ``rpc_bind_port`` 0 turns the port mapper off, ``nsm_port`` 0 picks a free
    port for the status monitor, ``enable_nsm_udp`` lets it hear UDP, where a message that releases a client's locks can be forged, and ``snapshot_directory``
    False the hidden ``.snapshot`` of every folder. To update, set only the fields to change.
    """

    enabled: bool | None = None
    hostname: str | None = None
    server_hostnames: list[str] | None = None
    port: int | None = None
    mount_port: int | None = None
    lock_manager_port: int | None = None
    rpc_bind_port: int | None = None
    nsm_port: int | None = None
    enable_nsm_udp: bool | None = None
    enable_v3: bool | None = None
    enable_v40: bool | None = None
    enable_v41: bool | None = None
    enable_v42: bool | None = None
    pem_certificate_file: str | None = None
    pem_private_key_file: str | None = None
    client_ca_pem_file: str | None = None
    require_tls: bool | None = None
    max_connections: int | None = None
    max_io_bytes: int | None = None
    attribute_cache_ms: int | None = None
    node_timeout_ms: int | None = None
    node_connections: int | None = None
    lock_client_timeout_seconds: int | None = None
    snapshot_directory: bool | None = None
    proxy_protocol: WardenProxyProtocolSettings | None = field(
        default=None, metadata=_parse_with(WardenProxyProtocolSettings.from_wire)
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    def to_wire(self) -> dict[str, Any]:
        """The fields that are set, in Warden's camelCase JSON (``raw`` is never sent)."""
        body = super().to_wire()
        body.pop("raw", None)
        if self.proxy_protocol is not None:
            body["proxyProtocol"] = self.proxy_protocol.to_wire()
        return body


@dataclass
class WardenSmbListenerSettings(_WireRecord, _WireRequest):
    """The SMB data plane's settings (``dataPlane.smb``), read and updated with ``get_smb_settings`` and
    ``update_smb_settings``. Changes need a restart, except ``server_hostnames`` (the host names clients connect to),
    which applies live. ``min_dialect`` and ``max_dialect`` are ``2.0.2``, ``2.1``, ``3.0``, ``3.0.2``, or ``3.1.1``.
    ``previous_versions`` False stops offering snapshots as previous versions, and
    ``proxy_protocol`` takes the client address from a load balancer. To update, set only the fields to change.
    """

    enabled: bool | None = None
    hostname: str | None = None
    server_hostnames: list[str] | None = None
    port: int | None = None
    min_dialect: str | None = None
    max_dialect: str | None = None
    max_connections: int | None = None
    node_timeout_ms: int | None = None
    node_connections: int | None = None
    previous_versions: bool | None = None
    proxy_protocol: WardenProxyProtocolSettings | None = field(
        default=None, metadata=_parse_with(WardenProxyProtocolSettings.from_wire)
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)

    def to_wire(self) -> dict[str, Any]:
        """The fields that are set, in Warden's camelCase JSON (``raw`` is never sent)."""
        body = super().to_wire()
        body.pop("raw", None)
        if self.proxy_protocol is not None:
            body["proxyProtocol"] = self.proxy_protocol.to_wire()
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
    posix_uid: int | None = None
    posix_gid: int | None = None
    smb_password_set_utc: datetime | None = None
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
    posix_uid: int | None = None
    posix_gid: int | None = None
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
class WardenContainerFileAccess(_WireRecord):
    """How NFS and SMB clients may use a container. It only takes away: tenant settings and roles still decide.
    ``read_only`` holds for every NFS and SMB client, administrators included."""

    nfs: bool = True
    smb: bool = True
    read_only: bool = False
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
    file_access: WardenContainerFileAccess | None = field(
        default=None, metadata=_parse_with(WardenContainerFileAccess.from_wire)
    )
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
class WardenNfsTenantSettings(_WireRecord):
    """A tenant's NFS settings. ``tls`` and ``kerberos`` say whether each method is off, allowed, or required;
    ``kerberos_flavors`` (read-only) lists the flavors accepted, from ``kerberos_minimum_flavor`` up, and is empty
    when Kerberos is off."""

    enabled: bool = False
    tls: WardenFileAuthMode | str = field(
        default=WardenFileAuthMode.OFF, metadata=_parse_with(_enum_or_raw(WardenFileAuthMode))
    )
    kerberos: WardenFileAuthMode | str = field(
        default=WardenFileAuthMode.OFF, metadata=_parse_with(_enum_or_raw(WardenFileAuthMode))
    )
    kerberos_minimum_flavor: WardenKerberosFlavor | str = field(
        default=WardenKerberosFlavor.KRB5, metadata=_parse_with(_enum_or_raw(WardenKerberosFlavor))
    )
    kerberos_flavors: list[WardenKerberosFlavor | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenKerberosFlavor))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenSmbTenantSettings(_WireRecord):
    """A tenant's SMB settings. ``access_key`` accepts a credential's access key and secret key, ``password`` a user's
    ID and SMB password. Guest and anonymous sessions are never accepted. ``encryption`` applies to SMB 3 and
    is ``preferred`` unless the tenant changes it."""

    enabled: bool = False
    access_key: bool = False
    password: bool = False
    kerberos: bool = False
    encryption: WardenSmbEncryption | str = field(
        default=WardenSmbEncryption.PREFERRED, metadata=_parse_with(_enum_or_raw(WardenSmbEncryption))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileProtocolLimits(_WireRecord):
    """What the system allows a tenant (read-only): whether Warden's NFS and SMB listeners are on, the methods tenants
    may turn on, and the host names and ports clients use."""

    nfs_listening: bool = False
    allowed_nfs_methods: list[WardenNfsAuthMethod | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenNfsAuthMethod))
    )
    nfs_hostnames: list[str] = field(default_factory=list)
    nfs_port: int = 0
    smb_listening: bool = False
    allowed_smb_methods: list[WardenSmbAuthMethod | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenSmbAuthMethod))
    )
    smb_kerberos_available: bool = False
    smb_hostnames: list[str] = field(default_factory=list)
    smb_port: int = 0
    smb_min_dialect: str = ""
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenNfsConnect(_WireRecord):
    """How a tenant's clients connect over NFS: the settings in force. Nobody can connect unless both ``enabled`` (the
    tenant offers it) and ``listening`` (Warden serves it). Without ``hostnames``, use Warden's own."""

    enabled: bool = False
    listening: bool = False
    tls: WardenFileAuthMode | str = field(
        default=WardenFileAuthMode.OFF, metadata=_parse_with(_enum_or_raw(WardenFileAuthMode))
    )
    kerberos: WardenFileAuthMode | str = field(
        default=WardenFileAuthMode.OFF, metadata=_parse_with(_enum_or_raw(WardenFileAuthMode))
    )
    kerberos_flavors: list[WardenKerberosFlavor | str] = field(
        default_factory=list, metadata=_parse_with(_enum_list(WardenKerberosFlavor))
    )
    hostnames: list[str] = field(default_factory=list)
    port: int = 0
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenSmbConnect(_WireRecord):
    """How a tenant's clients connect over SMB: the settings in force."""

    enabled: bool = False
    listening: bool = False
    access_key: bool = False
    password: bool = False
    kerberos: bool = False
    encryption: WardenSmbEncryption | str = field(
        default=WardenSmbEncryption.PREFERRED, metadata=_parse_with(_enum_or_raw(WardenSmbEncryption))
    )
    hostnames: list[str] = field(default_factory=list)
    port: int = 0
    min_dialect: str = ""
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileProtocolsConnect(_WireRecord):
    """What anyone of a tenant needs to connect (``/v1.0/tenants/{tenant_id}/file-protocols/connect``)."""

    tenant_id: str = ""
    nfs: WardenNfsConnect = field(default_factory=WardenNfsConnect, metadata=_parse_with(WardenNfsConnect.from_wire))
    smb: WardenSmbConnect = field(default_factory=WardenSmbConnect, metadata=_parse_with(WardenSmbConnect.from_wire))
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenTenantFileProtocols(_WireRecord):
    """A tenant's file-protocol settings (``/v1.0/tenants/{tenant_id}/file-protocols``); ``system`` is what the
    system allows."""

    tenant_id: str = ""
    nfs: WardenNfsTenantSettings = field(
        default_factory=WardenNfsTenantSettings, metadata=_parse_with(WardenNfsTenantSettings.from_wire)
    )
    smb: WardenSmbTenantSettings = field(
        default_factory=WardenSmbTenantSettings, metadata=_parse_with(WardenSmbTenantSettings.from_wire)
    )
    system: WardenFileProtocolLimits | None = field(
        default=None, metadata=_parse_with(WardenFileProtocolLimits.from_wire)
    )
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileStateRange(_WireRecord):
    """A byte range of a lock. For NFS, a ``length`` of 0 is to the end of the file and beyond."""

    offset: int = 0
    length: int = 0
    exclusive: bool = False
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileHold(_WireRecord):
    """An open file, or the locks of one lock owner in one file, that an NFS or SMB client holds in a tenant's
    container. The fields are those of :class:`~pepperx.FileHold`; ``container`` is the name in the tenant."""

    id: str = ""
    kind: WardenFileHoldKind | str = field(
        default=WardenFileHoldKind.OPEN, metadata=_parse_with(_enum_or_raw(WardenFileHoldKind))
    )
    protocol: WardenFileStateProtocol | str = field(
        default=WardenFileStateProtocol.NFS, metadata=_parse_with(_enum_or_raw(WardenFileStateProtocol))
    )
    client_protocol: str = ""
    client_id: str = ""
    client_name: str | None = None
    container: str | None = None
    object_id: int | None = None
    path: str | None = None
    owner: str | None = None
    access: WardenFileShareMode | str = field(
        default=WardenFileShareMode.NONE, metadata=_parse_with(_enum_or_raw(WardenFileShareMode))
    )
    deny: WardenFileShareMode | str = field(
        default=WardenFileShareMode.NONE, metadata=_parse_with(_enum_or_raw(WardenFileShareMode))
    )
    ranges: list[WardenFileStateRange] = field(
        default_factory=list, metadata=_parse_with(_records(WardenFileStateRange.from_wire))
    )
    instance_id: str = ""
    node_id: str = ""
    instance_live: bool = True
    since_utc: datetime | None = None
    age_seconds: int = 0
    last_seen_utc: datetime | None = None
    expires_utc: datetime | None = None
    detached: bool = False
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileHoldReleaseItem(_WireRecord):
    """What became of one open file or lock; ``message`` says why it is pending or failed."""

    hold: WardenFileHold = field(default_factory=WardenFileHold, metadata=_parse_with(WardenFileHold.from_wire))
    outcome: WardenFileHoldReleaseOutcome | str = field(
        default=WardenFileHoldReleaseOutcome.RELEASED,
        metadata=_parse_with(_enum_or_raw(WardenFileHoldReleaseOutcome)),
    )
    message: str | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenFileHoldReleaseResult(_WireRecord):
    """The answer to a release: how many opens and locks were released, are pending, or failed, and each of them."""

    released: int = 0
    pending: int = 0
    failed: int = 0
    items: list[WardenFileHoldReleaseItem] = field(
        default_factory=list, metadata=_parse_with(_records(WardenFileHoldReleaseItem.from_wire))
    )
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenClientCertificate(_WireRecord):
    """A TLS client certificate registered on a credential, for NFS over mutual TLS. ``thumbprint`` is the
    lowercase SHA-256 hex of the certificate; Warden never holds the private key."""

    id: str = ""
    tenant_id: str = ""
    credential_id: str = ""
    user_id: str = ""
    name: str = ""
    thumbprint: str = ""
    subject: str = ""
    issuer: str = ""
    serial_number: str = ""
    not_before_utc: datetime | None = None
    not_after_utc: datetime | None = None
    certificate_pem: str = ""
    active: bool = True
    last_used_utc: datetime | None = None
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenKerberosKeytabEntry(_WireRecord):
    """One key of a realm's service keytab (the key itself is never returned)."""

    principal: str = ""
    key_version: int = 0
    encryption_type: int = 0
    encryption_type_name: str = ""
    supported: bool = False
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenKerberosRealm(_WireRecord):
    """A Kerberos realm a tenant registered for NFS. ``has_keytab`` and ``keytab_entries`` describe the uploaded
    service keytab, which is never returned."""

    id: str = ""
    tenant_id: str = ""
    realm: str = ""
    kdcs: list[str] = field(default_factory=list)
    mapping_rule: WardenPrincipalMappingRule | str = field(
        default=WardenPrincipalMappingRule.EXPLICIT, metadata=_parse_with(_enum_or_raw(WardenPrincipalMappingRule))
    )
    mapping_domain: str | None = None
    has_keytab: bool = False
    keytab_entries: list[WardenKerberosKeytabEntry] = field(
        default_factory=list, metadata=_parse_with(_records(WardenKerberosKeytabEntry.from_wire))
    )
    keytab_uploaded_utc: datetime | None = None
    active: bool = True
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
    raw: dict[str, Any] = field(default_factory=dict, repr=False, compare=False)


@dataclass
class WardenKerberosPrincipalMap(_WireRecord):
    """A Kerberos principal (without its realm, for example ``alice`` or ``host/client.example``) mapped to a user."""

    id: str = ""
    tenant_id: str = ""
    realm_id: str = ""
    principal: str = ""
    user_id: str = ""
    created_utc: datetime | None = None
    last_update_utc: datetime | None = None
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
    tenant's ``is_tenant_admin`` users may set ``is_tenant_admin``. ``posix_uid`` and ``posix_gid`` (1000 to
    2147483646, not 65534; the uid unique in the tenant) are allocated on create when left None."""

    first_name: str | None = None
    last_name: str | None = None
    email: str | None = None
    password: str | None = None
    is_admin: bool | None = None
    is_tenant_admin: bool | None = None
    posix_uid: int | None = None
    posix_gid: int | None = None
    active: bool | None = None


@dataclass
class WardenCredentialRequest(_WireRequest):
    """Create or update a credential. ``posix_uid`` and ``posix_gid`` (1000 to 2147483646, not 65534; the uid unique
    in the tenant) are allocated on create when left None (the gid is then the owner's)."""

    user_id: str | None = None
    name: str | None = None
    auth_mode: WardenAuthMode | str | None = None
    expires_utc: datetime | None = None
    posix_uid: int | None = None
    posix_gid: int | None = None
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


@dataclass
class WardenNfsTenantSettingsRequest(_WireRequest):
    """Change a tenant's NFS settings; fields left None keep their values. Turning NFS on needs ``tls`` or
    ``kerberos`` not ``off`` (AUTH_SYS alone is never accepted), and a method the system does not allow cannot be
    turned on."""

    enabled: bool | None = None
    tls: WardenFileAuthMode | str | None = None
    kerberos: WardenFileAuthMode | str | None = None
    kerberos_minimum_flavor: WardenKerberosFlavor | str | None = None


@dataclass
class WardenSmbTenantSettingsRequest(_WireRequest):
    """Change a tenant's SMB settings; fields left None keep their values. Turning SMB on needs ``access_key`` or
    ``password``, and a method the system does not allow cannot be turned on."""

    enabled: bool | None = None
    access_key: bool | None = None
    password: bool | None = None
    kerberos: bool | None = None
    encryption: WardenSmbEncryption | str | None = None


@dataclass
class WardenFileHoldReleaseRequest(_WireRequest):
    """Release one open file or lock (``id``), or everything a client holds in the tenant's containers (``client_id``).
    Exactly one of the two. Meant for a client that is known to be gone: nothing checks that it is. A client that is
    still there loses its lock or open file without being asked. ``containers`` limits it to these containers of the
    tenant (an empty list is sent as it is), and ``reason``, up to 256 characters, goes to the log."""

    id: str | None = None
    client_id: str | None = None
    containers: list[str] | None = None
    reason: str | None = None


@dataclass
class WardenTenantFileProtocolsRequest(_WireRequest):
    """Change a tenant's file-protocol settings; sections left None keep their values."""

    nfs: WardenNfsTenantSettingsRequest | None = None
    smb: WardenSmbTenantSettingsRequest | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON body the server expects; unset (None) fields are left out."""
        body: dict[str, Any] = {}
        if self.nfs is not None:
            body["nfs"] = self.nfs.to_wire()
        if self.smb is not None:
            body["smb"] = self.smb.to_wire()
        return body


@dataclass
class WardenClientCertificateRequest(_WireRequest):
    """Register (``certificate_pem`` required: a certificate only, never a private key) or update (``name`` and
    ``active`` only) a client certificate. ``name`` defaults to the subject's common name."""

    name: str | None = None
    certificate_pem: str | None = None
    active: bool | None = None


@dataclass
class WardenKerberosRealmRequest(_WireRequest):
    """Create or update a Kerberos realm. ``realm`` is required on create and cannot change; ``mapping_domain`` is
    needed for ``nameAtDomain``; at most 16 ``kdcs``."""

    realm: str | None = None
    kdcs: list[str] | None = None
    mapping_rule: WardenPrincipalMappingRule | str | None = None
    mapping_domain: str | None = None
    active: bool | None = None


@dataclass
class WardenKerberosPrincipalMapRequest(_WireRequest):
    """Map a Kerberos principal (without its realm) to a user."""

    principal: str | None = None
    user_id: str | None = None
