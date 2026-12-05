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

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {}
        if self.containers:
            body["Containers"] = self.containers
        if self.key_prefix:
            body["KeyPrefix"] = self.key_prefix
        if self.event_types:
            body["EventTypes"] = [ObjectEventType(t).value for t in self.event_types]
        return body

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectEventFilter":
        """Build from the server's JSON representation."""
        event_types = data.get("EventTypes")
        return ObjectEventFilter(
            containers=data.get("Containers"),
            key_prefix=data.get("KeyPrefix"),
            event_types=[ObjectEventType(t) for t in event_types] if event_types else None,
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
    """A change to an object, pushed to matching subscriptions."""

    event_id: str = ""
    event_type: ObjectEventType = ObjectEventType.WRITTEN
    container_id: str = ""
    container_name: str = ""
    key: str = ""
    extent_id: Optional[str] = None
    size_bytes: Optional[int] = None
    expires_utc: Optional[datetime] = None
    node_id: str = ""
    timestamp_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "ObjectEvent":
        """Build from the server's JSON representation."""
        return ObjectEvent(
            event_id=data.get("EventId", ""),
            event_type=ObjectEventType(data.get("EventType", ObjectEventType.WRITTEN.value)),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            key=data.get("Key", ""),
            extent_id=data.get("ExtentId"),
            size_bytes=data.get("SizeBytes"),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            node_id=data.get("NodeId", ""),
            timestamp_utc=_parse_datetime(data.get("TimestampUtc")),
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
        )
