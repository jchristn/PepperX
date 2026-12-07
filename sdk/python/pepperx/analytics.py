"""Analytics (``/v1.0/admin/analytics``): request building, typed models, and the client methods.

The REST and WebSocket clients gain the methods here through :class:`AnalyticsRestMethods`,
:class:`AsyncAnalyticsRestMethods`, and :class:`AnalyticsWebsocketMethods`. Every read takes an
optional :class:`AnalyticsQuery` (window and filters) plus the view's own parameters, and returns the
typed response. See ``ANALYTICS.md`` for what each view measures.
"""

from __future__ import annotations

import base64
from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Dict, Iterable, List, Optional, Tuple, Type, TypeVar, Union

E = TypeVar("E", bound=Enum)


class AnalyticsProtocol(str, Enum):
    """A protocol PepperX records analytics for."""

    REST = "Rest"
    S3 = "S3"
    RESP = "Resp"
    WEBSOCKET = "Websocket"
    MCP_HTTP = "McpHttp"
    MCP_TCP = "McpTcp"


class AnalyticsRange(str, Enum):
    """A preset time range; each reads one rollup tier (1, 15, 60, or 360-minute buckets)."""

    HOUR = "hour"
    DAY = "day"
    WEEK = "week"
    MONTH = "month"


class AnalyticsMetric(str, Enum):
    """What the series view reports per bucket."""

    REQUESTS = "requests"
    ERRORS = "errors"
    LATENCY = "latency"
    THROUGHPUT = "throughput"


class AnalyticsGroupBy(str, Enum):
    """How results are grouped. ``STATUS_CODE``, ``CLIENT``, and ``ERROR_KIND`` apply to the breakdown, ``VALUE_TYPE`` to gauges."""

    NONE = "none"
    PROTOCOL = "protocol"
    OPERATION = "operation"
    CONTAINER = "container"
    NODE = "node"
    STATUS_CLASS = "statusClass"
    COMMAND_FAMILY = "commandFamily"
    STATUS_CODE = "statusCode"
    CLIENT = "client"
    VALUE_TYPE = "valueType"
    ERROR_KIND = "errorKind"


class AnalyticsStatusClass(str, Enum):
    """The outcome class of a request."""

    SUCCESS = "Success"
    CLIENT_ERROR = "ClientError"
    SERVER_ERROR = "ServerError"


class AnalyticsLatencyMeasure(str, Enum):
    """Which duration latency figures use: time to first byte or total time."""

    TTFB = "ttfb"
    TOTAL = "total"


class AnalyticsResolution(str, Enum):
    """The rollup tier a response was read from."""

    MINUTE = "Minute"
    QUARTER_HOUR = "QuarterHour"
    HOUR = "Hour"
    SIX_HOUR = "SixHour"


class AnalyticsHistogramMeasure(str, Enum):
    """The quantity a distribution is built over."""

    TTFB = "ttfb"
    TOTAL = "total"
    REQUEST_BYTES = "requestBytes"
    RESPONSE_BYTES = "responseBytes"


class AnalyticsOrderBy(str, Enum):
    """Sort order of breakdown rows."""

    COUNT = "count"
    ERRORS = "errors"
    ERROR_RATE = "errorRate"
    P99 = "p99"
    BYTES = "bytes"


class AnalyticsView(str, Enum):
    """An analytics view, as the WebSocket ``Analytics`` operation names it."""

    SERIES = "Series"
    BREAKDOWN = "Breakdown"
    HISTOGRAM = "Histogram"
    GAUGES = "Gauges"
    LIVE = "Live"
    SLOW_REQUESTS = "SlowRequests"
    TOP_KEYS = "TopKeys"
    CATALOG = "Catalog"


class AnalyticsGauge(str, Enum):
    """A sampled gauge (``GET /v1.0/admin/analytics/gauges``)."""

    CONNECTIONS = "Connections"
    CONNECTIONS_PEAK = "ConnectionsPeak"
    CONNECTIONS_OPENED = "ConnectionsOpened"
    CONNECTIONS_CLOSED = "ConnectionsClosed"
    WEBSOCKET_SUBSCRIPTIONS = "WebsocketSubscriptions"
    MULTIPART_UPLOADS_ACTIVE = "MultipartUploadsActive"
    MULTIPART_STAGED_BYTES = "MultipartStagedBytes"
    MULTIPART_INITIATED = "MultipartInitiated"
    MULTIPART_COMPLETED = "MultipartCompleted"
    MULTIPART_ABORTED = "MultipartAborted"
    MULTIPART_EXPIRED = "MultipartExpired"
    CONTAINER_COUNT = "ContainerCount"
    OBJECT_COUNT = "ObjectCount"
    CONTAINER_OBJECTS = "ContainerObjects"
    CONTAINER_BYTES = "ContainerBytes"
    KEYS_BY_TYPE = "KeysByType"
    DISK_TOTAL_BYTES = "DiskTotalBytes"
    DISK_FREE_BYTES = "DiskFreeBytes"
    DATABASE_BYTES = "DatabaseBytes"
    MEMORY_LIMIT_BYTES = "MemoryLimitBytes"
    MEMORY_USED_BYTES = "MemoryUsedBytes"
    MEMORY_RSS_BYTES = "MemoryRssBytes"
    KEYSPACE_HITS = "KeyspaceHits"
    KEYSPACE_MISSES = "KeyspaceMisses"
    EVICTED_KEYS = "EvictedKeys"
    EXPIRED_KEYS = "ExpiredKeys"
    EXPIRED_FIELDS = "ExpiredFields"
    OOM_REJECTIONS = "OomRejections"
    CACHE_HITS = "CacheHits"
    CACHE_MISSES = "CacheMisses"
    CACHE_EVICTIONS = "CacheEvictions"
    EXPIRY_SWEPT = "ExpirySwept"
    EXPIRED_ON_READ = "ExpiredOnRead"


# ---------------------------------------------------------------------------------- helpers


def _enum(cls: Type[E], value: Any) -> Optional[E]:
    """Parse an enum leniently: any case; unknown, numeric, or missing values read as None."""
    if not isinstance(value, str) or not value:
        return None
    lowered = value.lower()
    for member in cls:
        if member.value.lower() == lowered or member.name.replace("_", "").lower() == lowered:
            return member
    return None


def _coerce(cls: Type[E], value: Union[E, str]) -> E:
    """Accept an enum member or its wire or member name for a request parameter."""
    if isinstance(value, cls):
        return value
    parsed = _enum(cls, value)
    if parsed is None:
        raise ValueError(f"{value!r} is not a valid {cls.__name__}.")
    return parsed


def _time(value: Any) -> Optional[datetime]:
    """Parse an ISO-8601 timestamp, tolerating a trailing Z and up to 7 fractional digits."""
    if not isinstance(value, str) or not value:
        return None
    text = value.replace("Z", "+00:00")
    if "." in text:
        head, _, rest = text.partition(".")
        count = 0
        while count < len(rest) and rest[count].isdigit():
            count += 1
        digits, tail = rest[:count], rest[count:]
        text = f"{head}.{digits[:6].ljust(6, '0')}{tail}"
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return None


def _format_time(value: datetime) -> str:
    """Format a timestamp as UTC ISO-8601 with a Z suffix."""
    if value.tzinfo is None:
        value = value.replace(tzinfo=timezone.utc)
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def _key_bytes(key: Optional[str], key_base64: Optional[str]) -> Optional[bytes]:
    """The key bytes: decoded from ``KeyBase64`` when set, else the UTF-8 of ``Key``; None when neither is set."""
    if key_base64:
        return base64.b64decode(key_base64)
    if key is not None:
        return key.encode("utf-8")
    return None


def _num(data: Dict[str, Any], name: str, default: Any = 0) -> Any:
    value = data.get(name)
    return default if value is None else value


# ---------------------------------------------------------------------------------- requests


@dataclass
class AnalyticsQuery:
    """The window and filters shared by every analytics read.

    Set either ``range`` or both ``from_utc`` and ``to_utc``; the server refuses both at once with 400.
    Unset fields take the server's defaults (range ``day``, top 8, latency ``total``, blocking RESP
    commands excluded from latency).
    """

    range: Optional[Union[AnalyticsRange, str]] = None
    from_utc: Optional[datetime] = None
    to_utc: Optional[datetime] = None
    bucket_minutes: Optional[int] = None
    protocols: List[Union[AnalyticsProtocol, str]] = field(default_factory=list)
    operations: List[str] = field(default_factory=list)
    container: Optional[str] = None
    node: Optional[str] = None
    status_class: Optional[Union[AnalyticsStatusClass, str]] = None
    group_by: Optional[Union[AnalyticsGroupBy, str]] = None
    top: Optional[int] = None
    latency: Optional[Union[AnalyticsLatencyMeasure, str]] = None
    exclude_blocking: Optional[bool] = None
    exclude_status: List[int] = field(default_factory=list)

    def copy(self) -> "AnalyticsQuery":
        """A copy whose lists can be changed without touching this query."""
        return AnalyticsQuery(
            range=self.range,
            from_utc=self.from_utc,
            to_utc=self.to_utc,
            bucket_minutes=self.bucket_minutes,
            protocols=list(self.protocols),
            operations=list(self.operations),
            container=self.container,
            node=self.node,
            status_class=self.status_class,
            group_by=self.group_by,
            top=self.top,
            latency=self.latency,
            exclude_blocking=self.exclude_blocking,
            exclude_status=list(self.exclude_status),
        )


_ROUTES = {
    AnalyticsView.SERIES: "/v1.0/admin/analytics/series",
    AnalyticsView.BREAKDOWN: "/v1.0/admin/analytics/breakdown",
    AnalyticsView.HISTOGRAM: "/v1.0/admin/analytics/histogram",
    AnalyticsView.GAUGES: "/v1.0/admin/analytics/gauges",
    AnalyticsView.LIVE: "/v1.0/admin/analytics/live",
    AnalyticsView.SLOW_REQUESTS: "/v1.0/admin/analytics/slow-requests",
    AnalyticsView.TOP_KEYS: "/v1.0/admin/analytics/top-keys",
    AnalyticsView.CATALOG: "/v1.0/admin/analytics/catalog",
}

_NUMERIC = {"bucketMinutes", "top", "limit", "maxUploads"}


@dataclass
class AnalyticsRequest:
    """One analytics read: the view, the query, and the view's own parameters.

    Renders as REST query parameters (:meth:`to_params`) or as the body of the WebSocket ``Analytics``
    operation (:meth:`to_websocket_body`), with the same values in both.
    """

    view: AnalyticsView = AnalyticsView.SERIES
    query: AnalyticsQuery = field(default_factory=AnalyticsQuery)
    metric: Optional[Union[AnalyticsMetric, str]] = None
    gauges: List[Union[AnalyticsGauge, str]] = field(default_factory=list)
    measure: Optional[Union[AnalyticsHistogramMeasure, str]] = None
    order_by: Optional[Union[AnalyticsOrderBy, str]] = None
    limit: Optional[int] = None
    max_uploads: Optional[int] = None

    @property
    def path(self) -> str:
        """The REST route of the view."""
        return _ROUTES[_coerce(AnalyticsView, self.view)]

    def to_params(self) -> List[Tuple[str, str]]:
        """The query parameters in REST form and a fixed order (values not yet URL-encoded)."""
        q = self.query
        out: List[Tuple[str, str]] = []
        if self.metric is not None:
            out.append(("metric", _coerce(AnalyticsMetric, self.metric).value))
        if self.gauges:
            out.append(("metric", ",".join(_coerce(AnalyticsGauge, g).value for g in self.gauges)))
        if self.measure is not None:
            out.append(("measure", _coerce(AnalyticsHistogramMeasure, self.measure).value))
        if q.range is not None:
            out.append(("range", _coerce(AnalyticsRange, q.range).value))
        if q.from_utc is not None:
            out.append(("fromUtc", _format_time(q.from_utc)))
        if q.to_utc is not None:
            out.append(("toUtc", _format_time(q.to_utc)))
        if q.bucket_minutes is not None:
            out.append(("bucketMinutes", str(q.bucket_minutes)))
        if q.protocols:
            out.append(("protocol", ",".join(_coerce(AnalyticsProtocol, p).value for p in q.protocols)))
        if q.operations:
            out.append(("operation", ",".join(q.operations)))
        if q.container:
            out.append(("container", q.container))
        if q.node:
            out.append(("node", q.node))
        if q.status_class is not None:
            out.append(("statusClass", _coerce(AnalyticsStatusClass, q.status_class).value))
        if q.group_by is not None:
            out.append(("groupBy", _coerce(AnalyticsGroupBy, q.group_by).value))
        if q.top is not None:
            out.append(("top", str(q.top)))
        if q.latency is not None:
            out.append(("latency", _coerce(AnalyticsLatencyMeasure, q.latency).value))
        if q.exclude_blocking is not None:
            out.append(("excludeBlocking", "true" if q.exclude_blocking else "false"))
        if q.exclude_status:
            out.append(("excludeStatus", ",".join(str(code) for code in q.exclude_status)))
        if self.order_by is not None:
            out.append(("orderBy", _coerce(AnalyticsOrderBy, self.order_by).value))
        if self.limit is not None:
            out.append(("limit", str(self.limit)))
        if self.max_uploads is not None:
            out.append(("maxUploads", str(self.max_uploads)))
        return out

    def to_websocket_body(self) -> Dict[str, Any]:
        """The ``Analytics`` operation body: ``View`` plus each set parameter in PascalCase."""
        body: Dict[str, Any] = {"View": _coerce(AnalyticsView, self.view).value}
        for name, value in self.to_params():
            wire = name[0].upper() + name[1:]
            if name in _NUMERIC:
                body[wire] = int(value)
            elif name == "excludeBlocking":
                body[wire] = value == "true"
            else:
                body[wire] = value
        return body


# ---------------------------------------------------------------------------------- models


@dataclass
class AnalyticsNodeStatus:
    """One node that contributed to a response."""

    node_id: str = ""
    last_flush_utc: Optional[datetime] = None
    is_alive: bool = False

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsNodeStatus":
        """Build from the server's JSON representation."""
        return AnalyticsNodeStatus(
            node_id=data.get("NodeId") or "",
            last_flush_utc=_time(data.get("LastFlushUtc")),
            is_alive=bool(data.get("IsAlive", False)),
        )


@dataclass
class AnalyticsWindow:
    """Fields every analytics response carries: mode, aligned window, tier, ``partial``, and nodes."""

    mode: Optional[str] = None
    from_utc: Optional[datetime] = None
    to_utc: Optional[datetime] = None
    bucket_minutes: int = 0
    resolution: Optional[AnalyticsResolution] = None
    partial: bool = False
    nodes: List[AnalyticsNodeStatus] = field(default_factory=list)

    @staticmethod
    def _window(data: Dict[str, Any]) -> Dict[str, Any]:
        return {
            "mode": data.get("Mode"),
            "from_utc": _time(data.get("FromUtc")),
            "to_utc": _time(data.get("ToUtc")),
            "bucket_minutes": _num(data, "BucketMinutes"),
            "resolution": _enum(AnalyticsResolution, data.get("Resolution")),
            "partial": bool(data.get("Partial", False)),
            "nodes": [AnalyticsNodeStatus.from_wire(n) for n in (data.get("Nodes") or []) if isinstance(n, dict)],
        }


@dataclass
class AnalyticsLatencyStats:
    """Latency statistics in milliseconds; percentiles are within 3.2%, average and maximum exact."""

    average_ms: Optional[float] = None
    p50_ms: Optional[float] = None
    p95_ms: Optional[float] = None
    p99_ms: Optional[float] = None
    p999_ms: Optional[float] = None
    max_ms: Optional[float] = None

    @staticmethod
    def from_wire(data: Optional[Dict[str, Any]]) -> Optional["AnalyticsLatencyStats"]:
        """Build from the server's JSON representation, or None when absent."""
        if not isinstance(data, dict):
            return None
        return AnalyticsLatencyStats(
            average_ms=data.get("AverageMs"),
            p50_ms=data.get("P50Ms"),
            p95_ms=data.get("P95Ms"),
            p99_ms=data.get("P99Ms"),
            p999_ms=data.get("P999Ms"),
            max_ms=data.get("MaxMs"),
        )


@dataclass
class AnalyticsPoint:
    """One bucket of a series. Empty buckets have zero counts and None latency; ``open`` marks the filling bucket."""

    bucket_start_utc: Optional[datetime] = None
    count: int = 0
    success_count: int = 0
    client_error_count: int = 0
    server_error_count: int = 0
    error_rate: float = 0.0
    requests_per_second: float = 0.0
    bytes_in: int = 0
    bytes_out: int = 0
    bytes_in_per_second: float = 0.0
    bytes_out_per_second: float = 0.0
    average_ms: Optional[float] = None
    p50_ms: Optional[float] = None
    p95_ms: Optional[float] = None
    p99_ms: Optional[float] = None
    p999_ms: Optional[float] = None
    max_ms: Optional[float] = None
    open: bool = False

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsPoint":
        """Build from the server's JSON representation."""
        return AnalyticsPoint(
            bucket_start_utc=_time(data.get("BucketStartUtc")),
            count=_num(data, "Count"),
            success_count=_num(data, "SuccessCount"),
            client_error_count=_num(data, "ClientErrorCount"),
            server_error_count=_num(data, "ServerErrorCount"),
            error_rate=_num(data, "ErrorRate", 0.0),
            requests_per_second=_num(data, "RequestsPerSecond", 0.0),
            bytes_in=_num(data, "BytesIn"),
            bytes_out=_num(data, "BytesOut"),
            bytes_in_per_second=_num(data, "BytesInPerSecond", 0.0),
            bytes_out_per_second=_num(data, "BytesOutPerSecond", 0.0),
            average_ms=data.get("AverageMs"),
            p50_ms=data.get("P50Ms"),
            p95_ms=data.get("P95Ms"),
            p99_ms=data.get("P99Ms"),
            p999_ms=data.get("P999Ms"),
            max_ms=data.get("MaxMs"),
            open=bool(data.get("Open", False)),
        )


@dataclass
class AnalyticsSeries:
    """One series; a field is set only when the request was grouped by it."""

    name: str = ""
    protocol: Optional[AnalyticsProtocol] = None
    operation: Optional[str] = None
    container_name: Optional[str] = None
    node_id: Optional[str] = None
    status_class: Optional[AnalyticsStatusClass] = None
    points: List[AnalyticsPoint] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsSeries":
        """Build from the server's JSON representation."""
        return AnalyticsSeries(
            name=data.get("Name") or "",
            protocol=_enum(AnalyticsProtocol, data.get("Protocol")),
            operation=data.get("Operation"),
            container_name=data.get("ContainerName"),
            node_id=data.get("NodeId"),
            status_class=_enum(AnalyticsStatusClass, data.get("StatusClass")),
            points=[AnalyticsPoint.from_wire(p) for p in (data.get("Points") or []) if isinstance(p, dict)],
        )


@dataclass
class AnalyticsSummary:
    """Totals over the whole window of a series response."""

    count: int = 0
    error_rate: float = 0.0
    peak_requests_per_second: float = 0.0
    peak_bucket_start_utc: Optional[datetime] = None
    bytes_in: int = 0
    bytes_out: int = 0
    ttfb_average_ms: Optional[float] = None
    ttfb_p50_ms: Optional[float] = None
    ttfb_p95_ms: Optional[float] = None
    ttfb_p99_ms: Optional[float] = None
    ttfb_p999_ms: Optional[float] = None
    total_average_ms: Optional[float] = None
    total_p50_ms: Optional[float] = None
    total_p95_ms: Optional[float] = None
    total_p99_ms: Optional[float] = None
    total_p999_ms: Optional[float] = None
    total_max_ms: Optional[float] = None

    @staticmethod
    def from_wire(data: Optional[Dict[str, Any]]) -> "AnalyticsSummary":
        """Build from the server's JSON representation."""
        d = data if isinstance(data, dict) else {}
        return AnalyticsSummary(
            count=_num(d, "Count"),
            error_rate=_num(d, "ErrorRate", 0.0),
            peak_requests_per_second=_num(d, "PeakRequestsPerSecond", 0.0),
            peak_bucket_start_utc=_time(d.get("PeakBucketStartUtc")),
            bytes_in=_num(d, "BytesIn"),
            bytes_out=_num(d, "BytesOut"),
            ttfb_average_ms=d.get("TtfbAverageMs"),
            ttfb_p50_ms=d.get("TtfbP50Ms"),
            ttfb_p95_ms=d.get("TtfbP95Ms"),
            ttfb_p99_ms=d.get("TtfbP99Ms"),
            ttfb_p999_ms=d.get("TtfbP999Ms"),
            total_average_ms=d.get("TotalAverageMs"),
            total_p50_ms=d.get("TotalP50Ms"),
            total_p95_ms=d.get("TotalP95Ms"),
            total_p99_ms=d.get("TotalP99Ms"),
            total_p999_ms=d.get("TotalP999Ms"),
            total_max_ms=d.get("TotalMaxMs"),
        )


@dataclass
class AnalyticsSeriesResponse(AnalyticsWindow):
    """A time series from ``GET /v1.0/admin/analytics/series``."""

    metric: Optional[AnalyticsMetric] = None
    latency: Optional[AnalyticsLatencyMeasure] = None
    totals: AnalyticsSummary = field(default_factory=AnalyticsSummary)
    series: List[AnalyticsSeries] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsSeriesResponse":
        """Build from the server's JSON representation."""
        return AnalyticsSeriesResponse(
            **AnalyticsWindow._window(data),
            metric=_enum(AnalyticsMetric, data.get("Metric")),
            latency=_enum(AnalyticsLatencyMeasure, data.get("Latency")),
            totals=AnalyticsSummary.from_wire(data.get("Totals")),
            series=[AnalyticsSeries.from_wire(s) for s in (data.get("Series") or []) if isinstance(s, dict)],
        )


@dataclass
class AnalyticsBreakdownRow:
    """One breakdown row. ``statusCode`` and ``client`` breakdowns set only ``value`` and ``count``."""

    value: Optional[str] = None
    protocol: Optional[AnalyticsProtocol] = None
    operation: Optional[str] = None
    container_name: Optional[str] = None
    node_id: Optional[str] = None
    status_class: Optional[AnalyticsStatusClass] = None
    count: int = 0
    share_percent: float = 0.0
    client_error_count: int = 0
    server_error_count: int = 0
    error_rate: float = 0.0
    bytes_in: int = 0
    bytes_out: int = 0
    request_bytes_average: float = 0.0
    request_bytes_p95: int = 0
    response_bytes_average: float = 0.0
    response_bytes_p95: int = 0
    ttfb: Optional[AnalyticsLatencyStats] = None
    total: Optional[AnalyticsLatencyStats] = None
    total_measured: bool = True
    bytes_measured: bool = True

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsBreakdownRow":
        """Build from the server's JSON representation."""
        value = data.get("Value")
        return AnalyticsBreakdownRow(
            value=None if value is None else str(value),
            protocol=_enum(AnalyticsProtocol, data.get("Protocol")),
            operation=data.get("Operation"),
            container_name=data.get("ContainerName"),
            node_id=data.get("NodeId"),
            status_class=_enum(AnalyticsStatusClass, data.get("StatusClass")),
            count=_num(data, "Count"),
            share_percent=_num(data, "SharePercent", 0.0),
            client_error_count=_num(data, "ClientErrorCount"),
            server_error_count=_num(data, "ServerErrorCount"),
            error_rate=_num(data, "ErrorRate", 0.0),
            bytes_in=_num(data, "BytesIn"),
            bytes_out=_num(data, "BytesOut"),
            request_bytes_average=_num(data, "RequestBytesAverage", 0.0),
            request_bytes_p95=_num(data, "RequestBytesP95"),
            response_bytes_average=_num(data, "ResponseBytesAverage", 0.0),
            response_bytes_p95=_num(data, "ResponseBytesP95"),
            ttfb=AnalyticsLatencyStats.from_wire(data.get("Ttfb")),
            total=AnalyticsLatencyStats.from_wire(data.get("Total")),
            total_measured=bool(data.get("TotalMeasured", True)),
            bytes_measured=bool(data.get("BytesMeasured", True)),
        )


@dataclass
class AnalyticsBreakdownResponse(AnalyticsWindow):
    """Totals per group from ``GET /v1.0/admin/analytics/breakdown``."""

    rows: List[AnalyticsBreakdownRow] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsBreakdownResponse":
        """Build from the server's JSON representation."""
        return AnalyticsBreakdownResponse(
            **AnalyticsWindow._window(data),
            rows=[AnalyticsBreakdownRow.from_wire(r) for r in (data.get("Rows") or []) if isinstance(r, dict)],
        )


@dataclass
class AnalyticsHistogramBin:
    """One bin of a distribution, in the response's unit."""

    lower_bound: float = 0.0
    upper_bound: float = 0.0
    count: int = 0


@dataclass
class AnalyticsHistogramResponse(AnalyticsWindow):
    """A distribution from ``GET /v1.0/admin/analytics/histogram`` (at most 120 bins)."""

    measure: Optional[AnalyticsHistogramMeasure] = None
    unit: str = ""
    count: int = 0
    bins: List[AnalyticsHistogramBin] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsHistogramResponse":
        """Build from the server's JSON representation."""
        return AnalyticsHistogramResponse(
            **AnalyticsWindow._window(data),
            measure=_enum(AnalyticsHistogramMeasure, data.get("Measure")),
            unit=data.get("Unit") or "",
            count=_num(data, "Count"),
            bins=[
                AnalyticsHistogramBin(
                    lower_bound=_num(b, "LowerBound", 0.0),
                    upper_bound=_num(b, "UpperBound", 0.0),
                    count=_num(b, "Count"),
                )
                for b in (data.get("Bins") or [])
                if isinstance(b, dict)
            ],
        )


@dataclass
class AnalyticsGaugePoint:
    """One bucket of a gauge. ``sample_count`` 0 means no reading (a gap), not a zero."""

    bucket_start_utc: Optional[datetime] = None
    last: int = 0
    min: int = 0
    max: int = 0
    average: float = 0.0
    sample_count: int = 0

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsGaugePoint":
        """Build from the server's JSON representation."""
        return AnalyticsGaugePoint(
            bucket_start_utc=_time(data.get("BucketStartUtc")),
            last=_num(data, "Last"),
            min=_num(data, "Min"),
            max=_num(data, "Max"),
            average=_num(data, "Average", 0.0),
            sample_count=_num(data, "SampleCount"),
        )


@dataclass
class AnalyticsCapacityProjection:
    """Growth estimate for a capacity gauge; ``projected_full_utc`` is None when flat or shrinking."""

    growth_bytes_per_day: float = 0.0
    projected_full_utc: Optional[datetime] = None


@dataclass
class AnalyticsGaugeSeries:
    """One gauge series."""

    metric: Optional[AnalyticsGauge] = None
    dimension: str = ""
    node_id: Optional[str] = None
    points: List[AnalyticsGaugePoint] = field(default_factory=list)
    projection: Optional[AnalyticsCapacityProjection] = None

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsGaugeSeries":
        """Build from the server's JSON representation."""
        projection = data.get("Projection")
        return AnalyticsGaugeSeries(
            metric=_enum(AnalyticsGauge, data.get("Metric")),
            dimension=data.get("Dimension") or "",
            node_id=data.get("NodeId"),
            points=[AnalyticsGaugePoint.from_wire(p) for p in (data.get("Points") or []) if isinstance(p, dict)],
            projection=AnalyticsCapacityProjection(
                growth_bytes_per_day=_num(projection, "GrowthBytesPerDay", 0.0),
                projected_full_utc=_time(projection.get("ProjectedFullUtc")),
            )
            if isinstance(projection, dict)
            else None,
        )


@dataclass
class AnalyticsGaugeResponse(AnalyticsWindow):
    """Sampled gauges from ``GET /v1.0/admin/analytics/gauges``."""

    series: List[AnalyticsGaugeSeries] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsGaugeResponse":
        """Build from the server's JSON representation."""
        return AnalyticsGaugeResponse(
            **AnalyticsWindow._window(data),
            series=[AnalyticsGaugeSeries.from_wire(s) for s in (data.get("Series") or []) if isinstance(s, dict)],
        )


@dataclass
class AnalyticsConnectionCount:
    """Open connections of one protocol on one node."""

    protocol: Optional[AnalyticsProtocol] = None
    node_id: str = ""
    current: int = 0
    peak_last_hour: int = 0


@dataclass
class AnalyticsClientGroup:
    """RESP connections that share a client library name (``unknown`` when not set)."""

    client: str = ""
    connections: int = 0
    commands_per_second: float = 0.0


@dataclass
class AnalyticsUploadInfo:
    """A multipart upload in progress. ``key`` is None for a binary key; see ``key_bytes``."""

    upload_id: str = ""
    container_name: str = ""
    key: Optional[str] = None
    key_base64: Optional[str] = None
    initiated_utc: Optional[datetime] = None
    expires_utc: Optional[datetime] = None
    part_count: int = 0
    staged_bytes: int = 0

    @property
    def key_bytes(self) -> Optional[bytes]:
        """The key as bytes (from ``key_base64`` when set, else UTF-8 of ``key``)."""
        return _key_bytes(self.key, self.key_base64)


@dataclass
class AnalyticsCapacityNow:
    """Capacity read now; mode-specific fields are None in the other mode."""

    disk_total_bytes: Optional[int] = None
    disk_free_bytes: Optional[int] = None
    database_bytes: Optional[int] = None
    memory_limit_bytes: Optional[int] = None
    memory_used_bytes: Optional[int] = None
    logical_bytes: int = 0
    container_count: int = 0
    object_count: int = 0


@dataclass
class AnalyticsLiveResponse(AnalyticsWindow):
    """Current state from ``GET /v1.0/admin/analytics/live``, read now rather than from rollups."""

    connections: List[AnalyticsConnectionCount] = field(default_factory=list)
    websocket_subscriptions: int = 0
    resp_clients: List[AnalyticsClientGroup] = field(default_factory=list)
    multipart_uploads: List[AnalyticsUploadInfo] = field(default_factory=list)
    multipart_upload_count: int = 0
    capacity: AnalyticsCapacityNow = field(default_factory=AnalyticsCapacityNow)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsLiveResponse":
        """Build from the server's JSON representation."""
        raw_capacity = data.get("Capacity")
        cap: Dict[str, Any] = raw_capacity if isinstance(raw_capacity, dict) else {}
        return AnalyticsLiveResponse(
            **AnalyticsWindow._window(data),
            connections=[
                AnalyticsConnectionCount(
                    protocol=_enum(AnalyticsProtocol, c.get("Protocol")),
                    node_id=c.get("NodeId") or "",
                    current=_num(c, "Current"),
                    peak_last_hour=_num(c, "PeakLastHour"),
                )
                for c in (data.get("Connections") or [])
                if isinstance(c, dict)
            ],
            websocket_subscriptions=_num(data, "WebsocketSubscriptions"),
            resp_clients=[
                AnalyticsClientGroup(
                    client=c.get("Client") or "",
                    connections=_num(c, "Connections"),
                    commands_per_second=_num(c, "CommandsPerSecond", 0.0),
                )
                for c in (data.get("RespClients") or [])
                if isinstance(c, dict)
            ],
            multipart_uploads=[
                AnalyticsUploadInfo(
                    upload_id=u.get("UploadId") or "",
                    container_name=u.get("ContainerName") or "",
                    key=u.get("Key"),
                    key_base64=u.get("KeyBase64"),
                    initiated_utc=_time(u.get("InitiatedUtc")),
                    expires_utc=_time(u.get("ExpiresUtc")),
                    part_count=_num(u, "PartCount"),
                    staged_bytes=_num(u, "StagedBytes"),
                )
                for u in (data.get("MultipartUploads") or [])
                if isinstance(u, dict)
            ],
            multipart_upload_count=_num(data, "MultipartUploadCount"),
            capacity=AnalyticsCapacityNow(
                disk_total_bytes=cap.get("DiskTotalBytes"),
                disk_free_bytes=cap.get("DiskFreeBytes"),
                database_bytes=cap.get("DatabaseBytes"),
                memory_limit_bytes=cap.get("MemoryLimitBytes"),
                memory_used_bytes=cap.get("MemoryUsedBytes"),
                logical_bytes=_num(cap, "LogicalBytes"),
                container_count=_num(cap, "ContainerCount"),
                object_count=_num(cap, "ObjectCount"),
            ),
        )


@dataclass
class AnalyticsSlowRequest:
    """One request over ``Analytics.SlowRequestThresholdMs``. Keys appear only with ``CaptureKeys`` on."""

    id: str = ""
    node_id: str = ""
    created_utc: Optional[datetime] = None
    protocol: Optional[AnalyticsProtocol] = None
    operation: str = ""
    container_name: Optional[str] = None
    key: Optional[str] = None
    key_base64: Optional[str] = None
    status_class: Optional[AnalyticsStatusClass] = None
    status_code: int = 0
    ttfb_ms: float = 0.0
    total_ms: float = 0.0
    bytes_in: int = 0
    bytes_out: int = 0
    client: Optional[str] = None

    @property
    def key_bytes(self) -> Optional[bytes]:
        """The key as bytes (from ``key_base64`` when set, else UTF-8 of ``key``)."""
        return _key_bytes(self.key, self.key_base64)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsSlowRequest":
        """Build from the server's JSON representation."""
        return AnalyticsSlowRequest(
            id=data.get("Id") or "",
            node_id=data.get("NodeId") or "",
            created_utc=_time(data.get("CreatedUtc")),
            protocol=_enum(AnalyticsProtocol, data.get("Protocol")),
            operation=data.get("Operation") or "",
            container_name=data.get("ContainerName"),
            key=data.get("Key"),
            key_base64=data.get("KeyBase64"),
            status_class=_enum(AnalyticsStatusClass, data.get("StatusClass")),
            status_code=_num(data, "StatusCode"),
            ttfb_ms=_num(data, "TtfbMs", 0.0),
            total_ms=_num(data, "TotalMs", 0.0),
            bytes_in=_num(data, "BytesIn"),
            bytes_out=_num(data, "BytesOut"),
            client=data.get("Client"),
        )


@dataclass
class AnalyticsSlowRequestPage(AnalyticsWindow):
    """Recent slow requests from ``GET /v1.0/admin/analytics/slow-requests``, newest first."""

    entries: List[AnalyticsSlowRequest] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsSlowRequestPage":
        """Build from the server's JSON representation."""
        return AnalyticsSlowRequestPage(
            **AnalyticsWindow._window(data),
            entries=[AnalyticsSlowRequest.from_wire(e) for e in (data.get("Entries") or []) if isinstance(e, dict)],
        )


@dataclass
class AnalyticsTopKey:
    """One of the most requested keys; ``estimated_count`` overstates by at most ``error_bound``."""

    container_name: str = ""
    key: Optional[str] = None
    key_base64: Optional[str] = None
    estimated_count: int = 0
    error_bound: int = 0

    @property
    def key_bytes(self) -> Optional[bytes]:
        """The key as bytes (from ``key_base64`` when set, else UTF-8 of ``key``)."""
        return _key_bytes(self.key, self.key_base64)


@dataclass
class AnalyticsTopKeysResponse(AnalyticsWindow):
    """The most requested keys. ``applicable`` is False while ``Analytics.CaptureKeys`` is off."""

    applicable: bool = True
    sample_rate: int = 0
    keys: List[AnalyticsTopKey] = field(default_factory=list)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsTopKeysResponse":
        """Build from the server's JSON representation."""
        return AnalyticsTopKeysResponse(
            **AnalyticsWindow._window(data),
            applicable=bool(data.get("Applicable", True)),
            sample_rate=_num(data, "SampleRate"),
            keys=[
                AnalyticsTopKey(
                    container_name=k.get("ContainerName") or "",
                    key=k.get("Key"),
                    key_base64=k.get("KeyBase64"),
                    estimated_count=_num(k, "EstimatedCount"),
                    error_bound=_num(k, "ErrorBound"),
                )
                for k in (data.get("Keys") or [])
                if isinstance(k, dict)
            ],
        )


@dataclass
class AnalyticsSettings:
    """The ``Analytics`` settings block (also the catalog's ``Settings``). Defaults match the server's."""

    enabled: bool = True
    flush_interval_seconds: int = 15
    sample_interval_seconds: int = 60
    minute_retention_hours: int = 26
    quarter_hour_retention_days: int = 8
    hour_retention_days: int = 35
    six_hour_retention_days: int = 90
    memory_max_bytes: int = 67108864
    max_series: int = 2000
    max_containers: int = 500
    recorder_stripes: int = 0
    exclude_paths: List[str] = field(default_factory=lambda: ["/v1.0/admin/analytics*"])
    slow_request_threshold_ms: int = 100
    slow_request_max_per_minute: int = 60
    slow_request_retention_days: int = 7
    capture_keys: bool = True
    key_sample_rate: int = 100
    top_keys_per_container: int = 32
    capture_clients: bool = True

    @staticmethod
    def from_wire(data: Optional[Dict[str, Any]]) -> "AnalyticsSettings":
        """Build from the server's JSON representation; absent fields keep the defaults."""
        result = AnalyticsSettings()
        if not isinstance(data, dict):
            return result
        for name, wire in _SETTINGS_FIELDS.items():
            if data.get(wire) is not None:
                value = data[wire]
                setattr(result, name, list(value) if name == "exclude_paths" else value)
        return result


_SETTINGS_FIELDS = {
    "enabled": "Enabled",
    "flush_interval_seconds": "FlushIntervalSeconds",
    "sample_interval_seconds": "SampleIntervalSeconds",
    "minute_retention_hours": "MinuteRetentionHours",
    "quarter_hour_retention_days": "QuarterHourRetentionDays",
    "hour_retention_days": "HourRetentionDays",
    "six_hour_retention_days": "SixHourRetentionDays",
    "memory_max_bytes": "MemoryMaxBytes",
    "max_series": "MaxSeries",
    "max_containers": "MaxContainers",
    "recorder_stripes": "RecorderStripes",
    "exclude_paths": "ExcludePaths",
    "slow_request_threshold_ms": "SlowRequestThresholdMs",
    "slow_request_max_per_minute": "SlowRequestMaxPerMinute",
    "slow_request_retention_days": "SlowRequestRetentionDays",
    "capture_keys": "CaptureKeys",
    "key_sample_rate": "KeySampleRate",
    "top_keys_per_container": "TopKeysPerContainer",
    "capture_clients": "CaptureClients",
}

#: Flat settings-update names (``analytics_*`` on ``SettingsUpdateRequest``) and their wire names.
ANALYTICS_SETTINGS_UPDATE_FIELDS = {f"analytics_{name}": f"Analytics{wire}" for name, wire in _SETTINGS_FIELDS.items()}


@dataclass
class AnalyticsOperationCount:
    """An operation seen in the catalog window."""

    protocol: Optional[AnalyticsProtocol] = None
    operation: str = ""
    count: int = 0


@dataclass
class AnalyticsTierInfo:
    """One rollup tier."""

    bucket_minutes: int = 0
    retention_hours: int = 0
    oldest_bucket_utc: Optional[datetime] = None


@dataclass
class AnalyticsCatalog(AnalyticsWindow):
    """What analytics holds, from ``GET /v1.0/admin/analytics/catalog``."""

    enabled: bool = False
    protocols: List[str] = field(default_factory=list)
    operations: List[AnalyticsOperationCount] = field(default_factory=list)
    containers: List[str] = field(default_factory=list)
    tiers: List[AnalyticsTierInfo] = field(default_factory=list)
    stored_bytes: int = 0
    max_bytes: Optional[int] = None
    series_count: int = 0
    overflowed_series: int = 0
    settings: AnalyticsSettings = field(default_factory=AnalyticsSettings)

    @staticmethod
    def from_wire(data: Dict[str, Any]) -> "AnalyticsCatalog":
        """Build from the server's JSON. ``Series`` (a count here) becomes ``series_count``."""
        containers: List[str] = []
        for c in data.get("Containers") or []:
            if isinstance(c, str):
                containers.append(c)
            elif isinstance(c, dict):
                name = c.get("Name") or c.get("ContainerName")
                if isinstance(name, str) and name:
                    containers.append(name)
        return AnalyticsCatalog(
            **AnalyticsWindow._window(data),
            enabled=bool(data.get("Enabled", False)),
            protocols=[str(p) for p in (data.get("Protocols") or [])],
            operations=[
                AnalyticsOperationCount(
                    protocol=_enum(AnalyticsProtocol, o.get("Protocol")),
                    operation=o.get("Operation") or "",
                    count=_num(o, "Count"),
                )
                for o in (data.get("Operations") or [])
                if isinstance(o, dict)
            ],
            containers=containers,
            tiers=[
                AnalyticsTierInfo(
                    bucket_minutes=_num(t, "BucketMinutes"),
                    retention_hours=_num(t, "RetentionHours"),
                    oldest_bucket_utc=_time(t.get("OldestBucketUtc")),
                )
                for t in (data.get("Tiers") or [])
                if isinstance(t, dict)
            ],
            stored_bytes=_num(data, "StoredBytes"),
            max_bytes=data.get("MaxBytes"),
            series_count=_num(data, "Series"),
            overflowed_series=_num(data, "OverflowedSeries"),
            settings=AnalyticsSettings.from_wire(data.get("Settings")),
        )


@dataclass
class AnalyticsResetResult:
    """The result of ``DELETE /v1.0/admin/analytics?confirm=true``."""

    deleted_rows: int = 0


# ---------------------------------------------------------------------------------- request factories


def _base(view: AnalyticsView, query: Optional[AnalyticsQuery]) -> AnalyticsRequest:
    return AnalyticsRequest(view=view, query=query.copy() if query is not None else AnalyticsQuery())


def series_request(metric: Union[AnalyticsMetric, str], query: Optional[AnalyticsQuery] = None) -> AnalyticsRequest:
    """The request behind ``analytics_series``."""
    request = _base(AnalyticsView.SERIES, query)
    request.metric = _coerce(AnalyticsMetric, metric)
    return request


def breakdown_request(
    group_by: Union[AnalyticsGroupBy, str],
    query: Optional[AnalyticsQuery] = None,
    order_by: Optional[Union[AnalyticsOrderBy, str]] = None,
    limit: Optional[int] = None,
) -> AnalyticsRequest:
    """The request behind ``analytics_breakdown``; ``group_by`` overrides ``query.group_by``."""
    request = _base(AnalyticsView.BREAKDOWN, query)
    request.query.group_by = _coerce(AnalyticsGroupBy, group_by)
    request.order_by = order_by
    request.limit = limit
    return request


def histogram_request(
    measure: Union[AnalyticsHistogramMeasure, str], query: Optional[AnalyticsQuery] = None
) -> AnalyticsRequest:
    """The request behind ``analytics_histogram``."""
    request = _base(AnalyticsView.HISTOGRAM, query)
    request.measure = _coerce(AnalyticsHistogramMeasure, measure)
    return request


def gauges_request(
    metrics: Union[AnalyticsGauge, str, Iterable[Union[AnalyticsGauge, str]]], query: Optional[AnalyticsQuery] = None
) -> AnalyticsRequest:
    """The request behind ``analytics_gauges``; at least one gauge."""
    request = _base(AnalyticsView.GAUGES, query)
    items = [metrics] if isinstance(metrics, (str, AnalyticsGauge)) else list(metrics)
    if not items:
        raise ValueError("Name at least one gauge.")
    request.gauges = [_coerce(AnalyticsGauge, m) for m in items]
    return request


def live_request(max_uploads: Optional[int] = None) -> AnalyticsRequest:
    """The request behind ``analytics_live``."""
    request = _base(AnalyticsView.LIVE, None)
    request.max_uploads = max_uploads
    return request


def slow_requests_request(limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None) -> AnalyticsRequest:
    """The request behind ``analytics_slow_requests``."""
    request = _base(AnalyticsView.SLOW_REQUESTS, query)
    request.limit = limit
    return request


def top_keys_request(
    container: Optional[str] = None, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
) -> AnalyticsRequest:
    """The request behind ``analytics_top_keys``; ``container`` overrides ``query.container`` when set."""
    request = _base(AnalyticsView.TOP_KEYS, query)
    if container:
        request.query.container = container
    request.limit = limit
    return request


def catalog_request(query: Optional[AnalyticsQuery] = None) -> AnalyticsRequest:
    """The request behind ``analytics_catalog``."""
    return _base(AnalyticsView.CATALOG, query)


def _check(response: Any) -> None:
    from .rest import _raise_for_status  # deferred: rest imports this module

    _raise_for_status(response)


# ---------------------------------------------------------------------------------- client methods


class AnalyticsRestMethods:
    """Analytics reads for the synchronous REST client (``/v1.0/admin/analytics``)."""

    _http: Any

    def _analytics_get(self, request: AnalyticsRequest) -> Dict[str, Any]:
        response = self._http.get(request.path, params=request.to_params())
        _check(response)
        return response.json()

    def analytics_series(
        self, metric: Union[AnalyticsMetric, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSeriesResponse:
        """Read a time series of requests, errors, latency, or throughput (``GET .../series``)."""
        return AnalyticsSeriesResponse.from_wire(self._analytics_get(series_request(metric, query)))

    def analytics_breakdown(
        self,
        group_by: Union[AnalyticsGroupBy, str],
        query: Optional[AnalyticsQuery] = None,
        order_by: Optional[Union[AnalyticsOrderBy, str]] = None,
        limit: Optional[int] = None,
    ) -> AnalyticsBreakdownResponse:
        """Read totals per group (``GET .../breakdown``)."""
        request = breakdown_request(group_by, query, order_by, limit)
        return AnalyticsBreakdownResponse.from_wire(self._analytics_get(request))

    def analytics_histogram(
        self, measure: Union[AnalyticsHistogramMeasure, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsHistogramResponse:
        """Read a latency or size distribution (``GET .../histogram``)."""
        return AnalyticsHistogramResponse.from_wire(self._analytics_get(histogram_request(measure, query)))

    def analytics_gauges(
        self,
        metrics: Union[AnalyticsGauge, str, Iterable[Union[AnalyticsGauge, str]]],
        query: Optional[AnalyticsQuery] = None,
    ) -> AnalyticsGaugeResponse:
        """Read sampled gauges over time (``GET .../gauges``)."""
        return AnalyticsGaugeResponse.from_wire(self._analytics_get(gauges_request(metrics, query)))

    def analytics_live(self, max_uploads: Optional[int] = None) -> AnalyticsLiveResponse:
        """Read connections, RESP clients, subscriptions, uploads, and capacity now (``GET .../live``)."""
        return AnalyticsLiveResponse.from_wire(self._analytics_get(live_request(max_uploads)))

    def analytics_slow_requests(
        self, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSlowRequestPage:
        """Read recent slow requests, newest first (``GET .../slow-requests``)."""
        return AnalyticsSlowRequestPage.from_wire(self._analytics_get(slow_requests_request(limit, query)))

    def analytics_top_keys(
        self, container: Optional[str] = None, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsTopKeysResponse:
        """Read the most requested keys (``GET .../top-keys``); ``applicable`` is False while CaptureKeys is off."""
        return AnalyticsTopKeysResponse.from_wire(self._analytics_get(top_keys_request(container, limit, query)))

    def analytics_catalog(self, query: Optional[AnalyticsQuery] = None) -> AnalyticsCatalog:
        """Read protocols, operations, containers, nodes, tiers, stored bytes, and settings (``GET .../catalog``)."""
        return AnalyticsCatalog.from_wire(self._analytics_get(catalog_request(query)))

    def reset_analytics(self, confirm: bool) -> AnalyticsResetResult:
        """Clear stored analytics (``DELETE /v1.0/admin/analytics?confirm=true``). Without ``confirm`` the
        server refuses with 400."""
        response = self._http.delete("/v1.0/admin/analytics" + ("?confirm=true" if confirm else ""))
        _check(response)
        return AnalyticsResetResult(deleted_rows=_num(response.json() or {}, "DeletedRows"))


class AsyncAnalyticsRestMethods:
    """Analytics reads for the asynchronous REST client; the same surface as :class:`AnalyticsRestMethods`."""

    _http: Any

    async def _analytics_get(self, request: AnalyticsRequest) -> Dict[str, Any]:
        response = await self._http.get(request.path, params=request.to_params())
        _check(response)
        return response.json()

    async def analytics_series(
        self, metric: Union[AnalyticsMetric, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSeriesResponse:
        """Read a time series of requests, errors, latency, or throughput (``GET .../series``)."""
        return AnalyticsSeriesResponse.from_wire(await self._analytics_get(series_request(metric, query)))

    async def analytics_breakdown(
        self,
        group_by: Union[AnalyticsGroupBy, str],
        query: Optional[AnalyticsQuery] = None,
        order_by: Optional[Union[AnalyticsOrderBy, str]] = None,
        limit: Optional[int] = None,
    ) -> AnalyticsBreakdownResponse:
        """Read totals per group (``GET .../breakdown``)."""
        request = breakdown_request(group_by, query, order_by, limit)
        return AnalyticsBreakdownResponse.from_wire(await self._analytics_get(request))

    async def analytics_histogram(
        self, measure: Union[AnalyticsHistogramMeasure, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsHistogramResponse:
        """Read a latency or size distribution (``GET .../histogram``)."""
        return AnalyticsHistogramResponse.from_wire(await self._analytics_get(histogram_request(measure, query)))

    async def analytics_gauges(
        self,
        metrics: Union[AnalyticsGauge, str, Iterable[Union[AnalyticsGauge, str]]],
        query: Optional[AnalyticsQuery] = None,
    ) -> AnalyticsGaugeResponse:
        """Read sampled gauges over time (``GET .../gauges``)."""
        return AnalyticsGaugeResponse.from_wire(await self._analytics_get(gauges_request(metrics, query)))

    async def analytics_live(self, max_uploads: Optional[int] = None) -> AnalyticsLiveResponse:
        """Read connections, RESP clients, subscriptions, uploads, and capacity now (``GET .../live``)."""
        return AnalyticsLiveResponse.from_wire(await self._analytics_get(live_request(max_uploads)))

    async def analytics_slow_requests(
        self, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSlowRequestPage:
        """Read recent slow requests, newest first (``GET .../slow-requests``)."""
        return AnalyticsSlowRequestPage.from_wire(await self._analytics_get(slow_requests_request(limit, query)))

    async def analytics_top_keys(
        self, container: Optional[str] = None, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsTopKeysResponse:
        """Read the most requested keys (``GET .../top-keys``); ``applicable`` is False while CaptureKeys is off."""
        request = top_keys_request(container, limit, query)
        return AnalyticsTopKeysResponse.from_wire(await self._analytics_get(request))

    async def analytics_catalog(self, query: Optional[AnalyticsQuery] = None) -> AnalyticsCatalog:
        """Read protocols, operations, containers, nodes, tiers, stored bytes, and settings (``GET .../catalog``)."""
        return AnalyticsCatalog.from_wire(await self._analytics_get(catalog_request(query)))

    async def reset_analytics(self, confirm: bool) -> AnalyticsResetResult:
        """Clear stored analytics (``DELETE /v1.0/admin/analytics?confirm=true``). Without ``confirm`` the
        server refuses with 400."""
        response = await self._http.delete("/v1.0/admin/analytics" + ("?confirm=true" if confirm else ""))
        _check(response)
        return AnalyticsResetResult(deleted_rows=_num(response.json() or {}, "DeletedRows"))


class AnalyticsWebsocketMethods:
    """Analytics reads over the WebSocket ``Analytics`` operation; each returns the REST body. Reset is REST only."""

    async def _analytics(self, request: AnalyticsRequest) -> Dict[str, Any]:
        response = await self._send("Analytics", body=request.to_websocket_body())  # type: ignore[attr-defined]
        return self._require(response)  # type: ignore[attr-defined]

    async def analytics_series(
        self, metric: Union[AnalyticsMetric, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSeriesResponse:
        """Read a time series (view ``Series``)."""
        return AnalyticsSeriesResponse.from_wire(await self._analytics(series_request(metric, query)))

    async def analytics_breakdown(
        self,
        group_by: Union[AnalyticsGroupBy, str],
        query: Optional[AnalyticsQuery] = None,
        order_by: Optional[Union[AnalyticsOrderBy, str]] = None,
        limit: Optional[int] = None,
    ) -> AnalyticsBreakdownResponse:
        """Read totals per group (view ``Breakdown``)."""
        return AnalyticsBreakdownResponse.from_wire(
            await self._analytics(breakdown_request(group_by, query, order_by, limit))
        )

    async def analytics_histogram(
        self, measure: Union[AnalyticsHistogramMeasure, str], query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsHistogramResponse:
        """Read a distribution (view ``Histogram``)."""
        return AnalyticsHistogramResponse.from_wire(await self._analytics(histogram_request(measure, query)))

    async def analytics_gauges(
        self,
        metrics: Union[AnalyticsGauge, str, Iterable[Union[AnalyticsGauge, str]]],
        query: Optional[AnalyticsQuery] = None,
    ) -> AnalyticsGaugeResponse:
        """Read sampled gauges (view ``Gauges``)."""
        return AnalyticsGaugeResponse.from_wire(await self._analytics(gauges_request(metrics, query)))

    async def analytics_live(self, max_uploads: Optional[int] = None) -> AnalyticsLiveResponse:
        """Read the current state (view ``Live``)."""
        return AnalyticsLiveResponse.from_wire(await self._analytics(live_request(max_uploads)))

    async def analytics_slow_requests(
        self, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsSlowRequestPage:
        """Read recent slow requests (view ``SlowRequests``)."""
        return AnalyticsSlowRequestPage.from_wire(await self._analytics(slow_requests_request(limit, query)))

    async def analytics_top_keys(
        self, container: Optional[str] = None, limit: Optional[int] = None, query: Optional[AnalyticsQuery] = None
    ) -> AnalyticsTopKeysResponse:
        """Read the most requested keys (view ``TopKeys``)."""
        return AnalyticsTopKeysResponse.from_wire(await self._analytics(top_keys_request(container, limit, query)))

    async def analytics_catalog(self, query: Optional[AnalyticsQuery] = None) -> AnalyticsCatalog:
        """Read the catalog (view ``Catalog``)."""
        return AnalyticsCatalog.from_wire(await self._analytics(catalog_request(query)))
