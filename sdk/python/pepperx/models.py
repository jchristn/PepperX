"""Typed models mirroring the PepperX wire contracts."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Dict, Generic, List, Optional, TypeVar, Union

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

    @staticmethod
    def parse(value: Optional[str]) -> "ApiError":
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
    def parse(value: Optional[str], default: Optional["ValueType"] = None) -> "ValueType":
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


class ObjectEventType(str, Enum):
    """The kind of change an :class:`ObjectEvent` describes."""

    WRITTEN = "Written"
    METADATA_UPDATED = "MetadataUpdated"
    DELETED = "Deleted"
    EXPIRY_CHANGED = "ExpiryChanged"
    EXPIRED = "Expired"
    MODIFIED = "Modified"


_EVENT_TYPE_VALUES = {t.value for t in ObjectEventType}


def _parse_event_type(value: Optional[str]) -> Union[ObjectEventType, str]:
    """Parse an event type, keeping unknown values as their string."""
    if not value:
        return ObjectEventType.WRITTEN
    return ObjectEventType(value) if value in _EVENT_TYPE_VALUES else value


def _parse_datetime(value: Optional[str]) -> datetime:
    """Parse an ISO-8601 timestamp from the server, tolerating a trailing Z."""
    if not value:
        return datetime.min
    text = value.replace("Z", "+00:00")
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return datetime.min


def _parse_optional_datetime(value: Optional[str]) -> Optional[datetime]:
    """Parse an optional ISO-8601 timestamp, returning None when absent or unparseable."""
    if not value:
        return None
    parsed = _parse_datetime(value)
    return None if parsed == datetime.min else parsed


def format_expiry(value: Union[datetime, str]) -> str:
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
    continuation_token: Optional[str] = None
    ordering: EnumerationOrder = EnumerationOrder.CREATED_DESCENDING
    prefix: Optional[str] = None
    suffix: Optional[str] = None
    created_after_utc: Optional[datetime] = None
    created_before_utc: Optional[datetime] = None
    labels: Optional[List[str]] = None
    tags: Optional[Dict[str, str]] = None
    case_insensitive: bool = False
    containers: Optional[List[str]] = None
    value_types: Optional[List[ValueType]] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {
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
    tags: Dict[str, str] = field(default_factory=dict)
    object_count: int = 0
    total_bytes: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    default_ttl_seconds: Optional[int] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "Container":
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
        )


@dataclass
class ObjectMetadata:
    """Metadata for a stored object.

    ``metadata_object`` holds the freeform JSON attached to the object. Listings omit it for
    performance; read an object's metadata directly to retrieve it. ``expires_utc`` is None when the
    object never expires.
    """

    key: str = ""
    extent_id: str = ""
    container_id: str = ""
    container_name: Optional[str] = None
    size_bytes: int = 0
    sha256: str = ""
    content_type: Optional[str] = None
    labels: List[str] = field(default_factory=list)
    tags: Dict[str, str] = field(default_factory=dict)
    metadata_object: Optional[Any] = None
    has_metadata_object: bool = False
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    expires_utc: Optional[datetime] = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    member_bytes: int = 0
    encoding_hint: Optional[str] = None
    md5: Optional[str] = None
    etag: Optional[str] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectMetadata":
        """Build from the server's JSON representation."""
        return ObjectMetadata(
            key=data.get("Key", ""),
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
        )


@dataclass
class ObjectWriteResult:
    """The result of writing (creating or replacing) an object."""

    extent_id: str = ""
    key: str = ""
    container_id: str = ""
    size_bytes: int = 0
    sha256: str = ""
    content_type: Optional[str] = None
    replaced: bool = False
    expires_utc: Optional[datetime] = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    deleted: bool = False
    md5: Optional[str] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectWriteResult":
        """Build from the server's JSON representation."""
        return ObjectWriteResult(
            extent_id=data.get("ExtentId", ""),
            key=data.get("Key", ""),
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
        )


@dataclass
class ObjectReadResult:
    """An object's payload plus the identifying headers the server returned."""

    data: bytes = b""
    content_type: Optional[str] = None
    extent_id: Optional[str] = None
    sha256: Optional[str] = None
    has_metadata_object: bool = False
    expires_utc: Optional[datetime] = None
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0


@dataclass
class UpdateExpiryRequest:
    """A request to set, extend, shorten, or clear an object's expiry.

    Set at most one of ``ttl_seconds`` and ``expires_utc``; setting neither clears the expiry so the
    object never expires. A non-positive TTL or a past timestamp expires the object immediately.
    """

    ttl_seconds: Optional[int] = None
    expires_utc: Optional[Union[datetime, str]] = None
    condition: ExpiryCondition = ExpiryCondition.ALWAYS

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {"Condition": ExpiryCondition(self.condition).value}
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
    key: str = ""
    extent_id: str = ""
    applied: bool = False
    previous_expires_utc: Optional[datetime] = None
    expires_utc: Optional[datetime] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectExpiryResult":
        """Build from the server's JSON representation."""
        return ObjectExpiryResult(
            container_name=data.get("ContainerName", ""),
            key=data.get("Key", ""),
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

    containers: Optional[List[str]] = None
    key_prefix: Optional[str] = None
    event_types: Optional[List[ObjectEventType]] = None
    value_types: Optional[List[ValueType]] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {}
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
    def from_wire(data: Dict[str, Any]) -> "ObjectEventFilter":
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
    def from_wire(data: Dict[str, Any]) -> "Subscription":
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
    event_type: Union[ObjectEventType, str] = ObjectEventType.WRITTEN
    container_id: str = ""
    container_name: str = ""
    key: str = ""
    extent_id: Optional[str] = None
    size_bytes: Optional[int] = None
    expires_utc: Optional[datetime] = None
    node_id: str = ""
    timestamp_utc: datetime = field(default_factory=lambda: datetime.min)
    value_type: Optional[ValueType] = None
    command: Optional[str] = None
    version: Optional[int] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectEvent":
        """Build from the server's JSON representation."""
        return ObjectEvent(
            event_id=data.get("EventId", ""),
            event_type=_parse_event_type(data.get("EventType")),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            key=data.get("Key", ""),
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
    def from_wire(data: Dict[str, Any]) -> "ObjectNotification":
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
    def from_wire(data: Dict[str, Any]) -> "OverflowNotification":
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
    continuation_token: Optional[str] = None
    end_of_results: bool = True
    total_records: int = 0
    records_remaining: int = 0
    objects: List[T] = field(default_factory=list)


@dataclass
class ContainerStatistics:
    """Per-container rollup within a statistics response."""

    id: str = ""
    name: str = ""
    object_count: int = 0
    total_bytes: int = 0


@dataclass
class Node:
    """A cluster node and its liveness."""

    id: str = ""
    hostname: Optional[str] = None
    heartbeat_age_seconds: float = 0.0
    is_alive: bool = True

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "Node":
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
    containers: List[ContainerStatistics] = field(default_factory=list)
    storage_total_bytes: int = 0
    storage_free_bytes: int = 0
    database_size_bytes: int = 0
    nodes: List[Node] = field(default_factory=list)
    mode: ServerMode = ServerMode.DURABLE
    memory: Optional["MemoryStatistics"] = None
    backups: Optional["BackupStatistics"] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "Statistics":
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
        )


def _parse_mode(value: Optional[str]) -> ServerMode:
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
    def from_wire(data: Dict[str, Any]) -> "HealthInfo":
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
    mode: Optional[str] = None
    max_memory_bytes: int = 0
    used_bytes: int = 0
    entry_bytes: int = 0
    staged_bytes: int = 0
    used_memory_rss_bytes: int = 0
    bytes_by_type: Dict[str, int] = field(default_factory=dict)
    eviction_policy: str = ""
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
    def from_wire(data: Dict[str, Any]) -> "MemoryStatistics":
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
    last_backup_utc: Optional[datetime] = None
    referenced_extents: int = 0
    retained_extents: int = 0
    retained_bytes: int = 0
    pending_extents: int = 0
    snapshot_extents: int = 0
    unreferenced_files: int = 0
    unreferenced_bytes: int = 0

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "BackupStatistics":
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
    key: str = ""
    value_type: ValueType = ValueType.STRING
    bytes: int = 0
    member_count: int = 0
    expires_utc: Optional[datetime] = None
    idle_seconds: int = 0

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "TopKeyEntry":
        """Build from the server's JSON representation (field names accepted leniently)."""
        size = data.get("AccountedBytes")
        if size is None:
            size = data.get("Bytes")
        if size is None:
            size = data.get("SizeBytes")
        if size is None:
            size = data.get("MemoryBytes", 0)
        return TopKeyEntry(
            container_name=data.get("ContainerName") or data.get("Container") or "",
            key=data.get("Key", ""),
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

    keys: List[TopKeyEntry] = field(default_factory=list)
    applicable: bool = True
    mode: Optional[str] = None
    keys_scanned: int = 0

    @staticmethod
    def from_wire(data: Any) -> "TopKeysResponse":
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
    container_id: Optional[str] = None
    container_name: Optional[str] = None
    state: Union[BackupState, str] = BackupState.CREATING
    node_id: Optional[str] = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    completed_utc: Optional[datetime] = None
    expires_utc: Optional[datetime] = None
    object_count: int = 0
    total_bytes: int = 0
    extent_count: int = 0
    planned_objects: int = 0
    processed_objects: int = 0
    progress: float = 0.0
    export_location: Optional[str] = None
    error: Optional[str] = None
    last_update_utc: Optional[datetime] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "Backup":
        """Build from the server's JSON representation."""
        state_text = data.get("State") or BackupState.CREATING.value
        try:
            state: Union[BackupState, str] = BackupState(state_text)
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

    name: Optional[str] = None
    container: Optional[str] = None
    retention_days: Optional[int] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {}
        if self.name is not None:
            body["Name"] = self.name
        if self.container is not None:
            body["Container"] = self.container
        if self.retention_days is not None:
            body["RetentionDays"] = self.retention_days
        return body


@dataclass
class BackupRestoreRequest:
    """A restore request: into the original containers, or into ``target_container``."""

    target_container: Optional[str] = None
    source_container: Optional[str] = None
    clear_target: bool = False

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {"ClearTarget": self.clear_target}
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
    containers: List[str] = field(default_factory=list)
    warnings: List[str] = field(default_factory=list)
    duration_ms: float = 0.0

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "BackupRestoreResult":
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
