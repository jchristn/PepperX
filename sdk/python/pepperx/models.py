"""Typed models mirroring the PepperX wire contracts."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Generic, TypeVar

from .analytics import ANALYTICS_SETTINGS_UPDATE_FIELDS, AnalyticsSettings
from .keys import key_from_wire

T = TypeVar("T")


class ApiError(str, Enum):
    """Machine-readable error classification returned by the server."""

    BAD_REQUEST = "BadRequest"
    NOT_FOUND = "NotFound"
    CONFLICT = "Conflict"
    NOT_EMPTY = "NotEmpty"
    TOO_LARGE = "TooLarge"
    DELETING = "Deleting"
    NOT_IMPLEMENTED = "NotImplemented"
    INTERNAL_ERROR = "InternalError"
    INSUFFICIENT_STORAGE = "InsufficientStorage"
    NOT_SUPPORTED_IN_MODE = "NotSupportedInMode"
    DATA_LOSS_CONFIRMATION_REQUIRED = "DataLossConfirmationRequired"
    INVALID_VALUE_ENVELOPE = "InvalidValueEnvelope"
    COMMAND_ERROR = "CommandError"
    COMMAND_NOT_ALLOWED = "CommandNotAllowed"
    NOT_AUTHORIZED = "NotAuthorized"
    FORBIDDEN = "Forbidden"
    TOO_MANY_REQUESTS = "TooManyRequests"
    INVALID_VERSIONING_TRANSITION = "InvalidVersioningTransition"
    NO_SUCH_VERSION = "NoSuchVersion"
    METHOD_NOT_ALLOWED = "MethodNotAllowed"
    PRECONDITION_FAILED = "PreconditionFailed"

    @staticmethod
    def parse(value: str | None) -> ApiError:
        """Parse a server classification, falling back to ``INTERNAL_ERROR`` for unknown values."""
        try:
            return ApiError(value) if value else ApiError.INTERNAL_ERROR
        except ValueError:
            return ApiError.INTERNAL_ERROR


class ValueType(str, Enum):
    """The type of value a key holds."""

    STRING = "String"
    HASH = "Hash"
    LIST = "List"
    SET = "Set"
    SORTED_SET = "SortedSet"
    STREAM = "Stream"
    JSON = "Json"
    BLOOM_FILTER = "BloomFilter"
    CUCKOO_FILTER = "CuckooFilter"
    COUNT_MIN_SKETCH = "CountMinSketch"
    TOP_K = "TopK"
    T_DIGEST = "TDigest"
    TIME_SERIES = "TimeSeries"
    VECTOR_SET = "VectorSet"

    @staticmethod
    def parse(value: str | None, default: ValueType | None = None) -> ValueType:
        """Parse a value type name, returning ``default`` (``STRING`` when not given) when unknown."""
        try:
            return ValueType(value) if value else (default or ValueType.STRING)
        except ValueError:
            return default or ValueType.STRING


class ServerMode(str, Enum):
    """How a node stores data: ``DURABLE`` (PostgreSQL and extent files) or ``MEMORY`` (process memory only)."""

    DURABLE = "Durable"
    MEMORY = "Memory"


class BackupState(str, Enum):
    """The state of a backup."""

    CREATING = "Creating"
    COMPLETED = "Completed"
    FAILED = "Failed"


class EnumerationOrder(str, Enum):
    """Sort ordering for an enumeration result set."""

    CREATED_ASCENDING = "CreatedAscending"
    CREATED_DESCENDING = "CreatedDescending"
    KEY_ASCENDING = "KeyAscending"
    KEY_DESCENDING = "KeyDescending"


class ExpiryCondition(str, Enum):
    """When an expiry update applies, relative to the object's current expiry.

    An object without an expiry counts as expiring at infinity: ``IF_GREATER`` never applies to it
    and ``IF_LESS`` always does.
    """

    ALWAYS = "Always"
    IF_NO_EXPIRY = "IfNoExpiry"
    IF_HAS_EXPIRY = "IfHasExpiry"
    IF_GREATER = "IfGreater"
    IF_LESS = "IfLess"


class VersioningState(str, Enum):
    """A container's versioning state.

    ``UNVERSIONED`` is the default. Once ``ENABLED``, a container can be ``SUSPENDED`` but never returned
    to ``UNVERSIONED``.
    """

    UNVERSIONED = "Unversioned"
    ENABLED = "Enabled"
    SUSPENDED = "Suspended"

    @staticmethod
    def parse(value: str | None) -> VersioningState:
        """Parse a state name case-insensitively, returning ``UNVERSIONED`` when absent or unknown."""
        for state in VersioningState:
            if value and state.value.lower() == value.lower():
                return state
        return VersioningState.UNVERSIONED


NULL_VERSION_ID = "null"
"""The version ID of a null version: an object written while its container was unversioned or suspended."""


class ChecksumAlgorithm(str, Enum):
    """The algorithm of an object's stored checksum (``ObjectMetadata.checksum_algorithm``)."""

    CRC32 = "Crc32"
    CRC32C = "Crc32c"
    CRC64NVME = "Crc64Nvme"
    SHA1 = "Sha1"
    SHA256 = "Sha256"


class ChecksumType(str, Enum):
    """Whether a stored checksum covers the whole object or combines per-part checksums (``-N`` suffix)."""

    FULL_OBJECT = "FullObject"
    COMPOSITE = "Composite"


def _parse_lenient(enum: type[Enum], value: Any) -> Any:
    """Parse a server enum value case-insensitively; an unknown value stays its string, an absent one is None."""
    if not isinstance(value, str) or not value:
        return None
    for member in enum:
        if str(member.value).lower() == value.lower():
            return member
    return value


class ObjectEventType(str, Enum):
    """The kind of change an :class:`ObjectEvent` describes."""

    WRITTEN = "Written"
    METADATA_UPDATED = "MetadataUpdated"
    DELETED = "Deleted"
    EXPIRY_CHANGED = "ExpiryChanged"
    EXPIRED = "Expired"
    MODIFIED = "Modified"


_EVENT_TYPE_VALUES = {t.value for t in ObjectEventType}


def _parse_event_type(value: str | None) -> ObjectEventType | str:
    """Parse an event type, keeping unknown values as their string."""
    if not value:
        return ObjectEventType.WRITTEN
    return ObjectEventType(value) if value in _EVENT_TYPE_VALUES else value


def _parse_datetime(value: str | None) -> datetime:
    """Parse an ISO-8601 timestamp from the server, tolerating a trailing Z."""
    if not value:
        return datetime.min
    text = value.replace("Z", "+00:00")
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return datetime.min


def _parse_optional_datetime(value: str | None) -> datetime | None:
    """Parse an optional ISO-8601 timestamp, returning None when absent or unparseable."""
    if not value:
        return None
    parsed = _parse_datetime(value)
    return None if parsed == datetime.min else parsed


def format_expiry(value: datetime | str) -> str:
    """Format an absolute expiry for the wire.

    Strings pass through unchanged. A naive :class:`~datetime.datetime` is taken to be UTC; an aware
    one is converted to UTC.
    """
    if isinstance(value, str):
        return value
    if value.tzinfo is None:
        value = value.replace(tzinfo=timezone.utc)
    return value.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


@dataclass
class EnumerationQuery:
    """Query parameters for paginated, filtered enumeration of containers or objects.

    ``labels`` and ``tags`` both use AND semantics: every label listed must be present, and every
    tag key must be present with the given value.
    """

    max_results: int = 100
    skip: int = 0
    continuation_token: str | None = None
    ordering: EnumerationOrder = EnumerationOrder.CREATED_DESCENDING
    prefix: str | None = None
    suffix: str | None = None
    created_after_utc: datetime | None = None
    created_before_utc: datetime | None = None
    labels: list[str] | None = None
    tags: dict[str, str] | None = None
    case_insensitive: bool = False
    containers: list[str] | None = None
    value_types: list[ValueType] | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {
            "MaxResults": max(1, min(self.max_results, 1000)),
            "Skip": self.skip,
            "Ordering": self.ordering.value,
            "CaseInsensitive": self.case_insensitive,
        }
        if self.continuation_token is not None:
            body["ContinuationToken"] = self.continuation_token
        if self.prefix is not None:
            body["Prefix"] = self.prefix
        if self.suffix is not None:
            body["Suffix"] = self.suffix
        if self.created_after_utc is not None:
            body["CreatedAfterUtc"] = self.created_after_utc.isoformat()
        if self.created_before_utc is not None:
            body["CreatedBeforeUtc"] = self.created_before_utc.isoformat()
        if self.labels:
            body["Labels"] = self.labels
        if self.tags:
            body["Tags"] = self.tags
        if self.containers:
            body["Containers"] = self.containers
        if self.value_types:
            body["ValueTypes"] = [ValueType(t).value for t in self.value_types]
        return body


@dataclass
class Container:
    """A container: the top-level scope that holds objects."""

    id: str = ""
    name: str = ""
    tags: dict[str, str] = field(default_factory=dict)
    object_count: int = 0
    total_bytes: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    default_ttl_seconds: int | None = None
    versioning_state: VersioningState = VersioningState.UNVERSIONED
    noncurrent_version_expiration_days: int | None = None
    newer_noncurrent_versions: int | None = None
    expired_object_delete_marker_cleanup: bool = False
    noncurrent_version_count: int = 0
    noncurrent_bytes: int = 0
    delete_marker_count: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Container:
        """Build from the server's JSON representation."""
        return Container(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            tags=data.get("Tags") or {},
            object_count=data.get("ObjectCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
            default_ttl_seconds=data.get("DefaultTtlSeconds"),
            versioning_state=VersioningState.parse(data.get("VersioningState")),
            noncurrent_version_expiration_days=data.get("NoncurrentVersionExpirationDays"),
            newer_noncurrent_versions=data.get("NewerNoncurrentVersions"),
            expired_object_delete_marker_cleanup=data.get("ExpiredObjectDeleteMarkerCleanup", False),
            noncurrent_version_count=data.get("NoncurrentVersionCount", 0),
            noncurrent_bytes=data.get("NoncurrentBytes", 0),
            delete_marker_count=data.get("DeleteMarkerCount", 0),
        )


@dataclass
class ObjectMetadata:
    """Metadata for a stored object.

    ``key`` is the key as text, or None when the key is not valid UTF-8; ``key_bytes`` always holds
    the exact bytes (``KeyBase64`` on the wire). Pass ``key_bytes`` back to address the object.

    ``metadata_object`` holds the freeform JSON attached to the object. Listings omit it for
    performance; read an object's metadata directly to retrieve it. ``expires_utc`` is None when the
    object never expires.

    ``version_id`` is the version's ID (``"null"`` for a null version); ``is_latest`` and
    ``is_delete_marker`` describe it within its key's versions, and ``noncurrent_since_utc`` is when it
    stopped being current (None for the current version).

    A string carries the per-object attributes S3 calls ``x-amz-meta-*`` and the content headers:
    ``user_metadata`` (names lowercase), ``content_disposition``, ``content_encoding``,
    ``content_language``, ``cache_control``, and ``expires_header`` (the stored ``Expires`` header
    text, not the object's expiry ``expires_utc``); each is empty or None when unset. ``checksum_algorithm``,
    ``checksum_value`` (base64; a composite one ends ``-N``), and ``checksum_type`` describe the stored
    checksum, and ``part_count`` the number of parts of an S3 multipart object (None otherwise). An
    algorithm or type the SDK does not know stays its string. ``etag`` is the S3 ETag of a multipart
    object, without quotes.
    """

    key: str | None = ""
    key_bytes: bytes | None = None
    extent_id: str = ""
    container_id: str = ""
    container_name: str | None = None
    size_bytes: int = 0
    sha256: str = ""
    content_type: str | None = None
    labels: list[str] = field(default_factory=list)
    tags: dict[str, str] = field(default_factory=dict)
    metadata_object: Any | None = None
    has_metadata_object: bool = False
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    expires_utc: datetime | None = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    member_bytes: int = 0
    encoding_hint: str | None = None
    md5: str | None = None
    etag: str | None = None
    version_id: str = NULL_VERSION_ID
    is_delete_marker: bool = False
    is_latest: bool = False
    version_sequence: int = 0
    noncurrent_since_utc: datetime | None = None
    user_metadata: dict[str, str] = field(default_factory=dict)
    content_disposition: str | None = None
    content_encoding: str | None = None
    content_language: str | None = None
    cache_control: str | None = None
    expires_header: str | None = None
    checksum_algorithm: ChecksumAlgorithm | str | None = None
    checksum_value: str | None = None
    checksum_type: ChecksumType | str | None = None
    part_count: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectMetadata:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return ObjectMetadata(
            key=key,
            key_bytes=key_bytes,
            extent_id=data.get("ExtentId", ""),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName"),
            size_bytes=data.get("SizeBytes", 0),
            sha256=data.get("Sha256", ""),
            content_type=data.get("ContentType"),
            labels=data.get("Labels") or [],
            tags=data.get("Tags") or {},
            metadata_object=data.get("Object"),
            has_metadata_object=data.get("HasMetadataObject", False),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            value_type=ValueType.parse(data.get("ValueType")),
            version=data.get("Version", 0),
            member_count=data.get("MemberCount", 0),
            member_bytes=data.get("MemberBytes", 0),
            encoding_hint=data.get("EncodingHint"),
            md5=data.get("Md5"),
            etag=data.get("Etag"),
            version_id=data.get("VersionId") or NULL_VERSION_ID,
            is_delete_marker=data.get("IsDeleteMarker", False),
            is_latest=data.get("IsLatest", False),
            version_sequence=data.get("VersionSequence", 0),
            noncurrent_since_utc=_parse_optional_datetime(data.get("NoncurrentSinceUtc")),
            user_metadata=dict(data.get("UserMetadata") or {}),
            content_disposition=data.get("ContentDisposition"),
            content_encoding=data.get("ContentEncoding"),
            content_language=data.get("ContentLanguage"),
            cache_control=data.get("CacheControl"),
            expires_header=data.get("ExpiresHeader"),
            checksum_algorithm=_parse_lenient(ChecksumAlgorithm, data.get("ChecksumAlgorithm")),
            checksum_value=data.get("ChecksumValue"),
            checksum_type=_parse_lenient(ChecksumType, data.get("ChecksumType")),
            part_count=data.get("PartCount"),
        )


@dataclass
class ObjectWriteResult:
    """The result of writing (creating or replacing) an object. ``version_id`` is the version the write
    created (``"null"`` in an unversioned or suspended container)."""

    extent_id: str = ""
    key: str | None = ""
    key_bytes: bytes | None = None
    container_id: str = ""
    size_bytes: int = 0
    sha256: str = ""
    content_type: str | None = None
    replaced: bool = False
    expires_utc: datetime | None = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    deleted: bool = False
    md5: str | None = None
    version_id: str = NULL_VERSION_ID

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectWriteResult:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return ObjectWriteResult(
            extent_id=data.get("ExtentId", ""),
            key=key,
            key_bytes=key_bytes,
            container_id=data.get("ContainerId", ""),
            size_bytes=data.get("SizeBytes", 0),
            sha256=data.get("Sha256", ""),
            content_type=data.get("ContentType"),
            replaced=data.get("Replaced", False),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            value_type=ValueType.parse(data.get("ValueType")),
            version=data.get("Version", 0),
            member_count=data.get("MemberCount", 0),
            deleted=data.get("Deleted", False),
            md5=data.get("Md5"),
            version_id=data.get("VersionId") or NULL_VERSION_ID,
        )


@dataclass
class ObjectReadResult:
    """An object's payload plus the identifying headers the server returned. ``version_id`` is the
    version read (``x-pepperx-version-id``), or None when the server did not name one."""

    data: bytes = b""
    content_type: str | None = None
    extent_id: str | None = None
    sha256: str | None = None
    has_metadata_object: bool = False
    expires_utc: datetime | None = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    version_id: str | None = None
    etag: str | None = None
    """The object's ETag, quoted, as REST sends it (the value S3 reports), or None when not reported."""
    last_modified_utc: datetime | None = None
    """The time of the object's last write, from REST's ``Last-Modified`` (whole seconds, UTC), or None."""
    user_metadata: dict[str, str] = field(default_factory=dict)
    """User metadata (S3 ``x-amz-meta-*``), names lowercase. Over REST it comes from the ``x-pepperx-user-<name>``
    headers, where the server sends a non-ASCII value RFC 2047 encoded and the client decodes it, so it is exact."""
    content_disposition: str | None = None
    content_encoding: str | None = None
    """The stored ``Content-Encoding`` label. ``data`` is always the bytes as stored: the SDK never decodes them."""
    content_language: str | None = None
    cache_control: str | None = None
    expires_header: str | None = None
    """The stored ``Expires`` header text, kept as the raw string (not the object's expiry, ``expires_utc``)."""
    not_modified: bool = False
    """True when a conditional read (``if_none_match`` or ``if_modified_since``) answered ``304 Not Modified``: ``data``
    is empty and only ``etag``, ``last_modified_utc``, and ``version_id`` are filled."""


@dataclass
class UpdateExpiryRequest:
    """A request to set, extend, shorten, or clear an object's expiry.

    Set at most one of ``ttl_seconds`` and ``expires_utc``; setting neither clears the expiry so the
    object never expires. A non-positive TTL or a past timestamp expires the object immediately.
    """

    ttl_seconds: int | None = None
    expires_utc: datetime | str | None = None
    condition: ExpiryCondition = ExpiryCondition.ALWAYS

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"Condition": ExpiryCondition(self.condition).value}
        if self.ttl_seconds is not None:
            body["TtlSeconds"] = self.ttl_seconds
        if self.expires_utc is not None:
            body["ExpiresUtc"] = format_expiry(self.expires_utc)
        return body


@dataclass
class ObjectExpiryResult:
    """The outcome of an expiry update.

    ``applied`` is False when the condition was not met, in which case the expiry is unchanged.
    """

    container_name: str = ""
    key: str | None = ""
    key_bytes: bytes | None = None
    extent_id: str = ""
    applied: bool = False
    previous_expires_utc: datetime | None = None
    expires_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectExpiryResult:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return ObjectExpiryResult(
            container_name=data.get("ContainerName", ""),
            key=key,
            key_bytes=key_bytes,
            extent_id=data.get("ExtentId", ""),
            applied=data.get("Applied", False),
            previous_expires_utc=_parse_optional_datetime(data.get("PreviousExpiresUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
        )


@dataclass
class ObjectEventFilter:
    """Selects which object events a subscription receives. Every field is optional.

    ``containers`` limits events to the named containers, ``key_prefix`` to keys with that prefix,
    and ``event_types`` to the listed kinds. An empty filter matches every event.
    """

    containers: list[str] | None = None
    key_prefix: str | None = None
    event_types: list[ObjectEventType] | None = None
    value_types: list[ValueType] | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {}
        if self.containers:
            body["Containers"] = self.containers
        if self.key_prefix:
            body["KeyPrefix"] = self.key_prefix
        if self.event_types:
            body["EventTypes"] = [ObjectEventType(t).value for t in self.event_types]
        if self.value_types:
            body["ValueTypes"] = [ValueType(t).value for t in self.value_types]
        return body

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectEventFilter:
        """Build from the server's JSON representation."""
        event_types = data.get("EventTypes")
        value_types = data.get("ValueTypes")
        return ObjectEventFilter(
            containers=data.get("Containers"),
            key_prefix=data.get("KeyPrefix"),
            event_types=[ObjectEventType(t) for t in event_types if t in _EVENT_TYPE_VALUES] if event_types else None,
            value_types=[ValueType.parse(t) for t in value_types] if value_types else None,
        )


@dataclass
class Subscription:
    """An active notification subscription on a WebSocket connection."""

    subscription_id: str = ""
    filter: ObjectEventFilter = field(default_factory=ObjectEventFilter)
    cluster_wide: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Subscription:
        """Build from the server's JSON representation."""
        return Subscription(
            subscription_id=data.get("SubscriptionId", ""),
            filter=ObjectEventFilter.from_wire(data.get("Filter") or {}),
            cluster_wide=data.get("ClusterWide", False),
        )


@dataclass
class ObjectEvent:
    """A change to an object, pushed to matching subscriptions.

    ``event_type`` is ``MODIFIED`` when a data-type command changed a structured value in place, in
    which case ``command`` names it (for example ``hset``). An event type this SDK does not know is
    kept as its string.
    """

    event_id: str = ""
    event_type: ObjectEventType | str = ObjectEventType.WRITTEN
    container_id: str = ""
    container_name: str = ""
    key: str | None = ""
    key_bytes: bytes | None = None
    extent_id: str | None = None
    size_bytes: int | None = None
    expires_utc: datetime | None = None
    node_id: str = ""
    timestamp_utc: datetime = field(default_factory=lambda: datetime.min)
    value_type: ValueType | None = None
    command: str | None = None
    version: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectEvent:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return ObjectEvent(
            event_id=data.get("EventId", ""),
            event_type=_parse_event_type(data.get("EventType")),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            key=key,
            key_bytes=key_bytes,
            extent_id=data.get("ExtentId"),
            size_bytes=data.get("SizeBytes"),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            node_id=data.get("NodeId", ""),
            timestamp_utc=_parse_datetime(data.get("TimestampUtc")),
            value_type=ValueType.parse(data.get("ValueType")) if data.get("ValueType") else None,
            command=data.get("Command"),
            version=data.get("Version"),
        )


@dataclass
class ObjectNotification:
    """A server-pushed notification carrying one :class:`ObjectEvent` for a subscription."""

    subscription_id: str = ""
    event: ObjectEvent = field(default_factory=ObjectEvent)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectNotification:
        """Build from the server's JSON representation."""
        return ObjectNotification(
            subscription_id=data.get("SubscriptionId", ""),
            event=ObjectEvent.from_wire(data.get("Event") or {}),
        )


@dataclass
class OverflowNotification:
    """A server-pushed notice that a subscription fell behind and events were dropped.

    Delivery is at-most-once with no replay, so resynchronize (for example by re-listing) on receipt.
    """

    subscription_id: str = ""
    dropped_events: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> OverflowNotification:
        """Build from the server's JSON representation."""
        return OverflowNotification(
            subscription_id=data.get("SubscriptionId", ""),
            dropped_events=data.get("DroppedEvents", 0),
        )


@dataclass
class EnumerationResult(Generic[T]):
    """A page of enumeration results."""

    success: bool = True
    max_results: int = 100
    continuation_token: str | None = None
    end_of_results: bool = True
    total_records: int = 0
    records_remaining: int = 0
    objects: list[T] = field(default_factory=list)


@dataclass
class ContainerStatistics:
    """Per-container rollup within a statistics response."""

    id: str = ""
    name: str = ""
    object_count: int = 0
    total_bytes: int = 0
    noncurrent_version_count: int = 0
    noncurrent_bytes: int = 0
    delete_marker_count: int = 0


@dataclass
class Node:
    """A cluster node and its liveness."""

    id: str = ""
    hostname: str | None = None
    heartbeat_age_seconds: float = 0.0
    is_alive: bool = True

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Node:
        """Build from the server's JSON representation."""
        return Node(
            id=data.get("Id", ""),
            hostname=data.get("Hostname"),
            heartbeat_age_seconds=data.get("HeartbeatAgeSeconds", 0.0),
            is_alive=data.get("IsAlive", True),
        )


@dataclass
class Statistics:
    """Aggregate statistics across containers, storage, database, and cluster nodes."""

    container_count: int = 0
    object_count: int = 0
    total_bytes: int = 0
    containers: list[ContainerStatistics] = field(default_factory=list)
    storage_total_bytes: int = 0
    storage_free_bytes: int = 0
    database_size_bytes: int = 0
    nodes: list[Node] = field(default_factory=list)
    mode: ServerMode = ServerMode.DURABLE
    memory: MemoryStatistics | None = None
    backups: BackupStatistics | None = None
    keys_by_type: dict[str, int] = field(default_factory=dict)
    snapshots: SnapshotStatistics | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Statistics:
        """Build from the server's JSON representation."""
        return Statistics(
            container_count=data.get("ContainerCount", 0),
            object_count=data.get("ObjectCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            containers=[
                ContainerStatistics(
                    id=c.get("Id", ""),
                    name=c.get("Name", ""),
                    object_count=c.get("ObjectCount", 0),
                    total_bytes=c.get("TotalBytes", 0),
                    noncurrent_version_count=c.get("NoncurrentVersionCount", 0),
                    noncurrent_bytes=c.get("NoncurrentBytes", 0),
                    delete_marker_count=c.get("DeleteMarkerCount", 0),
                )
                for c in (data.get("Containers") or [])
            ],
            storage_total_bytes=data.get("StorageTotalBytes", 0),
            storage_free_bytes=data.get("StorageFreeBytes", 0),
            database_size_bytes=data.get("DatabaseSizeBytes", 0),
            nodes=[Node.from_wire(n) for n in (data.get("Nodes") or [])],
            mode=_parse_mode(data.get("Mode")),
            memory=MemoryStatistics.from_wire(data["Memory"]) if data.get("Memory") else None,
            backups=BackupStatistics.from_wire(data["Backups"]) if data.get("Backups") else None,
            keys_by_type=dict(data.get("KeysByType") or {}),
            snapshots=SnapshotStatistics.from_wire(data["Snapshots"]) if data.get("Snapshots") else None,
        )


def _parse_mode(value: str | None) -> ServerMode:
    """Parse a server mode, defaulting to Durable."""
    try:
        return ServerMode(value) if value else ServerMode.DURABLE
    except ValueError:
        return ServerMode.DURABLE


@dataclass
class HealthInfo:
    """A node's health report, including the mode it runs in."""

    status: str = ""
    product: str = ""
    version: str = ""
    mode: ServerMode = ServerMode.DURABLE

    @staticmethod
    def from_wire(data: dict[str, Any]) -> HealthInfo:
        """Build from the server's JSON representation."""
        return HealthInfo(
            status=data.get("Status", ""),
            product=data.get("Product") or data.get("Name", ""),
            version=data.get("Version", ""),
            mode=_parse_mode(data.get("Mode")),
        )


@dataclass
class MemoryStatistics:
    """Memory accounting for a Memory-mode node.

    A Durable node answers ``GET /v1.0/admin/memory`` with ``applicable`` False and zero counters:
    Durable mode has no memory limit.
    """

    applicable: bool = True
    mode: str | None = None
    max_memory_bytes: int = 0
    used_bytes: int = 0
    entry_bytes: int = 0
    staged_bytes: int = 0
    used_memory_rss_bytes: int = 0
    bytes_by_type: dict[str, int] = field(default_factory=dict)
    eviction_policy: str = ""
    eviction_sample_size: int = 0
    max_object_bytes: int = 0
    active_expiry_interval_ms: int = 0
    active_expiry_sample_size: int = 0
    lock_stripes: int = 0
    keys_by_type: dict[str, int] = field(default_factory=dict)
    containers: list[MemoryContainerUsage] = field(default_factory=list)
    request_history_entries: int = 0
    request_history_capacity: int = 0
    eviction_passes: int = 0
    active_expiry_passes: int = 0
    keys: int = 0
    expiring_keys: int = 0
    evicted_keys: int = 0
    evicted_bytes: int = 0
    expired_keys: int = 0
    expired_fields: int = 0
    oom_rejections: int = 0
    keyspace_hits: int = 0
    keyspace_misses: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> MemoryStatistics:
        """Build from the server's JSON representation."""
        return MemoryStatistics(
            applicable=bool(data.get("Applicable", True)),
            mode=data.get("Mode"),
            max_memory_bytes=data.get("MaxMemoryBytes", 0),
            used_bytes=data.get("UsedBytes", 0),
            entry_bytes=data.get("EntryBytes", 0),
            staged_bytes=data.get("StagedBytes", 0),
            used_memory_rss_bytes=data.get("UsedMemoryRssBytes", 0),
            bytes_by_type=dict(data.get("BytesByType") or {}),
            eviction_policy=data.get("EvictionPolicy", ""),
            eviction_sample_size=data.get("EvictionSampleSize", 0),
            max_object_bytes=data.get("MaxObjectBytes", 0),
            active_expiry_interval_ms=data.get("ActiveExpiryIntervalMs", 0),
            active_expiry_sample_size=data.get("ActiveExpirySampleSize", 0),
            lock_stripes=data.get("LockStripes", 0),
            keys_by_type=dict(data.get("KeysByType") or {}),
            containers=[
                MemoryContainerUsage.from_wire(c) for c in (data.get("Containers") or []) if isinstance(c, dict)
            ],
            request_history_entries=data.get("RequestHistoryEntries", 0),
            request_history_capacity=data.get("RequestHistoryCapacity", 0),
            eviction_passes=data.get("EvictionPasses", 0),
            active_expiry_passes=data.get("ActiveExpiryPasses", 0),
            keys=data.get("Keys", 0),
            expiring_keys=data.get("ExpiringKeys", 0),
            evicted_keys=data.get("EvictedKeys", 0),
            evicted_bytes=data.get("EvictedBytes", 0),
            expired_keys=data.get("ExpiredKeys", 0),
            expired_fields=data.get("ExpiredFields", 0),
            oom_rejections=data.get("OomRejections", 0),
            keyspace_hits=data.get("KeyspaceHits", 0),
            keyspace_misses=data.get("KeyspaceMisses", 0),
        )


@dataclass
class BackupStatistics:
    """Backup and extent-reference counters. ``applicable`` is False on a Memory-mode node."""

    applicable: bool = True
    backup_count: int = 0
    completed_backups: int = 0
    last_backup_utc: datetime | None = None
    referenced_extents: int = 0
    retained_extents: int = 0
    retained_bytes: int = 0
    pending_extents: int = 0
    snapshot_extents: int = 0
    unreferenced_files: int = 0
    unreferenced_bytes: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> BackupStatistics:
        """Build from the server's JSON representation."""
        return BackupStatistics(
            applicable=data.get("Applicable", True),
            backup_count=data.get("BackupCount", 0),
            completed_backups=data.get("CompletedBackups", 0),
            last_backup_utc=_parse_optional_datetime(data.get("LastBackupUtc")),
            referenced_extents=data.get("ReferencedExtents", 0),
            retained_extents=data.get("RetainedExtents", 0),
            retained_bytes=data.get("RetainedBytes", 0),
            pending_extents=data.get("PendingExtents", 0),
            snapshot_extents=data.get("SnapshotExtents", 0),
            unreferenced_files=data.get("UnreferencedFiles", 0),
            unreferenced_bytes=data.get("UnreferencedBytes", 0),
        )


@dataclass
class TopKeyEntry:
    """One of the largest keys on a Memory-mode node."""

    container_name: str = ""
    key: str | None = ""
    key_bytes: bytes | None = None
    value_type: ValueType = ValueType.STRING
    bytes: int = 0
    member_count: int = 0
    expires_utc: datetime | None = None
    idle_seconds: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> TopKeyEntry:
        """Build from the server's JSON representation (field names accepted leniently)."""
        key, key_bytes = key_from_wire(data)
        size = data.get("AccountedBytes")
        if size is None:
            size = data.get("Bytes")
        if size is None:
            size = data.get("SizeBytes")
        if size is None:
            size = data.get("MemoryBytes", 0)
        return TopKeyEntry(
            container_name=data.get("ContainerName") or data.get("Container") or "",
            key=key,
            key_bytes=key_bytes,
            value_type=ValueType.parse(data.get("ValueType")),
            bytes=int(size or 0),
            member_count=data.get("MemberCount", 0),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            idle_seconds=data.get("IdleSeconds", 0),
        )


@dataclass
class TopKeysResponse:
    """The largest keys on a Memory-mode node, largest first.

    A Durable node answers ``GET /v1.0/admin/memory/top-keys`` with ``applicable`` False and no keys.
    """

    keys: list[TopKeyEntry] = field(default_factory=list)
    applicable: bool = True
    mode: str | None = None
    keys_scanned: int = 0

    @staticmethod
    def from_wire(data: Any) -> TopKeysResponse:
        """Build from the server's JSON: an object with ``Keys`` or ``Objects``, or a bare array."""
        result = TopKeysResponse()
        if isinstance(data, list):
            items = data
        elif isinstance(data, dict):
            items = data.get("Keys") or data.get("Objects") or []
            result.applicable = bool(data.get("Applicable", True))
            result.mode = data.get("Mode")
            result.keys_scanned = data.get("KeysScanned", 0)
        else:
            items = []
        result.keys = [TopKeyEntry.from_wire(i) for i in items if isinstance(i, dict)]
        return result


@dataclass
class Backup:
    """A backup of one container (``scope`` ``Container``) or of the whole node (``Node``).

    A backup copies no payload: it references the extents of every object at one point in time.
    """

    id: str = ""
    name: str = ""
    scope: str = "Node"
    container_id: str | None = None
    container_name: str | None = None
    state: BackupState | str = BackupState.CREATING
    node_id: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    completed_utc: datetime | None = None
    expires_utc: datetime | None = None
    object_count: int = 0
    total_bytes: int = 0
    extent_count: int = 0
    planned_objects: int = 0
    processed_objects: int = 0
    progress: float = 0.0
    export_location: str | None = None
    error: str | None = None
    last_update_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Backup:
        """Build from the server's JSON representation."""
        state_text = data.get("State") or BackupState.CREATING.value
        try:
            state: BackupState | str = BackupState(state_text)
        except ValueError:
            state = state_text
        return Backup(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            scope=data.get("Scope", "Node"),
            container_id=data.get("ContainerId"),
            container_name=data.get("ContainerName"),
            state=state,
            node_id=data.get("NodeId"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            object_count=data.get("ObjectCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            extent_count=data.get("ExtentCount", 0),
            planned_objects=data.get("PlannedObjects", 0),
            processed_objects=data.get("ProcessedObjects", 0),
            progress=float(data.get("Progress", 0) or 0),
            export_location=data.get("ExportLocation"),
            error=data.get("Error"),
            last_update_utc=_parse_optional_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class BackupCreateRequest:
    """A backup request. Every field is optional; without ``container`` the whole node is backed up."""

    name: str | None = None
    container: str | None = None
    retention_days: int | None = None
    include_versions: bool = False
    """Also back up noncurrent versions and delete markers of versioned containers."""

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {}
        if self.name is not None:
            body["Name"] = self.name
        if self.container is not None:
            body["Container"] = self.container
        if self.retention_days is not None:
            body["RetentionDays"] = self.retention_days
        if self.include_versions:
            body["IncludeVersions"] = True
        return body


@dataclass
class BackupRestoreRequest:
    """A restore request: into the original containers, or into ``target_container``."""

    target_container: str | None = None
    source_container: str | None = None
    clear_target: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"ClearTarget": self.clear_target}
        if self.target_container is not None:
            body["TargetContainer"] = self.target_container
        if self.source_container is not None:
            body["SourceContainer"] = self.source_container
        return body


@dataclass
class BackupRestoreResult:
    """The outcome of restoring a backup."""

    backup_id: str = ""
    objects_restored: int = 0
    structured_restored: int = 0
    expired_skipped: int = 0
    failed: int = 0
    bytes_restored: int = 0
    registered: bool = False
    containers: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    duration_ms: float = 0.0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> BackupRestoreResult:
        """Build from the server's JSON representation."""
        return BackupRestoreResult(
            backup_id=data.get("BackupId", ""),
            objects_restored=data.get("ObjectsRestored", 0),
            structured_restored=data.get("StructuredRestored", 0),
            expired_skipped=data.get("ExpiredSkipped", 0),
            failed=data.get("Failed", 0),
            bytes_restored=data.get("BytesRestored", 0),
            registered=data.get("Registered", False),
            containers=list(data.get("Containers") or []),
            warnings=list(data.get("Warnings") or []),
            duration_ms=float(data.get("DurationMs", 0) or 0),
        )


@dataclass
class MemoryContainerUsage:
    """Memory used by one container on a Memory-mode node (``MemoryStatistics.containers``)."""

    name: str = ""
    resp_database_index: int | None = None
    keys: int = 0
    accounted_bytes: int = 0
    keys_by_type: dict[str, int] = field(default_factory=dict)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> MemoryContainerUsage:
        """Build from the server's JSON representation."""
        return MemoryContainerUsage(
            name=data.get("Name", ""),
            resp_database_index=data.get("RespDatabaseIndex"),
            keys=data.get("Keys", 0),
            accounted_bytes=data.get("AccountedBytes", 0),
            keys_by_type=dict(data.get("KeysByType") or {}),
        )


@dataclass
class SnapshotStatistics:
    """Structured-value snapshot counters in statistics. ``applicable`` is False on a Memory-mode node."""

    applicable: bool = True
    delay_seconds: int = 0
    dirty: int = 0
    lag_seconds: float = 0.0
    max_lag_seconds: float = 0.0
    stale: int = 0
    written: int = 0
    skipped: int = 0
    superseded: int = 0
    failed: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotStatistics:
        """Build from the server's JSON representation."""
        return SnapshotStatistics(
            applicable=bool(data.get("Applicable", True)),
            delay_seconds=data.get("DelaySeconds", 0),
            dirty=data.get("Dirty", 0),
            lag_seconds=float(data.get("LagSeconds", 0) or 0),
            max_lag_seconds=float(data.get("MaxLagSeconds", 0) or 0),
            stale=data.get("Stale", 0),
            written=data.get("Written", 0),
            skipped=data.get("Skipped", 0),
            superseded=data.get("Superseded", 0),
            failed=data.get("Failed", 0),
        )


@dataclass
class ProtocolSettings:
    """One protocol listener in the settings response."""

    name: str = ""
    enabled: bool = False
    hostname: str = ""
    port: int = 0
    scheme: str = ""

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ProtocolSettings:
        """Build from the server's JSON representation."""
        return ProtocolSettings(
            name=data.get("Name", ""),
            enabled=bool(data.get("Enabled", False)),
            hostname=data.get("Hostname", ""),
            port=data.get("Port", 0),
            scheme=data.get("Scheme", ""),
        )


@dataclass
class MemorySettings:
    """The ``Memory`` block of the settings response: Memory-mode storage settings."""

    max_memory_bytes: int = 0
    eviction_policy: str = "noeviction"
    eviction_sample_size: int = 5
    max_object_bytes: int = 0
    active_expiry_interval_ms: int = 100
    active_expiry_sample_size: int = 20
    lock_stripes: int = 4096

    @staticmethod
    def from_wire(data: dict[str, Any]) -> MemorySettings:
        """Build from the server's JSON representation."""
        return MemorySettings(
            max_memory_bytes=data.get("MaxMemoryBytes", 0),
            eviction_policy=data.get("EvictionPolicy", "noeviction"),
            eviction_sample_size=data.get("EvictionSampleSize", 5),
            max_object_bytes=data.get("MaxObjectBytes", 0),
            active_expiry_interval_ms=data.get("ActiveExpiryIntervalMs", 100),
            active_expiry_sample_size=data.get("ActiveExpirySampleSize", 20),
            lock_stripes=data.get("LockStripes", 4096),
        )


@dataclass
class StructuredValueSettings:
    """The ``StructuredValues`` block of the settings response: limits and timing for structured values."""

    structured_snapshot_delay_seconds: int = 0
    max_structured_write_bytes: int = 0
    max_render_members: int = 0
    max_json_document_bytes: int = 0
    vector_exact_scan_threshold: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StructuredValueSettings:
        """Build from the server's JSON representation."""
        return StructuredValueSettings(
            structured_snapshot_delay_seconds=data.get("StructuredSnapshotDelaySeconds", 0),
            max_structured_write_bytes=data.get("MaxStructuredWriteBytes", 0),
            max_render_members=data.get("MaxRenderMembers", 0),
            max_json_document_bytes=data.get("MaxJsonDocumentBytes", 0),
            vector_exact_scan_threshold=data.get("VectorExactScanThreshold", 0),
        )


@dataclass
class RespDataTypeSettings:
    """The ``RespDataTypes`` block of the settings response: RESP settings that concern data types."""

    notify_keyspace_events: str = ""
    max_transaction_commands: int = 0
    max_subscriptions_per_connection: int = 0
    pub_sub_output_buffer_bytes: int = 0
    stream_node_max_entries: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> RespDataTypeSettings:
        """Build from the server's JSON representation."""
        return RespDataTypeSettings(
            notify_keyspace_events=data.get("NotifyKeyspaceEvents", ""),
            max_transaction_commands=data.get("MaxTransactionCommands", 0),
            max_subscriptions_per_connection=data.get("MaxSubscriptionsPerConnection", 0),
            pub_sub_output_buffer_bytes=data.get("PubSubOutputBufferBytes", 0),
            stream_node_max_entries=data.get("StreamNodeMaxEntries", 0),
        )


@dataclass
class ScriptingSettings:
    """The ``Scripting`` block of the settings response: whether Lua scripts and functions run, where, and their
    limits. ``function_directory`` is read-only here: it is set in the settings file or the environment."""

    enabled: bool = False
    busy_reply_threshold_ms: int = 0
    max_duration_ms: int = 0
    max_memory_bytes: int = 0
    max_total_memory_bytes: int = 0
    max_concurrent: int = 0
    max_commands_per_script: int = 0
    max_script_bytes: int = 0
    max_reply_depth: int = 0
    max_cached_scripts: int = 0
    max_cache_bytes: int = 0
    allow_on_command_interface: bool = False
    allow_on_mcp: bool = False
    shared_path_enabled: bool = False
    function_directory: str = ""

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ScriptingSettings:
        """Build from the server's JSON representation."""
        return ScriptingSettings(
            enabled=data.get("Enabled", False),
            busy_reply_threshold_ms=data.get("BusyReplyThresholdMs", 0),
            max_duration_ms=data.get("MaxDurationMs", 0),
            max_memory_bytes=data.get("MaxMemoryBytes", 0),
            max_total_memory_bytes=data.get("MaxTotalMemoryBytes", 0),
            max_concurrent=data.get("MaxConcurrent", 0),
            max_commands_per_script=data.get("MaxCommandsPerScript", 0),
            max_script_bytes=data.get("MaxScriptBytes", 0),
            max_reply_depth=data.get("MaxReplyDepth", 0),
            max_cached_scripts=data.get("MaxCachedScripts", 0),
            max_cache_bytes=data.get("MaxCacheBytes", 0),
            allow_on_command_interface=data.get("AllowOnCommandInterface", False),
            allow_on_mcp=data.get("AllowOnMcp", False),
            shared_path_enabled=data.get("SharedPathEnabled", False),
            function_directory=data.get("FunctionDirectory") or "",
        )


@dataclass
class ServerSettings:
    """Node settings from ``GET`` and ``PUT /v1.0/admin/settings``.

    ``mode`` is the mode in the settings file, which applies at the next start. After an update,
    ``applied_live`` names the settings that took effect at once (by settings-file path, for example
    ``Storage.Memory.EvictionPolicy``), ``restart_required`` the ones that wait for the next start, and
    ``warnings`` carries only mode-switch data-loss notices.
    """

    protocols: list[ProtocolSettings] = field(default_factory=list)
    storage_driver: str = ""
    storage_directory: str | None = None
    verify_checksum_on_read: bool = False
    database_type: str = ""
    database_hostname: str = ""
    database_port: int = 0
    database_name: str = ""
    node_id: str = ""
    delete_coordination_mode: str = ""
    request_history_enabled: bool = False
    request_history_retention_days: int = 0
    request_history_max_request_body_bytes: int = 0
    request_history_max_response_body_bytes: int = 0
    request_history_memory_max_entries: int = 0
    log_minimum_severity: str = ""
    mode: ServerMode = ServerMode.DURABLE
    memory: MemorySettings = field(default_factory=MemorySettings)
    structured_values: StructuredValueSettings = field(default_factory=StructuredValueSettings)
    resp_data_types: RespDataTypeSettings = field(default_factory=RespDataTypeSettings)
    scripting: ScriptingSettings = field(default_factory=ScriptingSettings)
    analytics: AnalyticsSettings = field(default_factory=AnalyticsSettings)
    applied_live: list[str] = field(default_factory=list)
    restart_required: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ServerSettings:
        """Build from the server's JSON representation."""
        return ServerSettings(
            protocols=[ProtocolSettings.from_wire(p) for p in (data.get("Protocols") or []) if isinstance(p, dict)],
            storage_driver=data.get("StorageDriver", ""),
            storage_directory=data.get("StorageDirectory"),
            verify_checksum_on_read=bool(data.get("VerifyChecksumOnRead", False)),
            database_type=data.get("DatabaseType", ""),
            database_hostname=data.get("DatabaseHostname", ""),
            database_port=data.get("DatabasePort", 0),
            database_name=data.get("DatabaseName", ""),
            node_id=data.get("NodeId", ""),
            delete_coordination_mode=data.get("DeleteCoordinationMode", ""),
            request_history_enabled=bool(data.get("RequestHistoryEnabled", False)),
            request_history_retention_days=data.get("RequestHistoryRetentionDays", 0),
            request_history_max_request_body_bytes=data.get("RequestHistoryMaxRequestBodyBytes", 0),
            request_history_max_response_body_bytes=data.get("RequestHistoryMaxResponseBodyBytes", 0),
            request_history_memory_max_entries=data.get("RequestHistoryMemoryMaxEntries", 0),
            log_minimum_severity=data.get("LogMinimumSeverity", ""),
            mode=_parse_mode(data.get("Mode")),
            memory=MemorySettings.from_wire(data.get("Memory") or {}),
            structured_values=StructuredValueSettings.from_wire(data.get("StructuredValues") or {}),
            resp_data_types=RespDataTypeSettings.from_wire(data.get("RespDataTypes") or {}),
            scripting=ScriptingSettings.from_wire(data.get("Scripting") or {}),
            analytics=AnalyticsSettings.from_wire(data.get("Analytics")),
            applied_live=list(data.get("AppliedLive") or []),
            restart_required=list(data.get("RestartRequired") or []),
            warnings=list(data.get("Warnings") or []),
        )


_SETTINGS_UPDATE_FIELDS = {
    "log_minimum_severity": "LogMinimumSeverity",
    "verify_checksum_on_read": "VerifyChecksumOnRead",
    "delete_coordination_mode": "DeleteCoordinationMode",
    "request_history_enabled": "RequestHistoryEnabled",
    "request_history_retention_days": "RequestHistoryRetentionDays",
    "request_history_max_request_body_bytes": "RequestHistoryMaxRequestBodyBytes",
    "request_history_max_response_body_bytes": "RequestHistoryMaxResponseBodyBytes",
    "request_history_memory_max_entries": "RequestHistoryMemoryMaxEntries",
    "mode": "Mode",
    "memory_max_memory_bytes": "MemoryMaxMemoryBytes",
    "memory_eviction_policy": "MemoryEvictionPolicy",
    "memory_eviction_sample_size": "MemoryEvictionSampleSize",
    "memory_active_expiry_interval_ms": "MemoryActiveExpiryIntervalMs",
    "memory_active_expiry_sample_size": "MemoryActiveExpirySampleSize",
    "memory_max_object_bytes": "MemoryMaxObjectBytes",
    "memory_lock_stripes": "MemoryLockStripes",
    "structured_snapshot_delay_seconds": "StructuredSnapshotDelaySeconds",
    "max_structured_write_bytes": "MaxStructuredWriteBytes",
    "max_render_members": "MaxRenderMembers",
    "max_json_document_bytes": "MaxJsonDocumentBytes",
    "vector_exact_scan_threshold": "VectorExactScanThreshold",
    "resp_notify_keyspace_events": "RespNotifyKeyspaceEvents",
    "resp_max_transaction_commands": "RespMaxTransactionCommands",
    "resp_max_subscriptions_per_connection": "RespMaxSubscriptionsPerConnection",
    "resp_pub_sub_output_buffer_bytes": "RespPubSubOutputBufferBytes",
    "resp_stream_node_max_entries": "RespStreamNodeMaxEntries",
    "scripting_enabled": "ScriptingEnabled",
    "scripting_busy_reply_threshold_ms": "ScriptingBusyReplyThresholdMs",
    "scripting_max_duration_ms": "ScriptingMaxDurationMs",
    "scripting_max_memory_bytes": "ScriptingMaxMemoryBytes",
    "scripting_max_total_memory_bytes": "ScriptingMaxTotalMemoryBytes",
    "scripting_max_concurrent": "ScriptingMaxConcurrent",
    "scripting_max_commands_per_script": "ScriptingMaxCommandsPerScript",
    "scripting_max_script_bytes": "ScriptingMaxScriptBytes",
    "scripting_max_reply_depth": "ScriptingMaxReplyDepth",
    "scripting_max_cached_scripts": "ScriptingMaxCachedScripts",
    "scripting_max_cache_bytes": "ScriptingMaxCacheBytes",
    "scripting_allow_on_command_interface": "ScriptingAllowOnCommandInterface",
    "scripting_allow_on_mcp": "ScriptingAllowOnMcp",
    "scripting_shared_path_enabled": "ScriptingSharedPathEnabled",
    **ANALYTICS_SETTINGS_UPDATE_FIELDS,
}


@dataclass
class SettingsUpdateRequest:
    """A partial settings update for ``PUT /v1.0/admin/settings``.

    Only the fields that are set (not None) are sent. Out-of-range values are refused with a 400
    naming the field.
    """

    log_minimum_severity: str | None = None
    verify_checksum_on_read: bool | None = None
    delete_coordination_mode: str | None = None
    request_history_enabled: bool | None = None
    request_history_retention_days: int | None = None
    request_history_max_request_body_bytes: int | None = None
    request_history_max_response_body_bytes: int | None = None
    request_history_memory_max_entries: int | None = None
    mode: ServerMode | str | None = None
    memory_max_memory_bytes: int | None = None
    memory_eviction_policy: str | None = None
    memory_eviction_sample_size: int | None = None
    memory_active_expiry_interval_ms: int | None = None
    memory_active_expiry_sample_size: int | None = None
    memory_max_object_bytes: int | None = None
    memory_lock_stripes: int | None = None
    structured_snapshot_delay_seconds: int | None = None
    max_structured_write_bytes: int | None = None
    max_render_members: int | None = None
    max_json_document_bytes: int | None = None
    vector_exact_scan_threshold: int | None = None
    resp_notify_keyspace_events: str | None = None
    resp_max_transaction_commands: int | None = None
    resp_max_subscriptions_per_connection: int | None = None
    resp_pub_sub_output_buffer_bytes: int | None = None
    resp_stream_node_max_entries: int | None = None
    scripting_enabled: bool | None = None
    scripting_busy_reply_threshold_ms: int | None = None
    scripting_max_duration_ms: int | None = None
    scripting_max_memory_bytes: int | None = None
    scripting_max_total_memory_bytes: int | None = None
    scripting_max_concurrent: int | None = None
    scripting_max_commands_per_script: int | None = None
    scripting_max_script_bytes: int | None = None
    scripting_max_reply_depth: int | None = None
    scripting_max_cached_scripts: int | None = None
    scripting_max_cache_bytes: int | None = None
    scripting_allow_on_command_interface: bool | None = None
    scripting_allow_on_mcp: bool | None = None
    scripting_shared_path_enabled: bool | None = None
    # Analytics (M25.8): the flat Analytics* fields of the settings API.
    analytics_enabled: bool | None = None
    analytics_flush_interval_seconds: int | None = None
    analytics_sample_interval_seconds: int | None = None
    analytics_minute_retention_hours: int | None = None
    analytics_quarter_hour_retention_days: int | None = None
    analytics_hour_retention_days: int | None = None
    analytics_six_hour_retention_days: int | None = None
    analytics_memory_max_bytes: int | None = None
    analytics_max_series: int | None = None
    analytics_max_containers: int | None = None
    analytics_recorder_stripes: int | None = None
    analytics_exclude_paths: list[str] | None = None
    analytics_slow_request_threshold_ms: int | None = None
    analytics_slow_request_max_per_minute: int | None = None
    analytics_slow_request_retention_days: int | None = None
    analytics_capture_keys: bool | None = None
    analytics_key_sample_rate: int | None = None
    analytics_top_keys_per_container: int | None = None
    analytics_capture_clients: bool | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize the set fields to the server's JSON representation."""
        body: dict[str, Any] = {}
        for name, wire in _SETTINGS_UPDATE_FIELDS.items():
            value = getattr(self, name)
            if value is None:
                continue
            body[wire] = value.value if isinstance(value, Enum) else value
        return body


@dataclass
class MemoryUpdateRequest:
    """A live change to a Memory-mode node's limit, eviction policy, or sampling.

    Sent by ``update_memory`` (``PUT /v1.0/admin/memory`` or the WebSocket ``MemoryUpdate``
    operation). Only the fields that are set are sent. A Durable node refuses it with
    :class:`~pepperx.NotSupportedInModeError`.
    """

    max_memory_bytes: int | None = None
    eviction_policy: str | None = None
    eviction_sample_size: int | None = None
    active_expiry_interval_ms: int | None = None
    active_expiry_sample_size: int | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize the set fields to the server's JSON representation."""
        body: dict[str, Any] = {}
        if self.max_memory_bytes is not None:
            body["MaxMemoryBytes"] = self.max_memory_bytes
        if self.eviction_policy is not None:
            body["EvictionPolicy"] = self.eviction_policy
        if self.eviction_sample_size is not None:
            body["EvictionSampleSize"] = self.eviction_sample_size
        if self.active_expiry_interval_ms is not None:
            body["ActiveExpiryIntervalMs"] = self.active_expiry_interval_ms
        if self.active_expiry_sample_size is not None:
            body["ActiveExpirySampleSize"] = self.active_expiry_sample_size
        return body


# ------------------------------------------------------------------------------------------- versioning


@dataclass
class ContainerRetention:
    """A container's version retention: how long noncurrent versions and lone delete markers are kept.

    ``noncurrent_version_expiration_days`` (1 to 36500) removes a version that many days after it became
    noncurrent; ``newer_noncurrent_versions`` (1 to 100) keeps that many newest noncurrent versions of each
    key regardless of age; ``expired_object_delete_marker_cleanup`` removes a delete marker that is the only
    version left of its key. None clears a number. Setting retention replaces all three values.
    """

    noncurrent_version_expiration_days: int | None = None
    newer_noncurrent_versions: int | None = None
    expired_object_delete_marker_cleanup: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects (every field, null clearing a number)."""
        return {
            "NoncurrentVersionExpirationDays": self.noncurrent_version_expiration_days,
            "NewerNoncurrentVersions": self.newer_noncurrent_versions,
            "ExpiredObjectDeleteMarkerCleanup": self.expired_object_delete_marker_cleanup,
        }

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ContainerRetention:
        """Build from the server's JSON representation."""
        return ContainerRetention(
            noncurrent_version_expiration_days=data.get("NoncurrentVersionExpirationDays"),
            newer_noncurrent_versions=data.get("NewerNoncurrentVersions"),
            expired_object_delete_marker_cleanup=data.get("ExpiredObjectDeleteMarkerCleanup", False),
        )


@dataclass
class ObjectVersionQuery:
    """A version listing query: S3 ``ListObjectVersions``.

    ``key_marker`` and ``version_id_marker`` are the previous page's ``next_key_marker`` and
    ``next_version_id_marker``; ``version_id_marker`` needs ``key_marker``. ``max_results`` is 1 to 1000
    (the server's default is 1000); versions and common prefixes together count toward it.
    """

    prefix: str | None = None
    delimiter: str | None = None
    key_marker: str | None = None
    version_id_marker: str | None = None
    max_results: int | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize the set fields to the JSON body of ``versions/enumerate`` and ``ObjectVersionList``."""
        body: dict[str, Any] = {}
        if self.prefix is not None:
            body["Prefix"] = self.prefix
        if self.delimiter is not None:
            body["Delimiter"] = self.delimiter
        if self.key_marker is not None:
            body["KeyMarker"] = self.key_marker
        if self.version_id_marker is not None:
            body["VersionIdMarker"] = self.version_id_marker
        if self.max_results is not None:
            body["MaxResults"] = self.max_results
        return body

    def to_params(self) -> dict[str, Any]:
        """The query-string form of the listing (``GET .../versions``)."""
        params: dict[str, Any] = {}
        if self.prefix is not None:
            params["prefix"] = self.prefix
        if self.delimiter is not None:
            params["delimiter"] = self.delimiter
        if self.key_marker is not None:
            params["keyMarker"] = self.key_marker
        if self.version_id_marker is not None:
            params["versionIdMarker"] = self.version_id_marker
        if self.max_results is not None:
            params["maxResults"] = self.max_results
        return params


@dataclass
class ObjectVersion:
    """One version or delete marker in a version listing.

    ``key`` is None and ``key_bytes`` holds the bytes for a key that is not valid UTF-8. A delete marker
    has ``size_bytes`` 0 and no ``etag``, ``sha256``, or ``content_type``. ``expires_utc`` is the current
    version's expiry, None when none.
    """

    key: str | None = ""
    key_bytes: bytes | None = None
    version_id: str = NULL_VERSION_ID
    is_latest: bool = False
    is_delete_marker: bool = False
    size_bytes: int = 0
    etag: str | None = None
    sha256: str | None = None
    content_type: str | None = None
    value_type: ValueType = ValueType.STRING
    version_sequence: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    noncurrent_since_utc: datetime | None = None
    expires_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectVersion:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return ObjectVersion(
            key=key,
            key_bytes=key_bytes,
            version_id=data.get("VersionId") or NULL_VERSION_ID,
            is_latest=data.get("IsLatest", False),
            is_delete_marker=data.get("IsDeleteMarker", False),
            size_bytes=data.get("SizeBytes", 0),
            etag=data.get("Etag"),
            sha256=data.get("Sha256"),
            content_type=data.get("ContentType"),
            value_type=ValueType.parse(data.get("ValueType")),
            version_sequence=data.get("VersionSequence", 0),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            noncurrent_since_utc=_parse_optional_datetime(data.get("NoncurrentSinceUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
        )


@dataclass
class ObjectVersionPage:
    """One page of a version listing, in key order and newest first within a key.

    When ``is_truncated``, pass ``next_key_marker`` and ``next_version_id_marker`` as the next query's
    ``key_marker`` and ``version_id_marker`` (or use the clients' ``iterate_versions``).
    """

    prefix: str | None = None
    delimiter: str | None = None
    key_marker: str | None = None
    version_id_marker: str | None = None
    next_key_marker: str | None = None
    next_version_id_marker: str | None = None
    max_results: int = 1000
    is_truncated: bool = False
    common_prefixes: list[str] = field(default_factory=list)
    versions: list[ObjectVersion] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectVersionPage:
        """Build from the server's JSON representation."""
        return ObjectVersionPage(
            prefix=data.get("Prefix"),
            delimiter=data.get("Delimiter"),
            key_marker=data.get("KeyMarker"),
            version_id_marker=data.get("VersionIdMarker"),
            next_key_marker=data.get("NextKeyMarker"),
            next_version_id_marker=data.get("NextVersionIdMarker"),
            max_results=data.get("MaxResults", 1000),
            is_truncated=data.get("IsTruncated", False),
            common_prefixes=list(data.get("CommonPrefixes") or []),
            versions=[ObjectVersion.from_wire(v) for v in (data.get("Versions") or [])],
        )

    def next_query(self, query: ObjectVersionQuery | None = None) -> ObjectVersionQuery | None:
        """The query for the page after this one (keeping ``query``'s other fields), or None when this is
        the last page."""
        if not self.is_truncated or self.next_key_marker is None:
            return None
        base = query or ObjectVersionQuery()
        return ObjectVersionQuery(
            prefix=base.prefix,
            delimiter=base.delimiter,
            key_marker=self.next_key_marker,
            version_id_marker=self.next_version_id_marker,
            max_results=base.max_results,
        )


@dataclass
class ObjectDeleteResult:
    """The result of deleting an object or one of its versions.

    ``version_id`` is the version the delete created (a delete marker, ``delete_marker_created`` True) or
    removed. ``is_delete_marker`` is True when the version created or removed is a delete marker (removing
    the latest marker undeletes the key). ``promoted_version_id`` is the version that became current when
    the latest version was removed, when the server reports it (WebSockets; REST does not). ``deleted`` is
    False when there was nothing to delete.
    """

    deleted: bool = False
    version_id: str | None = None
    is_delete_marker: bool = False
    delete_marker_created: bool = False
    delete_marker_version_id: str | None = None
    promoted_version_id: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectDeleteResult:
        """Build from the server's JSON representation (the WebSocket ``ObjectDelete`` result)."""
        return ObjectDeleteResult(
            deleted=data.get("Deleted", False),
            version_id=data.get("VersionId"),
            is_delete_marker=data.get("IsDeleteMarker", False),
            delete_marker_created=data.get("DeleteMarkerCreated", False),
            delete_marker_version_id=data.get("DeleteMarkerVersionId"),
            promoted_version_id=data.get("PromotedVersionId"),
        )

    @staticmethod
    def from_headers(headers: Any, version_id: str | None) -> ObjectDeleteResult:
        """Build from a REST ``DELETE`` answer's ``x-pepperx-version-id`` and ``x-pepperx-delete-marker``
        headers; ``version_id`` is the version the request named, or None."""
        answered = headers.get("x-pepperx-version-id") or version_id
        marker = str(headers.get("x-pepperx-delete-marker") or "").lower() == "true"
        created = marker and version_id is None
        return ObjectDeleteResult(
            deleted=True,
            version_id=answered,
            is_delete_marker=marker,
            delete_marker_created=created,
            delete_marker_version_id=answered if created else None,
        )


@dataclass
class RestoreVersionResult:
    """The result of restoring a version: ``source_version_id`` was copied to the new current version
    ``version_id``."""

    key: str | None = ""
    key_bytes: bytes | None = None
    source_version_id: str = NULL_VERSION_ID
    version_id: str = NULL_VERSION_ID

    @staticmethod
    def from_wire(data: dict[str, Any]) -> RestoreVersionResult:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return RestoreVersionResult(
            key=key,
            key_bytes=key_bytes,
            source_version_id=data.get("SourceVersionId") or NULL_VERSION_ID,
            version_id=data.get("VersionId") or NULL_VERSION_ID,
        )
