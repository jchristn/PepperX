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

from .models import ValueType, _parse_optional_datetime, format_expiry

VALUE_CONTENT_TYPE = "application/vnd.pepperx.value+json"
"""Content type of a structured value envelope."""

BASE64 = "Base64"
"""Encoding name used when a value or reply carries binary (non-UTF-8) strings."""

Argument = Union[str, int, float]
"""A command argument: a string or a number."""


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

    destination_key: str = ""
    aggregation: str = "avg"
    bucket_duration: int = 0
    align_timestamp: int = 0
    state: Optional[str] = None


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
    source_key: Optional[str] = None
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
            "SourceKey": self.source_key,
        }
        for name, value in optional.items():
            if value is not None:
                body[name] = value
        body["Labels"] = dict(self.labels)
        rules: List[Dict[str, Any]] = []
        for rule in self.rules:
            item: Dict[str, Any] = {
                "DestinationKey": rule.destination_key,
                "Aggregation": rule.aggregation,
                "BucketDuration": rule.bucket_duration,
                "AlignTimestamp": rule.align_timestamp,
            }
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
        self.source_key = data.get("SourceKey")
        self.rules = [
            TimeSeriesRule(
                destination_key=r.get("DestinationKey", ""),
                aggregation=r.get("Aggregation", ""),
                bucket_duration=int(r.get("BucketDuration") or 0),
                align_timestamp=int(r.get("AlignTimestamp") or 0),
                state=r.get("State"),
            )
            for r in (data.get("Rules") or [])
        ]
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

    key: str = ""
    value_type: ValueType = ValueType.STRING
    version: int = 0
    member_count: int = 0
    truncated: bool = False
    expires_utc: Optional[datetime] = None
    extent_id: Optional[str] = None
    value: Optional[ValueEnvelope] = None
    data: Optional[bytes] = None


# ----------------------------------------------------------------------------------- command interface


@dataclass
class CommandRequest:
    """One data-type command against one key.

    ``key`` is the key the command addresses (None for keyless commands such as ``FT.SEARCH``);
    ``arguments`` are the remaining arguments, strings or numbers. Set ``argument_encoding`` to
    ``"Base64"`` to send binary string arguments as base64.
    """

    command: str = ""
    arguments: List[Argument] = field(default_factory=list)
    key: Optional[str] = None
    argument_encoding: Optional[str] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {"Command": self.command, "Arguments": list(self.arguments)}
        if self.key is not None:
            body["Key"] = self.key
        if self.argument_encoding:
            body["ArgumentEncoding"] = self.argument_encoding
        return body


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


@dataclass
class TransactionWatch:
    """A key a transaction watches, with the version it must still have (0: the key did not exist)."""

    key: str = ""
    version: int = 0


@dataclass
class TransactionRequest:
    """Commands to run atomically, as ``MULTI``/``EXEC``, optionally guarded by watched versions."""

    commands: List[CommandRequest] = field(default_factory=list)
    watch: Optional[List[TransactionWatch]] = None

    def to_wire(self) -> Dict[str, Any]:
        """Serialize to the JSON shape the server expects."""
        body: Dict[str, Any] = {"Commands": [c.to_wire() for c in self.commands]}
        if self.watch:
            body["Watch"] = [{"Key": w.key, "Version": w.version} for w in self.watch]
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
