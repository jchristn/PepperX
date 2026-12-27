"""Typed models mirroring the PepperX wire contracts."""

from __future__ import annotations

import base64
import re
from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Generic, TypeVar
from urllib.parse import quote

from .analytics import ANALYTICS_SETTINGS_UPDATE_FIELDS, AnalyticsSettings
from .keys import KeyLike, key_fields, key_from_wire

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
    STORAGE_UNAVAILABLE = "StorageUnavailable"
    POLICY_UNSATISFIABLE = "PolicyUnsatisfiable"
    SNAPSHOT_NOT_FOUND = "SnapshotNotFound"
    SNAPSHOT_NOT_READY = "SnapshotNotReady"
    SNAPSHOT_LIMIT_REACHED = "SnapshotLimitReached"
    SNAPSHOTS_DISABLED = "SnapshotsDisabled"
    CLONE_IN_PROGRESS = "CloneInProgress"
    CLONE_FAILED = "CloneFailed"
    """A clone with ``wait`` ended ``Failed`` (409); raised as :class:`~pepperx.CloneFailedError`, whose ``clone``
    holds the record from the error's ``Context``."""
    CAPTURE_TIMEOUT = "CaptureTimeout"
    """Writers did not pause within ``Snapshots.MaxCaptureStallMs`` (503, with ``Retry-After``); retry, or raise the
    setting."""
    CLUSTER_UPGRADE_REQUIRED = "ClusterUpgradeRequired"
    """An older node in the cluster refuses the operation (409); upgrade every node first."""
    INVALID_KEY = "InvalidKey"
    """The key cannot be a file path (400); raised as :class:`~pepperx.InvalidKeyError`, whose ``key``, ``reason``, and
    ``part`` come from the error's ``Context``."""
    ALREADY_EXISTS = "AlreadyExists"
    """The name already exists in its folder (409); choose another name, or rename with ``replace``."""
    NOT_A_DIRECTORY = "NotADirectory"
    """A path goes through a file as if it were a folder (409)."""
    IS_A_DIRECTORY = "IsADirectory"
    """The path is a folder where a file was expected (409)."""
    NOT_A_FILE = "NotAFile"
    """The path is a structured value or a link where a file was expected (409)."""
    RENAME_CYCLE = "RenameCycle"
    """A folder cannot move into itself or one of its descendants (409)."""
    NAME_CASE_CONFLICT = "NameCaseConflict"
    """A case-insensitive container already holds a name that differs only in case (409)."""
    LOCK_CONFLICT = "LockConflict"
    """A file client holds an overlapping byte-range lock (409); raised as :class:`~pepperx.LockConflictError`, whose
    ``holder`` comes from the error's ``Context.Holder``."""
    SHARE_MODE_CONFLICT = "ShareModeConflict"
    """A file client holds the name open with a share mode that refuses the operation (409)."""
    TOO_MANY_LINKS = "TooManyLinks"
    """The file already has the most names it can have (409)."""
    STALE_OBJECT = "StaleObject"
    """The object ID no longer names anything in the container (404); resolve the path again."""
    WRITE_BUFFER_FULL = "WriteBufferFull"
    """The controller's write-back buffer is full (503, with ``Retry-After``); raised as
    :class:`~pepperx.WriteBufferFullError`, whose ``retry_after`` is the header in seconds."""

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
    """The kind of change an :class:`ObjectEvent` describes.

    The snapshot and clone events carry ``snapshot_id``, and ``reason`` holds the snapshot's name; on a clone event
    the container fields name the clone (the new container). ``SNAPSHOT_CREATED`` and ``CLONE_READY`` (and
    ``CLONE_FAILED``) set ``size_bytes`` to the snapshot's total bytes and the bytes copied. ``RENAMED`` carries the old
    key in ``previous_key`` (and ``previous_key_bytes``). An event type this SDK does not know is kept as its string,
    never dropped.
    """

    WRITTEN = "Written"
    METADATA_UPDATED = "MetadataUpdated"
    DELETED = "Deleted"
    EXPIRY_CHANGED = "ExpiryChanged"
    EXPIRED = "Expired"
    MODIFIED = "Modified"
    SNAPSHOT_CREATED = "SnapshotCreated"
    SNAPSHOT_DELETED = "SnapshotDeleted"
    SNAPSHOT_ROLLED_BACK = "SnapshotRolledBack"
    CLONE_CREATED = "CloneCreated"
    CLONE_READY = "CloneReady"
    CLONE_FAILED = "CloneFailed"
    """A clone's copy failed, leaving a partial container to delete."""
    RENAMED = "Renamed"
    """A name moved to another path in its container: a file, link, or structured value, or a folder with everything
    under it. ``key`` is the new key and ``previous_key`` the old one; a folder's keys end in ``/``. One event for a
    folder, not one for each name under it. A rename that replaced a target also publishes ``DELETED`` for the
    target."""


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
    text = _FRACTION.sub(_six_digits, value.replace("Z", "+00:00"), count=1)
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return datetime.min


_FRACTION = re.compile(r"\.(\d+)")


def _six_digits(match: re.Match[str]) -> str:
    """Fractional seconds as exactly six digits: the server writes seven, and Python before 3.11 reads only three
    or six."""
    return "." + match.group(1)[:6].ljust(6, "0")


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
    """A container: the top-level scope that holds objects.

    ``protection_policy_id`` is the protection policy of its own, or None when it follows the default policy.
    ``volatile`` says whether its data may live in RAM alone, where a restart loses it.
    """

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
    protection_policy_id: str | None = None
    volatile: bool = False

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
            protection_policy_id=data.get("ProtectionPolicyId"),
            volatile=data.get("Volatile", False),
        )


@dataclass
class FileAttributes:
    """An object's file attributes: identity, permission bits, owner, group, timestamps, change counter,
    and Windows attributes.

    Read from :attr:`ObjectMetadata.file_attributes`, which is None for a structured value and a delete
    marker. To change them, pass one to ``update_object_metadata(..., file_attributes=...)`` with any of
    ``mode`` (four octal digits, for example ``"0644"``), ``uid``, ``gid``, ``accessed_utc``,
    ``modified_utc``, and ``dos_attributes`` (names: ``ReadOnly``, ``Hidden``, ``System``, ``Archive``,
    ``Temporary``, ``Offline``, ``NotContentIndexed``). The other fields are read-only, and the server
    refuses a request that sets one. A field left None is not sent and keeps its value. Attributes belong
    to the object, not to one version.
    """

    object_id: int | None = None
    kind: str | None = None
    mode: str | None = None
    uid: int | None = None
    gid: int | None = None
    link_count: int | None = None
    accessed_utc: datetime | None = None
    modified_utc: datetime | None = None
    changed_utc: datetime | None = None
    birth_utc: datetime | None = None
    change_counter: int | None = None
    dos_attributes: list[str] | None = None

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> FileAttributes | None:
        """Build from the server's JSON representation, or return None when the block is absent."""
        if not data:
            return None
        dos = data.get("DosAttributes")
        return FileAttributes(
            object_id=data.get("ObjectId"),
            kind=data.get("Kind"),
            mode=data.get("Mode"),
            uid=data.get("Uid"),
            gid=data.get("Gid"),
            link_count=data.get("LinkCount"),
            accessed_utc=_parse_optional_datetime(data.get("AccessedUtc")),
            modified_utc=_parse_optional_datetime(data.get("ModifiedUtc")),
            changed_utc=_parse_optional_datetime(data.get("ChangedUtc")),
            birth_utc=_parse_optional_datetime(data.get("BirthUtc")),
            change_counter=data.get("ChangeCounter"),
            dos_attributes=list(dos) if dos is not None else None,
        )

    def to_wire(self) -> dict[str, Any]:
        """Serialize the fields that are set to the server's JSON shape (PascalCase)."""
        body: dict[str, Any] = {}
        for name, value in (
            ("ObjectId", self.object_id),
            ("Kind", self.kind),
            ("Mode", self.mode),
            ("Uid", self.uid),
            ("Gid", self.gid),
            ("LinkCount", self.link_count),
            ("AccessedUtc", self.accessed_utc),
            ("ModifiedUtc", self.modified_utc),
            ("ChangedUtc", self.changed_utc),
            ("BirthUtc", self.birth_utc),
            ("ChangeCounter", self.change_counter),
            ("DosAttributes", self.dos_attributes),
        ):
            if value is None:
                continue
            if isinstance(value, datetime):
                value = format_expiry(value)
            elif isinstance(value, list):
                value = list(value)
            body[name] = value
        return body


_FILE_ATTRIBUTE_WIRE_NAMES = {
    "object_id": "ObjectId",
    "kind": "Kind",
    "mode": "Mode",
    "uid": "Uid",
    "gid": "Gid",
    "link_count": "LinkCount",
    "accessed_utc": "AccessedUtc",
    "modified_utc": "ModifiedUtc",
    "changed_utc": "ChangedUtc",
    "birth_utc": "BirthUtc",
    "change_counter": "ChangeCounter",
    "dos_attributes": "DosAttributes",
}


def file_attributes_to_wire(value: FileAttributes | dict[str, Any]) -> dict[str, Any]:
    """Serialize file attributes for ``PUT .../object/metadata``.

    A :class:`FileAttributes` sends the fields that are set. A dict may use the wire names
    (``Mode``, ``Uid``) or the snake_case field names (``mode``, ``uid``); a datetime value is formatted
    as ISO 8601 UTC, and an entry whose value is None is left out.
    """
    if isinstance(value, FileAttributes):
        return value.to_wire()
    if not isinstance(value, dict):
        raise TypeError("file_attributes must be a FileAttributes or a dict")
    body: dict[str, Any] = {}
    for name, item in value.items():
        if item is None:
            continue
        wire_name = _FILE_ATTRIBUTE_WIRE_NAMES.get(name, name)
        body[wire_name] = format_expiry(item) if isinstance(item, datetime) else item
    return body


def update_metadata_to_wire(
    labels: list[str] | None = None,
    tags: dict[str, str] | None = None,
    metadata_object: Any | None = None,
    clear_object: bool = False,
    file_attributes: FileAttributes | dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Build the body of a metadata update, shared by REST ``PUT .../object/metadata`` and the WebSocket
    ``ObjectUpdateMetadata`` operation. None leaves a field unchanged; the version ID is addressed outside
    the body."""
    body: dict[str, Any] = {"ClearObject": clear_object}
    if labels is not None:
        body["Labels"] = labels
    if tags is not None:
        body["Tags"] = tags
    if metadata_object is not None:
        body["Object"] = metadata_object
    if file_attributes is not None:
        body["FileAttributes"] = file_attributes_to_wire(file_attributes)
    return body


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

    ``file_attributes`` holds the object's :class:`FileAttributes` (object ID, mode, owner, group,
    timestamps, change counter, Windows attributes); None for a structured value or a delete marker.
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
    file_attributes: FileAttributes | None = None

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
            file_attributes=FileAttributes.from_wire(data.get("FileAttributes")),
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
    file_attributes: FileAttributes | None = None
    """The object's file attributes after the write, or None for a structured value or an older server."""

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
            file_attributes=FileAttributes.from_wire(data.get("FileAttributes")),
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
    """The object's ETag, quoted (the value S3 reports: the MD5 of content written whole, the multipart ETag, or the
    change-counter tag of content written in place). REST reads send it as a header; WebSocket reads of a string return it
    in the result, and the client quotes it."""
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
    file_attributes: FileAttributes | None = None
    """The string's file attributes (object ID, mode, owner, group, link count, times, change counter), as a WebSocket
    read returns them; None for a structured value and on REST reads (read them with ``read_object_metadata``)."""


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
    kept as its string. On a snapshot or clone event ``snapshot_id`` is the snapshot (``snp_...``; ``key`` also holds
    it, for older clients) and ``reason`` its name; ``reason`` is ``Evicted`` for a Memory-mode eviction, and
    ``FolderKept`` when a folder that existed only through its files got a key of its own. On a
    ``RENAMED`` event ``key`` is the new key and ``previous_key`` the old one (None, with ``previous_key_bytes`` set,
    when the old key is not valid UTF-8); a folder's keys end in ``/``. ``object_id`` is the object's ID, which the
    filesystem API uses and which stays the same when the object is renamed; None when it is not known.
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
    reason: str | None = None
    snapshot_id: str | None = None
    previous_key: str | None = None
    previous_key_bytes: bytes | None = None
    object_id: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ObjectEvent:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        previous_key, previous_key_bytes = key_from_wire(data, "PreviousKey", None)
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
            reason=data.get("Reason"),
            snapshot_id=data.get("SnapshotId"),
            previous_key=previous_key,
            previous_key_bytes=previous_key_bytes,
            object_id=data.get("ObjectId"),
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
    storage_raw_total_bytes: int = 0
    storage_raw_free_bytes: int = 0
    database_size_bytes: int = 0
    nodes: list[Node] = field(default_factory=list)
    mode: ServerMode = ServerMode.DURABLE
    memory: MemoryStatistics | None = None
    backups: BackupStatistics | None = None
    keys_by_type: dict[str, int] = field(default_factory=dict)
    snapshots: SnapshotStatistics | None = None
    container_snapshots: ContainerSnapshotStatistics | None = None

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
            storage_raw_total_bytes=data.get("StorageRawTotalBytes", 0),
            storage_raw_free_bytes=data.get("StorageRawFreeBytes", 0),
            database_size_bytes=data.get("DatabaseSizeBytes", 0),
            nodes=[Node.from_wire(n) for n in (data.get("Nodes") or [])],
            mode=_parse_mode(data.get("Mode")),
            memory=MemoryStatistics.from_wire(data["Memory"]) if data.get("Memory") else None,
            backups=BackupStatistics.from_wire(data["Backups"]) if data.get("Backups") else None,
            keys_by_type=dict(data.get("KeysByType") or {}),
            snapshots=SnapshotStatistics.from_wire(data["Snapshots"]) if data.get("Snapshots") else None,
            container_snapshots=(
                ContainerSnapshotStatistics.from_wire(data["ContainerSnapshots"])
                if data.get("ContainerSnapshots")
                else None
            ),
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


# ------------------------------------------------------------------------------ snapshots and clones


class SnapshotState(str, Enum):
    """The state of a container snapshot."""

    CAPTURING = "Capturing"
    READY = "Ready"
    FAILED = "Failed"
    DELETING = "Deleting"


class SnapshotKind(str, Enum):
    """Why a snapshot exists: taken by a caller, by a schedule, by a clone of a live container, or before a rollback."""

    MANUAL = "Manual"
    SCHEDULED = "Scheduled"
    IMPLICIT = "Implicit"
    SAFETY = "Safety"


class CloneState(str, Enum):
    """The state of a clone's copy."""

    COPYING = "Copying"
    READY = "Ready"
    FAILED = "Failed"


@dataclass
class Snapshot:
    """A read-only view of a container at one instant (``as_of_utc``). It holds every object, noncurrent version, and
    delete marker by reference, and outlives its container.

    ``exclusive_bytes`` is what deleting it would free, refreshed every ``Snapshots.ExclusiveBytesIntervalSeconds``
    (``exclusive_bytes_utc``); None until first computed.
    """

    id: str = ""
    container_id: str = ""
    container_name: str = ""
    name: str = ""
    description: str | None = None
    state: SnapshotState | str = SnapshotState.CAPTURING
    kind: SnapshotKind | str = SnapshotKind.MANUAL
    node_id: str | None = None
    as_of_utc: datetime | None = None
    completed_utc: datetime | None = None
    expires_utc: datetime | None = None
    object_count: int = 0
    version_count: int = 0
    total_bytes: int = 0
    exclusive_bytes: int | None = None
    exclusive_bytes_utc: datetime | None = None
    schedule_id: str | None = None
    capture_stall_ms: float = 0.0
    error: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Snapshot:
        """Build from the server's JSON representation."""
        return Snapshot(
            id=data.get("Id", ""),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            name=data.get("Name", ""),
            description=data.get("Description"),
            state=_parse_lenient(SnapshotState, data.get("State")) or SnapshotState.CAPTURING,
            kind=_parse_lenient(SnapshotKind, data.get("Kind")) or SnapshotKind.MANUAL,
            node_id=data.get("NodeId"),
            as_of_utc=_parse_optional_datetime(data.get("AsOfUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            object_count=data.get("ObjectCount", 0),
            version_count=data.get("VersionCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            exclusive_bytes=data.get("ExclusiveBytes"),
            exclusive_bytes_utc=_parse_optional_datetime(data.get("ExclusiveBytesUtc")),
            schedule_id=data.get("ScheduleId"),
            capture_stall_ms=float(data.get("CaptureStallMs", 0) or 0),
            error=data.get("Error"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class SnapshotObjectRecord:
    """An object, noncurrent version, or delete marker as a snapshot holds it (no payload).

    ``state`` is ``Active`` for the current version, ``Noncurrent``, or ``DeleteMarker``. ``key_bytes`` has the key's
    bytes, also for a key that is not valid UTF-8 (then ``key`` is None).
    """

    container_id: str = ""
    container_name: str = ""
    key: str | None = ""
    key_bytes: bytes | None = None
    extent_id: str = ""
    value_type: ValueType = ValueType.STRING
    size_bytes: int = 0
    sha256: str = ""
    md5: str | None = None
    etag: str | None = None
    content_type: str | None = None
    labels: list[str] = field(default_factory=list)
    tags: dict[str, str] = field(default_factory=dict)
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    expires_utc: datetime | None = None
    version: int = 0
    member_count: int = 0
    version_id: str = "null"
    state: str = "Active"
    is_delete_marker: bool = False
    noncurrent_since_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotObjectRecord:
        """Build from the server's JSON representation."""
        key, key_bytes = key_from_wire(data)
        return SnapshotObjectRecord(
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            key=key,
            key_bytes=key_bytes,
            extent_id=data.get("ExtentId", ""),
            value_type=ValueType.parse(data.get("ValueType")),
            size_bytes=data.get("SizeBytes", 0),
            sha256=data.get("Sha256", ""),
            md5=data.get("Md5"),
            etag=data.get("Etag"),
            content_type=data.get("ContentType"),
            labels=list(data.get("Labels") or []),
            tags=dict(data.get("Tags") or {}),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            version=data.get("Version", 0),
            member_count=data.get("MemberCount", 0),
            version_id=data.get("VersionId") or "null",
            state=data.get("State") or "Active",
            is_delete_marker=bool(data.get("IsDeleteMarker", False)),
            noncurrent_since_utc=_parse_optional_datetime(data.get("NoncurrentSinceUtc")),
        )


@dataclass
class SnapshotRollbackChange:
    """A key that a rollback would change. ``change`` is ``Restore`` (the snapshot's value is written over the live one,
    or a missing key comes back) or ``Delete`` (the snapshot does not hold the key). ``key`` is None when it is not valid
    UTF-8; its bytes are then in ``key_base64``."""

    key: str | None = None
    key_base64: str | None = None
    change: str = "Restore"

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotRollbackChange:
        """Build from the server's JSON representation."""
        return SnapshotRollbackChange(
            key=data.get("Key"), key_base64=data.get("KeyBase64"), change=data.get("Change", "Restore")
        )


@dataclass
class SnapshotRollbackResult:
    """The outcome of rolling a container back to a snapshot. ``safety_snapshot_id`` names the snapshot taken first
    (roll back to it to undo), or None when ``preserve_current`` was False."""

    container_name: str = ""
    snapshot_id: str = ""
    safety_snapshot_id: str | None = None
    safety_snapshot_name: str | None = None
    keys_restored: int = 0
    keys_deleted: int = 0
    keys_unchanged: int = 0
    expired_skipped: int = 0
    failed: int = 0
    succeeded: bool = True
    """True when every key was handled (``failed`` is 0). A 200 response does not mean every key succeeded; check
    ``succeeded`` or ``failed``."""
    warnings: list[str] = field(default_factory=list)
    duration_ms: float = 0.0
    dry_run: bool = False
    """True when nothing was changed: the counts are what a rollback at that moment would have done."""
    changes: list[SnapshotRollbackChange] | None = None
    """For a dry run, up to 1000 of the keys a rollback would change; None otherwise."""
    changes_truncated: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotRollbackResult:
        """Build from the server's JSON representation."""
        return SnapshotRollbackResult(
            container_name=data.get("ContainerName", ""),
            snapshot_id=data.get("SnapshotId", ""),
            safety_snapshot_id=data.get("SafetySnapshotId"),
            safety_snapshot_name=data.get("SafetySnapshotName"),
            keys_restored=data.get("KeysRestored", 0),
            keys_deleted=data.get("KeysDeleted", 0),
            keys_unchanged=data.get("KeysUnchanged", 0),
            expired_skipped=data.get("ExpiredSkipped", 0),
            failed=data.get("Failed", 0),
            succeeded=bool(data.get("Succeeded", (data.get("Failed") or 0) == 0)),
            warnings=list(data.get("Warnings") or []),
            duration_ms=float(data.get("DurationMs", 0) or 0),
            dry_run=bool(data.get("DryRun", False)),
            changes=None
            if data.get("Changes") is None
            else [SnapshotRollbackChange.from_wire(change) for change in data["Changes"]],
            changes_truncated=bool(data.get("ChangesTruncated", False)),
        )


@dataclass
class SnapshotSchedulePreview:
    """What a schedule's next run would keep and delete. ``kept`` counts the snapshot that run takes; ``freed_bytes`` is
    the least that deleting ``snapshots`` (newest first) frees, by the last measurement."""

    kept: int = 0
    deleted: int = 0
    freed_bytes: int = 0
    snapshots: list[Snapshot] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotSchedulePreview:
        """Build from the server's JSON representation."""
        return SnapshotSchedulePreview(
            kept=data.get("Kept", 0),
            deleted=data.get("Deleted", 0),
            freed_bytes=data.get("FreedBytes", 0),
            snapshots=[Snapshot.from_wire(item) for item in data.get("Snapshots") or []],
        )


@dataclass
class SnapshotRestoreResult:
    """The outcome of restoring objects from a snapshot."""

    snapshot_id: str = ""
    target_container: str = ""
    keys_restored: int = 0
    bytes_restored: int = 0
    not_found: int = 0
    skipped: int = 0
    expired_skipped: int = 0
    failed: int = 0
    succeeded: bool = True
    """True when every key was handled (``failed`` is 0). A 200 response does not mean every key succeeded; check
    ``succeeded`` or ``failed``."""
    warnings: list[str] = field(default_factory=list)
    duration_ms: float = 0.0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotRestoreResult:
        """Build from the server's JSON representation."""
        return SnapshotRestoreResult(
            snapshot_id=data.get("SnapshotId", ""),
            target_container=data.get("TargetContainer", ""),
            keys_restored=data.get("KeysRestored", 0),
            bytes_restored=data.get("BytesRestored", 0),
            not_found=data.get("NotFound", 0),
            skipped=data.get("Skipped", 0),
            expired_skipped=data.get("ExpiredSkipped", 0),
            failed=data.get("Failed", 0),
            succeeded=bool(data.get("Succeeded", (data.get("Failed") or 0) == 0)),
            warnings=list(data.get("Warnings") or []),
            duration_ms=float(data.get("DurationMs", 0) or 0),
        )


@dataclass
class CloneRecord:
    """A container made by a clone: its source snapshot, and the progress of the copy.

    ``implicit_snapshot`` is True for a clone of a live container, whose snapshot is deleted when the copy finishes
    unless ``keep_snapshot``.
    """

    container_id: str = ""
    container_name: str = ""
    source_container_id: str = ""
    source_container_name: str = ""
    source_snapshot_id: str = ""
    source_snapshot_name: str = ""
    implicit_snapshot: bool = False
    keep_snapshot: bool = False
    state: CloneState | str = CloneState.COPYING
    total_objects: int = 0
    copied_objects: int = 0
    copied_bytes: int = 0
    failed_objects: int = 0
    error: str | None = None
    node_id: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    completed_utc: datetime | None = None
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    percent_complete: float = 0.0
    """Share of the copy done, 0 to 100, as the server computes it: 100 once ``READY``, otherwise copied plus failed
    objects over ``total_objects`` (0 while the total is not known), rounded to one decimal."""

    @staticmethod
    def from_wire(data: dict[str, Any]) -> CloneRecord:
        """Build from the server's JSON representation."""
        return CloneRecord(
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            source_container_id=data.get("SourceContainerId", ""),
            source_container_name=data.get("SourceContainerName", ""),
            source_snapshot_id=data.get("SourceSnapshotId", ""),
            source_snapshot_name=data.get("SourceSnapshotName", ""),
            implicit_snapshot=bool(data.get("ImplicitSnapshot", False)),
            keep_snapshot=bool(data.get("KeepSnapshot", False)),
            state=_parse_lenient(CloneState, data.get("State")) or CloneState.COPYING,
            total_objects=data.get("TotalObjects", 0),
            copied_objects=data.get("CopiedObjects", 0),
            copied_bytes=data.get("CopiedBytes", 0),
            failed_objects=data.get("FailedObjects", 0),
            error=data.get("Error"),
            node_id=data.get("NodeId"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
            percent_complete=float(data.get("PercentComplete", 0) or 0),
        )


@dataclass
class ContainerSnapshotSpace:
    """How a container's space divides: live bytes, bytes only its snapshots hold (deleting every snapshot frees
    them), and bytes its snapshots share with live data."""

    container_name: str = ""
    live_bytes: int = 0
    snapshot_exclusive_bytes: int = 0
    shared_bytes: int = 0
    snapshot_count: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ContainerSnapshotSpace:
        """Build from the server's JSON representation."""
        return ContainerSnapshotSpace(
            container_name=data.get("ContainerName", ""),
            live_bytes=data.get("LiveBytes", 0),
            snapshot_exclusive_bytes=data.get("SnapshotExclusiveBytes", 0),
            shared_bytes=data.get("SharedBytes", 0),
            snapshot_count=data.get("SnapshotCount", 0),
        )


@dataclass
class ContainerLineage:
    """What a container was cloned from (None when it is not a clone), and the clones made from it, newest first."""

    container_name: str = ""
    cloned_from: CloneRecord | None = None
    clones: list[CloneRecord] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ContainerLineage:
        """Build from the server's JSON representation."""
        source = data.get("ClonedFrom")
        return ContainerLineage(
            container_name=data.get("ContainerName", ""),
            cloned_from=CloneRecord.from_wire(source) if source else None,
            clones=[CloneRecord.from_wire(c) for c in (data.get("Clones") or [])],
        )


@dataclass
class SnapshotSchedule:
    """A schedule that takes snapshots of a container and prunes the ones it took.

    ``cron`` is five UTC fields or ``@hourly``, ``@daily``, ``@weekly``, ``@monthly``. ``keep_last`` keeps the newest
    N; ``keep_hourly``, ``keep_daily``, and ``keep_weekly`` keep the newest of each of the last N hours, days, and ISO
    weeks. With no keep rule every snapshot is kept until its own expiry.
    """

    id: str = ""
    container_id: str = ""
    container_name: str = ""
    name: str = ""
    cron: str = ""
    keep_last: int | None = None
    keep_hourly: int | None = None
    keep_daily: int | None = None
    keep_weekly: int | None = None
    enabled: bool = True
    next_run_utc: datetime | None = None
    last_run_utc: datetime | None = None
    last_snapshot_id: str | None = None
    last_error: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotSchedule:
        """Build from the server's JSON representation."""
        return SnapshotSchedule(
            id=data.get("Id", ""),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            name=data.get("Name", ""),
            cron=data.get("Cron", ""),
            keep_last=data.get("KeepLast"),
            keep_hourly=data.get("KeepHourly"),
            keep_daily=data.get("KeepDaily"),
            keep_weekly=data.get("KeepWeekly"),
            enabled=bool(data.get("Enabled", True)),
            next_run_utc=_parse_optional_datetime(data.get("NextRunUtc")),
            last_run_utc=_parse_optional_datetime(data.get("LastRunUtc")),
            last_snapshot_id=data.get("LastSnapshotId"),
            last_error=data.get("LastError"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class ContainerSnapshotStatistics:
    """Container snapshot counters in statistics. ``applicable`` is False when snapshots are turned off
    (``Snapshots.Enabled`` false). Snapshots work in Durable and Memory modes."""

    applicable: bool = True
    snapshot_count: int = 0
    ready_snapshots: int = 0
    exclusive_bytes: int = 0
    referenced_extents: int = 0
    clones_copying: int = 0
    enabled_schedules: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ContainerSnapshotStatistics:
        """Build from the server's JSON representation."""
        return ContainerSnapshotStatistics(
            applicable=bool(data.get("Applicable", True)),
            snapshot_count=data.get("SnapshotCount", 0),
            ready_snapshots=data.get("ReadySnapshots", 0),
            exclusive_bytes=data.get("ExclusiveBytes", 0),
            referenced_extents=data.get("ReferencedExtents", 0),
            clones_copying=data.get("ClonesCopying", 0),
            enabled_schedules=data.get("EnabledSchedules", 0),
        )


@dataclass
class SnapshotCreateRequest:
    """A snapshot request. Every field is optional: ``name`` (1 to 128 letters, digits, ``.``, ``_``, ``-``) defaults
    to ``snap-<time>``; give ``retention_days`` or ``expires_utc``, not both."""

    name: str | None = None
    description: str | None = None
    retention_days: int | None = None
    expires_utc: datetime | str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {}
        if self.name is not None:
            body["Name"] = self.name
        if self.description is not None:
            body["Description"] = self.description
        if self.retention_days is not None:
            body["RetentionDays"] = self.retention_days
        if self.expires_utc is not None:
            body["ExpiresUtc"] = format_expiry(self.expires_utc)
        return body


@dataclass
class SnapshotListRequest:
    """Paging and the kind filter for listing snapshots, newest first. ``max_results`` is 1 to 1000."""

    max_results: int = 100
    skip: int = 0
    continuation_token: str | None = None
    kind: SnapshotKind | str | None = None

    def to_params(self) -> list[tuple[str, str]]:
        """The query string, in the order the server documents."""
        params = _paging_params(self.max_results, self.skip, self.continuation_token)
        if self.kind is not None:
            params.append(("kind", SnapshotKind(self.kind).value))
        return params

    def to_wire(self) -> dict[str, Any]:
        """The WebSocket body."""
        body: dict[str, Any] = {"MaxResults": self.max_results, "Skip": self.skip}
        if self.continuation_token:
            body["ContinuationToken"] = self.continuation_token
        if self.kind is not None:
            body["Kind"] = SnapshotKind(self.kind).value
        return body


@dataclass
class SnapshotObjectListRequest:
    """Paging and filters for listing a snapshot's objects in key order. ``include_versions`` lists noncurrent
    versions and delete markers too."""

    max_results: int = 100
    skip: int = 0
    continuation_token: str | None = None
    prefix: str | None = None
    include_versions: bool = False

    def to_params(self) -> list[tuple[str, str]]:
        """The query string, in the order the server documents."""
        params = _paging_params(self.max_results, self.skip, self.continuation_token)
        if self.prefix:
            params.append(("prefix", self.prefix))
        if self.include_versions:
            params.append(("includeVersions", "true"))
        return params

    def to_wire(self) -> dict[str, Any]:
        """The WebSocket body."""
        body: dict[str, Any] = {
            "MaxResults": self.max_results,
            "Skip": self.skip,
            "IncludeVersions": self.include_versions,
        }
        if self.continuation_token:
            body["ContinuationToken"] = self.continuation_token
        if self.prefix:
            body["Prefix"] = self.prefix
        return body


@dataclass
class SnapshotScheduleListRequest:
    """Paging for listing a container's snapshot schedules by name."""

    max_results: int = 100
    skip: int = 0
    continuation_token: str | None = None

    def to_params(self) -> list[tuple[str, str]]:
        """The query string, in the order the server documents."""
        return _paging_params(self.max_results, self.skip, self.continuation_token)


@dataclass
class SnapshotRollbackRequest:
    """A rollback request. With ``preserve_current`` (the default) a safety snapshot of the container is taken first,
    named ``safety_snapshot_name`` when given."""

    preserve_current: bool = True
    safety_snapshot_name: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"PreserveCurrent": self.preserve_current}
        if self.safety_snapshot_name is not None:
            body["SafetySnapshotName"] = self.safety_snapshot_name
        return body


@dataclass
class SnapshotRestoreRequest:
    """A selective restore: ``keys`` (at most 1000 per call; ``keys_base64`` for keys that are not UTF-8) or
    ``prefix``, or ``all=True`` for every object; into the snapshot's container or into ``target_container`` (created
    when missing). With ``overwrite`` False keys that exist are skipped. The server refuses (400) a request that names
    none of ``keys``, ``keys_base64``, and ``prefix`` and does not set ``all``; to make the container match the
    snapshot, roll back instead."""

    keys: list[str] | None = None
    keys_base64: list[str] | None = None
    prefix: str | None = None
    target_container: str | None = None
    overwrite: bool = True
    all: bool = False
    """Restore every current object of the snapshot. Needed when no keys and no prefix are named. Unlike a rollback it
    takes no safety snapshot and deletes nothing."""

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"Overwrite": self.overwrite}
        if self.keys is not None:
            body["Keys"] = list(self.keys)
        if self.keys_base64 is not None:
            body["KeysBase64"] = list(self.keys_base64)
        if self.prefix is not None:
            body["Prefix"] = self.prefix
        if self.all:
            body["All"] = True
        if self.target_container is not None:
            body["TargetContainer"] = self.target_container
        return body


@dataclass
class CloneCreateRequest:
    """A clone request. ``name`` (the new container) is required. ``keep_snapshot`` keeps the implicit snapshot of a
    clone of a live container; ``wait`` returns once the copy finishes instead of at once."""

    name: str = ""
    keep_snapshot: bool = False
    wait: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return {"Name": self.name, "KeepSnapshot": self.keep_snapshot, "Wait": self.wait}


@dataclass
class SnapshotScheduleRequest:
    """A schedule's settings; the name comes from the path. ``cron`` is required. With ``create_only`` the server refuses
    (409) a name that exists instead of replacing that schedule."""

    cron: str = ""
    keep_last: int | None = None
    keep_hourly: int | None = None
    keep_daily: int | None = None
    keep_weekly: int | None = None
    enabled: bool = True
    create_only: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"Cron": self.cron, "Enabled": self.enabled}
        for name, value in (
            ("KeepLast", self.keep_last),
            ("KeepHourly", self.keep_hourly),
            ("KeepDaily", self.keep_daily),
            ("KeepWeekly", self.keep_weekly),
        ):
            if value is not None:
                body[name] = value
        if self.create_only:
            body["CreateOnly"] = True
        return body


def _paging_params(max_results: int, skip: int, continuation_token: str | None) -> list[tuple[str, str]]:
    """``maxResults``, then ``skip`` when above zero, then ``continuationToken`` when set."""
    params: list[tuple[str, str]] = [("maxResults", str(max_results))]
    if skip > 0:
        params.append(("skip", str(skip)))
    if continuation_token:
        params.append(("continuationToken", continuation_token))
    return params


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
    #: Port clients connect to, for example a container's published port. 0 from a server that does not report it.
    public_port: int = 0
    #: Whether the controller started with the listener; it differs from ``enabled`` until a restart. None from a server that does not report it.
    running: bool | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ProtocolSettings:
        """Build from the server's JSON representation."""
        return ProtocolSettings(
            name=data.get("Name", ""),
            enabled=bool(data.get("Enabled", False)),
            hostname=data.get("Hostname", ""),
            port=data.get("Port", 0),
            scheme=data.get("Scheme", ""),
            public_port=data.get("PublicPort", 0),
            running=data.get("Running"),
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
class DistributedStorageSettings:
    """The ``Distributed`` block of the settings response: how the controller that answered stores data on storage
    nodes. ``seeds`` is empty when the controller runs a storage node itself; the cluster key is never shown."""

    seeds: list[str] = field(default_factory=list)
    cluster_key_set: bool = False
    ca_certificate_file: str | None = None
    write_timeout_ms: int = 0
    hedge_after_ms: int = 0
    storage_node_health_interval_seconds: int = 0
    storage_node_suspect_after_seconds: int = 0
    storage_node_down_after_seconds: int = 0
    repair_delay_seconds: int = 0
    repair_concurrency: int = 0
    repair_bytes_per_second: int = 0
    orphan_grace_seconds: int = 0
    rebalance_tolerance_percent: int = 0
    volume_error_limit: int = 0
    run_background_jobs: bool = False
    scrub_interval_hours: int = 0
    scrub_bytes_per_second: int = 0
    in_process_volumes: list[str] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> DistributedStorageSettings:
        """Build from the server's JSON representation."""
        return DistributedStorageSettings(
            seeds=list(data.get("Seeds") or []),
            cluster_key_set=data.get("ClusterKeySet", False),
            ca_certificate_file=data.get("CaCertificateFile"),
            write_timeout_ms=data.get("WriteTimeoutMs", 0),
            hedge_after_ms=data.get("HedgeAfterMs", 0),
            storage_node_health_interval_seconds=data.get("StorageNodeHealthIntervalSeconds", 0),
            storage_node_suspect_after_seconds=data.get("StorageNodeSuspectAfterSeconds", 0),
            storage_node_down_after_seconds=data.get("StorageNodeDownAfterSeconds", 0),
            repair_delay_seconds=data.get("RepairDelaySeconds", 0),
            repair_concurrency=data.get("RepairConcurrency", 0),
            repair_bytes_per_second=data.get("RepairBytesPerSecond", 0),
            orphan_grace_seconds=data.get("OrphanGraceSeconds", 0),
            rebalance_tolerance_percent=data.get("RebalanceTolerancePercent", 0),
            volume_error_limit=data.get("VolumeErrorLimit", 0),
            run_background_jobs=data.get("RunBackgroundJobs", False),
            scrub_interval_hours=data.get("ScrubIntervalHours", 0),
            scrub_bytes_per_second=data.get("ScrubBytesPerSecond", 0),
            in_process_volumes=list(data.get("InProcessVolumes") or []),
        )


class SettingsState(str, Enum):
    """Whether a controller or a storage node uses the settings of the cluster.

    - ``APPLIED``: It uses them.
    - ``PENDING``: It does not use the latest revision yet.
    - ``FAILED``: It could not apply them and keeps its own values. It tries again.
    - ``OFFLINE``: It does not answer. It gets them when it returns.
    """

    APPLIED = "Applied"
    PENDING = "Pending"
    FAILED = "Failed"
    OFFLINE = "Offline"


@dataclass
class ControllerSettingsState:
    """A controller and the settings of the cluster.

    - ``node_id``: Identifier of the controller.
    - ``hostname``: Its host name.
    - ``state``: Whether it uses the latest revision. A state that the SDK does not know stays its string.
    - ``restart_required``: Settings, by their path in the settings file, that it uses only after its next start.
    - ``error``: Why it could not apply them, with the state ``FAILED``. None otherwise.
    """

    node_id: str = ""
    hostname: str = ""
    state: SettingsState | str = SettingsState.PENDING
    restart_required: list[str] = field(default_factory=list)
    error: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ControllerSettingsState:
        """Build from the server's JSON representation."""
        return ControllerSettingsState(
            node_id=data.get("NodeId", ""),
            hostname=data.get("Hostname", ""),
            state=_parse_lenient(SettingsState, data.get("State")) or SettingsState.PENDING,
            restart_required=list(data.get("RestartRequired") or []),
            error=data.get("Error"),
        )


@dataclass
class StorageNodeSettingsState:
    """A separate storage node and the settings of the cluster that concern storage nodes.

    - ``storage_node_id``: Identifier of the storage node.
    - ``hostname``: Its host name.
    - ``state``: Whether it uses them. A state that the SDK does not know stays its string.
    - ``error``: Why it did not take them, with the state ``FAILED``. None otherwise.
    """

    storage_node_id: str = ""
    hostname: str = ""
    state: SettingsState | str = SettingsState.PENDING
    error: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageNodeSettingsState:
        """Build from the server's JSON representation."""
        return StorageNodeSettingsState(
            storage_node_id=data.get("StorageNodeId", ""),
            hostname=data.get("Hostname", ""),
            state=_parse_lenient(SettingsState, data.get("State")) or SettingsState.PENDING,
            error=data.get("Error"),
        )


@dataclass
class ClusterSettings:
    """The settings that have one value for the whole cluster, and which controllers and storage nodes use them
    (``GET /v1.0/admin/settings/cluster``).

    - ``revision``: Grows by one with every change. 0 when nothing was ever set for the cluster.
    - ``settings``: Values by setting name, as the server spells it (``DistributedRepairConcurrency``).
    - ``updated_utc``: When they last changed. None when nothing was ever set.
    - ``updated_by``: Controller that took the last change. None when nothing was ever set.
    - ``controllers``: The controllers.
    - ``storage_nodes``: The separate storage nodes, when the interval or the speed of scrubbing is set. Those are the
      only settings that they get.
    """

    revision: int = 0
    settings: dict[str, Any] = field(default_factory=dict)
    updated_utc: datetime | None = None
    updated_by: str | None = None
    controllers: list[ControllerSettingsState] = field(default_factory=list)
    storage_nodes: list[StorageNodeSettingsState] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ClusterSettings:
        """Build from the server's JSON representation."""
        return ClusterSettings(
            revision=data.get("Revision", 0),
            settings=dict(data.get("Settings") or {}),
            updated_utc=_parse_optional_datetime(data.get("UpdatedUtc")),
            updated_by=data.get("UpdatedBy"),
            controllers=[ControllerSettingsState.from_wire(c) for c in (data.get("Controllers") or [])],
            storage_nodes=[StorageNodeSettingsState.from_wire(n) for n in (data.get("StorageNodes") or [])],
        )


@dataclass
class NfsTlsSettings:
    """RPC-with-TLS (RFC 9289) for NFS.

    - ``pem_certificate_file``: PEM file with the server certificate and its chain, or None for no TLS
      (``Nfs.Tls.PemCertificateFile``).
    - ``pem_private_key_file``: PEM file with the private key, or None when the certificate file holds it
      (``Nfs.Tls.PemPrivateKeyFile``).
    - ``required``: Whether connections without TLS are refused (``Nfs.Tls.Required``).
    - ``configured``: Whether a certificate is configured. Read-only.
    """

    pem_certificate_file: str | None = None
    pem_private_key_file: str | None = None
    required: bool = False
    configured: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> NfsTlsSettings:
        """Build from the server's JSON representation."""
        data = data or {}
        return NfsTlsSettings(
            pem_certificate_file=data.get("PemCertificateFile"),
            pem_private_key_file=data.get("PemPrivateKeyFile"),
            required=bool(data.get("Required", False)),
            configured=bool(data.get("Configured", False)),
        )


@dataclass
class ProxyProtocolSettings:
    """PROXY protocol on a listener: which load balancers may say what a client's address is.

    - ``enabled``: Whether a PROXY protocol header is accepted from the trusted proxies (``ProxyProtocol.Enabled``).
    - ``trusted_proxies``: Addresses and CIDR ranges that may send a header (``ProxyProtocol.TrustedProxies``).
    - ``header_timeout_ms``: Milliseconds a header may take to finish once it has started
      (``ProxyProtocol.HeaderTimeoutMs``).
    """

    enabled: bool = False
    trusted_proxies: list[str] = field(default_factory=list)
    header_timeout_ms: int = 5000

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> ProxyProtocolSettings:
        """Build from the server's JSON representation."""
        data = data or {}
        return ProxyProtocolSettings(
            enabled=bool(data.get("Enabled", False)),
            trusted_proxies=list(data.get("TrustedProxies") or []),
            header_timeout_ms=data.get("HeaderTimeoutMs", 5000),
        )


@dataclass
class FilesSettings:
    """The ``Files`` block of the settings response: how file content, folders, and locks are kept.

    - ``piece_bytes``: Size of the pieces that content is cut into, for containers created without their own (``Files.PieceBytes``).
    - ``inline_max_bytes``: Largest file content kept in the database row, in bytes (``Files.InlineMaxBytes``).
    - ``manifest_checkpoint_every``: Changes of an object between full manifest records (``Files.ManifestCheckpointEvery``).
    - ``default_file_mode``: Permission bits of a file written without any, as a decimal number: 420 is octal 0644 (``Files.DefaultFileMode``).
    - ``default_directory_mode``: Permission bits of a folder created without any, as a decimal number: 493 is octal 0755 (``Files.DefaultDirectoryMode``).
    - ``default_uid``: Owner of an object written without one (``Files.DefaultUid``).
    - ``default_gid``: Group of an object written without one (``Files.DefaultGid``).
    - ``feature_check_interval_seconds``: Seconds between checks whether every controller supports partial content (``Files.FeatureCheckIntervalSeconds``).
    - ``entry_cache_entries``: Resolved paths each controller keeps (``Files.EntryCacheEntries``).
    - ``write_back_max_bytes``: Bytes of not yet stable writes a controller keeps in memory (``Files.WriteBackMaxBytes``).
    - ``write_back_max_age_ms``: Milliseconds such a write waits at most before it is stored (``Files.WriteBackMaxAgeMs``).
    - ``compaction_max_bytes_per_second``: Bytes per second that compaction of small pieces may rewrite. 0 when it is off (``Files.CompactionMaxBytesPerSecond``).
    - ``lock_lease_seconds``: Seconds a lock of a controller that stopped is kept (``Files.LockLeaseSeconds``).
    - ``rename_batch_keys``: Keys that one step of a folder rename moves (``Files.RenameBatchKeys``).
    - ``rename_workers``: Folder renames a controller works on at once (``Files.RenameWorkers``).
    - ``deferred_delete_interval_seconds``: Seconds between passes that remove the content of deleted files (``Files.DeferredDeleteIntervalSeconds``).
    - ``deferred_delete_batch_size``: Files that one such pass takes (``Files.DeferredDeleteBatchSize``).
    - ``deferred_delete_workers``: Workers that remove such content (``Files.DeferredDeleteWorkers``).
    - ``max_symlink_depth``: Links one path may pass through (``Files.MaxSymlinkDepth``).
    - ``max_link_count``: Most names a file can have (``Files.MaxLinkCount``).
    - ``enforce_mode_bits``: Whether POSIX mode bits are checked for file protocol requests (``Files.EnforceModeBits``).
    """

    piece_bytes: int = 4194304
    inline_max_bytes: int = 4096
    manifest_checkpoint_every: int = 64
    default_file_mode: int = 420
    default_directory_mode: int = 493
    default_uid: int = 0
    default_gid: int = 0
    feature_check_interval_seconds: int = 30
    entry_cache_entries: int = 100000
    write_back_max_bytes: int = 268435456
    write_back_max_age_ms: int = 5000
    compaction_max_bytes_per_second: int = 67108864
    lock_lease_seconds: int = 90
    rename_batch_keys: int = 1000
    rename_workers: int = 2
    deferred_delete_interval_seconds: int = 10
    deferred_delete_batch_size: int = 100
    deferred_delete_workers: int = 1
    max_symlink_depth: int = 40
    max_link_count: int = 65000
    enforce_mode_bits: bool = True

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> FilesSettings:
        """Build from the server's JSON representation."""
        data = data or {}
        return FilesSettings(
            piece_bytes=data.get("PieceBytes", 4194304),
            inline_max_bytes=data.get("InlineMaxBytes", 4096),
            manifest_checkpoint_every=data.get("ManifestCheckpointEvery", 64),
            default_file_mode=data.get("DefaultFileMode", 420),
            default_directory_mode=data.get("DefaultDirectoryMode", 493),
            default_uid=data.get("DefaultUid", 0),
            default_gid=data.get("DefaultGid", 0),
            feature_check_interval_seconds=data.get("FeatureCheckIntervalSeconds", 30),
            entry_cache_entries=data.get("EntryCacheEntries", 100000),
            write_back_max_bytes=data.get("WriteBackMaxBytes", 268435456),
            write_back_max_age_ms=data.get("WriteBackMaxAgeMs", 5000),
            compaction_max_bytes_per_second=data.get("CompactionMaxBytesPerSecond", 67108864),
            lock_lease_seconds=data.get("LockLeaseSeconds", 90),
            rename_batch_keys=data.get("RenameBatchKeys", 1000),
            rename_workers=data.get("RenameWorkers", 2),
            deferred_delete_interval_seconds=data.get("DeferredDeleteIntervalSeconds", 10),
            deferred_delete_batch_size=data.get("DeferredDeleteBatchSize", 100),
            deferred_delete_workers=data.get("DeferredDeleteWorkers", 1),
            max_symlink_depth=data.get("MaxSymlinkDepth", 40),
            max_link_count=data.get("MaxLinkCount", 65000),
            enforce_mode_bits=bool(data.get("EnforceModeBits", True)),
        )


@dataclass
class NfsSettings:
    """The ``Nfs`` block of the settings response, without the file handle secret, which the server never shows.

    - ``enabled``: Whether the NFS listeners run (``Nfs.Enabled``).
    - ``hostname``: Address the listeners bind, ``*`` for every IPv4 address (``Nfs.Hostname``).
    - ``port``: The port of NFSv3 and every NFSv4 minor version (``Nfs.Port``).
    - ``mount_port``: The MOUNT port, for NFSv3 clients (``Nfs.MountPort``).
    - ``lock_manager_port``: The NLM (lock manager) port, for NFSv3 clients (``Nfs.LockManagerPort``).
    - ``rpc_bind_port``: The rpcbind (portmapper) port, for NFSv3 clients. 0 when it is off (``Nfs.RpcBindPort``).
    - ``nsm_port``: The status monitor (NSM) port, where an NFSv3 client that restarted says so. 0 picks a free port
      (``Nfs.NsmPort``).
    - ``enable_nsm_udp``: Whether that is heard over UDP too. Such a message can be forged, and releases the client's locks
      (``Nfs.EnableNsmUdp``).
    - ``server_hostnames``: Names and addresses clients mount by; NFSv3 clients are told that these restarted
      (``Nfs.ServerHostnames``).
    - ``enable_v3``: Whether NFSv3 is served, with MOUNT and NLM (``Nfs.EnableV3``).
    - ``enable_v40``: Whether NFSv4.0 is served (``Nfs.EnableV40``).
    - ``enable_v41``: Whether NFSv4.1 is served (``Nfs.EnableV41``).
    - ``enable_v42``: Whether NFSv4.2 is served (``Nfs.EnableV42``).
    - ``tls``: RPC-with-TLS (``Nfs.Tls``).
    - ``grace_period_seconds``: Seconds clients have to reclaim their locks after a controller fails
      (``Nfs.GracePeriodSeconds``).
    - ``snapshot_directory``: Whether every folder has a hidden ``.snapshot`` with the container's snapshots
      (``Nfs.SnapshotDirectory``).
    - ``max_connections``: Most connections at once (``Nfs.MaxConnections``).
    - ``max_io_bytes``: Largest read and write offered to clients, in bytes (``Nfs.MaxIoBytes``).
    - ``proxy_protocol``: PROXY protocol from a load balancer (``Nfs.ProxyProtocol``).
    """

    enabled: bool = False
    hostname: str = "*"
    port: int = 2049
    mount_port: int = 20048
    lock_manager_port: int = 32803
    rpc_bind_port: int = 111
    nsm_port: int = 0
    enable_nsm_udp: bool = False
    server_hostnames: list[str] = field(default_factory=list)
    enable_v3: bool = True
    enable_v40: bool = True
    enable_v41: bool = True
    enable_v42: bool = True
    tls: NfsTlsSettings = field(default_factory=NfsTlsSettings)
    grace_period_seconds: int = 90
    snapshot_directory: bool = True
    max_connections: int = 1024
    max_io_bytes: int = 1048576
    proxy_protocol: ProxyProtocolSettings = field(default_factory=ProxyProtocolSettings)

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> NfsSettings:
        """Build from the server's JSON representation."""
        data = data or {}
        return NfsSettings(
            enabled=bool(data.get("Enabled", False)),
            hostname=data.get("Hostname", "*"),
            port=data.get("Port", 2049),
            mount_port=data.get("MountPort", 20048),
            lock_manager_port=data.get("LockManagerPort", 32803),
            rpc_bind_port=data.get("RpcBindPort", 111),
            nsm_port=data.get("NsmPort", 0),
            enable_nsm_udp=bool(data.get("EnableNsmUdp", False)),
            server_hostnames=list(data.get("ServerHostnames") or []),
            enable_v3=bool(data.get("EnableV3", True)),
            enable_v40=bool(data.get("EnableV40", True)),
            enable_v41=bool(data.get("EnableV41", True)),
            enable_v42=bool(data.get("EnableV42", True)),
            tls=NfsTlsSettings.from_wire(data.get("Tls")),
            grace_period_seconds=data.get("GracePeriodSeconds", 90),
            snapshot_directory=bool(data.get("SnapshotDirectory", True)),
            max_connections=data.get("MaxConnections", 1024),
            max_io_bytes=data.get("MaxIoBytes", 1048576),
            proxy_protocol=ProxyProtocolSettings.from_wire(data.get("ProxyProtocol")),
        )


@dataclass
class SmbSettings:
    """The ``Smb`` block of the settings response, without the account key.

    - ``enabled``: Whether the SMB listener runs (``Smb.Enabled``). Changes at the next start.
    - ``hostname``: Address the listener binds (``Smb.Hostname``), ``*`` for every address.
    - ``port``: TCP port (``Smb.Port``).
    - ``min_dialect``, ``max_dialect``: Lowest dialect accepted and highest offered: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1.
    - ``server_name``: NetBIOS name as set (``Smb.ServerName``), or None for the host name.
    - ``effective_server_name``: The NetBIOS name the server uses.
    - ``allow_guest``: Whether guest sessions are accepted (``Smb.AllowGuest``).
    - ``previous_versions``: Whether snapshots are offered as previous versions (``Smb.PreviousVersions``).
    - ``guest_uid``, ``guest_gid``: POSIX IDs of guests.
    - ``min_account_password_length``: Shortest password an account may have.
    - ``max_connections``: Most connections at once.
    - ``max_credits``: Most credits, and so requests waiting at once, of one connection.
    - ``account_key_set``: Whether ``Smb.AccountKey`` is set. The key itself is never shown.
    - ``accounts``: Names of the accounts defined in ``Smb.Accounts``.
    """

    enabled: bool = False
    hostname: str = "*"
    port: int = 445
    min_dialect: str = ""
    max_dialect: str = ""
    server_name: str | None = None
    effective_server_name: str = ""
    allow_guest: bool = False
    previous_versions: bool = True
    guest_uid: int = 65534
    guest_gid: int = 65534
    min_account_password_length: int = 12
    max_connections: int = 1024
    max_credits: int = 8192
    account_key_set: bool = False
    accounts: list[str] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> SmbSettings:
        """Build from the server's JSON representation."""
        data = data or {}
        return SmbSettings(
            enabled=bool(data.get("Enabled", False)),
            hostname=data.get("Hostname", "*"),
            port=data.get("Port", 445),
            min_dialect=data.get("MinDialect", ""),
            max_dialect=data.get("MaxDialect", ""),
            server_name=data.get("ServerName"),
            effective_server_name=data.get("EffectiveServerName", ""),
            allow_guest=bool(data.get("AllowGuest", False)),
            previous_versions=bool(data.get("PreviousVersions", True)),
            guest_uid=data.get("GuestUid", 65534),
            guest_gid=data.get("GuestGid", 65534),
            min_account_password_length=data.get("MinAccountPasswordLength", 12),
            max_connections=data.get("MaxConnections", 1024),
            max_credits=data.get("MaxCredits", 8192),
            account_key_set=bool(data.get("AccountKeySet", False)),
            accounts=list(data.get("Accounts") or []),
        )


@dataclass
class ServerSettings:
    """Node settings from ``GET`` and ``PUT /v1.0/admin/settings``.

    ``mode`` is the mode in the settings file, which applies at the next start. After an update,
    ``applied_live`` names the settings that took effect at once (by settings-file path, for example
    ``Storage.Memory.EvictionPolicy``), ``restart_required`` the ones that wait for the next start, and
    ``warnings`` carries only mode-switch data-loss notices. ``set_for_cluster`` names the settings that have
    one value for the whole cluster, as the server spells them; this controller alone cannot change them.
    ``cluster`` has those settings, and which controllers use them, after ``update_cluster_settings``, and is
    None otherwise.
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
    distributed: DistributedStorageSettings = field(default_factory=DistributedStorageSettings)
    analytics: AnalyticsSettings = field(default_factory=AnalyticsSettings)
    smb: SmbSettings = field(default_factory=SmbSettings)
    nfs: NfsSettings = field(default_factory=NfsSettings)
    files: FilesSettings = field(default_factory=FilesSettings)
    applied_live: list[str] = field(default_factory=list)
    restart_required: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    set_for_cluster: list[str] = field(default_factory=list)
    cluster: ClusterSettings | None = None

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
            distributed=DistributedStorageSettings.from_wire(data.get("Distributed") or {}),
            analytics=AnalyticsSettings.from_wire(data.get("Analytics")),
            smb=SmbSettings.from_wire(data.get("Smb")),
            nfs=NfsSettings.from_wire(data.get("Nfs")),
            files=FilesSettings.from_wire(data.get("Files")),
            applied_live=list(data.get("AppliedLive") or []),
            restart_required=list(data.get("RestartRequired") or []),
            warnings=list(data.get("Warnings") or []),
            set_for_cluster=list(data.get("SetForCluster") or []),
            cluster=ClusterSettings.from_wire(data["Cluster"]) if data.get("Cluster") else None,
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
    "distributed_seeds": "DistributedSeeds",
    "distributed_write_timeout_ms": "DistributedWriteTimeoutMs",
    "distributed_hedge_after_ms": "DistributedHedgeAfterMs",
    "distributed_storage_node_health_interval_seconds": "DistributedStorageNodeHealthIntervalSeconds",
    "distributed_storage_node_suspect_after_seconds": "DistributedStorageNodeSuspectAfterSeconds",
    "distributed_storage_node_down_after_seconds": "DistributedStorageNodeDownAfterSeconds",
    "distributed_repair_delay_seconds": "DistributedRepairDelaySeconds",
    "distributed_repair_concurrency": "DistributedRepairConcurrency",
    "distributed_repair_bytes_per_second": "DistributedRepairBytesPerSecond",
    "distributed_orphan_grace_seconds": "DistributedOrphanGraceSeconds",
    "distributed_rebalance_tolerance_percent": "DistributedRebalanceTolerancePercent",
    "distributed_volume_error_limit": "DistributedVolumeErrorLimit",
    "distributed_run_background_jobs": "DistributedRunBackgroundJobs",
    "distributed_scrub_interval_hours": "DistributedScrubIntervalHours",
    "distributed_scrub_bytes_per_second": "DistributedScrubBytesPerSecond",
    **ANALYTICS_SETTINGS_UPDATE_FIELDS,
    "smb_enabled": "SmbEnabled",
    "smb_port": "SmbPort",
    "smb_min_dialect": "SmbMinDialect",
    "smb_max_dialect": "SmbMaxDialect",
    "smb_server_name": "SmbServerName",
    "smb_allow_guest": "SmbAllowGuest",
    "smb_previous_versions": "SmbPreviousVersions",
    "smb_guest_uid": "SmbGuestUid",
    "smb_guest_gid": "SmbGuestGid",
    "smb_min_account_password_length": "SmbMinAccountPasswordLength",
    "smb_max_connections": "SmbMaxConnections",
    "smb_max_credits": "SmbMaxCredits",
    "files_enforce_mode_bits": "FilesEnforceModeBits",
    "files_max_link_count": "FilesMaxLinkCount",
    "files_max_symlink_depth": "FilesMaxSymlinkDepth",
    "files_piece_bytes": "FilesPieceBytes",
    "files_inline_max_bytes": "FilesInlineMaxBytes",
    "files_manifest_checkpoint_every": "FilesManifestCheckpointEvery",
    "files_default_file_mode": "FilesDefaultFileMode",
    "files_default_directory_mode": "FilesDefaultDirectoryMode",
    "files_default_uid": "FilesDefaultUid",
    "files_default_gid": "FilesDefaultGid",
    "files_feature_check_interval_seconds": "FilesFeatureCheckIntervalSeconds",
    "files_entry_cache_entries": "FilesEntryCacheEntries",
    "files_write_back_max_bytes": "FilesWriteBackMaxBytes",
    "files_write_back_max_age_ms": "FilesWriteBackMaxAgeMs",
    "files_compaction_max_bytes_per_second": "FilesCompactionMaxBytesPerSecond",
    "files_lock_lease_seconds": "FilesLockLeaseSeconds",
    "files_rename_batch_keys": "FilesRenameBatchKeys",
    "files_rename_workers": "FilesRenameWorkers",
    "files_deferred_delete_interval_seconds": "FilesDeferredDeleteIntervalSeconds",
    "files_deferred_delete_batch_size": "FilesDeferredDeleteBatchSize",
    "files_deferred_delete_workers": "FilesDeferredDeleteWorkers",
    "nfs_enabled": "NfsEnabled",
    "nfs_hostname": "NfsHostname",
    "nfs_port": "NfsPort",
    "nfs_mount_port": "NfsMountPort",
    "nfs_lock_manager_port": "NfsLockManagerPort",
    "nfs_rpc_bind_port": "NfsRpcBindPort",
    "nfs_nsm_port": "NfsNsmPort",
    "nfs_enable_nsm_udp": "NfsEnableNsmUdp",
    "nfs_server_hostnames": "NfsServerHostnames",
    "nfs_enable_v3": "NfsEnableV3",
    "nfs_enable_v40": "NfsEnableV40",
    "nfs_enable_v41": "NfsEnableV41",
    "nfs_enable_v42": "NfsEnableV42",
    "nfs_tls_pem_certificate_file": "NfsTlsPemCertificateFile",
    "nfs_tls_pem_private_key_file": "NfsTlsPemPrivateKeyFile",
    "nfs_tls_required": "NfsTlsRequired",
    "nfs_grace_period_seconds": "NfsGracePeriodSeconds",
    "nfs_snapshot_directory": "NfsSnapshotDirectory",
    "nfs_proxy_protocol_enabled": "NfsProxyProtocolEnabled",
    "nfs_trusted_proxies": "NfsTrustedProxies",
    "nfs_proxy_protocol_header_timeout_ms": "NfsProxyProtocolHeaderTimeoutMs",
    "nfs_max_connections": "NfsMaxConnections",
    "nfs_max_io_bytes": "NfsMaxIoBytes",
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
    # Distributed storage: the flat Distributed* fields of the settings API.
    distributed_seeds: list[str] | None = None
    distributed_write_timeout_ms: int | None = None
    distributed_hedge_after_ms: int | None = None
    distributed_storage_node_health_interval_seconds: int | None = None
    distributed_storage_node_suspect_after_seconds: int | None = None
    distributed_storage_node_down_after_seconds: int | None = None
    distributed_repair_delay_seconds: int | None = None
    distributed_repair_concurrency: int | None = None
    distributed_repair_bytes_per_second: int | None = None
    distributed_orphan_grace_seconds: int | None = None
    distributed_rebalance_tolerance_percent: int | None = None
    distributed_volume_error_limit: int | None = None
    distributed_run_background_jobs: bool | None = None
    distributed_scrub_interval_hours: int | None = None
    distributed_scrub_bytes_per_second: int | None = None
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
    # SMB (FP8): the flat Smb* fields of the settings API. smb_enabled, smb_port, the dialects, smb_server_name (an
    # empty string clears it), and smb_max_connections apply at the next start; the guest fields,
    # smb_max_credits, and smb_min_account_password_length apply at once.
    smb_enabled: bool | None = None
    smb_port: int | None = None
    smb_min_dialect: str | None = None
    smb_max_dialect: str | None = None
    smb_server_name: str | None = None
    smb_allow_guest: bool | None = None
    smb_previous_versions: bool | None = None
    smb_guest_uid: int | None = None
    smb_guest_gid: int | None = None
    smb_min_account_password_length: int | None = None
    smb_max_connections: int | None = None
    smb_max_credits: int | None = None
    # Files (FP6.7): most names a file can have, and links one path may pass through. Both apply at once.
    files_enforce_mode_bits: bool | None = None
    files_max_link_count: int | None = None
    files_max_symlink_depth: int | None = None
    # The rest of the Files block. The rename and deferred delete workers change at the next start, the others at once.
    # The two modes are decimal numbers: octal 0644 is 420, or 0o644.
    files_piece_bytes: int | None = None
    files_inline_max_bytes: int | None = None
    files_manifest_checkpoint_every: int | None = None
    files_default_file_mode: int | None = None
    files_default_directory_mode: int | None = None
    files_default_uid: int | None = None
    files_default_gid: int | None = None
    files_feature_check_interval_seconds: int | None = None
    files_entry_cache_entries: int | None = None
    files_write_back_max_bytes: int | None = None
    files_write_back_max_age_ms: int | None = None
    files_compaction_max_bytes_per_second: int | None = None
    files_lock_lease_seconds: int | None = None
    files_rename_batch_keys: int | None = None
    files_rename_workers: int | None = None
    files_deferred_delete_interval_seconds: int | None = None
    files_deferred_delete_batch_size: int | None = None
    files_deferred_delete_workers: int | None = None
    # NFS (FP7): the flat Nfs* fields of the settings API. nfs_grace_period_seconds, nfs_snapshot_directory, and
    # nfs_server_hostnames apply at once, the rest at the next start. An empty string clears a TLS file; nfs_rpc_bind_port 0 turns
    # rpcbind off, and nfs_nsm_port 0 picks a free port.
    nfs_enabled: bool | None = None
    nfs_hostname: str | None = None
    nfs_port: int | None = None
    nfs_mount_port: int | None = None
    nfs_lock_manager_port: int | None = None
    nfs_rpc_bind_port: int | None = None
    nfs_nsm_port: int | None = None
    nfs_enable_nsm_udp: bool | None = None
    nfs_server_hostnames: list[str] | None = None
    nfs_enable_v3: bool | None = None
    nfs_enable_v40: bool | None = None
    nfs_enable_v41: bool | None = None
    nfs_enable_v42: bool | None = None
    nfs_tls_pem_certificate_file: str | None = None
    nfs_tls_pem_private_key_file: str | None = None
    nfs_tls_required: bool | None = None
    nfs_grace_period_seconds: int | None = None
    nfs_snapshot_directory: bool | None = None
    nfs_proxy_protocol_enabled: bool | None = None
    nfs_trusted_proxies: list[str] | None = None
    nfs_proxy_protocol_header_timeout_ms: int | None = None
    nfs_max_connections: int | None = None
    nfs_max_io_bytes: int | None = None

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


# ---------------------------------------------------------------- storage administration


class NodeRole(str, Enum):
    """What a member of the cluster does."""

    # Serves clients and owns no data.
    CONTROLLER = "Controller"
    # Keeps shards.
    STORAGE_NODE = "StorageNode"


class StorageNodeState(str, Enum):
    """State of a storage node. When several apply, the one that says most about the data wins: Retired, Drained,
    Down, Suspect, Draining, Healthy."""

    # It answers, and takes new shards.
    HEALTHY = "Healthy"
    # It has not answered for a short time. Nothing is written to it, and reads prefer others.
    SUSPECT = "Suspect"
    # It has not answered for longer. Its shards count as unavailable, and are rebuilt elsewhere after a delay.
    DOWN = "Down"
    # Its shards are moving to other storage nodes. It takes no new ones.
    DRAINING = "Draining"
    # It holds no shards and can be retired.
    DRAINED = "Drained"
    # It left the cluster for good.
    RETIRED = "Retired"


class StorageVolumeState(str, Enum):
    """What an operator wants of a volume."""

    # It takes new shards.
    ACTIVE = "Active"
    # Its shards are moving to other volumes. It takes no new ones.
    DRAINING = "Draining"
    # It holds no shards and can be retired.
    DRAINED = "Drained"
    # It is no longer used.
    RETIRED = "Retired"


class VolumeHealth(str, Enum):
    """Whether a volume can be used."""

    # Reads and writes work.
    HEALTHY = "Healthy"
    # A write failed. The volume still serves reads.
    READ_ONLY = "ReadOnly"
    # The volume cannot be used.
    FAILED = "Failed"


class StorageBackend(str, Enum):
    """Where a storage node keeps its shards."""

    # Files on the node's volumes, flushed before a write is confirmed.
    DISK = "Disk"
    # Process memory. Everything is lost when the process ends.
    MEMORY = "Memory"


class ProtectionScheme(str, Enum):
    """How a protection policy keeps extents safe."""

    # Whole copies.
    REPLICATION = "Replication"
    # Data shards and parity shards.
    ERASURE_CODING = "ErasureCoding"


class FailureDomainLevel(str, Enum):
    """What two shards of an extent never share."""

    # A zone.
    ZONE = "Zone"
    # A rack.
    RACK = "Rack"
    # A host.
    HOST = "Host"


class StorageHealthStatus(str, Enum):
    """Whether the data is safe."""

    # Every extent has all its shards.
    HEALTHY = "Healthy"
    # An extent misses a shard and can still lose one, or a storage node or volume does not work.
    DEGRADED = "Degraded"
    # An extent that should survive a loss no longer can.
    AT_RISK = "AtRisk"
    # An extent cannot be read.
    UNAVAILABLE = "Unavailable"


class StorageJobKind(str, Enum):
    """What a storage job does."""

    # Rebuilds shards that are missing, damaged, or on a storage node that is down.
    REPAIR = "Repair"
    # Moves every shard off a storage node or volume.
    DRAIN = "Drain"
    # Rewrites extents with the protection policy their container has now.
    REPROTECT = "Reprotect"
    # Moves shards from full volumes to empty ones.
    REBALANCE = "Rebalance"
    # Deletes files that no database row names.
    ORPHAN_PURGE = "OrphanPurge"


class StorageJobState(str, Enum):
    """State of a storage job."""

    # It waits for a controller.
    QUEUED = "Queued"
    # A controller works on it.
    RUNNING = "Running"
    # It is done.
    COMPLETED = "Completed"
    # It gave up. It can be retried.
    FAILED = "Failed"
    # An operator stopped it.
    CANCELLED = "Cancelled"


class StorageJobReason(str, Enum):
    """Why a storage job exists."""

    # A storage node or volume is gone.
    STORAGE_NODE_DOWN = "StorageNodeDown"
    # A write landed on fewer storage nodes than its policy asks for.
    DEGRADED_WRITE = "DegradedWrite"
    # A checksum failed.
    CORRUPT_SHARD = "CorruptShard"
    # A storage node does not have a shard that it should have.
    MISSING_SHARD = "MissingShard"
    # An operator asked for it.
    OPERATOR_REQUEST = "OperatorRequest"


class RebalancePlanState(str, Enum):
    """State of a rebalance plan."""

    # Its moves are being worked out.
    PLANNING = "Planning"
    # Its moves are known, and none has started.
    READY = "Ready"
    # Shards are moving.
    RUNNING = "Running"
    # An operator paused it.
    PAUSED = "Paused"
    # Every move has been tried.
    COMPLETED = "Completed"
    # An operator stopped it.
    CANCELLED = "Cancelled"
    # It could not be planned, or it gave up.
    FAILED = "Failed"


class RebalanceMoveState(str, Enum):
    """State of one move of a rebalance plan."""

    # It waits.
    PENDING = "Pending"
    # The shard is being copied.
    RUNNING = "Running"
    # The shard has moved.
    COMPLETED = "Completed"
    # The shard stayed where it was.
    FAILED = "Failed"
    # The extent changed or went away before its turn.
    SKIPPED = "Skipped"


class ClusterKeyMatch(str, Enum):
    """Which cluster key a request was signed with."""

    # The current key.
    CURRENT = "Current"
    # The previous key, during a rotation.
    PREVIOUS = "Previous"


@dataclass
class FailureDomain:
    """Where a storage node is. Shards of one extent go to different domains, so that one failure takes at most one
    of them.

    - ``zone``: Zone, such as a data center or an availability zone.
    - ``rack``: Rack within the zone.
    - ``host``: Machine. None means the host name of the operating system.
    """

    zone: str = ""
    rack: str = ""
    host: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FailureDomain:
        """Build from the server's JSON representation."""
        return FailureDomain(
            zone=data.get("Zone", ""),
            rack=data.get("Rack", ""),
            host=data.get("Host"),
        )


@dataclass
class StorageNode:
    """A storage node as the cluster knows it.

    - ``id``: Identifier, prefix ``stn_``. The storage node keeps it in the labels of its volumes.
    - ``hostname``: Host name that the storage node reports.
    - ``address``: Where controllers reach it. in-process when it runs inside a controller.
    - ``is_in_process``: Whether it runs inside a controller.
    - ``backend``: Where it keeps shards.
    - ``version``: Version of its software.
    - ``protocol_version``: Version of the protocol that it speaks.
    - ``failure_domain``: Where it is.
    - ``state``: State.
    - ``repair_starts_utc``: When the shards of a storage node that is down start to be rebuilt. None while it is not
      down.
    - ``repair_started_utc``: When that rebuild started. None while it has not.
    - ``cluster_key_match``: Which of its cluster keys the controllers use.
    - ``last_seen_utc``: When a controller last had an answer from it.
    - ``last_error``: Why it does not answer, or why it is not used.
    - ``last_error_code``: Why, as a code: the error that the storage node gave, or Unavailable.
    - ``drain_job_id``: The job that empties it.
    - ``volume_count``: Volumes that it has.
    - ``shard_count``: Shards that it holds.
    - ``total_bytes``: Size of its volumes.
    - ``used_bytes``: Bytes in use on them.
    - ``free_bytes``: Bytes that shards can still take.
    - ``error_count``: Damaged and unreadable shards found on it.
    - ``created_utc``: When the cluster first saw it.
    - ``last_update_utc``: When this record last changed.
    """

    id: str = ""
    hostname: str = ""
    address: str = ""
    is_in_process: bool = False
    backend: StorageBackend = StorageBackend.DISK
    version: str = ""
    protocol_version: str = ""
    failure_domain: FailureDomain = field(default_factory=FailureDomain)
    state: StorageNodeState = StorageNodeState.HEALTHY
    repair_starts_utc: datetime | None = None
    repair_started_utc: datetime | None = None
    cluster_key_match: ClusterKeyMatch = ClusterKeyMatch.CURRENT
    last_seen_utc: datetime | None = None
    last_error: str | None = None
    last_error_code: str | None = None
    drain_job_id: str | None = None
    volume_count: int = 0
    shard_count: int = 0
    total_bytes: int = 0
    used_bytes: int = 0
    free_bytes: int = 0
    error_count: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageNode:
        """Build from the server's JSON representation."""
        return StorageNode(
            id=data.get("Id", ""),
            hostname=data.get("Hostname", ""),
            address=data.get("Address", ""),
            is_in_process=data.get("IsInProcess", False),
            backend=_parse_lenient(StorageBackend, data.get("Backend")) or StorageBackend.DISK,
            version=data.get("Version", ""),
            protocol_version=data.get("ProtocolVersion", ""),
            failure_domain=FailureDomain.from_wire(data.get("FailureDomain") or {}),
            state=_parse_lenient(StorageNodeState, data.get("State")) or StorageNodeState.HEALTHY,
            repair_starts_utc=_parse_optional_datetime(data.get("RepairStartsUtc")),
            repair_started_utc=_parse_optional_datetime(data.get("RepairStartedUtc")),
            cluster_key_match=_parse_lenient(ClusterKeyMatch, data.get("ClusterKeyMatch")) or ClusterKeyMatch.CURRENT,
            last_seen_utc=_parse_optional_datetime(data.get("LastSeenUtc")),
            last_error=data.get("LastError"),
            last_error_code=data.get("LastErrorCode"),
            drain_job_id=data.get("DrainJobId"),
            volume_count=data.get("VolumeCount", 0),
            shard_count=data.get("ShardCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            used_bytes=data.get("UsedBytes", 0),
            free_bytes=data.get("FreeBytes", 0),
            error_count=data.get("ErrorCount", 0),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class StorageVolume:
    """A volume of a storage node as the cluster knows it.

    - ``id``: Identifier, prefix ``vol_``.
    - ``storage_node_id``: The storage node that has it.
    - ``path``: Directory on the storage node.
    - ``state``: What an operator wants of it.
    - ``drained_by_errors``: Whether it was drained because it had too many errors, and not by an operator.
    - ``health``: What the storage node last said about it.
    - ``last_error``: Why it is not healthy.
    - ``drain_job_id``: The job that empties it.
    - ``shard_count``: Shards that it holds.
    - ``total_bytes``: Size.
    - ``used_bytes``: Bytes in use.
    - ``free_bytes``: Bytes that shards can still take.
    - ``reserved_bytes``: Bytes that shards never take.
    - ``fill_percent``: Share of the size that is in use.
    - ``error_count``: Damaged and unreadable shards found on it.
    - ``last_scrub_completed_utc``: When all its shards were last read.
    - ``scrub_bytes_verified``: Bytes read by the scrub in progress or the last one.
    - ``scrub_bytes_total``: Bytes that the scrub reads in all.
    - ``created_utc``: When the cluster first saw it.
    - ``last_update_utc``: When this record last changed.
    """

    id: str = ""
    storage_node_id: str = ""
    path: str = ""
    state: StorageVolumeState = StorageVolumeState.ACTIVE
    drained_by_errors: bool = False
    health: VolumeHealth = VolumeHealth.HEALTHY
    last_error: str | None = None
    drain_job_id: str | None = None
    shard_count: int = 0
    total_bytes: int = 0
    used_bytes: int = 0
    free_bytes: int = 0
    reserved_bytes: int = 0
    fill_percent: float = 0.0
    error_count: int = 0
    last_scrub_completed_utc: datetime | None = None
    scrub_bytes_verified: int = 0
    scrub_bytes_total: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageVolume:
        """Build from the server's JSON representation."""
        return StorageVolume(
            id=data.get("Id", ""),
            storage_node_id=data.get("StorageNodeId", ""),
            path=data.get("Path", ""),
            state=_parse_lenient(StorageVolumeState, data.get("State")) or StorageVolumeState.ACTIVE,
            drained_by_errors=data.get("DrainedByErrors", False),
            health=_parse_lenient(VolumeHealth, data.get("Health")) or VolumeHealth.HEALTHY,
            last_error=data.get("LastError"),
            drain_job_id=data.get("DrainJobId"),
            shard_count=data.get("ShardCount", 0),
            total_bytes=data.get("TotalBytes", 0),
            used_bytes=data.get("UsedBytes", 0),
            free_bytes=data.get("FreeBytes", 0),
            reserved_bytes=data.get("ReservedBytes", 0),
            fill_percent=data.get("FillPercent", 0.0),
            error_count=data.get("ErrorCount", 0),
            last_scrub_completed_utc=_parse_optional_datetime(data.get("LastScrubCompletedUtc")),
            scrub_bytes_verified=data.get("ScrubBytesVerified", 0),
            scrub_bytes_total=data.get("ScrubBytesTotal", 0),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class ClusterControllerInfo:
    """What only a controller has to say about itself.

    - ``started_utc``: When it started.
    - ``heartbeat_age_seconds``: Time since its last sign of life.
    - ``run_background_jobs``: Whether it takes part in repair, drains, and rebalancing.
    - ``protocols``: Protocols that it listens on.
    - ``in_process_storage_node_id``: Storage node that it runs itself, or None.
    - ``storage_settings``: The settings for storage nodes and repair that it uses, by name. They should be the same on
      every controller.
    """

    started_utc: datetime = field(default_factory=lambda: datetime.min)
    heartbeat_age_seconds: float = 0.0
    run_background_jobs: bool = False
    protocols: list[str] = field(default_factory=list)
    in_process_storage_node_id: str | None = None
    storage_settings: dict[str, int] = field(default_factory=dict)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ClusterControllerInfo:
        """Build from the server's JSON representation."""
        return ClusterControllerInfo(
            started_utc=_parse_datetime(data.get("StartedUtc")),
            heartbeat_age_seconds=data.get("HeartbeatAgeSeconds", 0.0),
            run_background_jobs=data.get("RunBackgroundJobs", False),
            protocols=data.get("Protocols") or [],
            in_process_storage_node_id=data.get("InProcessStorageNodeId"),
            storage_settings=data.get("StorageSettings") or {},
        )


@dataclass
class ClusterMember:
    """A member of the cluster: a controller, which serves clients, or a storage node, which holds their data.

    - ``id``: Identifier.
    - ``role``: What it does.
    - ``hostname``: Name of its host.
    - ``version``: Software version.
    - ``is_healthy``: Whether it was heard of lately. A storage node that is being drained is healthy.
    - ``last_seen_utc``: When it was last heard of.
    - ``created_utc``: When it joined.
    - ``controller``: With a controller: more about it.
    - ``storage_node``: With a storage node: its record.
    """

    id: str = ""
    role: NodeRole = NodeRole.CONTROLLER
    hostname: str = ""
    version: str = ""
    is_healthy: bool = True
    last_seen_utc: datetime | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    controller: ClusterControllerInfo | None = None
    storage_node: StorageNode | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ClusterMember:
        """Build from the server's JSON representation."""
        return ClusterMember(
            id=data.get("Id", ""),
            role=_parse_lenient(NodeRole, data.get("Role")) or NodeRole.CONTROLLER,
            hostname=data.get("Hostname", ""),
            version=data.get("Version", ""),
            is_healthy=data.get("IsHealthy", True),
            last_seen_utc=_parse_optional_datetime(data.get("LastSeenUtc")),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            controller=ClusterControllerInfo.from_wire(data["Controller"]) if data.get("Controller") else None,
            storage_node=StorageNode.from_wire(data["StorageNode"]) if data.get("StorageNode") else None,
        )


@dataclass
class StorageHealthNodes:
    """Storage nodes by state.

    - ``total``: All but the retired ones.
    - ``healthy``: Those that work.
    - ``suspect``: Those that have not answered for a short time.
    - ``down``: Those that are down.
    - ``draining``: Those that are being emptied, or are empty.
    """

    total: int = 0
    healthy: int = 0
    suspect: int = 0
    down: int = 0
    draining: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealthNodes:
        """Build from the server's JSON representation."""
        return StorageHealthNodes(
            total=data.get("Total", 0),
            healthy=data.get("Healthy", 0),
            suspect=data.get("Suspect", 0),
            down=data.get("Down", 0),
            draining=data.get("Draining", 0),
        )


@dataclass
class StorageHealthExtents:
    """Extents by how safe they are. The classes do not overlap.

    - ``total``: All extents, those of the system included.
    - ``fully_protected``: Extents with all their shards.
    - ``degraded``: Extents that miss a shard and can still lose one.
    - ``at_risk``: Extents that should survive a loss and no longer can.
    - ``unavailable``: Extents that cannot be read now.
    - ``single_copy``: Extents that are kept once, because their policy says so.
    - ``older_layout``: Extents that were written with another policy, or another version of it, than their container
      has now.
    - ``degraded_bytes``: Size of the extents that are not fully protected.
    - ``at_risk_bytes``: Size of the extents at risk.
    - ``unavailable_bytes``: Size of the extents that cannot be read.
    - ``lost``, ``lost_bytes``: Those of the unavailable extents that no storage node can bring back.
    - ``pending_shard_deletes``: Shards that wait to be removed from their storage nodes.
    - ``corrupt_shards``: Shards found damaged and not repaired yet.
    """

    total: int = 0
    fully_protected: int = 0
    degraded: int = 0
    at_risk: int = 0
    unavailable: int = 0
    single_copy: int = 0
    older_layout: int = 0
    degraded_bytes: int = 0
    at_risk_bytes: int = 0
    unavailable_bytes: int = 0
    lost: int = 0
    lost_bytes: int = 0
    pending_shard_deletes: int = 0
    corrupt_shards: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealthExtents:
        """Build from the server's JSON representation."""
        return StorageHealthExtents(
            total=data.get("Total", 0),
            fully_protected=data.get("FullyProtected", 0),
            degraded=data.get("Degraded", 0),
            at_risk=data.get("AtRisk", 0),
            unavailable=data.get("Unavailable", 0),
            single_copy=data.get("SingleCopy", 0),
            older_layout=data.get("OlderLayout", 0),
            degraded_bytes=data.get("DegradedBytes", 0),
            at_risk_bytes=data.get("AtRiskBytes", 0),
            unavailable_bytes=data.get("UnavailableBytes", 0),
            lost=data.get("Lost", 0),
            lost_bytes=data.get("LostBytes", 0),
            pending_shard_deletes=data.get("PendingShardDeletes", 0),
            corrupt_shards=data.get("CorruptShards", 0),
        )


@dataclass
class StorageHealthRepair:
    """What is being rebuilt.

    - ``starts_utc``: When the shards of a storage node that is down start to be rebuilt.
    - ``paused_reason``: Why nothing is rebuilt automatically.
    - ``blocked_reason``: Why extents that miss a shard cannot be repaired now, as a code: PolicyUnsatisfiable,
      InsufficientStorage, SourceUnavailable, or the last error.
    - ``blocked_context``: Numbers that belong to PolicyUnsatisfiable: PolicyName, FailureDomainLevel,
      RequiredDomains, AvailableDomains.
    - ``active_jobs``: Extents being repaired now.
    - ``extents_remaining``: Extents that miss a shard.
    - ``bytes_remaining``: Size of those extents.
    - ``bytes_per_second``: Bytes repaired per second, over the last minute.
    - ``estimated_completion_utc``: When the repair ends at that rate.
    """

    starts_utc: datetime | None = None
    paused_reason: str | None = None
    blocked_reason: str | None = None
    blocked_context: dict[str, Any] | None = None
    active_jobs: int = 0
    extents_remaining: int = 0
    bytes_remaining: int = 0
    bytes_per_second: int = 0
    estimated_completion_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealthRepair:
        """Build from the server's JSON representation."""
        return StorageHealthRepair(
            starts_utc=_parse_optional_datetime(data.get("StartsUtc")),
            paused_reason=data.get("PausedReason"),
            blocked_reason=data.get("BlockedReason"),
            blocked_context=data.get("BlockedContext"),
            active_jobs=data.get("ActiveJobs", 0),
            extents_remaining=data.get("ExtentsRemaining", 0),
            bytes_remaining=data.get("BytesRemaining", 0),
            bytes_per_second=data.get("BytesPerSecond", 0),
            estimated_completion_utc=_parse_optional_datetime(data.get("EstimatedCompletionUtc")),
        )


@dataclass
class StorageHealthScrub:
    """How far the search for damage is.

    - ``oldest_completed_utc``: When the volume that has waited longest was last read in full.
    - ``bytes_verified``: Bytes read by the scrubs in progress.
    - ``bytes_total``: Bytes that they read in all.
    - ``unresolved_findings``: Damaged and missing shards that are not repaired yet.
    """

    oldest_completed_utc: datetime | None = None
    bytes_verified: int = 0
    bytes_total: int = 0
    unresolved_findings: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealthScrub:
        """Build from the server's JSON representation."""
        return StorageHealthScrub(
            oldest_completed_utc=_parse_optional_datetime(data.get("OldestCompletedUtc")),
            bytes_verified=data.get("BytesVerified", 0),
            bytes_total=data.get("BytesTotal", 0),
            unresolved_findings=data.get("UnresolvedFindings", 0),
        )


@dataclass
class StorageHealthCapacity:
    """Space of the cluster.

    - ``raw_total_bytes``: Size of all volumes.
    - ``raw_free_bytes``: Bytes that shards can still take.
    - ``usable_total_bytes``: Data that the volumes hold with the default policy.
    - ``usable_free_bytes``: Data that still fits with the default policy.
    """

    raw_total_bytes: int = 0
    raw_free_bytes: int = 0
    usable_total_bytes: int = 0
    usable_free_bytes: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealthCapacity:
        """Build from the server's JSON representation."""
        return StorageHealthCapacity(
            raw_total_bytes=data.get("RawTotalBytes", 0),
            raw_free_bytes=data.get("RawFreeBytes", 0),
            usable_total_bytes=data.get("UsableTotalBytes", 0),
            usable_free_bytes=data.get("UsableFreeBytes", 0),
        )


@dataclass
class StorageHealth:
    """Whether the data is safe, and the numbers behind the answer.

    - ``status``: The answer.
    - ``summary``: The answer in words.
    - ``mode``: Mode of the cluster.
    - ``computed_utc``: When the numbers were counted.
    - ``storage_nodes``: Storage nodes by state.
    - ``extents``: Extents by how safe they are.
    - ``repair``: What is being rebuilt.
    - ``scrub``: How far the search for damage is.
    - ``orphan_shards``: Files that no database row names.
    - ``orphan_bytes``: Size of those files.
    - ``capacity``: Space.
    """

    status: StorageHealthStatus = StorageHealthStatus.HEALTHY
    summary: str = ""
    mode: ServerMode = ServerMode.DURABLE
    computed_utc: datetime = field(default_factory=lambda: datetime.min)
    storage_nodes: StorageHealthNodes = field(default_factory=StorageHealthNodes)
    extents: StorageHealthExtents = field(default_factory=StorageHealthExtents)
    repair: StorageHealthRepair = field(default_factory=StorageHealthRepair)
    scrub: StorageHealthScrub = field(default_factory=StorageHealthScrub)
    orphan_shards: int = 0
    orphan_bytes: int = 0
    capacity: StorageHealthCapacity = field(default_factory=StorageHealthCapacity)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageHealth:
        """Build from the server's JSON representation."""
        return StorageHealth(
            status=_parse_lenient(StorageHealthStatus, data.get("Status")) or StorageHealthStatus.HEALTHY,
            summary=data.get("Summary", ""),
            mode=_parse_mode(data.get("Mode")),
            computed_utc=_parse_datetime(data.get("ComputedUtc")),
            storage_nodes=StorageHealthNodes.from_wire(data.get("StorageNodes") or {}),
            extents=StorageHealthExtents.from_wire(data.get("Extents") or {}),
            repair=StorageHealthRepair.from_wire(data.get("Repair") or {}),
            scrub=StorageHealthScrub.from_wire(data.get("Scrub") or {}),
            orphan_shards=data.get("OrphanShards", 0),
            orphan_bytes=data.get("OrphanBytes", 0),
            capacity=StorageHealthCapacity.from_wire(data.get("Capacity") or {}),
        )


@dataclass
class UnreadableObject:
    """An object, or other stored data, that cannot be read because too few of its shards are available.

    - ``extent_id``: The extent that holds the data.
    - ``kind``: ``Object``, or what PepperX keeps there for itself, such as ``BackupExport`` or ``Part``.
    - ``container``: Container of the object. None for anything else.
    - ``key``: Key of the object. None for anything else, and for a binary key, which ``key_base64`` carries.
    - ``key_base64``: The bytes of the key in base64 when it is not valid UTF-8. Otherwise None.
    - ``version_id``: Version of the object. None for anything else.
    - ``is_current``: Whether it is the current version of the object.
    - ``name``: What the data belongs to when it is not an object.
    - ``size_bytes``: Size.
    - ``is_lost``: Whether it is lost, because too few shards are left on storage that can return.
    - ``readable_shards``: Shards that can be read now.
    - ``needed_shards``: Shards that reading it takes.
    - ``created_utc``: When it was written.
    """

    extent_id: str = ""
    kind: str = "Object"
    container: str | None = None
    key: str | None = None
    key_base64: str | None = None
    version_id: str | None = None
    is_current: bool = True
    name: str | None = None
    size_bytes: int = 0
    is_lost: bool = False
    readable_shards: int = 0
    needed_shards: int = 1
    created_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> UnreadableObject:
        """Build from the server's JSON representation."""
        return UnreadableObject(
            extent_id=data.get("ExtentId", ""),
            kind=data.get("Kind", "Object"),
            container=data.get("Container"),
            key=data.get("Key"),
            key_base64=data.get("KeyBase64"),
            version_id=data.get("VersionId"),
            is_current=data.get("IsCurrent", True),
            name=data.get("Name"),
            size_bytes=data.get("SizeBytes", 0),
            is_lost=data.get("IsLost", False),
            readable_shards=data.get("ReadableShards", 0),
            needed_shards=data.get("NeededShards", 1),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
        )


@dataclass
class OrphanShard:
    """A shard file that no database row names.

    - ``storage_node_id``: The storage node that has it.
    - ``volume_id``: The volume that it is on.
    - ``extent_id``: The extent that it says it belongs to.
    - ``shard_index``: Index of the shard.
    - ``generation``: Generation of the shard.
    - ``size_bytes``: Size of the file.
    - ``last_write_utc``: When the file was written.
    """

    storage_node_id: str = ""
    volume_id: str = ""
    extent_id: str = ""
    shard_index: int = 0
    generation: int = 0
    size_bytes: int = 0
    last_write_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> OrphanShard:
        """Build from the server's JSON representation."""
        return OrphanShard(
            storage_node_id=data.get("StorageNodeId", ""),
            volume_id=data.get("VolumeId", ""),
            extent_id=data.get("ExtentId", ""),
            shard_index=data.get("ShardIndex", 0),
            generation=data.get("Generation", 0),
            size_bytes=data.get("SizeBytes", 0),
            last_write_utc=_parse_datetime(data.get("LastWriteUtc")),
        )


@dataclass
class ProtectionPolicy:
    """How the extents of a container are kept safe.

    - ``id``: Identifier, prefix pol_. The one that exists from the start is pol_default.
    - ``name``: Name, unique, 1 to 64 characters.
    - ``scheme``: Copies, or data and parity shards.
    - ``copies``: Copies of each extent. None with erasure coding.
    - ``data_shards``: Data shards of each extent. None with replication.
    - ``parity_shards``: Parity shards of each extent. None with replication.
    - ``min_write_shards``: Shards that must be safe before a write is acknowledged.
    - ``failure_domain_level``: What two shards of an extent never share.
    - ``chunk_bytes``: Bytes with a checksum of their own.
    - ``small_object_replication_below_bytes``: With erasure coding, extents smaller than this are kept as copies.
      None with replication.
    - ``is_default``: Whether containers without a policy of their own use it.
    - ``is_satisfiable``: Whether the storage nodes of now can hold all its shards.
    - ``storage_overhead``: Bytes stored for each byte of data.
    - ``container_count``: Containers that name it.
    - ``extent_count``: Extents written with it.
    - ``extent_bytes``: Bytes of those extents, before copies and parity.
    - ``outdated_extent_count``: Extents that should follow this policy and are still stored another way.
      Re-protecting brings it to 0.
    - ``reprotect_job_id``: The job that rewrites existing extents with it.
    - ``created_utc``: When it was created.
    - ``last_update_utc``: When it last changed.
    """

    id: str = ""
    name: str = ""
    scheme: ProtectionScheme = ProtectionScheme.REPLICATION
    copies: int | None = None
    data_shards: int | None = None
    parity_shards: int | None = None
    min_write_shards: int = 0
    failure_domain_level: FailureDomainLevel = FailureDomainLevel.HOST
    chunk_bytes: int = 0
    small_object_replication_below_bytes: int | None = None
    is_default: bool = False
    is_satisfiable: bool = True
    storage_overhead: float = 0.0
    container_count: int = 0
    extent_count: int = 0
    extent_bytes: int = 0
    outdated_extent_count: int = 0
    reprotect_job_id: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ProtectionPolicy:
        """Build from the server's JSON representation."""
        return ProtectionPolicy(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            scheme=_parse_lenient(ProtectionScheme, data.get("Scheme")) or ProtectionScheme.REPLICATION,
            copies=data.get("Copies"),
            data_shards=data.get("DataShards"),
            parity_shards=data.get("ParityShards"),
            min_write_shards=data.get("MinWriteShards", 0),
            failure_domain_level=_parse_lenient(FailureDomainLevel, data.get("FailureDomainLevel"))
            or FailureDomainLevel.HOST,
            chunk_bytes=data.get("ChunkBytes", 0),
            small_object_replication_below_bytes=data.get("SmallObjectReplicationBelowBytes"),
            is_default=data.get("IsDefault", False),
            is_satisfiable=data.get("IsSatisfiable", True),
            storage_overhead=data.get("StorageOverhead", 0.0),
            container_count=data.get("ContainerCount", 0),
            extent_count=data.get("ExtentCount", 0),
            extent_bytes=data.get("ExtentBytes", 0),
            outdated_extent_count=data.get("OutdatedExtentCount", 0),
            reprotect_job_id=data.get("ReprotectJobId"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class ContainerProtection:
    """How the data of a container is protected.

    - ``policy_id``: Policy that new objects follow.
    - ``policy_name``: Its name.
    - ``is_inherited``: Whether that is the default policy, because the container has none of its own.
    - ``volatile``: Whether data may live in RAM alone, where a restart loses it.
    - ``reprotect_job_id``: Job that rewrites existing objects with the policy, while it runs.
    - ``extent_count``: Extents in the container, those of older versions and backups included.
    - ``extent_bytes``: Size of those extents, before copies and parity.
    - ``outdated_extent_count``: Extents stored another way than the policy says. Re-protecting brings it to 0.
    """

    policy_id: str = ""
    policy_name: str = ""
    is_inherited: bool = True
    volatile: bool = False
    reprotect_job_id: str | None = None
    extent_count: int = 0
    extent_bytes: int = 0
    outdated_extent_count: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> ContainerProtection:
        """Build from the server's JSON representation."""
        return ContainerProtection(
            policy_id=data.get("PolicyId", ""),
            policy_name=data.get("PolicyName", ""),
            is_inherited=data.get("IsInherited", True),
            volatile=data.get("Volatile", False),
            reprotect_job_id=data.get("ReprotectJobId"),
            extent_count=data.get("ExtentCount", 0),
            extent_bytes=data.get("ExtentBytes", 0),
            outdated_extent_count=data.get("OutdatedExtentCount", 0),
        )


@dataclass
class StorageJob:
    """Work that controllers share out among them to keep the data safe.

    - ``id``: Identifier, prefix job_.
    - ``parent_job_id``: The job that this one is a part of.
    - ``kind``: What it does.
    - ``reason``: Why it exists.
    - ``state``: State.
    - ``priority``: Work with a lower number goes first. For a repair, the shards that the extent can still lose.
    - ``storage_node_id``: The storage node that it is about.
    - ``volume_id``: The volume that it is about.
    - ``container_name``: The container that it is about.
    - ``policy_id``: The policy that it applies.
    - ``rebalance_plan_id``: The plan that it executes.
    - ``extent_id``: The extent that it is about.
    - ``node_id``: The controller that works on it, or last did.
    - ``total_extents``: Extents to handle.
    - ``completed_extents``: Extents done.
    - ``failed_extents``: Extents given up.
    - ``total_bytes``: Bytes to handle.
    - ``completed_bytes``: Bytes done.
    - ``progress``: Share that is done, 0 to 100.
    - ``attempts``: Times that it was tried.
    - ``error``: Why it failed, or why it waits.
    - ``error_code``: Why it failed, as a code: PolicyUnsatisfiable, InsufficientStorage, SourceUnavailable,
      ExtentCorrupt, InternalError, or the error that a storage node gave.
    - ``error_context``: Numbers that belong to the code: PolicyName, FailureDomainLevel, RequiredDomains,
      AvailableDomains.
    - ``next_attempt_utc``: When it is tried again.
    - ``created_utc``: When it was created.
    - ``started_utc``: When a controller first took it.
    - ``completed_utc``: When it ended.
    - ``last_update_utc``: When it last changed.
    """

    id: str = ""
    parent_job_id: str | None = None
    kind: StorageJobKind = StorageJobKind.REPAIR
    reason: StorageJobReason = StorageJobReason.OPERATOR_REQUEST
    state: StorageJobState = StorageJobState.QUEUED
    priority: int = 0
    storage_node_id: str | None = None
    volume_id: str | None = None
    container_name: str | None = None
    policy_id: str | None = None
    rebalance_plan_id: str | None = None
    extent_id: str | None = None
    node_id: str | None = None
    total_extents: int = 0
    completed_extents: int = 0
    failed_extents: int = 0
    total_bytes: int = 0
    completed_bytes: int = 0
    progress: float = 0.0
    attempts: int = 0
    error: str | None = None
    error_code: str | None = None
    error_context: dict[str, Any] | None = None
    next_attempt_utc: datetime | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    started_utc: datetime | None = None
    completed_utc: datetime | None = None
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> StorageJob:
        """Build from the server's JSON representation."""
        return StorageJob(
            id=data.get("Id", ""),
            parent_job_id=data.get("ParentJobId"),
            kind=_parse_lenient(StorageJobKind, data.get("Kind")) or StorageJobKind.REPAIR,
            reason=_parse_lenient(StorageJobReason, data.get("Reason")) or StorageJobReason.OPERATOR_REQUEST,
            state=_parse_lenient(StorageJobState, data.get("State")) or StorageJobState.QUEUED,
            priority=data.get("Priority", 0),
            storage_node_id=data.get("StorageNodeId"),
            volume_id=data.get("VolumeId"),
            container_name=data.get("ContainerName"),
            policy_id=data.get("PolicyId"),
            rebalance_plan_id=data.get("RebalancePlanId"),
            extent_id=data.get("ExtentId"),
            node_id=data.get("NodeId"),
            total_extents=data.get("TotalExtents", 0),
            completed_extents=data.get("CompletedExtents", 0),
            failed_extents=data.get("FailedExtents", 0),
            total_bytes=data.get("TotalBytes", 0),
            completed_bytes=data.get("CompletedBytes", 0),
            progress=data.get("Progress", 0.0),
            attempts=data.get("Attempts", 0),
            error=data.get("Error"),
            error_code=data.get("ErrorCode"),
            error_context=data.get("ErrorContext"),
            next_attempt_utc=_parse_optional_datetime(data.get("NextAttemptUtc")),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            started_utc=_parse_optional_datetime(data.get("StartedUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


class JobState(str, Enum):
    """State of a job of any kind."""

    # It waits for a controller (or for its next attempt).
    QUEUED = "Queued"
    # A controller holds its lease and works on it.
    RUNNING = "Running"
    # It is done.
    COMPLETED = "Completed"
    # It gave up after its attempts and waits for a retry or a cancel. A failed job is still open.
    FAILED = "Failed"
    # An operator stopped it.
    CANCELLED = "Cancelled"


class LivenessState(str, Enum):
    """Health of a liveness loop."""

    # It ticked within its expected interval and its last tick did not fail.
    HEALTHY = "Healthy"
    # Its last tick failed, or it has not ticked for more than two expected intervals (but less than three).
    DEGRADED = "Degraded"
    # It has not ticked for three expected intervals or more.
    STALLED = "Stalled"
    # It was stopped (its service was disposed).
    STOPPED = "Stopped"


@dataclass
class Job:
    """A unit of background work that outlives the request that started it: a folder rename, a deferred delete, an
    expiry sweep, or a data protection job of the storage layer (repair, drain, reprotect, rebalance, orphan purge).

    - ``id``: Identifier, prefix job_.
    - ``kind``: The kind, one of the registry's: for example ``Backup``, ``Clone``, ``ContainerDelete``,
      ``Repair``, ``Drain``, ``Reprotect``, ``Rebalance``, or ``OrphanPurge``.
    - ``state``: State.
    - ``priority``: Work with a lower number goes first.
    - ``parent_job_id``: The job that this one is a part of.
    - ``schedule_id``: The schedule whose run this is (prefix jsc_), if any.
    - ``purpose_key``: What the job is for, unique among the open jobs of its kind.
    - ``tenant_id``: The tenant the job belongs to, when it is tenant-scoped.
    - ``container_id``: The container the job is about, if any.
    - ``container_name``: The name of the container, when it still exists.
    - ``object_id``: The object the job is about, if any.
    - ``node_id``: The node the job is about, if any (for a storage job, the storage node).
    - ``payload``: The parameters and results of the kind, as the server sent them (PascalCase JSON).
    - ``cursor``: Where the job resumes, opaque to everyone but the handler of its kind.
    - ``unit``: What the units of progress count (for example ``keys``, ``objects``, ``extents``).
    - ``units_done``: Units done.
    - ``units_total``: Units in all, or 0 when the kind does not know in advance.
    - ``bytes_done``: Bytes done.
    - ``bytes_total``: Bytes in all, or 0 when the kind does not count bytes or does not know in advance.
    - ``progress``: Fraction done, 0 to 1, from units (or bytes) done and in all; 0 when the total is not known.
    - ``owner_node_id``: The controller that holds the lease of the job.
    - ``lease_expires_utc``: When the lease of the owner lapses unless it renews it.
    - ``lease_epoch``: Incremented on every claim of the job.
    - ``attempts``: Failed attempts since the job was created or last retried.
    - ``next_attempt_utc``: When the job may run next.
    - ``error``: The last failure.
    - ``error_code``: The code of the last failure.
    - ``cancel_requested``: A cancel was asked for while the job ran; it stops after the batch in hand.
    - ``cancellable``: Whether an operator may cancel the job now: its kind can be cancelled and it is not Completed
      or Cancelled.
    - ``created_utc``: Created.
    - ``started_utc``: First claimed.
    - ``last_update_utc``: Last changed.
    - ``completed_utc``: Completed or cancelled.
    """

    id: str = ""
    kind: str = ""
    state: JobState = JobState.QUEUED
    priority: int = 0
    parent_job_id: str | None = None
    schedule_id: str | None = None
    purpose_key: str | None = None
    tenant_id: str | None = None
    container_id: str | None = None
    container_name: str | None = None
    object_id: int | None = None
    node_id: str | None = None
    payload: dict[str, Any] | None = None
    cursor: str | None = None
    unit: str | None = None
    units_done: int = 0
    units_total: int = 0
    bytes_done: int = 0
    bytes_total: int = 0
    progress: float = 0.0
    owner_node_id: str | None = None
    lease_expires_utc: datetime | None = None
    lease_epoch: int = 0
    attempts: int = 0
    next_attempt_utc: datetime = field(default_factory=lambda: datetime.min)
    error: str | None = None
    error_code: str | None = None
    cancel_requested: bool = False
    cancellable: bool = False
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    started_utc: datetime | None = None
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    completed_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> Job:
        """Build from the server's JSON representation."""
        return Job(
            id=data.get("Id", ""),
            kind=data.get("Kind", ""),
            state=_parse_lenient(JobState, data.get("State")) or JobState.QUEUED,
            priority=data.get("Priority", 0),
            parent_job_id=data.get("ParentJobId"),
            schedule_id=data.get("ScheduleId"),
            purpose_key=data.get("PurposeKey"),
            tenant_id=data.get("TenantId"),
            container_id=data.get("ContainerId"),
            container_name=data.get("ContainerName"),
            object_id=data.get("ObjectId"),
            node_id=data.get("NodeId"),
            payload=data.get("Payload"),
            cursor=data.get("Cursor"),
            unit=data.get("Unit"),
            units_done=data.get("UnitsDone", 0),
            units_total=data.get("UnitsTotal", 0),
            bytes_done=data.get("BytesDone", 0),
            bytes_total=data.get("BytesTotal", 0),
            progress=data.get("Progress", 0.0),
            owner_node_id=data.get("OwnerNodeId"),
            lease_expires_utc=_parse_optional_datetime(data.get("LeaseExpiresUtc")),
            lease_epoch=data.get("LeaseEpoch", 0),
            attempts=data.get("Attempts", 0),
            next_attempt_utc=_parse_datetime(data.get("NextAttemptUtc")),
            error=data.get("Error"),
            error_code=data.get("ErrorCode"),
            cancel_requested=data.get("CancelRequested", False),
            cancellable=data.get("Cancellable", False),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            started_utc=_parse_optional_datetime(data.get("StartedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
        )


@dataclass
class JobKindSummary:
    """The open jobs of one kind across the cluster, and the rate of the controller that answered.

    - ``kind``: Kind.
    - ``queued``: Jobs waiting for a controller.
    - ``running``: Jobs a controller works on.
    - ``failed``: Jobs that gave up and wait for a retry.
    - ``lag_seconds``: Age of the oldest open job (queued, running, or failed), in seconds; 0 when there is none.
    - ``units_per_second``: Units of progress per second the controller's workers made recently (a moving average).
    """

    kind: str = ""
    queued: int = 0
    running: int = 0
    failed: int = 0
    lag_seconds: float = 0.0
    units_per_second: float = 0.0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> JobKindSummary:
        """Build from the server's JSON representation."""
        return JobKindSummary(
            kind=data.get("Kind", ""),
            queued=data.get("Queued", 0),
            running=data.get("Running", 0),
            failed=data.get("Failed", 0),
            lag_seconds=data.get("LagSeconds", 0.0),
            units_per_second=data.get("UnitsPerSecond", 0.0),
        )


@dataclass
class JobSummary:
    """The open jobs of the cluster at a glance, by kind.

    - ``pending``: Open jobs of every kind: queued, running, and failed.
    - ``failed``: Jobs of every kind that gave up and wait for a retry.
    - ``lag_seconds``: Age of the oldest open job of any kind, in seconds.
    - ``kinds``: Each kind with open jobs or a registered handler, in kind order.
    - ``timestamp_utc``: When the summary was read.
    """

    pending: int = 0
    failed: int = 0
    lag_seconds: float = 0.0
    kinds: list[JobKindSummary] = field(default_factory=list)
    timestamp_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> JobSummary:
        """Build from the server's JSON representation."""
        return JobSummary(
            pending=data.get("Pending", 0),
            failed=data.get("Failed", 0),
            lag_seconds=data.get("LagSeconds", 0.0),
            kinds=[JobKindSummary.from_wire(item) for item in data.get("Kinds") or []],
            timestamp_utc=_parse_datetime(data.get("TimestampUtc")),
        )


@dataclass
class JobKindInfo:
    """One entry of the job kind registry.

    - ``kind``: Kind.
    - ``description``: What jobs of the kind do.
    - ``unit``: What the units of progress of the kind count.
    - ``cancellable``: Whether an operator may cancel a job of the kind.
    - ``retryable``: Whether a failed job of the kind may be retried.
    - ``concurrency``: How many jobs of the kind the controller that answered runs at once (0: none there).
    - ``storage``: Whether the kind is a data protection job of the storage layer, which also has routes under
      ``/v1.0/admin/storage/jobs``.
    """

    kind: str = ""
    description: str = ""
    unit: str = ""
    cancellable: bool = False
    retryable: bool = True
    concurrency: int = 0
    storage: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any]) -> JobKindInfo:
        """Build from the server's JSON representation."""
        return JobKindInfo(
            kind=data.get("Kind", ""),
            description=data.get("Description", ""),
            unit=data.get("Unit", ""),
            cancellable=data.get("Cancellable", False),
            retryable=data.get("Retryable", True),
            concurrency=data.get("Concurrency", 0),
            storage=data.get("Storage", False),
        )


@dataclass
class JobSchedule:
    """Recurring work: a schedule enqueues an ordinary job of its kind every interval, or at each time its cron
    expression gives.

    - ``id``: Identifier, prefix jsc_.
    - ``name``: Name, unique (for example ``expiry-sweep``).
    - ``kind``: The kind of job each run is.
    - ``description``: What the schedule does.
    - ``enabled``: Whether it fires.
    - ``interval_seconds``: Seconds between runs; None when a cron expression sets the times.
    - ``cron``: A five-field cron expression in UTC, or None when an interval sets the times.
    - ``overridden``: Whether an operator changed it from the defaults its settings give.
    - ``payload``: The payload each run gets, as the server sent it (PascalCase JSON).
    - ``next_run_utc``: When it fires next.
    - ``last_run_utc``: When it last fired.
    - ``last_job_id``: The job its last firing enqueued.
    - ``last_result``: How its last finished run ended (Completed, Failed, or Cancelled), or None.
    - ``last_error``: The error of its last run that failed.
    - ``last_completed_utc``: When its last run finished.
    - ``runs``: Times it fired.
    - ``failures``: Runs that failed.
    - ``skipped``: Times it was due while its last run was still open (the run is not enqueued twice).
    - ``created_utc``: Created.
    - ``last_update_utc``: Last changed.
    """

    id: str = ""
    name: str = ""
    kind: str = ""
    description: str = ""
    enabled: bool = True
    interval_seconds: int | None = None
    cron: str | None = None
    overridden: bool = False
    payload: dict[str, Any] | None = None
    next_run_utc: datetime = field(default_factory=lambda: datetime.min)
    last_run_utc: datetime | None = None
    last_job_id: str | None = None
    last_result: JobState | None = None
    last_error: str | None = None
    last_completed_utc: datetime | None = None
    runs: int = 0
    failures: int = 0
    skipped: int = 0
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> JobSchedule:
        """Build from the server's JSON representation."""
        return JobSchedule(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            kind=data.get("Kind", ""),
            description=data.get("Description", ""),
            enabled=data.get("Enabled", True),
            interval_seconds=data.get("IntervalSeconds"),
            cron=data.get("Cron"),
            overridden=data.get("Overridden", False),
            payload=data.get("Payload"),
            next_run_utc=_parse_datetime(data.get("NextRunUtc")),
            last_run_utc=_parse_optional_datetime(data.get("LastRunUtc")),
            last_job_id=data.get("LastJobId"),
            last_result=_parse_lenient(JobState, data.get("LastResult")),
            last_error=data.get("LastError"),
            last_completed_utc=_parse_optional_datetime(data.get("LastCompletedUtc")),
            runs=data.get("Runs", 0),
            failures=data.get("Failures", 0),
            skipped=data.get("Skipped", 0),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class LivenessLoop:
    """A hosted loop of the controller that answered that is not a job (for example ``jobs.scheduler``,
    ``jobs.monitor``, ``files.handle-lease``), as it last ticked.

    - ``name``: Name, unique on the controller.
    - ``description``: What the loop does.
    - ``state``: Health.
    - ``expected_interval_ms``: Milliseconds between ticks the loop expects; 0 for a loop that waits for events.
    - ``registered_utc``: When it registered.
    - ``last_tick_utc``: When it last ticked, or None.
    - ``seconds_since_tick``: Seconds since its last tick (or since it registered, when it never ticked).
    - ``ticks``: Ticks since it registered.
    - ``failures``: Ticks that failed.
    - ``last_error``: The message of the last failure, cleared by a tick that succeeds.
    """

    name: str = ""
    description: str = ""
    state: LivenessState = LivenessState.HEALTHY
    expected_interval_ms: int = 0
    registered_utc: datetime = field(default_factory=lambda: datetime.min)
    last_tick_utc: datetime | None = None
    seconds_since_tick: float = 0.0
    ticks: int = 0
    failures: int = 0
    last_error: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> LivenessLoop:
        """Build from the server's JSON representation."""
        return LivenessLoop(
            name=data.get("Name", ""),
            description=data.get("Description", ""),
            state=_parse_lenient(LivenessState, data.get("State")) or LivenessState.HEALTHY,
            expected_interval_ms=data.get("ExpectedIntervalMs", 0),
            registered_utc=_parse_datetime(data.get("RegisteredUtc")),
            last_tick_utc=_parse_optional_datetime(data.get("LastTickUtc")),
            seconds_since_tick=data.get("SecondsSinceTick", 0.0),
            ticks=data.get("Ticks", 0),
            failures=data.get("Failures", 0),
            last_error=data.get("LastError"),
        )


@dataclass
class RebalancePlan:
    """Moves that bring every volume near the mean fill.

    - ``id``: Identifier, prefix rbp_.
    - ``state``: State.
    - ``tolerance_percent``: How far from the mean fill a volume may be.
    - ``fill_before_min_percent``: Fill of the emptiest volume before.
    - ``fill_before_max_percent``: Fill of the fullest volume before.
    - ``fill_after_min_percent``: Fill of the emptiest volume after every move.
    - ``fill_after_max_percent``: Fill of the fullest volume after every move.
    - ``total_moves``: Moves in all.
    - ``completed_moves``: Moves done.
    - ``failed_moves``: Moves that failed.
    - ``total_bytes``: Bytes to move.
    - ``completed_bytes``: Bytes moved.
    - ``progress``: Share that is done, 0 to 100.
    - ``job_id``: The job that executes it.
    - ``error``: Why it failed.
    - ``created_utc``: When it was created.
    - ``started_utc``: When it started to move shards.
    - ``completed_utc``: When it ended.
    - ``last_update_utc``: When it last changed.
    """

    id: str = ""
    state: RebalancePlanState = RebalancePlanState.PLANNING
    tolerance_percent: int = 0
    fill_before_min_percent: float = 0.0
    fill_before_max_percent: float = 0.0
    fill_after_min_percent: float = 0.0
    fill_after_max_percent: float = 0.0
    total_moves: int = 0
    completed_moves: int = 0
    failed_moves: int = 0
    total_bytes: int = 0
    completed_bytes: int = 0
    progress: float = 0.0
    job_id: str | None = None
    error: str | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    started_utc: datetime | None = None
    completed_utc: datetime | None = None
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> RebalancePlan:
        """Build from the server's JSON representation."""
        return RebalancePlan(
            id=data.get("Id", ""),
            state=_parse_lenient(RebalancePlanState, data.get("State")) or RebalancePlanState.PLANNING,
            tolerance_percent=data.get("TolerancePercent", 0),
            fill_before_min_percent=data.get("FillBeforeMinPercent", 0.0),
            fill_before_max_percent=data.get("FillBeforeMaxPercent", 0.0),
            fill_after_min_percent=data.get("FillAfterMinPercent", 0.0),
            fill_after_max_percent=data.get("FillAfterMaxPercent", 0.0),
            total_moves=data.get("TotalMoves", 0),
            completed_moves=data.get("CompletedMoves", 0),
            failed_moves=data.get("FailedMoves", 0),
            total_bytes=data.get("TotalBytes", 0),
            completed_bytes=data.get("CompletedBytes", 0),
            progress=data.get("Progress", 0.0),
            job_id=data.get("JobId"),
            error=data.get("Error"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            started_utc=_parse_optional_datetime(data.get("StartedUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class RebalanceMove:
    """One shard that a rebalance plan moves.

    - ``id``: Identifier, prefix rbm_.
    - ``plan_id``: The plan.
    - ``extent_id``: The extent.
    - ``shard_index``: Index of the shard.
    - ``source_volume_id``: Where it is.
    - ``destination_volume_id``: Where it goes.
    - ``size_bytes``: Size of the shard.
    - ``state``: State.
    - ``error``: Why it failed.
    - ``error_code``: Why it failed, as a code: PolicyUnsatisfiable, InsufficientStorage, SourceUnavailable,
      ExtentCorrupt, InternalError, or the error that a storage node gave.
    - ``error_context``: Numbers that belong to the code: PolicyName, FailureDomainLevel, RequiredDomains,
      AvailableDomains.
    - ``created_utc``: When it was planned.
    - ``last_update_utc``: When it last changed.
    """

    id: str = ""
    plan_id: str = ""
    extent_id: str = ""
    shard_index: int = 0
    source_volume_id: str = ""
    destination_volume_id: str = ""
    size_bytes: int = 0
    state: RebalanceMoveState = RebalanceMoveState.PENDING
    error: str | None = None
    error_code: str | None = None
    error_context: dict[str, Any] | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> RebalanceMove:
        """Build from the server's JSON representation."""
        return RebalanceMove(
            id=data.get("Id", ""),
            plan_id=data.get("PlanId", ""),
            extent_id=data.get("ExtentId", ""),
            shard_index=data.get("ShardIndex", 0),
            source_volume_id=data.get("SourceVolumeId", ""),
            destination_volume_id=data.get("DestinationVolumeId", ""),
            size_bytes=data.get("SizeBytes", 0),
            state=_parse_lenient(RebalanceMoveState, data.get("State")) or RebalanceMoveState.PENDING,
            error=data.get("Error"),
            error_code=data.get("ErrorCode"),
            error_context=data.get("ErrorContext"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


def _compact(body: dict[str, Any]) -> dict[str, Any]:
    """A body without the fields that have no value, with enumerations by name."""
    return {
        name: value.value if isinstance(value, Enum) else value for name, value in body.items() if value is not None
    }


@dataclass
class OrphanPurgeRequest:
    """Which files without a database row to delete.

    - ``storage_node_id``: Storage node, or None for all of them.
    - ``older_than_hours``: Only files last written longer ago than this. At least the orphan grace period of the node
      (24 hours by default).
    - ``confirm``: Must be true. Otherwise nothing is deleted, and the answer says how many files there are.
    """

    storage_node_id: str | None = None
    older_than_hours: int | None = None
    confirm: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return _compact(
            {
                "StorageNodeId": self.storage_node_id,
                "OlderThanHours": self.older_than_hours,
                "Confirm": self.confirm,
            }
        )


@dataclass
class ProtectionPolicyRequest:
    """A policy to create, or the fields of a policy to change. A field that is left out gets its default or stays as
    it is.

    - ``name``: Name, 1 to 64 characters, unique. Required when creating.
    - ``scheme``: Copies or erasure coding.
    - ``copies``: Copies, 1 to 8. Replication only.
    - ``data_shards``: Data shards, 2 to 16. Erasure coding only.
    - ``parity_shards``: Parity shards, 1 to 4: how many may be lost. Erasure coding only.
    - ``min_write_shards``: Shards that must be safe before a write succeeds.
    - ``failure_domain_level``: What two shards of one extent never share.
    - ``chunk_bytes``: Length of a chunk, 65536 to 16777216.
    - ``small_object_replication_below_bytes``: Smaller objects are copied instead of coded; 0 turns that off, at most
      1073741824. Erasure coding only.
    - ``is_default``: Whether containers without a policy of their own follow it.
    - ``reprotect``: Also rewrite the extents that should follow it. Only when updating.
    """

    name: str | None = None
    scheme: ProtectionScheme | None = None
    copies: int | None = None
    data_shards: int | None = None
    parity_shards: int | None = None
    min_write_shards: int | None = None
    failure_domain_level: FailureDomainLevel | None = None
    chunk_bytes: int | None = None
    small_object_replication_below_bytes: int | None = None
    is_default: bool | None = None
    reprotect: bool | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return _compact(
            {
                "Name": self.name,
                "Scheme": self.scheme,
                "Copies": self.copies,
                "DataShards": self.data_shards,
                "ParityShards": self.parity_shards,
                "MinWriteShards": self.min_write_shards,
                "FailureDomainLevel": self.failure_domain_level,
                "ChunkBytes": self.chunk_bytes,
                "SmallObjectReplicationBelowBytes": self.small_object_replication_below_bytes,
                "IsDefault": self.is_default,
                "Reprotect": self.reprotect,
            }
        )


@dataclass
class ContainerProtectionRequest:
    """How a container should be protected. It replaces what was set before.

    - ``policy_id``: Policy, or None to follow the default policy.
    - ``volatile``: Accept policies whose copies may all be in RAM, where a restart loses them.
    - ``reprotect``: Also rewrite the objects that are there.
    """

    policy_id: str | None = None
    volatile: bool = False
    reprotect: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return {"PolicyId": self.policy_id, "Volatile": self.volatile, "Reprotect": self.reprotect}


@dataclass
class ClusterQuery(EnumerationQuery):
    """Which members of the cluster to list. Filters that are None match everything.

    - ``role``: Only members with this role.
    """

    role: NodeRole | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Role": self.role}))
        return body


@dataclass
class StorageNodeQuery(EnumerationQuery):
    """Which storage nodes to list. Retired ones are left out unless asked for. Filters that are None match
    everything.

    - ``state``: State.
    - ``zone``: Zone.
    """

    state: StorageNodeState | None = None
    zone: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"State": self.state, "Zone": self.zone}))
        return body


@dataclass
class StorageVolumeQuery(EnumerationQuery):
    """Which volumes to list. Retired ones are left out unless asked for. Filters that are None match everything.

    - ``storage_node_id``: Storage node.
    - ``state``: State that operators set.
    - ``health``: Health that its storage node measured.
    - ``min_fill_percent``: Only volumes that are at least this full.
    - ``fullest_first``: List the fullest first, instead of by ``ordering``.
    """

    storage_node_id: str | None = None
    state: StorageVolumeState | None = None
    health: VolumeHealth | None = None
    min_fill_percent: float | None = None
    fullest_first: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(
            _compact(
                {
                    "StorageNodeId": self.storage_node_id,
                    "State": self.state,
                    "Health": self.health,
                    "MinFillPercent": self.min_fill_percent,
                    "FullestFirst": self.fullest_first,
                }
            )
        )
        return body


@dataclass
class ProtectionPolicyQuery(EnumerationQuery):
    """Which protection policies to list. Filters that are None match everything.

    - ``scheme``: Scheme.
    - ``is_default``: Whether it is the default policy.
    """

    scheme: ProtectionScheme | None = None
    is_default: bool | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Scheme": self.scheme, "IsDefault": self.is_default}))
        return body


@dataclass
class StorageJobQuery(EnumerationQuery):
    """Which storage jobs to list. Filters that are None match everything.

    - ``kind``: Kind of the work.
    - ``state``: State.
    - ``storage_node_id``: Storage node that the work is about.
    - ``container``: Name of the container that the work is about.
    - ``parent_job_id``: List the single extents of this job. Null: jobs that belong to no other job.
    """

    kind: StorageJobKind | None = None
    state: StorageJobState | None = None
    storage_node_id: str | None = None
    container: str | None = None
    parent_job_id: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(
            _compact(
                {
                    "Kind": self.kind,
                    "State": self.state,
                    "StorageNodeId": self.storage_node_id,
                    "Container": self.container,
                    "ParentJobId": self.parent_job_id,
                }
            )
        )
        return body


@dataclass
class JobQuery(EnumerationQuery):
    """Which jobs to list. Filters that are None match everything. Without ``parent_job_id``, only jobs that are not a
    part of another are listed.

    - ``kind``: Only jobs of this kind.
    - ``state``: Only jobs in this state.
    - ``container``: Only jobs about this container (its name).
    - ``tenant_id``: Only jobs of this tenant.
    - ``parent_job_id``: Only the parts of this job.
    - ``schedule_id``: Only the runs of this schedule (prefix jsc_).
    """

    kind: str | None = None
    state: JobState | None = None
    container: str | None = None
    tenant_id: str | None = None
    parent_job_id: str | None = None
    schedule_id: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects (``POST /v1.0/admin/jobs/enumerate`` and ``JobList``)."""
        body = super().to_wire()
        body.update(
            _compact(
                {
                    "Kind": self.kind,
                    "State": self.state,
                    "Container": self.container,
                    "TenantId": self.tenant_id,
                    "ParentJobId": self.parent_job_id,
                    "ScheduleId": self.schedule_id,
                }
            )
        )
        return body

    def to_query_string(self) -> str:
        """The query string of ``GET /v1.0/admin/jobs``, with its leading ``?``: filters, page, and order."""
        ordering = self.ordering.value if isinstance(self.ordering, Enum) else self.ordering
        parameters = _compact(
            {
                "kind": self.kind,
                "state": self.state,
                "container": self.container,
                "tenantId": self.tenant_id,
                "parentJobId": self.parent_job_id,
                "scheduleId": self.schedule_id,
                "maxResults": max(1, min(self.max_results, 1000)),
                "skip": self.skip or None,
                "continuationToken": self.continuation_token,
                "ordering": ordering,
                "createdAfterUtc": self.created_after_utc.isoformat() if self.created_after_utc else None,
                "createdBeforeUtc": self.created_before_utc.isoformat() if self.created_before_utc else None,
            }
        )
        return "?" + "&".join(f"{name}={quote(str(value), safe='')}" for name, value in parameters.items())


@dataclass
class JobScheduleUpdateRequest:
    """A change to a job schedule. Fields that are None keep their values. Give at least one field;
    ``interval_seconds`` and ``cron`` not both; ``reset`` alone.

    - ``enabled``: Whether it fires.
    - ``interval_seconds``: Seconds between runs, 1 to 2592000 (30 days). Clears a cron expression.
    - ``cron``: A five-field cron expression in UTC. Clears an interval.
    - ``reset``: Return the schedule to the defaults its settings give (the other fields must be None).
    """

    enabled: bool | None = None
    interval_seconds: int | None = None
    cron: str | None = None
    reset: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return _compact(
            {"Enabled": self.enabled, "IntervalSeconds": self.interval_seconds, "Cron": self.cron, "Reset": self.reset}
        )


@dataclass
class RebalancePlanQuery(EnumerationQuery):
    """Which rebalance plans to list. Filters that are None match everything.

    - ``state``: State.
    """

    state: RebalancePlanState | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"State": self.state}))
        return body


@dataclass
class RebalanceMoveQuery(EnumerationQuery):
    """Which moves of a rebalance plan to list. Filters that are None match everything.

    - ``state``: State.
    """

    state: RebalanceMoveState | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"State": self.state}))
        return body


@dataclass
class UnreadableObjectQuery(EnumerationQuery):
    """Which unreadable objects to list. Filters that are None match everything.

    - ``container``: Name of the container.
    - ``is_lost``: True for what is lost, False for what can be read again when storage returns.
    """

    container: str | None = None
    is_lost: bool | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Container": self.container, "IsLost": self.is_lost}))
        return body


@dataclass
class OrphanShardQuery(EnumerationQuery):
    """Which files without a row to list. Filters that are None match everything.

    - ``storage_node_id``: Storage node that has the file.
    - ``volume_id``: Volume that has the file.
    - ``extent_id``: Extent that the file says it belongs to.
    """

    storage_node_id: str | None = None
    volume_id: str | None = None
    extent_id: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(
            _compact(
                {
                    "StorageNodeId": self.storage_node_id,
                    "VolumeId": self.volume_id,
                    "ExtentId": self.extent_id,
                }
            )
        )
        return body


class KeyRenameRule(str, Enum):
    """Why the 0.7.0 migration renamed a key. The rule reported is the first that applied."""

    EMPTY_SEGMENT = "EmptySegment"
    """An empty part between two slashes became ``_``."""
    LEADING_SLASH = "LeadingSlash"
    """A leading ``/`` became ``_/``."""
    DOT_SEGMENT = "DotSegment"
    """A ``.`` or ``..`` part became ``%2E`` or ``%2E%2E``."""
    NUL_BYTE = "NulByte"
    """A NUL byte became ``%00``."""
    LONG_COMPONENT = "LongComponent"
    """A part over 255 bytes was cut and given a hash of the whole part."""
    FILE_DIRECTORY_CLASH = "FileDirectoryClash"
    """A key that other keys use as a folder became ``name.file``."""
    TARGET_TAKEN = "TargetTaken"
    """The renamed key already existed, so ``~`` and the first 8 hex digits of the old key's SHA-256 went before the
    extension."""


class InvalidKeyReason(str, Enum):
    """Why a key cannot be a file path, as :class:`~pepperx.InvalidKeyError` reports it."""

    EMPTY_PART = "EmptyPart"
    """The key is empty, or has an empty part between two slashes."""
    LEADING_SLASH = "LeadingSlash"
    """The key starts with a slash."""
    DOT_PART = "DotPart"
    """A part is ``.`` or ``..``."""
    NUL_BYTE = "NulByte"
    """The key contains a NUL byte."""
    LONG_PART = "LongPart"
    """A part is longer than 255 bytes."""
    PARENT_IS_FILE = "ParentIsFile"
    """A folder of the key is a file."""
    IS_FOLDER = "IsFolder"
    """The key names a folder, so it cannot also be a file."""
    IS_FILE = "IsFile"
    """The key ending in ``/`` names a file, so it cannot also be a folder."""
    IS_LINK = "IsLink"
    """The key names a symbolic link, which object protocols do not write through."""
    FOLDER_CONTENT = "FolderContent"
    """A key ending in ``/`` is a folder and cannot hold content."""


@dataclass
class KeyRename:
    """A key the 0.7.0 migration renamed because it could not be a file path.

    - ``id``: Identifier, prefixed ``kre_``.
    - ``container_id``: Container identifier.
    - ``container_name``: Container name, or empty when the container is gone.
    - ``object_id``: The object the key named, or None when it was not known.
    - ``old_key``: The old key as text, or None when it is not valid UTF-8 or holds a NUL byte; see ``old_key_base64``.
    - ``old_key_base64``: The old key's bytes in base64, set when ``old_key`` is None.
    - ``new_key``: The key the object has now.
    - ``rule``: The rule that renamed it. A rule this SDK does not know stays its string.
    - ``renamed_utc``: When the migration renamed it, UTC.
    """

    id: str = ""
    container_id: str = ""
    container_name: str = ""
    object_id: int | None = None
    old_key: str | None = None
    old_key_base64: str | None = None
    new_key: str = ""
    rule: KeyRenameRule | str = KeyRenameRule.EMPTY_SEGMENT
    renamed_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> KeyRename:
        """Build from the server's JSON representation."""
        return KeyRename(
            id=data.get("Id", ""),
            container_id=data.get("ContainerId", ""),
            container_name=data.get("ContainerName", ""),
            object_id=data.get("ObjectId"),
            old_key=data.get("OldKey"),
            old_key_base64=data.get("OldKeyBase64"),
            new_key=data.get("NewKey", ""),
            rule=_parse_lenient(KeyRenameRule, data.get("Rule")) or KeyRenameRule.EMPTY_SEGMENT,
            renamed_utc=_parse_datetime(data.get("RenamedUtc")),
        )


@dataclass
class KeyRenameQuery(EnumerationQuery):
    """Which key renames to list, ordered by container then old key. Filters that are None match everything;
    ``created_after_utc`` and ``created_before_utc`` filter on the time of the rename.

    - ``container``: Container name.
    - ``rule``: Rule that renamed the key.
    """

    container: str | None = None
    rule: KeyRenameRule | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Container": self.container, "Rule": self.rule}))
        return body

    def to_params(self) -> list[tuple[str, str]]:
        """The filters as query parameters of ``GET /v1.0/admin/key-renames``, without paging."""
        params: list[tuple[str, str]] = []
        if self.container:
            params.append(("container", self.container))
        if self.rule is not None:
            params.append(("rule", KeyRenameRule(self.rule).value))
        if self.created_after_utc is not None:
            params.append(("createdAfterUtc", self.created_after_utc.isoformat()))
        if self.created_before_utc is not None:
            params.append(("createdBeforeUtc", self.created_before_utc.isoformat()))
        return params


# ------------------------------------------------------------------------------ NFS exports

NFS_MAX_ID = 4294967294
"""Largest user or group ID an NFS export accepts."""


class NfsSquash(str, Enum):
    """Which client users an NFS export maps to the anonymous user (``anonymous_uid``, ``anonymous_gid``)."""

    NONE = "None"
    """No user is mapped: root on a client acts as root in the export. The node warns when an export is saved this
    way."""
    ROOT = "Root"
    """Root (user 0) is mapped to the anonymous user; other users keep their IDs. The default."""
    ALL = "All"
    """Every user is mapped to the anonymous user."""


@dataclass
class NfsExport:
    """An NFS export: a folder of a container that NFS clients in the given networks mount as ``host:/{name}``.

    - ``id``: Identifier, prefixed ``nfx_``.
    - ``name``: Export name, unique on the controller ignoring case.
    - ``container_name``, ``container_id``: The container the export belongs to.
    - ``path``: The exported folder's current path, empty for the container root. Read-only: the export holds
      ``object_id``, so it follows a later rename of the folder.
    - ``object_id``: Object ID of the exported folder, 0 for the container root.
    - ``client_networks``: CIDR ranges, IPv4 or IPv6, whose clients may mount the export.
    - ``read_only``: Clients can read but not change anything.
    - ``squash``: Which client users map to the anonymous user. A value this SDK does not know stays its string.
    - ``anonymous_uid``, ``anonymous_gid``: The IDs squashed users act as, 0 to 4294967294.
    - ``require_tls``: Clients must mount over TLS.
    - ``last_client_address``, ``last_client_utc``: The last client that mounted the export, or None. Read-only.
    - ``created_utc``, ``last_update_utc``: When the export was created and last changed.
    - ``warnings``: Warnings about the saved export (NFS off, any address can mount it, root not squashed). Set only on
      the answers to create and update; None otherwise.
    """

    id: str = ""
    name: str = ""
    container_name: str = ""
    container_id: str = ""
    path: str = ""
    object_id: int = 0
    client_networks: list[str] = field(default_factory=list)
    read_only: bool = False
    squash: NfsSquash | str = NfsSquash.ROOT
    anonymous_uid: int = 65534
    anonymous_gid: int = 65534
    require_tls: bool = False
    last_client_address: str | None = None
    last_client_utc: datetime | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    warnings: list[str] | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> NfsExport:
        """Build from the server's JSON representation."""
        warnings = data.get("Warnings")
        return NfsExport(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            container_name=data.get("ContainerName", ""),
            container_id=data.get("ContainerId", ""),
            path=data.get("Path") or "",
            object_id=data.get("ObjectId") or 0,
            client_networks=list(data.get("ClientNetworks") or []),
            read_only=bool(data.get("ReadOnly", False)),
            squash=_parse_lenient(NfsSquash, data.get("Squash")) or NfsSquash.ROOT,
            anonymous_uid=data.get("AnonymousUid", 65534),
            anonymous_gid=data.get("AnonymousGid", 65534),
            require_tls=bool(data.get("RequireTls", False)),
            last_client_address=data.get("LastClientAddress"),
            last_client_utc=_parse_optional_datetime(data.get("LastClientUtc")),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
            warnings=list(warnings) if isinstance(warnings, list) else None,
        )


def _nfs_id(value: int, name: str) -> int:
    """A user or group ID, checked against 0 to :data:`NFS_MAX_ID`."""
    if isinstance(value, bool) or not isinstance(value, int) or value < 0 or value > NFS_MAX_ID:
        raise ValueError(f"{name} must be an integer from 0 to {NFS_MAX_ID}.")
    return value


@dataclass
class NfsExportRequest:
    """An NFS export to create, or the whole new state of one to replace. Update is a full replace: every field is
    sent, so start from :meth:`from_export` to change only some.

    - ``name``: Required. 1 to 64 of letters, digits, ``.``, ``_``, and ``-``, with a single ``/`` between parts and
      none at either end. Unique on the controller ignoring case (409 Conflict). Clients mount ``host:/{name}``.
    - ``container_name``: Required; must exist (404 NotFound).
    - ``client_networks``: Required: 1 to 64 CIDR ranges, IPv4 or IPv6; a bare address means /32 or /128. Empty or
      invalid is 400 BadRequest with ``Context.Field``. ``0.0.0.0/0`` or ``::/0`` adds a warning.
    - ``path``: A folder in the container. Default ``""``: the root. Missing: 404 NotFound; a file: 409 NotADirectory.
    - ``read_only``: Default False.
    - ``squash``: Default ``ROOT``; ``NONE`` adds a warning.
    - ``anonymous_uid``, ``anonymous_gid``: 0 to 4294967294, default 65534. :meth:`to_wire` raises ``ValueError``
      outside that range.
    - ``require_tls``: Default False. True while the controller has no ``Nfs.Tls`` certificate is 409 Conflict.
    """

    name: str = ""
    container_name: str = ""
    client_networks: list[str] = field(default_factory=list)
    path: str = ""
    read_only: bool = False
    squash: NfsSquash = NfsSquash.ROOT
    anonymous_uid: int = 65534
    anonymous_gid: int = 65534
    require_tls: bool = False

    @staticmethod
    def from_export(export: NfsExport) -> NfsExportRequest:
        """The request that replaces ``export`` with its own current state."""
        return NfsExportRequest(
            name=export.name,
            container_name=export.container_name,
            client_networks=list(export.client_networks),
            path=export.path,
            read_only=export.read_only,
            squash=NfsSquash(export.squash),
            anonymous_uid=export.anonymous_uid,
            anonymous_gid=export.anonymous_gid,
            require_tls=export.require_tls,
        )

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects, every field included."""
        return {
            "Name": self.name,
            "ContainerName": self.container_name,
            "Path": self.path or "",
            "ClientNetworks": list(self.client_networks),
            "ReadOnly": self.read_only,
            "Squash": NfsSquash(self.squash).value,
            "AnonymousUid": _nfs_id(self.anonymous_uid, "anonymous_uid"),
            "AnonymousGid": _nfs_id(self.anonymous_gid, "anonymous_gid"),
            "RequireTls": self.require_tls,
        }


@dataclass
class NfsExportQuery:
    """Which NFS exports to list, ordered by name. Filters that are None match everything.

    - ``max_results``: Results per page, clamped to 1 to 1000. Default 100.
    - ``skip``: Records to skip. Mutually exclusive with ``continuation_token``.
    - ``continuation_token``: Continuation token from a previous page.
    - ``container_name``: Keep only exports of this container.
    - ``prefix``: Keep only exports whose name starts with this prefix.
    """

    max_results: int = 100
    skip: int = 0
    continuation_token: str | None = None
    container_name: str | None = None
    prefix: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"MaxResults": max(1, min(self.max_results, 1000)), "Skip": self.skip}
        body.update(
            _compact(
                {
                    "ContinuationToken": self.continuation_token,
                    "ContainerName": self.container_name,
                    "Prefix": self.prefix,
                }
            )
        )
        return body


# ------------------------------------------------------------------------------ SMB shares and accounts


class SmbGuestAccess(str, Enum):
    """What guest sessions may do on an SMB share. Guests are accepted only while ``Smb.AllowGuest`` is true."""

    NONE = "None"
    """Guests cannot connect to the share (default)."""
    READ_ONLY = "ReadOnly"
    """Guests can read."""
    READ_WRITE = "ReadWrite"
    """Guests can read and write."""


class SmbEncryption(str, Enum):
    """Encryption on an SMB share."""

    PREFERRED = "Preferred"
    """Sessions are encrypted when the client can encrypt (SMB 3 with an account); SMB 2 and guest sessions are not
    (default)."""
    REQUIRED = "Required"
    """Only encrypted sessions can connect, which refuses SMB 2 dialects and guests."""
    OFF = "Off"
    """The share asks for nothing more. A session the controller encrypts for another reason stays encrypted."""


class SmbAccountSource(str, Enum):
    """Where an SMB account is defined."""

    API = "Api"
    """Created over the API or the dashboard."""
    SETTINGS = "Settings"
    """Defined in ``Smb.Accounts``, with its password in the environment; read-only over the API."""


@dataclass
class SmbShare:
    """An SMB share: a container, or a folder in it, offered to SMB clients on given networks. The share holds the
    folder's object ID, so it follows a rename of the folder.

    - ``id``: Identifier, prefixed ``shr_``.
    - ``name``: Share name clients connect to (``\\\\server\\name``), unique on the controller ignoring case.
    - ``container_name``, ``container_id``: The container.
    - ``path``: The folder's current path relative to the container root; empty for the root.
    - ``folder_object_id``: Object ID of the shared folder.
    - ``client_networks``: CIDR ranges, IPv4 or IPv6, that may connect.
    - ``read_only``: Whether clients can only read.
    - ``accounts``: Accounts that may connect, or None for every account.
    - ``guest_access``: What guest sessions may do. A value this SDK does not know stays its string.
    - ``encryption``: Encryption the share asks for. A value this SDK does not know stays its string.
    - ``write_through_always``: Whether every write is made durable before it is acknowledged.
    - ``last_client_address``, ``last_client_utc``: The last client that connected, or None.
    - ``created_utc``, ``last_update_utc``: When the share was created and last changed.
    - ``warnings``: On create and update only: why clients cannot connect yet (SMB off, guests off), or why the share
      is lost on restart (Memory mode). None otherwise.
    """

    id: str = ""
    name: str = ""
    container_name: str = ""
    container_id: str = ""
    path: str = ""
    folder_object_id: int = 0
    client_networks: list[str] = field(default_factory=list)
    read_only: bool = False
    accounts: list[str] | None = None
    guest_access: SmbGuestAccess | str = SmbGuestAccess.NONE
    encryption: SmbEncryption | str = SmbEncryption.PREFERRED
    write_through_always: bool = False
    last_client_address: str | None = None
    last_client_utc: datetime | None = None
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)
    warnings: list[str] | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SmbShare:
        """Build from the server's JSON representation."""
        accounts = data.get("Accounts")
        warnings = data.get("Warnings")
        return SmbShare(
            id=data.get("Id", ""),
            name=data.get("Name", ""),
            container_name=data.get("ContainerName", ""),
            container_id=data.get("ContainerId", ""),
            path=data.get("Path", ""),
            folder_object_id=data.get("FolderObjectId", 0),
            client_networks=list(data.get("ClientNetworks") or []),
            read_only=bool(data.get("ReadOnly", False)),
            accounts=None if accounts is None else list(accounts),
            guest_access=_parse_lenient(SmbGuestAccess, data.get("GuestAccess")) or SmbGuestAccess.NONE,
            encryption=_parse_lenient(SmbEncryption, data.get("Encryption")) or SmbEncryption.PREFERRED,
            write_through_always=bool(data.get("WriteThroughAlways", False)),
            last_client_address=data.get("LastClientAddress"),
            last_client_utc=_parse_optional_datetime(data.get("LastClientUtc")),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
            warnings=None if warnings is None else list(warnings),
        )


@dataclass
class SmbShareRequest:
    """An SMB share to create, or the whole share to replace it with. An update replaces every field: a field left at
    its default takes that default.

    - ``container_name``: Container name. Must exist.
    - ``client_networks``: 1 to 64 CIDR ranges, IPv4 or IPv6, that may connect.
    - ``name``: Share name, 1 to 80 characters, none of ``\\ / : * ? " < > |`` or control characters, not ending in
      ``.``, space, or ``$``; unique ignoring case. None uses the container name.
    - ``path``: A folder in the container, empty or None for the root. A file raises
      :class:`~pepperx.NotADirectoryError`.
    - ``read_only``: Whether clients can only read.
    - ``accounts``: Accounts that may connect, each of which must exist; None for every account. An empty list is
      refused.
    - ``guest_access``: What guest sessions may do. Saved even when ``Smb.AllowGuest`` is false, with a warning.
    - ``encryption``: Encryption the share asks for.
    - ``write_through_always``: Make every write durable before it is acknowledged.
    """

    container_name: str | None = None
    client_networks: list[str] | None = None
    name: str | None = None
    path: str | None = None
    read_only: bool = False
    accounts: list[str] | None = None
    guest_access: SmbGuestAccess = SmbGuestAccess.READ_WRITE
    encryption: SmbEncryption = SmbEncryption.PREFERRED
    write_through_always: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects: every field, with the defaults it would take."""
        body = _compact(
            {
                "Name": self.name,
                "ContainerName": self.container_name,
                "Path": self.path,
                "ClientNetworks": self.client_networks,
                "Accounts": self.accounts,
            }
        )
        body["ReadOnly"] = self.read_only
        body["GuestAccess"] = SmbGuestAccess(self.guest_access).value
        body["Encryption"] = SmbEncryption(self.encryption).value
        body["WriteThroughAlways"] = self.write_through_always
        return body


@dataclass
class SmbShareQuery(EnumerationQuery):
    """Which SMB shares to list, ordered by name ignoring case. ``prefix`` matches the start of the name, ignoring
    case. Filters that are None match everything.

    - ``container``: Only shares of this container (name).
    """

    container: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Container": self.container}))
        return body


@dataclass
class SmbAccount:
    """An SMB account on the controllers: a user name and password for SMB clients, with the POSIX IDs files are
    created with. Neither the password nor its NT one-way function value is ever returned.

    - ``name``: User name, 1 to 32 of letters, digits, ``.``, ``_``, ``-``; unique ignoring case.
    - ``uid``, ``gid``: POSIX IDs files are created with.
    - ``groups``: Supplementary POSIX group IDs.
    - ``has_password``: Whether a password is set. Without one the account cannot sign in.
    - ``password_set_utc``: When the password was last set, or None.
    - ``source``: Where the account is defined. A ``SETTINGS`` account cannot be changed or deleted over the API (409).
    - ``created_utc``, ``last_update_utc``: When the account was created and last changed.
    """

    name: str = ""
    uid: int = 0
    gid: int = 0
    groups: list[int] = field(default_factory=list)
    has_password: bool = False
    password_set_utc: datetime | None = None
    source: SmbAccountSource | str = SmbAccountSource.API
    created_utc: datetime = field(default_factory=lambda: datetime.min)
    last_update_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SmbAccount:
        """Build from the server's JSON representation."""
        return SmbAccount(
            name=data.get("Name", ""),
            uid=data.get("Uid", 0),
            gid=data.get("Gid", 0),
            groups=list(data.get("Groups") or []),
            has_password=bool(data.get("HasPassword", False)),
            password_set_utc=_parse_optional_datetime(data.get("PasswordSetUtc")),
            source=_parse_lenient(SmbAccountSource, data.get("Source")) or SmbAccountSource.API,
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            last_update_utc=_parse_datetime(data.get("LastUpdateUtc")),
        )


@dataclass
class SmbAccountRequest:
    """An SMB account to create, or the IDs to replace an account's with. An update replaces ``uid``, ``gid``, and
    ``groups``, keeps the password, and refuses ``password``. Only the fields that are set are sent.

    - ``name``: User name. Required when creating; on update it may repeat the name, and accounts cannot be renamed.
    - ``uid``, ``gid``: POSIX IDs, 0 to 4294967294. None uses 65534.
    - ``groups``: Supplementary POSIX group IDs, at most 32.
    - ``password``: At least ``Smb.MinAccountPasswordLength`` characters. Only when creating; without one the account
      cannot sign in until a password is set.
    """

    name: str | None = None
    uid: int | None = None
    gid: int | None = None
    groups: list[int] | None = None
    password: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return _compact(
            {"Name": self.name, "Uid": self.uid, "Gid": self.gid, "Groups": self.groups, "Password": self.password}
        )


@dataclass
class SmbAccountQuery(EnumerationQuery):
    """Which SMB accounts to list, ordered by name ignoring case. ``prefix`` matches the start of the name, ignoring
    case. Filters that are None match everything.

    - ``source``: Only accounts from this source.
    """

    source: SmbAccountSource | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(_compact({"Source": self.source}))
        return body


@dataclass
class SmbAccountPasswordResult:
    """The answer to setting or generating an SMB account's password.

    - ``name``: Account name.
    - ``password``: The generated password, shown this once; None when the password was set rather than generated.
    - ``password_set_utc``: When the password was set.
    """

    name: str = ""
    password: str | None = None
    password_set_utc: datetime = field(default_factory=lambda: datetime.min)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SmbAccountPasswordResult:
        """Build from the server's JSON representation."""
        return SmbAccountPasswordResult(
            name=data.get("Name", ""),
            password=data.get("Password"),
            password_set_utc=_parse_datetime(data.get("PasswordSetUtc")),
        )


# ------------------------------------------------------------------- open files and locks (NFS, SMB)


class FileHoldKind(str, Enum):
    """What a client of a file protocol holds."""

    OPEN = "Open"
    """A file the client has open."""
    LOCK = "Lock"
    """The byte ranges one lock owner of the client has locked in one file."""


class FileHoldReleaseOutcome(str, Enum):
    """What became of an open file or lock an administrator released."""

    RELEASED = "Released"
    """It is gone: another client can open the file or lock the range."""
    PENDING = "Pending"
    """The server that serves the client has not answered yet. The order stays, and that server does it when it can."""
    FAILED = "Failed"
    """It is still held; ``message`` says why."""


class FileStateProtocol(str, Enum):
    """File protocol that an open file or a lock belongs to."""

    NFS = "Nfs"
    SMB = "Smb"


class FileShareMode(str, Enum):
    """What an open does with a file, or does not let others do with it."""

    NONE = "None"
    READ = "Read"
    WRITE = "Write"
    BOTH = "Both"


@dataclass
class FileStateRange:
    """A byte range of a lock.

    - ``offset``: First byte.
    - ``length``: Bytes; for NFS, 0 is to the end of the file and beyond.
    - ``exclusive``: No other lock may overlap it.
    """

    offset: int = 0
    length: int = 0
    exclusive: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileStateRange:
        """Build from the server's JSON representation."""
        return FileStateRange(
            offset=data.get("Offset", 0), length=data.get("Length", 0), exclusive=bool(data.get("Exclusive", False))
        )


@dataclass
class FileHold:
    """An open file, or the locks of one lock owner in one file, that a client of a file protocol holds. An enum value
    this SDK does not know stays its string.

    - ``id``: Identifier, to release it with. It stays the same while the client holds the file.
    - ``kind``: Open or lock.
    - ``protocol``: NFS or SMB.
    - ``client_protocol``: ``nfs3``, ``nfs4.0``, ``nfs4.1``, ``smb``, or the name a client of the state routes gave.
    - ``client_id``: The client, to release everything it holds with. SMB clients before SMB 2.1 send none and share the
      ID of 32 zeros, which cannot be released by client.
    - ``client_name``: Host name, address, or account, as far as the server knows it.
    - ``container``: Container name.
    - ``object_id``: The file's object ID; None for a file in a snapshot.
    - ``path``: The file's current path.
    - ``owner``: The lock owner, or the user who opened the file.
    - ``access``: What an open may do; ``NONE`` for a lock.
    - ``deny``: What an open keeps others from doing; ``NONE`` for a lock.
    - ``ranges``: The locked ranges; empty for an open.
    - ``instance_id``: The server that serves the client: a node, or a Warden.
    - ``node_id``: The node that recorded it.
    - ``instance_live``: Whether that server still reports.
    - ``since_utc``, ``age_seconds``: When the client took it, and how long ago that was.
    - ``last_seen_utc``: When the client last renewed, where the protocol does that.
    - ``expires_utc``: When it goes away unless the client renews.
    - ``detached``: The client lost its connection and may still come back for the file.
    """

    id: str = ""
    kind: FileHoldKind | str = FileHoldKind.OPEN
    protocol: FileStateProtocol | str = FileStateProtocol.NFS
    client_protocol: str = ""
    client_id: str = ""
    client_name: str | None = None
    container: str | None = None
    object_id: int | None = None
    path: str | None = None
    owner: str | None = None
    access: FileShareMode | str = FileShareMode.NONE
    deny: FileShareMode | str = FileShareMode.NONE
    ranges: list[FileStateRange] = field(default_factory=list)
    instance_id: str = ""
    node_id: str = ""
    instance_live: bool = True
    since_utc: datetime = field(default_factory=lambda: datetime.min)
    age_seconds: int = 0
    last_seen_utc: datetime | None = None
    expires_utc: datetime | None = None
    detached: bool = False

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileHold:
        """Build from the server's JSON representation."""
        return FileHold(
            id=data.get("Id", ""),
            kind=_parse_lenient(FileHoldKind, data.get("Kind")) or FileHoldKind.OPEN,
            protocol=_parse_lenient(FileStateProtocol, data.get("Protocol")) or FileStateProtocol.NFS,
            client_protocol=data.get("ClientProtocol", ""),
            client_id=data.get("ClientId", ""),
            client_name=data.get("ClientName"),
            container=data.get("Container"),
            object_id=data.get("ObjectId"),
            path=data.get("Path"),
            owner=data.get("Owner"),
            access=_parse_lenient(FileShareMode, data.get("Access")) or FileShareMode.NONE,
            deny=_parse_lenient(FileShareMode, data.get("Deny")) or FileShareMode.NONE,
            ranges=[FileStateRange.from_wire(r) for r in data.get("Ranges") or []],
            instance_id=data.get("InstanceId", ""),
            node_id=data.get("NodeId", ""),
            instance_live=bool(data.get("InstanceLive", True)),
            since_utc=_parse_datetime(data.get("SinceUtc")),
            age_seconds=data.get("AgeSeconds", 0),
            last_seen_utc=_parse_optional_datetime(data.get("LastSeenUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            detached=bool(data.get("Detached", False)),
        )


@dataclass
class FileHoldQuery(EnumerationQuery):
    """Which open files and locks of NFS and SMB clients to list, oldest first. ``containers`` filters by container
    name; ``max_results``, ``skip``, and ``continuation_token`` page. The order cannot be changed. Filters that are None
    match everything.

    - ``kind``: Only opens, or only locks.
    - ``protocol``: Only this protocol.
    - ``client_id``: Only what this client holds.
    - ``node_id``: Only what this node recorded.
    """

    kind: FileHoldKind | None = None
    protocol: FileStateProtocol | None = None
    client_id: str | None = None
    node_id: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = super().to_wire()
        body.update(
            _compact(
                {"Kind": self.kind, "Protocol": self.protocol, "ClientId": self.client_id, "NodeId": self.node_id}
            )
        )
        return body


@dataclass
class FileHoldReleaseRequest:
    """Release one open file or lock (``id``), or everything a client holds (``client_id``). Exactly one of the two.
    Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its lock
    or open file without being asked.

    - ``id``: :attr:`FileHold.id` of the open or lock to release.
    - ``client_id``: :attr:`FileHold.client_id` of the client whose opens and locks to release. The ID of 32 zeros is
      refused (400).
    - ``containers``: Only in these containers; None for all. An empty list is sent as it is.
    - ``reason``: Why, for the log; up to 256 characters.
    """

    id: str | None = None
    client_id: str | None = None
    containers: list[str] | None = None
    reason: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        return _compact(
            {"Id": self.id, "ClientId": self.client_id, "Containers": self.containers, "Reason": self.reason}
        )


@dataclass
class FileHoldReleaseItem:
    """What became of one open file or lock.

    - ``hold``: The open or lock, as it was before the release.
    - ``outcome``: Released, pending, or failed.
    - ``message``: Why it is pending or failed.
    """

    hold: FileHold = field(default_factory=FileHold)
    outcome: FileHoldReleaseOutcome | str = FileHoldReleaseOutcome.RELEASED
    message: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileHoldReleaseItem:
        """Build from the server's JSON representation."""
        return FileHoldReleaseItem(
            hold=FileHold.from_wire(data.get("Hold") or {}),
            outcome=_parse_lenient(FileHoldReleaseOutcome, data.get("Outcome")) or FileHoldReleaseOutcome.RELEASED,
            message=data.get("Message"),
        )


@dataclass
class FileHoldReleaseResult:
    """The answer to a release: how many opens and locks were released, are pending, or failed, and each of them."""

    released: int = 0
    pending: int = 0
    failed: int = 0
    items: list[FileHoldReleaseItem] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileHoldReleaseResult:
        """Build from the server's JSON representation."""
        return FileHoldReleaseResult(
            released=data.get("Released", 0),
            pending=data.get("Pending", 0),
            failed=data.get("Failed", 0),
            items=[FileHoldReleaseItem.from_wire(item) for item in data.get("Items") or []],
        )


# ------------------------------------------------------------------------------ node filesystem API


class FileKind(str, Enum):
    """What a name in the filesystem is."""

    FILE = "File"
    DIRECTORY = "Directory"
    SYMLINK = "Symlink"
    STRUCTURED_VALUE = "StructuredValue"
    """A structured value (a hash, a stream, ...), read-only as a file: its bytes are its serialized form."""
    FIFO = "Fifo"
    CHARACTER_DEVICE = "CharacterDevice"
    BLOCK_DEVICE = "BlockDevice"
    SOCKET = "Socket"
    """A FIFO, device, or socket is a name with attributes and no data; nothing passes through it."""


def _file_kind(value: Any) -> FileKind | str:
    """A kind from the wire; an unknown kind stays its string, an absent one is ``FILE``."""
    return _parse_lenient(FileKind, value) or FileKind.FILE


def _file_mode(mode: str | int | None) -> str | None:
    """A mode for the wire: a string as given, an int as four octal digits (``0o644`` is ``"0644"``)."""
    if mode is None or isinstance(mode, str):
        return mode
    return format(mode, "04o")


@dataclass
class FileEntryAttributes(FileAttributes):
    """An entry's attributes in a listing with ``include_attributes``: the :class:`FileAttributes` block plus the size,
    the link target, the value type of a structured value, a folder's entry count, and a device's numbers, where they
    apply."""

    size_bytes: int | None = None
    symlink_target: str | None = None
    value_type: ValueType | str | None = None
    entry_count: int | None = None
    device_major: int | None = None
    device_minor: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any] | None) -> FileEntryAttributes | None:
        """Build from the server's JSON representation, or return None when the block is absent."""
        if not data:
            return None
        base = FileAttributes.from_wire(data) or FileAttributes()
        return FileEntryAttributes(
            **{name: getattr(base, name) for name in FileAttributes.__dataclass_fields__},
            size_bytes=data.get("SizeBytes"),
            symlink_target=data.get("SymlinkTarget"),
            value_type=_parse_lenient(ValueType, data.get("ValueType")),
            entry_count=data.get("EntryCount"),
            device_major=data.get("DeviceMajor"),
            device_minor=data.get("DeviceMinor"),
        )


@dataclass
class FileObject:
    """An object as the filesystem sees it (``GET .../fs/objects/{id}``).

    - ``object_id``: The object's ID, stable across renames.
    - ``container_name``: The container.
    - ``path``: The path from the container's root, without a leading ``/`` (one of its names when it is a
      hard-linked file; empty for the root folder).
    - ``kind``: File, folder, link, or structured value. A kind this SDK does not know stays its string.
    - ``size_bytes``: Size; a structured value's is the length of its serialized form.
    - ``content_type``, ``etag``, ``version_id``: As object reads report them.
    - ``file_attributes``: Mode, owner, group, timestamps, link count, and change counter.
    - ``symlink_target``: A link's target, as stored.
    - ``value_type``: A structured value's type.
    - ``entry_count``: A folder's number of entries.
    - ``device_major``, ``device_minor``: A device's numbers.
    """

    object_id: int = 0
    container_name: str = ""
    path: str = ""
    kind: FileKind | str = FileKind.FILE
    size_bytes: int = 0
    content_type: str | None = None
    etag: str | None = None
    version_id: str | None = None
    file_attributes: FileAttributes | None = None
    symlink_target: str | None = None
    value_type: ValueType | str | None = None
    entry_count: int | None = None
    device_major: int | None = None
    device_minor: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileObject:
        """Build from the server's JSON representation."""
        return FileObject(
            object_id=data.get("ObjectId", 0),
            container_name=data.get("ContainerName", ""),
            path=data.get("Path", ""),
            kind=_file_kind(data.get("Kind")),
            size_bytes=data.get("SizeBytes", 0),
            content_type=data.get("ContentType"),
            etag=data.get("ETag"),
            version_id=data.get("VersionId"),
            file_attributes=FileAttributes.from_wire(data.get("FileAttributes")),
            symlink_target=data.get("SymlinkTarget"),
            value_type=_parse_lenient(ValueType, data.get("ValueType")),
            entry_count=data.get("EntryCount"),
            device_major=data.get("DeviceMajor"),
            device_minor=data.get("DeviceMinor"),
        )


@dataclass
class FileEntry:
    """A name in a folder.

    - ``name``: The name as text; when it is not valid UTF-8, ``name_base64`` holds its bytes.
    - ``path``: The full path from the container's root, without a leading ``/``.
    - ``object_id``: The object the name points to.
    - ``kind``: What the name is.
    - ``attributes``: Set when the listing asked for attributes, and on a created entry.
    """

    name: str = ""
    name_base64: str | None = None
    path: str = ""
    object_id: int = 0
    kind: FileKind | str = FileKind.FILE
    attributes: FileEntryAttributes | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileEntry:
        """Build from the server's JSON representation."""
        return FileEntry(
            name=data.get("Name", ""),
            name_base64=data.get("NameBase64"),
            path=data.get("Path", ""),
            object_id=data.get("ObjectId", 0),
            kind=_file_kind(data.get("Kind")),
            attributes=FileEntryAttributes.from_wire(data.get("Attributes")),
        )


@dataclass
class SnapshotFile:
    """A file or folder as a snapshot holds it.

    - ``node_id``: Names it in this snapshot for good, 36 hexadecimal characters; the root folder's is all zeros.
    - ``name``, ``name_base64``: As :class:`FileEntry`; empty for the root folder.
    - ``path``: The path it had, without a leading ``/``.
    - ``object_id``: The live object it was taken of; 0 for the root folder and a folder that existed only by the names
      under it.
    - ``expires_utc``: When the object expires and leaves the snapshot.
    - ``attributes``: As they were. A listing leaves out ``symlink_target``.
    """

    node_id: str = ""
    name: str = ""
    name_base64: str | None = None
    path: str = ""
    kind: FileKind | str = FileKind.FILE
    object_id: int = 0
    expires_utc: datetime | None = None
    attributes: FileEntryAttributes | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotFile:
        """Build from the server's JSON representation."""
        return SnapshotFile(
            node_id=data.get("NodeId", ""),
            name=data.get("Name", ""),
            name_base64=data.get("NameBase64"),
            path=data.get("Path", ""),
            kind=_file_kind(data.get("Kind")),
            object_id=data.get("ObjectId", 0),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            attributes=FileEntryAttributes.from_wire(data.get("Attributes")),
        )


@dataclass
class SnapshotFileList:
    """A page of a folder of a snapshot. ``node_id`` and ``path`` are the folder's. It does not count the folder."""

    snapshot_id: str = ""
    node_id: str = ""
    path: str = ""
    max_results: int = 0
    continuation_token: str | None = None
    end_of_results: bool = True
    objects: list[SnapshotFile] = field(default_factory=list)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> SnapshotFileList:
        """Build from the server's JSON representation."""
        return SnapshotFileList(
            snapshot_id=data.get("SnapshotId", ""),
            node_id=data.get("NodeId", ""),
            path=data.get("Path", ""),
            max_results=data.get("MaxResults", 0),
            continuation_token=data.get("ContinuationToken"),
            end_of_results=data.get("EndOfResults", True),
            objects=[SnapshotFile.from_wire(item) for item in data.get("Objects") or []],
        )


@dataclass
class FolderSnapshot:
    """A snapshot that holds a live folder, and the ``path`` the folder had then."""

    snapshot_id: str = ""
    name: str = ""
    as_of_utc: datetime = field(default_factory=lambda: datetime.min)
    expires_utc: datetime | None = None
    path: str = ""

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FolderSnapshot:
        """Build from the server's JSON representation."""
        return FolderSnapshot(
            snapshot_id=data.get("SnapshotId", ""),
            name=data.get("Name", ""),
            as_of_utc=_parse_datetime(data.get("AsOfUtc")),
            expires_utc=_parse_optional_datetime(data.get("ExpiresUtc")),
            path=data.get("Path", ""),
        )


@dataclass
class FileResolution:
    """A resolved path (``GET .../fs/resolve``): the path, its folder's object ID, its last name, and its object."""

    path: str = ""
    parent_id: int = 0
    name: str = ""
    object: FileObject = field(default_factory=FileObject)

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileResolution:
        """Build from the server's JSON representation."""
        return FileResolution(
            path=data.get("Path", ""),
            parent_id=data.get("ParentId", 0),
            name=data.get("Name", ""),
            object=FileObject.from_wire(data.get("Object") or {}),
        )


@dataclass
class FileEntryQuery:
    """Which names of a folder to list, one page at a time.

    - ``max_results``: Page size, 1 to 1000.
    - ``continuation_token``: The token of the previous page; the every-page methods follow it for you.
    - ``skip``: Entries to skip; accepted for parity, and not stable while the folder changes.
    - ``prefix``: Only names that start with this.
    - ``include_attributes``: Add each entry's attributes.
    """

    max_results: int = 100
    continuation_token: str | None = None
    skip: int = 0
    prefix: str | None = None
    include_attributes: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"MaxResults": max(1, min(self.max_results, 1000)), "Skip": self.skip}
        if self.continuation_token is not None:
            body["ContinuationToken"] = self.continuation_token
        if self.prefix is not None:
            body["Prefix"] = self.prefix
        if self.include_attributes:
            body["IncludeAttributes"] = True
        return body


@dataclass
class FileEntryCreateRequest:
    """A file (empty), folder, link, FIFO, device, or socket to create in a folder.

    Give one of ``name`` (one part), ``name_base64``, ``path`` (several parts below the folder), or ``path_base64``.
    ``create_parents`` creates missing folders of ``path`` (``mkdir -p``). ``symlink_target`` is required for a link
    and at most 4096 bytes. ``device_major`` and ``device_minor`` are only for a device.
    ``mode`` is a string of octal digits (``"0644"``) or an int (``0o644``); ``mode``, ``uid``, and ``gid`` default
    from the container. ``exclusive`` (the default) refuses an existing name with
    :class:`~pepperx.AlreadyExistsError`; False returns the existing entry when it has the same kind.
    """

    name: str | None = None
    name_base64: str | None = None
    path: str | None = None
    path_base64: str | None = None
    create_parents: bool = False
    kind: FileKind | str = FileKind.FILE
    symlink_target: str | None = None
    device_major: int | None = None
    device_minor: int | None = None
    mode: str | int | None = None
    uid: int | None = None
    gid: int | None = None
    exclusive: bool = True

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = _compact(
            {
                "Name": self.name,
                "NameBase64": self.name_base64,
                "Path": self.path,
                "PathBase64": self.path_base64,
                "Kind": self.kind,
                "SymlinkTarget": self.symlink_target,
                "DeviceMajor": self.device_major,
                "DeviceMinor": self.device_minor,
                "Mode": _file_mode(self.mode),
                "Uid": self.uid,
                "Gid": self.gid,
            }
        )
        body["CreateParents"] = self.create_parents
        body["Exclusive"] = self.exclusive
        return body


@dataclass
class FileAttributesUpdate:
    """Attributes to change (``PATCH .../fs/objects/{id}``); a field left None keeps its value.

    ``size_bytes`` truncates, or extends with a hole. ``modified_to_server_time`` sets the modified time to the
    server's clock. ``mode`` is a string of octal digits or an int, as in :class:`FileEntryCreateRequest`.
    """

    mode: str | int | None = None
    uid: int | None = None
    gid: int | None = None
    size_bytes: int | None = None
    accessed_utc: datetime | None = None
    modified_utc: datetime | None = None
    modified_to_server_time: bool = False
    dos_attributes: list[str] | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize the fields that are set to the server's JSON shape."""
        body = _compact(
            {
                "Mode": _file_mode(self.mode),
                "Uid": self.uid,
                "Gid": self.gid,
                "SizeBytes": self.size_bytes,
                "AccessedUtc": format_expiry(self.accessed_utc) if self.accessed_utc is not None else None,
                "ModifiedUtc": format_expiry(self.modified_utc) if self.modified_utc is not None else None,
                "DosAttributes": list(self.dos_attributes) if self.dos_attributes is not None else None,
            }
        )
        if self.modified_to_server_time:
            body["ModifiedToServerTime"] = True
        return body


@dataclass
class FileRenameRequest:
    """A rename or move inside one container. Name the source by ``source_path``, or by ``source_parent_id`` and
    ``source_name`` (or ``source_name_base64``); the target the same way. ``replace`` renames over an existing file,
    or an empty folder."""

    source_parent_id: int | None = None
    source_name: str | None = None
    source_name_base64: str | None = None
    source_path: str | None = None
    target_parent_id: int | None = None
    target_name: str | None = None
    target_name_base64: str | None = None
    target_path: str | None = None
    replace: bool = False

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body = _compact(
            {
                "SourceParentId": self.source_parent_id,
                "SourceName": self.source_name,
                "SourceNameBase64": self.source_name_base64,
                "SourcePath": self.source_path,
                "TargetParentId": self.target_parent_id,
                "TargetName": self.target_name,
                "TargetNameBase64": self.target_name_base64,
                "TargetPath": self.target_path,
            }
        )
        body["Replace"] = self.replace
        return body


@dataclass
class FileRenameResult:
    """Where a renamed object is now; ``replaced_object_id`` is the object it renamed over, or None."""

    object_id: int = 0
    parent_id: int = 0
    name: str = ""
    path: str = ""
    replaced_object_id: int | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileRenameResult:
        """Build from the server's JSON representation."""
        return FileRenameResult(
            object_id=data.get("ObjectId", 0),
            parent_id=data.get("ParentId", 0),
            name=data.get("Name", ""),
            path=data.get("Path", ""),
            replaced_object_id=data.get("ReplacedObjectId"),
        )


@dataclass
class FileEntryReference:
    """A file, link, or folder: by ``path`` from the root, or by ``parent_id`` (None for the root folder) and ``name``.
    Bytes that are not valid UTF-8 are fine in either. ``expect_kind`` (``FILE`` for anything but a folder, or
    ``DIRECTORY``) refuses the other kind."""

    path: KeyLike | None = None
    parent_id: int | None = None
    name: KeyLike | None = None
    expect_kind: FileKind | str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {}
        if self.parent_id is not None:
            body["ParentId"] = self.parent_id
        if self.name is not None:
            body.update(key_fields(self.name, "Name"))
        if self.path is not None:
            body.update(key_fields(self.path, "Path"))
        if self.expect_kind is not None:
            body["ExpectKind"] = self.expect_kind.value if isinstance(self.expect_kind, FileKind) else self.expect_kind
        return body


@dataclass
class FileDeleteFailure:
    """A name that a delete left, and why. ``path_bytes`` is set when the path is not valid UTF-8."""

    path: str = ""
    path_bytes: bytes | None = None
    error: ApiError | str = ApiError.INTERNAL_ERROR
    message: str = ""

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileDeleteFailure:
        """Build from the server's JSON representation."""
        encoded = data.get("PathBase64")
        return FileDeleteFailure(
            path=data.get("Path", ""),
            path_bytes=base64.b64decode(encoded) if encoded else None,
            error=_parse_lenient(ApiError, data.get("Error")) or ApiError.INTERNAL_ERROR,
            message=data.get("Message", ""),
        )


@dataclass
class FileDeleteStatus:
    """How far a delete of files and folders is. ``QUEUED`` and ``RUNNING``: it goes on by itself. ``COMPLETED``: it
    went through everything; ``failed`` names were left, and ``failures`` has the first 100 of them. ``CANCELLED``: it
    was stopped. ``FAILED``: it gave up; see ``error``."""

    job_id: str = ""
    state: StorageJobState | str = StorageJobState.QUEUED
    cancel_requested: bool = False
    deleted: int = 0
    failed: int = 0
    failures: list[FileDeleteFailure] = field(default_factory=list)
    error: str | None = None
    created_utc: datetime | None = None
    completed_utc: datetime | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileDeleteStatus:
        """Build from the server's JSON representation."""
        return FileDeleteStatus(
            job_id=data.get("JobId", ""),
            state=_parse_lenient(StorageJobState, data.get("State")) or StorageJobState.QUEUED,
            cancel_requested=data.get("CancelRequested", False),
            deleted=data.get("Deleted", 0),
            failed=data.get("Failed", 0),
            failures=[FileDeleteFailure.from_wire(failure) for failure in data.get("Failures") or []],
            error=data.get("Error"),
            created_utc=_parse_datetime(data.get("CreatedUtc")),
            completed_utc=_parse_optional_datetime(data.get("CompletedUtc")),
        )


@dataclass
class FileLinkRequest:
    """Another name for a file: the file's ``object_id`` and the new name, by ``target_path`` or by
    ``target_parent_id`` and ``target_name`` (or ``target_name_base64``)."""

    object_id: int = 0
    target_parent_id: int | None = None
    target_name: str | None = None
    target_name_base64: str | None = None
    target_path: str | None = None

    def to_wire(self) -> dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: dict[str, Any] = {"ObjectId": self.object_id}
        body.update(
            _compact(
                {
                    "TargetParentId": self.target_parent_id,
                    "TargetName": self.target_name,
                    "TargetNameBase64": self.target_name_base64,
                    "TargetPath": self.target_path,
                }
            )
        )
        return body


@dataclass
class FileReadResult:
    """Bytes read from a file.

    - ``data``: The bytes; fewer than asked for at the end of the file, and none past it.
    - ``eof``: True when the read reached the end of the file.
    - ``etag``: The committed content's ETag.
    - ``object_id``, ``offset``: What was read, from where.
    - ``change_counter``: The committed content's change counter.
    - ``size_bytes``: The file's size, when the transport reports it (WebSocket does; REST does not).
    """

    data: bytes = b""
    eof: bool = False
    etag: str | None = None
    object_id: int = 0
    offset: int = 0
    change_counter: int | None = None
    size_bytes: int | None = None


@dataclass
class FileWriteResult:
    """A write (``PUT .../fs/objects/{id}/data``). ``committed`` is False for a buffered write (``stable=False``),
    which :meth:`~pepperx.PepperXClient.commit_file` commits. A ``write_verifier`` that changes between a buffered
    write and its commit means the controller restarted and the write is lost; send it again."""

    object_id: int = 0
    offset: int = 0
    bytes_written: int = 0
    size_bytes: int = 0
    committed: bool = False
    write_verifier: str = ""
    change_counter: int = 0
    version_id: str = "null"

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileWriteResult:
        """Build from the server's JSON representation."""
        return FileWriteResult(
            object_id=data.get("ObjectId", 0),
            offset=data.get("Offset", 0),
            bytes_written=data.get("BytesWritten", 0),
            size_bytes=data.get("SizeBytes", 0),
            committed=data.get("Committed", False),
            write_verifier=data.get("WriteVerifier", ""),
            change_counter=data.get("ChangeCounter", 0),
            version_id=data.get("VersionId") or "null",
        )


@dataclass
class FileCommitResponse:
    """A commit of buffered writes (``POST .../fs/objects/{id}/commit``)."""

    object_id: int = 0
    committed: bool = True
    write_verifier: str = ""
    change_counter: int = 0
    version_id: str = "null"
    size_bytes: int = 0

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileCommitResponse:
        """Build from the server's JSON representation."""
        return FileCommitResponse(
            object_id=data.get("ObjectId", 0),
            committed=data.get("Committed", True),
            write_verifier=data.get("WriteVerifier", ""),
            change_counter=data.get("ChangeCounter", 0),
            version_id=data.get("VersionId") or "null",
            size_bytes=data.get("SizeBytes", 0),
        )


@dataclass
class FileLockHolder:
    """Who holds the byte-range lock that refused an operation (``Context.Holder`` of a ``LockConflict``)."""

    client_id: str | None = None
    owner: str | None = None
    offset: int | None = None
    length: int | None = None
    instance_id: str | None = None
    node_id: str | None = None

    @staticmethod
    def from_wire(data: dict[str, Any]) -> FileLockHolder:
        """Build from the server's JSON representation."""
        return FileLockHolder(
            client_id=data.get("ClientId"),
            owner=data.get("Owner"),
            offset=data.get("Offset"),
            length=data.get("Length"),
            instance_id=data.get("InstanceId"),
            node_id=data.get("NodeId"),
        )
