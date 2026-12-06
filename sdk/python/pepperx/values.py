"""Structured values, command replies, and transactions.

A key in PepperX holds either a string (its bytes) or a structured value: a hash, list, set, sorted
set, stream, JSON document, probabilistic sketch, time series, or vector set. Structured values travel
as JSON *envelopes* with the content type ``application/vnd.pepperx.value+json``; the classes here
parse and produce those envelopes. Data types can also be driven one command at a time through the
command interface, whose typed replies are wrapped in :class:`CommandReply`.
"""

from __future__ import annotations

import base64
import binascii
import json
import math
from dataclasses import dataclass, field
from datetime import datetime
from typing import Any, ClassVar, Dict, List, Optional, Sequence, Type, Union

from .keys import KeyLike, key_fields, key_from_base64, key_from_wire, key_text, key_to_bytes
from .models import ValueType, _parse_optional_datetime, format_expiry

VALUE_CONTENT_TYPE = "application/vnd.pepperx.value+json"
"""Content type of a structured value envelope."""

BASE64 = "Base64"
"""Encoding name used when a value or reply carries binary (non-UTF-8) strings."""

Argument = Union[str, bytes, int, float]
"""A command argument: a string, raw bytes, or a number.

Bytes that are not valid UTF-8 switch the request to ``ArgumentEncoding: "Base64"`` automatically."""


def _score_from_wire(value: Any) -> float:
    """Parse a score that is a JSON number or one of the strings ``inf``, ``-inf``, and ``nan``."""
    if isinstance(value, bool):
        return float(value)
    if isinstance(value, (int, float)):
        return float(value)
    if isinstance(value, str):
        text = value.strip().lower()
        if text in ("inf", "+inf", "infinity"):
            return math.inf
        if text in ("-inf", "-infinity"):
            return -math.inf
        return float(text)
    raise ValueError(f"Not a score: {value!r}")


def _score_to_wire(value: float) -> Union[float, int, str]:
    """Render a score for the wire, using strings for infinities."""
    if math.isinf(value):
        return "inf" if value > 0 else "-inf"
    if math.isnan(value):
        return "nan"
    if float(value).is_integer() and abs(value) < 2**53:
        return int(value)
    return value


# --------------------------------------------------------------------------------------- envelopes


@dataclass
class ValueEnvelope:
    """Base class of every structured value envelope.

    ``encoding`` is ``"Base64"`` when the value holds binary strings, in which case every field,
    member, element, and stream field inside it is base64 text (decode one with :meth:`to_bytes`).
    ``count`` is the total member count even when a read was paged or truncated, and ``truncated``
    is True when the server cut the body at its render limit. ``raw`` is the envelope exactly as the
    server returned it.
    """

    TYPE: ClassVar[ValueType] = ValueType.STRING

    encoding: Optional[str] = None
    count: int = 0
    truncated: bool = False
    raw: Optional[Dict[str, Any]] = field(default=None, repr=False, compare=False)

    @property
    def type(self) -> ValueType:
        """The value type this envelope describes."""
        return self.TYPE

    @property
    def is_base64(self) -> bool:
        """Whether the strings inside this envelope are base64 text."""
        return self.encoding == BASE64

    def to_bytes(self, text: str) -> bytes:
        """Return the bytes of a string taken from this envelope, decoding base64 when it applies."""
        return base64.b64decode(text) if self.is_base64 else text.encode("utf-8")

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the envelope JSON object the server accepts on write."""
        body: Dict[str, Any] = {"Type": self.type.value}
        if self.encoding:
            body["Encoding"] = self.encoding
        self._write_body(body)
        return body

    def to_json(self) -> str:
        """Serialize to envelope JSON text."""
        return json.dumps(self.to_wire())

    def _write_body(self, body: Dict[str, Any]) -> None:
        """Add the type-specific members to ``body``."""
        raise NotImplementedError

    def _read_body(self, data: Dict[str, Any]) -> None:
        """Populate the type-specific members from ``data``."""
        raise NotImplementedError

    @staticmethod
    def parse(data: Union[str, bytes, Dict[str, Any]]) -> "ValueEnvelope":
        """Parse an envelope (JSON text or a decoded object) into its typed subclass."""
        if isinstance(data, (str, bytes)):
            data = json.loads(data)
        if not isinstance(data, dict):
            raise ValueError("A value envelope must be a JSON object.")
        type_name = data.get("Type")
        cls = _ENVELOPE_TYPES.get(str(type_name))
        if cls is None:
            raise ValueError(f"Unknown value envelope type {type_name!r}.")
        envelope = cls()
        envelope.encoding = data.get("Encoding")
        envelope.count = int(data.get("Count") or 0)
        envelope.truncated = bool(data.get("Truncated", False))
        envelope.raw = data
        envelope._read_body(data)
        return envelope


@dataclass
class HashValue(ValueEnvelope):
    """A hash: field names to values, with optional per-field expiry."""

    TYPE: ClassVar[ValueType] = ValueType.HASH

    fields: Dict[str, str] = field(default_factory=dict)
    field_expires_utc: Dict[str, datetime] = field(default_factory=dict)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = dict(self.fields)
        if self.field_expires_utc:
            body["FieldExpiresUtc"] = {k: format_expiry(v) for k, v in self.field_expires_utc.items()}

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.fields = dict(data.get("Value") or {})
        expires: Dict[str, datetime] = {}
        for name, text in (data.get("FieldExpiresUtc") or {}).items():
            parsed = _parse_optional_datetime(text)
            if parsed is not None:
                expires[name] = parsed
        self.field_expires_utc = expires


@dataclass
class ListValue(ValueEnvelope):
    """A list: items in position order. Duplicates are allowed."""

    TYPE: ClassVar[ValueType] = ValueType.LIST

    items: List[str] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = list(self.items)

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.items = list(data.get("Value") or [])


@dataclass
class SetValue(ValueEnvelope):
    """A set: distinct members, ordered by member bytes."""

    TYPE: ClassVar[ValueType] = ValueType.SET

    members: List[str] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = list(self.members)

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.members = list(data.get("Value") or [])


@dataclass
class SortedSetEntry:
    """A sorted-set member and its score. Scores may be ``math.inf`` or ``-math.inf``."""

    member: str = ""
    score: float = 0.0


@dataclass
class SortedSetValue(ValueEnvelope):
    """A sorted set: members ordered by score, then by member."""

    TYPE: ClassVar[ValueType] = ValueType.SORTED_SET

    entries: List[SortedSetEntry] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = [{"Member": e.member, "Score": _score_to_wire(e.score)} for e in self.entries]

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.entries = [
            SortedSetEntry(member=e.get("Member", ""), score=_score_from_wire(e.get("Score", 0)))
            for e in (data.get("Value") or [])
        ]


@dataclass
class StreamEntry:
    """A stream entry. ``fields`` is a flat list of field, value pairs (names may repeat)."""

    id: str = ""
    fields: List[str] = field(default_factory=list)

    def field_map(self) -> Dict[str, str]:
        """Return the fields as a dictionary; a repeated name keeps its last value."""
        return {self.fields[i]: self.fields[i + 1] for i in range(0, len(self.fields) - 1, 2)}


@dataclass
class StreamGroup:
    """A stream consumer group."""

    name: str = ""
    last_delivered_id: str = "0-0"
    entries_read: Optional[int] = None
    consumers: List[str] = field(default_factory=list)
    pending: int = 0


@dataclass
class StreamValue(ValueEnvelope):
    """A stream: entries in id order plus consumer groups. Entry ids must increase on write."""

    TYPE: ClassVar[ValueType] = ValueType.STREAM

    last_id: Optional[str] = None
    entries: List[StreamEntry] = field(default_factory=list)
    groups: List[StreamGroup] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = [{"Id": e.id, "Fields": list(e.fields)} for e in self.entries]
        if self.groups:
            groups: List[Dict[str, Any]] = []
            for g in self.groups:
                item: Dict[str, Any] = {"Name": g.name, "LastDeliveredId": g.last_delivered_id}
                if g.entries_read is not None:
                    item["EntriesRead"] = g.entries_read
                groups.append(item)
            body["Groups"] = groups

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.last_id = data.get("LastId")
        self.entries = [
            StreamEntry(id=e.get("Id", ""), fields=list(e.get("Fields") or [])) for e in (data.get("Value") or [])
        ]
        self.groups = [
            StreamGroup(
                name=g.get("Name", ""),
                last_delivered_id=g.get("LastDeliveredId", "0-0"),
                entries_read=g.get("EntriesRead"),
                consumers=list(g.get("Consumers") or []),
                pending=int(g.get("Pending") or 0),
            )
            for g in (data.get("Groups") or [])
        ]


@dataclass
class JsonValue(ValueEnvelope):
    """A JSON document, with key order and number formatting as stored."""

    TYPE: ClassVar[ValueType] = ValueType.JSON

    document: Any = None

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Value"] = self.document

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.document = data.get("Value")


@dataclass
class TimeSeriesRule:
    """A compaction rule from a time series into a destination series."""

    destination_key: Optional[KeyLike] = ""
    aggregation: str = "avg"
    bucket_duration: int = 0
    align_timestamp: int = 0
    state: Optional[str] = None
    destination_key_bytes: Optional[bytes] = None
    """The destination key's exact bytes when read from the server (``DestinationKeyBase64`` for a
    key that is not valid UTF-8, in which case ``destination_key`` is None)."""


@dataclass
class TimeSeriesSample:
    """One time-series sample: a millisecond timestamp and a value."""

    timestamp: int = 0
    value: float = 0.0


@dataclass
class TimeSeriesValue(ValueEnvelope):
    """A time series: settings, labels, compaction rules, and samples in timestamp order.

    A rule's destination key must already exist when the envelope is written.
    """

    TYPE: ClassVar[ValueType] = ValueType.TIME_SERIES

    retention: int = 0
    chunk_size: Optional[int] = None
    chunk_encoding: Optional[str] = None
    duplicate_policy: Optional[str] = None
    ignore_max_time_diff: Optional[int] = None
    ignore_max_val_diff: Optional[float] = None
    labels: Dict[str, str] = field(default_factory=dict)
    source_key: Optional[KeyLike] = None
    source_key_bytes: Optional[bytes] = None
    rules: List[TimeSeriesRule] = field(default_factory=list)
    samples: List[TimeSeriesSample] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Retention"] = self.retention
        optional = {
            "ChunkSize": self.chunk_size,
            "ChunkEncoding": self.chunk_encoding,
            "DuplicatePolicy": self.duplicate_policy,
            "IgnoreMaxTimeDiff": self.ignore_max_time_diff,
            "IgnoreMaxValDiff": self.ignore_max_val_diff,
        }
        for name, value in optional.items():
            if value is not None:
                body[name] = value
        source = self.source_key if self.source_key is not None else self.source_key_bytes
        body.update(key_fields(source, "SourceKey"))
        body["Labels"] = dict(self.labels)
        rules: List[Dict[str, Any]] = []
        for rule in self.rules:
            destination = rule.destination_key if rule.destination_key is not None else rule.destination_key_bytes
            item: Dict[str, Any] = key_fields(destination if destination is not None else "", "DestinationKey")
            item.update({
                "Aggregation": rule.aggregation,
                "BucketDuration": rule.bucket_duration,
                "AlignTimestamp": rule.align_timestamp,
            })
            if rule.state is not None:
                item["State"] = rule.state
            rules.append(item)
        body["Rules"] = rules
        body["Value"] = [[s.timestamp, _score_to_wire(s.value)] for s in self.samples]

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.retention = int(data.get("Retention") or 0)
        self.chunk_size = data.get("ChunkSize")
        self.chunk_encoding = data.get("ChunkEncoding")
        self.duplicate_policy = data.get("DuplicatePolicy")
        self.ignore_max_time_diff = data.get("IgnoreMaxTimeDiff")
        self.ignore_max_val_diff = data.get("IgnoreMaxValDiff")
        self.labels = dict(data.get("Labels") or {})
        self.source_key, self.source_key_bytes = key_from_wire(data, "SourceKey", None)
        self.rules = []
        for r in data.get("Rules") or []:
            destination, destination_bytes = key_from_wire(r, "DestinationKey")
            self.rules.append(
                TimeSeriesRule(
                    destination_key=destination,
                    aggregation=r.get("Aggregation", ""),
                    bucket_duration=int(r.get("BucketDuration") or 0),
                    align_timestamp=int(r.get("AlignTimestamp") or 0),
                    state=r.get("State"),
                    destination_key_bytes=destination_bytes,
                )
            )
        self.samples = [
            TimeSeriesSample(timestamp=int(s[0]), value=_score_from_wire(s[1])) for s in (data.get("Value") or [])
        ]


@dataclass
class VectorElement:
    """A vector-set element: its name, vector, and optional JSON attributes.

    Vectors read back from a quantized set carry quantization error.
    """

    element: str = ""
    vector: List[float] = field(default_factory=list)
    attributes: Any = None


@dataclass
class VectorSetValue(ValueEnvelope):
    """A vector set: dimensions, quantization (``Q8``, ``NOQUANT``, or ``BIN``), and elements."""

    TYPE: ClassVar[ValueType] = ValueType.VECTOR_SET

    dimensions: int = 0
    quantization: Optional[str] = None
    m: Optional[int] = None
    elements: List[VectorElement] = field(default_factory=list)

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Dimensions"] = self.dimensions
        if self.quantization is not None:
            body["Quantization"] = self.quantization
        if self.m is not None:
            body["M"] = self.m
        items: List[Dict[str, Any]] = []
        for e in self.elements:
            item: Dict[str, Any] = {"Element": e.element, "Vector": list(e.vector)}
            if e.attributes is not None:
                item["Attributes"] = e.attributes
            items.append(item)
        body["Value"] = items

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.dimensions = int(data.get("Dimensions") or 0)
        self.quantization = data.get("Quantization")
        self.m = data.get("M")
        self.elements = [
            VectorElement(
                element=e.get("Element", ""),
                vector=[float(x) for x in (e.get("Vector") or [])],
                attributes=e.get("Attributes"),
            )
            for e in (data.get("Value") or [])
        ]


@dataclass
class SketchValue(ValueEnvelope):
    """Base class of the probabilistic sketches, which are opaque.

    ``data`` is the base64 sketch body and ``header`` its base64 header (Bloom and Cuckoo only).
    ``parameters``, ``counters``, and ``info`` describe it. A sketch can only be written back as a
    copy of one that was read: :meth:`to_wire` returns the envelope as received.
    """

    parameters: Dict[str, Any] = field(default_factory=dict)
    counters: Any = None
    info: Dict[str, Any] = field(default_factory=dict)
    header: Optional[str] = None
    data: str = ""

    def to_wire(self) -> Dict[str, Any]:
        if self.raw is not None:
            return dict(self.raw)
        return super().to_wire()

    def _write_body(self, body: Dict[str, Any]) -> None:
        body["Count"] = self.count
        body["Parameters"] = dict(self.parameters)
        if self.counters is not None:
            body["Counters"] = self.counters
        if self.header is not None:
            body["Header"] = self.header
        body["Value"] = self.data

    def _read_body(self, data: Dict[str, Any]) -> None:
        self.parameters = dict(data.get("Parameters") or {})
        self.counters = data.get("Counters")
        self.info = dict(data.get("Info") or {})
        self.header = data.get("Header")
        self.data = data.get("Value") or ""


@dataclass
class BloomFilterValue(SketchValue):
    """A scaling Bloom filter."""

    TYPE: ClassVar[ValueType] = ValueType.BLOOM_FILTER

    @property
    def capacity(self) -> Optional[int]:
        """Configured capacity, from ``Info``."""
        return self.info.get("Capacity")

    @property
    def items_inserted(self) -> Optional[int]:
        """Items inserted so far, from ``Info``."""
        return self.info.get("Number of items inserted")


@dataclass
class CuckooFilterValue(SketchValue):
    """A Cuckoo filter."""

    TYPE: ClassVar[ValueType] = ValueType.CUCKOO_FILTER

    @property
    def items_inserted(self) -> Optional[int]:
        """Items currently inserted, from ``Counters``."""
        return self.counters.get("NumItems") if isinstance(self.counters, dict) else None


@dataclass
class CountMinSketchValue(SketchValue):
    """A Count-min sketch."""

    TYPE: ClassVar[ValueType] = ValueType.COUNT_MIN_SKETCH

    @property
    def width(self) -> Optional[int]:
        """Counters per row."""
        return self.parameters.get("Width")

    @property
    def depth(self) -> Optional[int]:
        """Number of rows."""
        return self.parameters.get("Depth")


@dataclass
class TopKValue(SketchValue):
    """A Top-K sketch."""

    TYPE: ClassVar[ValueType] = ValueType.TOP_K

    @property
    def k(self) -> Optional[int]:
        """Number of top items kept."""
        return self.parameters.get("K")

    @property
    def width(self) -> Optional[int]:
        """Counters per array."""
        return self.parameters.get("Width")

    @property
    def depth(self) -> Optional[int]:
        """Number of arrays."""
        return self.parameters.get("Depth")

    @property
    def decay(self) -> Optional[float]:
        """Decay probability."""
        return self.parameters.get("Decay")


@dataclass
class TDigestValue(SketchValue):
    """A t-digest."""

    TYPE: ClassVar[ValueType] = ValueType.T_DIGEST

    @property
    def compression(self) -> Optional[int]:
        """Compression parameter."""
        return self.parameters.get("Compression")


_ENVELOPE_TYPES: Dict[str, Type[ValueEnvelope]] = {
    cls.TYPE.value: cls
    for cls in (
        HashValue,
        ListValue,
        SetValue,
        SortedSetValue,
        StreamValue,
        JsonValue,
        BloomFilterValue,
        CuckooFilterValue,
        CountMinSketchValue,
        TopKValue,
        TDigestValue,
        TimeSeriesValue,
        VectorSetValue,
    )
}


@dataclass
class ValueReadResult:
    """The result of reading a key as a value.

    ``value`` is the typed envelope for a structured value and None for a string, whose bytes are in
    ``data``. ``version`` changes on every write and is the version a transaction can watch.
    """

    key: Optional[str] = ""
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    truncated: bool = False
    expires_utc: Optional[datetime] = None
    extent_id: Optional[str] = None
    value: Optional[ValueEnvelope] = None
    data: Optional[bytes] = None
    key_bytes: Optional[bytes] = None
    """The key's exact bytes; ``key`` is None when they are not valid UTF-8."""


# ----------------------------------------------------------------------------------- command interface


@dataclass
class CommandRequest:
    """One data-type command against one key.

    ``key`` is the key the command addresses: ``str`` or ``bytes``, ``""`` for the empty key, and None
    for keyless commands such as ``FT.SEARCH``. A key that is not valid UTF-8 travels as
    ``KeyBase64``. ``arguments`` are the remaining arguments: strings, bytes, or numbers. Set
    ``argument_encoding`` to ``"Base64"`` to send string arguments that are already base64 text; bytes
    that are not valid UTF-8 switch the request to base64 on their own.
    """

    command: str = ""
    arguments: List[Argument] = field(default_factory=list)
    key: Optional[KeyLike] = None
    argument_encoding: Optional[str] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        encoding, arguments = _wire_arguments(self.arguments, self.argument_encoding)
        body: Dict[str, Any] = {"Command": self.command, "Arguments": arguments}
        body.update(key_fields(self.key))
        if encoding:
            body["ArgumentEncoding"] = encoding
        return body


def _wire_arguments(arguments: Sequence[Argument], encoding: Optional[str]) -> "tuple[Optional[str], List[Any]]":
    """Render arguments for the wire, switching to base64 when a bytes argument is not valid UTF-8.

    With ``Base64`` (set by the caller or chosen here) strings are base64 text: the caller's strings
    are passed through when the caller chose it, and converted from UTF-8 when this function did.
    Numbers always travel as JSON numbers.
    """
    base64_requested = (encoding or "").lower() == BASE64.lower()
    needs_base64 = any(isinstance(a, (str, bytes, bytearray, memoryview)) and key_text(a) is None for a in arguments)
    if base64_requested or needs_base64:
        rendered: List[Any] = []
        for a in arguments:
            if isinstance(a, (bytes, bytearray, memoryview)):
                rendered.append(base64.b64encode(bytes(a)).decode("ascii"))
            elif isinstance(a, str) and not base64_requested:
                rendered.append(base64.b64encode(key_to_bytes(a)).decode("ascii"))
            else:
                rendered.append(a)
        return encoding if base64_requested else BASE64, rendered
    rendered = [bytes(a).decode("utf-8") if isinstance(a, (bytes, bytearray, memoryview)) else a for a in arguments]
    return encoding, rendered


class CommandReply:
    """A typed command reply.

    Strings, numbers, nulls, booleans, arrays, and maps arrive as JSON. When ``reply_encoding`` is
    ``"Base64"`` every string in the reply is base64 text, which :meth:`as_string` and
    :meth:`as_bytes` decode. Inside a transaction a runtime error appears in place as
    ``{"Error": "..."}`` (see :attr:`is_error`).
    """

    def __init__(self, raw: Any, reply_encoding: Optional[str] = None) -> None:
        self.raw = raw
        self.reply_encoding = reply_encoding

    def __repr__(self) -> str:
        return f"CommandReply({self.raw!r})"

    def __eq__(self, other: object) -> bool:
        if isinstance(other, CommandReply):
            return bool(self.raw == other.raw and self.reply_encoding == other.reply_encoding)
        return NotImplemented

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "CommandReply":
        """Build from a ``{"Reply": ..., "ReplyEncoding": ...}`` body."""
        return CommandReply(data.get("Reply"), data.get("ReplyEncoding"))

    @property
    def is_base64(self) -> bool:
        """Whether strings in this reply are base64 text."""
        return self.reply_encoding == BASE64

    @property
    def is_null(self) -> bool:
        """Whether the reply is nil."""
        return self.raw is None

    @property
    def is_error(self) -> bool:
        """Whether this is an in-place error (a transaction runtime error)."""
        return isinstance(self.raw, dict) and len(self.raw) == 1 and isinstance(self.raw.get("Error"), str)

    @property
    def error_message(self) -> Optional[str]:
        """The Redis error text of an in-place error, or None."""
        return str(self.raw["Error"]) if self.is_error else None

    def _text(self, value: str) -> str:
        if not self.is_base64:
            return value
        try:
            return base64.b64decode(value).decode("utf-8", errors="replace")
        except (binascii.Error, ValueError):
            return value

    def as_string(self) -> Optional[str]:
        """The reply as text; numbers render as text and nil is None."""
        value = self.raw
        if value is None:
            return None
        if isinstance(value, str):
            return self._text(value)
        if isinstance(value, bool):
            return "true" if value else "false"
        if isinstance(value, (int, float)):
            return json.dumps(value)
        return json.dumps(value)

    def as_bytes(self) -> Optional[bytes]:
        """The reply as bytes, decoding base64 when the reply is encoded."""
        value = self.raw
        if value is None:
            return None
        if isinstance(value, str):
            return base64.b64decode(value) if self.is_base64 else value.encode("utf-8")
        text = self.as_string()
        return text.encode("utf-8") if text is not None else None

    def as_integer(self) -> Optional[int]:
        """The reply as an integer (a number or a numeric string); nil is None."""
        value = self.raw
        if value is None:
            return None
        if isinstance(value, bool):
            return int(value)
        if isinstance(value, int):
            return value
        if isinstance(value, float):
            return int(value)
        if isinstance(value, str):
            return int(self._text(value))
        raise TypeError(f"The reply is not an integer: {value!r}")

    def as_double(self) -> Optional[float]:
        """The reply as a float (a number, a numeric string, ``inf``, ``-inf``, or ``nan``)."""
        value = self.raw
        if value is None:
            return None
        if isinstance(value, str):
            return _score_from_wire(self._text(value))
        if isinstance(value, (int, float)):
            return float(value)
        raise TypeError(f"The reply is not a number: {value!r}")

    def as_boolean(self) -> Optional[bool]:
        """The reply as a boolean (a boolean or the integers 0 and 1)."""
        value = self.raw
        if value is None:
            return None
        if isinstance(value, bool):
            return value
        if isinstance(value, int):
            return value != 0
        if isinstance(value, str):
            return self._text(value).upper() in ("OK", "1", "TRUE")
        raise TypeError(f"The reply is not a boolean: {value!r}")

    def as_array(self) -> List["CommandReply"]:
        """The reply as a list of replies; nil is an empty list."""
        value = self.raw
        if value is None:
            return []
        if isinstance(value, list):
            return [CommandReply(item, self.reply_encoding) for item in value]
        if isinstance(value, dict):
            return [CommandReply([k, v], self.reply_encoding) for k, v in value.items()]
        raise TypeError(f"The reply is not an array: {value!r}")

    def as_map(self) -> Dict[str, "CommandReply"]:
        """The reply as a map.

        Accepts a JSON object, an array of ``[key, value]`` pairs, or a flat array of alternating keys
        and values. Nil is an empty map.
        """
        value = self.raw
        if value is None:
            return {}
        if isinstance(value, dict):
            return {self._text(k): CommandReply(v, self.reply_encoding) for k, v in value.items()}
        if isinstance(value, list):
            if all(isinstance(item, list) and len(item) == 2 for item in value):
                enc = self.reply_encoding
                return {CommandReply(item[0], enc).as_string() or "": CommandReply(item[1], enc) for item in value}
            if len(value) % 2 == 0:
                return {
                    CommandReply(value[i], self.reply_encoding).as_string() or "": CommandReply(
                        value[i + 1], self.reply_encoding
                    )
                    for i in range(0, len(value), 2)
                }
        raise TypeError(f"The reply is not a map: {value!r}")

    def as_string_list(self) -> List[str]:
        """The reply as a list of strings (nil items become empty strings)."""
        return [item.as_string() or "" for item in self.as_array()]


_SEARCH_FLAGS = frozenset(
    ["SORTABLE", "UNF", "NOSTEM", "NOINDEX", "CASESENSITIVE", "WITHSUFFIXTRIE", "INDEXEMPTY", "INDEXMISSING"]
)


def _reply_text(reply: CommandReply) -> str:
    if isinstance(reply.raw, (list, dict)):
        return json.dumps(reply.raw)
    return reply.as_string() or ""


def _reply_float(reply: Optional[CommandReply]) -> Optional[float]:
    if reply is None or reply.is_null or isinstance(reply.raw, (list, dict)):
        return None
    if isinstance(reply.raw, bool):
        return 1.0 if reply.raw else 0.0
    try:
        return reply.as_double()
    except (TypeError, ValueError):
        return None


def _reply_int(reply: Optional[CommandReply]) -> Optional[int]:
    value = _reply_float(reply)
    if value is None or math.isnan(value) or math.isinf(value):
        return None
    return int(value)


def _reply_strings(reply: Optional[CommandReply]) -> List[str]:
    if reply is None or reply.is_null:
        return []
    if isinstance(reply.raw, list):
        return reply.as_string_list()
    return [_reply_text(reply)]


def _prefix_bytes(reply: Optional[CommandReply]) -> List[bytes]:
    """The exact bytes of each index prefix (base64-decoded when the reply is base64)."""
    if reply is None or reply.is_null:
        return []
    items = reply.as_array() if isinstance(reply.raw, list) else [reply]
    return [item.as_bytes() or b"" for item in items]


@dataclass
class SearchIndexAttribute:
    """One schema attribute of a search index, as ``FT.INFO`` reports it.

    ``flags`` holds the value-less flags (``SORTABLE``, ``UNF``, ``NOSTEM``, ``NOINDEX``,
    ``CASESENSITIVE``, ``WITHSUFFIXTRIE``, ``INDEXEMPTY``, ``INDEXMISSING``) in upper case, and
    ``options`` the keyed options as text under the reply's names (``WEIGHT``, ``SEPARATOR``,
    ``PHONETIC``, ``algorithm``, ``data_type``, ``dim``, ``distance_metric``).
    """

    identifier: str = ""
    attribute: str = ""
    type: str = ""
    flags: List[str] = field(default_factory=list)
    options: Dict[str, str] = field(default_factory=dict)

    @property
    def sortable(self) -> bool:
        """Whether the attribute is ``SORTABLE``."""
        return self.has_flag("SORTABLE")

    def has_flag(self, flag: str) -> bool:
        """Whether the attribute carries ``flag``, ignoring case."""
        return flag.upper() in self.flags

    def option(self, name: str) -> Optional[str]:
        """A keyed option, ignoring case, or None."""
        for key, value in self.options.items():
            if key.lower() == name.lower():
                return value
        return None

    def _set(self, name: str, value: str) -> None:
        lowered = name.lower()
        if lowered == "identifier":
            self.identifier = value
        elif lowered == "attribute":
            self.attribute = value
        elif lowered == "type":
            self.type = value
        else:
            self.options[name] = value

    @staticmethod
    def from_reply(reply: CommandReply) -> "SearchIndexAttribute":
        """Parse one attribute: a flat array (PepperX, and Redis over RESP2) with value-less flags
        between the keyed options, or a map (Redis over RESP3) with the flags under ``flags``."""
        attribute = SearchIndexAttribute()
        if isinstance(reply.raw, dict):
            for name, value in reply.as_map().items():
                if name.lower() == "flags" and isinstance(value.raw, list):
                    attribute.flags.extend(f.upper() for f in value.as_string_list() if f)
                elif value.is_null:
                    attribute.flags.append(name.upper())
                else:
                    attribute._set(name, _reply_text(value))
            return attribute
        if not isinstance(reply.raw, list):
            return attribute
        items = reply.as_array()
        i = 0
        while i < len(items):
            name = _reply_text(items[i])
            if name.upper() in _SEARCH_FLAGS or i + 1 >= len(items):
                if name:
                    attribute.flags.append(name.upper())
                i += 1
                continue
            attribute._set(name, _reply_text(items[i + 1]))
            i += 2
        return attribute


@dataclass
class SearchIndexInfo:
    """A search index's definition and statistics, parsed from ``FT.INFO``.

    Built from the command interface reply or from the body of
    ``GET /v1.0/containers/{container}/indexes/{name}``. Every field of the reply stays available in
    ``fields`` under Redis's names.
    """

    index_name: str = ""
    index_options: List[str] = field(default_factory=list)
    key_type: str = ""
    prefixes: List[Optional[str]] = field(default_factory=list)
    prefixes_bytes: List[bytes] = field(default_factory=list)
    filter: Optional[str] = None
    default_language: Optional[str] = None
    default_score: float = 1.0
    attributes: List[SearchIndexAttribute] = field(default_factory=list)
    num_docs: int = 0
    max_doc_id: int = 0
    num_terms: int = 0
    num_records: int = 0
    indexing: bool = False
    percent_indexed: float = 1.0
    hash_indexing_failures: int = 0
    total_indexing_time_ms: float = 0.0
    total_index_memory_mb: float = 0.0
    number_of_uses: int = 0
    fields: Dict[str, CommandReply] = field(default_factory=dict)

    def attribute(self, name: str) -> Optional[SearchIndexAttribute]:
        """An attribute by attribute name or identifier, ignoring case, or None."""
        for attribute in self.attributes:
            if name.lower() in (attribute.attribute.lower(), attribute.identifier.lower()):
                return attribute
        return None

    @staticmethod
    def from_reply(reply: Union[CommandReply, Any]) -> "SearchIndexInfo":
        """Parse an ``FT.INFO`` reply: a map (a JSON object, as PepperX sends and Redis sends over
        RESP3) or a flat array of alternating names and values (Redis's RESP2 shape). A plain JSON
        value (for example the REST route's body) is accepted too. Numbers may be JSON numbers or text.
        """
        if not isinstance(reply, CommandReply):
            reply = CommandReply(reply)
        fields = reply.as_map()
        info = SearchIndexInfo(fields=fields)
        name = fields.get("index_name")
        info.index_name = _reply_text(name) if name is not None and not name.is_null else ""
        info.index_options = _reply_strings(fields.get("index_options"))

        definition = fields.get("index_definition")
        if definition is not None and not definition.is_null:
            d = definition.as_map()
            key_type = d.get("key_type")
            info.key_type = _reply_text(key_type) if key_type is not None and not key_type.is_null else ""
            info.prefixes_bytes = _prefix_bytes(d.get("prefixes"))
            info.prefixes = [
                text if key_text(raw) is not None else None
                for text, raw in zip(_reply_strings(d.get("prefixes")), info.prefixes_bytes)
            ]
            filt = d.get("filter")
            info.filter = _reply_text(filt) if filt is not None and not filt.is_null else None
            language = d.get("default_language")
            info.default_language = _reply_text(language) if language is not None and not language.is_null else None
            score = _reply_float(d.get("default_score"))
            info.default_score = 1.0 if score is None else score

        attributes = fields.get("attributes")
        if attributes is not None and isinstance(attributes.raw, list):
            info.attributes = [SearchIndexAttribute.from_reply(a) for a in attributes.as_array()]

        info.num_docs = _reply_int(fields.get("num_docs")) or 0
        info.max_doc_id = _reply_int(fields.get("max_doc_id")) or 0
        info.num_terms = _reply_int(fields.get("num_terms")) or 0
        info.num_records = _reply_int(fields.get("num_records")) or 0
        info.indexing = bool(_reply_float(fields.get("indexing")) or 0)
        percent = _reply_float(fields.get("percent_indexed"))
        info.percent_indexed = 1.0 if percent is None else percent
        info.hash_indexing_failures = _reply_int(fields.get("hash_indexing_failures")) or 0
        info.total_indexing_time_ms = _reply_float(fields.get("total_indexing_time")) or 0.0
        info.total_index_memory_mb = _reply_float(fields.get("total_index_memory_sz_mb")) or 0.0
        info.number_of_uses = _reply_int(fields.get("number_of_uses")) or 0
        info._apply_prefixes_base64(reply.raw)
        return info

    def _apply_prefixes_base64(self, raw: Any) -> None:
        """Apply ``PrefixesBase64`` from the REST body: a list parallel to ``prefixes`` whose non-null
        entries are the base64 bytes of a prefix that is not valid UTF-8 (``prefixes`` holds null there).
        Accepted at the top level or inside ``index_definition``."""
        if not isinstance(raw, dict):
            return
        encoded = raw.get("PrefixesBase64")
        if encoded is None and isinstance(raw.get("index_definition"), dict):
            encoded = raw["index_definition"].get("PrefixesBase64")
        if not isinstance(encoded, list):
            return
        text = list(self.prefixes) + [None] * max(0, len(encoded) - len(self.prefixes))
        prefixes: List[Optional[str]] = []
        prefixes_bytes: List[bytes] = []
        for i, item in enumerate(encoded):
            if isinstance(item, str):
                prefixes.append(None)
                prefixes_bytes.append(key_from_base64(item))
            else:
                prefixes.append(text[i])
                prefixes_bytes.append((text[i] or "").encode("utf-8"))
        self.prefixes = prefixes
        self.prefixes_bytes = prefixes_bytes


@dataclass
class TransactionWatch:
    """A key a transaction watches, with the version it must still have (0: the key did not exist)."""

    key: KeyLike = ""
    version: int = 0

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to ``{"Key": ..., "Version": ...}``, or ``KeyBase64`` for a key that is not text."""
        body: Dict[str, Any] = key_fields(self.key)
        body["Version"] = self.version
        return body


@dataclass
class TransactionRequest:
    """Commands to run atomically, as ``MULTI``/``EXEC``, optionally guarded by watched versions."""

    commands: List[CommandRequest] = field(default_factory=list)
    watch: Optional[List[TransactionWatch]] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {"Commands": [c.to_wire() for c in self.commands]}
        if self.watch:
            body["Watch"] = [w.to_wire() for w in self.watch]
        return body


@dataclass
class TransactionResult:
    """The outcome of a transaction.

    ``executed`` is False, with ``replies`` None, when a watched key changed. A command that failed
    at run time has an in-place error reply and the later commands still ran, as in Redis.
    """

    executed: bool = False
    replies: Optional[List[CommandReply]] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "TransactionResult":
        """Build from the server's JSON representation."""
        encoding = data.get("ReplyEncoding")
        replies = data.get("Replies")
        return TransactionResult(
            executed=bool(data.get("Executed", False)),
            replies=None if replies is None else [CommandReply(r, encoding) for r in replies],
        )


@dataclass
class VectorMatch:
    """A vector-similarity match: the element and its similarity score."""

    element: str = ""
    score: float = 0.0


def _entries_from_pairs(reply: CommandReply) -> List[SortedSetEntry]:
    """Parse a WITHSCORES reply in RESP3 pair form or RESP2 flat form."""
    items = reply.as_array()
    if all(isinstance(i.raw, list) and len(i.raw) == 2 for i in items):
        pairs = [i.as_array() for i in items]
        return [SortedSetEntry(member=p[0].as_string() or "", score=p[1].as_double() or 0.0) for p in pairs]
    return [
        SortedSetEntry(member=items[i].as_string() or "", score=items[i + 1].as_double() or 0.0)
        for i in range(0, len(items) - 1, 2)
    ]


def _stream_entries(reply: CommandReply) -> List[StreamEntry]:
    """Parse an ``XRANGE`` style reply: ``[[id, [field, value, ...]], ...]``."""
    result: List[StreamEntry] = []
    for item in reply.as_array():
        parts = item.as_array()
        if len(parts) < 2:
            continue
        result.append(StreamEntry(id=parts[0].as_string() or "", fields=parts[1].as_string_list()))
    return result


def _flatten_fields(fields: Union[Dict[str, Argument], Sequence[Argument]]) -> List[Argument]:
    """Turn a field map or a flat sequence into a flat argument list."""
    if isinstance(fields, dict):
        flat: List[Argument] = []
        for name, value in fields.items():
            flat.append(name)
            flat.append(value)
        return flat
    return list(fields)
