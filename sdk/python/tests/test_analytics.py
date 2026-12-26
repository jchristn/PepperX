"""Analytics (M25) tests.

The unit tests need no node: they check request building and response parsing against the contract
fixtures in ``sdk/fixtures/analytics``, through ``httpx.MockTransport`` and an in-process WebSocket
server. The live tests (T-SDK-PY-61 to 72) run against ``PEPPERX_URL`` and skip until that node
answers ``GET /v1.0/admin/analytics/catalog``; run them once against a Durable node and once against
a Memory node.
"""

from __future__ import annotations

import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import httpx
import pytest
import websockets
from live import REST_URL, live_client, live_skip_reason, live_ws

from pepperx import (
    AnalyticsGauge,
    AnalyticsGroupBy,
    AnalyticsHistogramMeasure,
    AnalyticsLatencyMeasure,
    AnalyticsMetric,
    AnalyticsOrderBy,
    AnalyticsProtocol,
    AnalyticsQuery,
    AnalyticsRange,
    AnalyticsRequest,
    AnalyticsResolution,
    AnalyticsSettings,
    AnalyticsStatusClass,
    AnalyticsView,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    PepperXClient,
    PepperXError,
    ServerMode,
    ServerSettings,
    SettingsUpdateRequest,
)
from pepperx.analytics import (
    AnalyticsBreakdownResponse,
    AnalyticsCatalog,
    AnalyticsGaugeResponse,
    AnalyticsHistogramResponse,
    AnalyticsLiveResponse,
    AnalyticsSeriesResponse,
    AnalyticsSlowRequestPage,
    AnalyticsTopKeysResponse,
)

FIXTURES = Path(__file__).resolve().parents[2] / "fixtures" / "analytics"

ROUTE_FIXTURES = {
    "/v1.0/admin/analytics/series": "series-requests.json",
    "/v1.0/admin/analytics/breakdown": "breakdown-operation.json",
    "/v1.0/admin/analytics/histogram": "histogram.json",
    "/v1.0/admin/analytics/gauges": "gauges.json",
    "/v1.0/admin/analytics/live": "live.json",
    "/v1.0/admin/analytics/slow-requests": "slow-requests.json",
    "/v1.0/admin/analytics/top-keys": "top-keys.json",
    "/v1.0/admin/analytics/catalog": "catalog.json",
}
VIEW_FIXTURES = {
    "Series": "series-requests.json",
    "Breakdown": "breakdown-operation.json",
    "Histogram": "histogram.json",
    "Gauges": "gauges.json",
    "Live": "live.json",
    "SlowRequests": "slow-requests.json",
    "TopKeys": "top-keys.json",
    "Catalog": "catalog.json",
}


def fixture(name: str) -> Any:
    """Load one contract fixture."""
    return json.loads((FIXTURES / name).read_text(encoding="utf-8"))


def fixture_handler(seen: list[str]) -> Any:
    """A MockTransport handler that answers every analytics route from the fixtures."""

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(f"{request.method} {request.url.raw_path.decode('ascii')}")
        query = request.url.params
        if request.method == "DELETE":
            if query.get("confirm") == "true":
                return httpx.Response(200, json=fixture("reset.json"))
            return httpx.Response(400, json=fixture("error-confirmation-required.json"))
        if "range" in query and "fromUtc" in query:
            return httpx.Response(400, json=fixture("error-range-and-window.json"))
        name = ROUTE_FIXTURES.get(request.url.path)
        if name is None:
            return httpx.Response(404, json={"Error": "NotFound", "Message": "no route", "StatusCode": 404})
        return httpx.Response(200, json=fixture(name))

    return handler


# ------------------------------------------------------------------------------- request building


def test_query_strings_follow_the_contract() -> None:
    """Each view renders its route and parameters with the contract's names and casing."""
    query = AnalyticsQuery(
        range=AnalyticsRange.DAY,
        protocols=[AnalyticsProtocol.RESP, "McpHttp"],
        operations=["GET", "CONFIG|GET"],
        status_class=AnalyticsStatusClass.CLIENT_ERROR,
        group_by=AnalyticsGroupBy.COMMAND_FAMILY,
        top=5,
        latency=AnalyticsLatencyMeasure.TTFB,
        exclude_blocking=False,
    )
    series = AnalyticsRequest(view=AnalyticsView.SERIES, query=query, metric=AnalyticsMetric.LATENCY)
    assert series.path == "/v1.0/admin/analytics/series"
    assert series.to_params() == [
        ("metric", "latency"),
        ("range", "day"),
        ("protocol", "Resp,McpHttp"),
        ("operation", "GET,CONFIG|GET"),
        ("statusClass", "ClientError"),
        ("groupBy", "commandFamily"),
        ("top", "5"),
        ("latency", "ttfb"),
        ("excludeBlocking", "false"),
    ]

    window = AnalyticsQuery(
        from_utc=datetime(2026, 12, 6, 10, tzinfo=timezone.utc),
        to_utc=datetime(2026, 12, 6, 11),
        bucket_minutes=15,
        container="cache",
        node="node-a",
    )
    params = AnalyticsRequest(view=AnalyticsView.CATALOG, query=window).to_params()
    assert params == [
        ("fromUtc", "2026-12-06T10:00:00.000000Z"),
        ("toUtc", "2026-12-06T11:00:00.000000Z"),
        ("bucketMinutes", "15"),
        ("container", "cache"),
        ("node", "node-a"),
    ]

    breakdown = AnalyticsRequest(view=AnalyticsView.BREAKDOWN, order_by="P99", limit=50)
    breakdown.query.group_by = "statusCode"
    assert breakdown.to_params() == [("groupBy", "statusCode"), ("orderBy", "p99"), ("limit", "50")]
    gauges = AnalyticsRequest(view="Gauges", gauges=[AnalyticsGauge.DISK_FREE_BYTES, "KeysByType"])
    gauges.query.group_by = AnalyticsGroupBy.VALUE_TYPE
    assert gauges.to_params() == [("metric", "DiskFreeBytes,KeysByType"), ("groupBy", "valueType")]
    assert AnalyticsRequest(view=AnalyticsView.HISTOGRAM, measure="requestBytes").to_params() == [
        ("measure", "requestBytes")
    ]
    assert AnalyticsRequest(view=AnalyticsView.LIVE, max_uploads=10).path == "/v1.0/admin/analytics/live"
    assert AnalyticsRequest(view=AnalyticsView.TOP_KEYS).to_params() == []
    with pytest.raises(ValueError):
        AnalyticsRequest(view=AnalyticsView.SERIES, metric="bogus").to_params()


def test_websocket_body_uses_pascal_case_and_typed_values() -> None:
    """The Analytics operation body carries View plus the REST parameters in PascalCase."""
    query = AnalyticsQuery(range="hour", top=3, exclude_blocking=True, group_by="protocol", protocols=["Rest"])
    body = AnalyticsRequest(view=AnalyticsView.SERIES, query=query, metric="requests").to_websocket_body()
    assert body == {
        "View": "Series",
        "Metric": "requests",
        "Range": "hour",
        "Protocol": "Rest",
        "GroupBy": "protocol",
        "Top": 3,
        "ExcludeBlocking": True,
    }


# ------------------------------------------------------------------------------- REST routes


def test_rest_routes_and_reset() -> None:
    """Every REST read and the reset hit their routes and parse the fixtures."""
    seen: list[str] = []
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(fixture_handler(seen)))

    hour = AnalyticsQuery(range=AnalyticsRange.HOUR, group_by=AnalyticsGroupBy.PROTOCOL)
    series = client.analytics_series(AnalyticsMetric.REQUESTS, hour)
    assert seen[-1] == "GET /v1.0/admin/analytics/series?metric=requests&range=hour&groupBy=protocol"
    assert len(series.series) == 3

    breakdown = client.analytics_breakdown("operation", hour, AnalyticsOrderBy.COUNT, 20)
    assert seen[-1] == "GET /v1.0/admin/analytics/breakdown?range=hour&groupBy=operation&orderBy=count&limit=20"
    assert hour.group_by == AnalyticsGroupBy.PROTOCOL, "the caller's query is not modified"
    assert breakdown.rows[0].operation == "GET"

    assert client.analytics_histogram("total").count == 1003
    assert seen[-1] == "GET /v1.0/admin/analytics/histogram?measure=total"

    gauges = client.analytics_gauges(
        [AnalyticsGauge.CONNECTIONS, AnalyticsGauge.DATABASE_BYTES], AnalyticsQuery(range="month")
    )
    assert seen[-1] == "GET /v1.0/admin/analytics/gauges?metric=Connections%2CDatabaseBytes&range=month"
    assert len(gauges.series) == 2
    with pytest.raises(ValueError):
        client.analytics_gauges([])

    assert client.analytics_live(5).multipart_upload_count == 2
    assert seen[-1] == "GET /v1.0/admin/analytics/live?maxUploads=5"
    assert len(client.analytics_slow_requests(100).entries) == 2
    assert seen[-1] == "GET /v1.0/admin/analytics/slow-requests?limit=100"
    assert len(client.analytics_top_keys("cache", 20).keys) == 3
    assert seen[-1] == "GET /v1.0/admin/analytics/top-keys?container=cache&limit=20"
    assert client.analytics_catalog().enabled
    assert seen[-1] == "GET /v1.0/admin/analytics/catalog"

    assert client.reset_analytics(True).deleted_rows == 4821
    assert seen[-1] == "DELETE /v1.0/admin/analytics?confirm=true"
    with pytest.raises(PepperXError) as unconfirmed:
        client.reset_analytics(False)
    assert unconfirmed.value.status_code == 400
    assert seen[-1] == "DELETE /v1.0/admin/analytics"

    now = datetime.now(timezone.utc)
    with pytest.raises(PepperXError) as both:
        client.analytics_series("requests", AnalyticsQuery(range="day", from_utc=now - timedelta(hours=1), to_utc=now))
    assert both.value.status_code == 400
    client.close()


async def test_async_rest_routes() -> None:
    """The asynchronous REST client has the same surface."""
    seen: list[str] = []
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(fixture_handler(seen)))
    assert (await client.analytics_series("latency")).metric == AnalyticsMetric.REQUESTS
    assert seen[-1] == "GET /v1.0/admin/analytics/series?metric=latency"
    assert len((await client.analytics_breakdown("container")).rows) == 2
    assert len((await client.analytics_histogram(AnalyticsHistogramMeasure.TTFB)).bins) == 4
    assert len((await client.analytics_gauges("Connections")).series) == 2
    assert (await client.analytics_live()).websocket_subscriptions == 3
    assert len((await client.analytics_slow_requests()).entries) == 2
    assert (await client.analytics_top_keys()).sample_rate == 100
    assert len((await client.analytics_catalog()).tiers) == 4
    assert (await client.reset_analytics(True)).deleted_rows == 4821
    await client.close()


# ------------------------------------------------------------------------------- models


def test_series_models() -> None:
    """Series, points, open and empty buckets, and summaries parse from the fixtures."""
    series = AnalyticsSeriesResponse.from_wire(fixture("series-requests.json"))
    assert series.mode == "Durable" and series.metric == AnalyticsMetric.REQUESTS
    assert series.latency == AnalyticsLatencyMeasure.TOTAL and series.resolution == AnalyticsResolution.MINUTE
    assert series.bucket_minutes == 1 and not series.partial
    assert series.from_utc == datetime(2026, 12, 6, 10, tzinfo=timezone.utc)
    assert [n.node_id for n in series.nodes] == ["node-a", "node-b"] and series.nodes[0].is_alive
    assert series.totals.count == 12345 and series.totals.ttfb_p99_ms == 2.4 and series.totals.total_max_ms == 48.2
    resp = series.series[0]
    assert resp.protocol == AnalyticsProtocol.RESP and resp.operation is None and resp.status_class is None
    assert resp.points[0].count == 2400 and resp.points[0].client_error_count == 10
    assert not resp.points[0].open and resp.points[1].open
    assert resp.points[0].p99_ms is None
    assert series.series[2].name == "(other)" and series.series[2].protocol is None

    latency = AnalyticsSeriesResponse.from_wire(fixture("series-latency.json"))
    assert latency.resolution == AnalyticsResolution.QUARTER_HOUR and latency.latency == AnalyticsLatencyMeasure.TTFB
    point = latency.series[0].points[0]
    assert (point.p99_ms, point.p999_ms) == (2.4, 9.8)
    empty = latency.series[0].points[1]
    assert empty.count == 0 and empty.average_ms is None and empty.max_ms is None


def test_breakdown_histogram_gauge_models() -> None:
    """Breakdown rows, status-code rows, histogram bins, gauge gaps, and projections parse."""
    breakdown = AnalyticsBreakdownResponse.from_wire(fixture("breakdown-operation.json"))
    get = breakdown.rows[0]
    assert get.protocol == AnalyticsProtocol.RESP and get.share_percent == 64.8 and get.request_bytes_p95 == 16
    assert get.ttfb is not None and get.ttfb.p99_ms == 0.9
    assert get.total is not None and get.total.max_ms == 9.0
    assert get.total_measured and get.bytes_measured
    mcp = breakdown.rows[1]
    assert mcp.protocol == AnalyticsProtocol.MCP_HTTP and not mcp.total_measured and not mcp.bytes_measured

    codes = AnalyticsBreakdownResponse.from_wire(fixture("breakdown-status-code.json"))
    assert (codes.rows[0].value, codes.rows[0].count) == ("404", 42)
    assert codes.rows[0].ttfb is None and codes.rows[0].protocol is None

    histogram = AnalyticsHistogramResponse.from_wire(fixture("histogram.json"))
    assert histogram.measure == AnalyticsHistogramMeasure.TOTAL and histogram.unit == "ms"
    assert len(histogram.bins) == 4 and histogram.bins[1].lower_bound == 0.256 and histogram.bins[1].count == 900

    gauges = AnalyticsGaugeResponse.from_wire(fixture("gauges.json"))
    assert gauges.resolution == AnalyticsResolution.SIX_HOUR
    connections = gauges.series[0]
    assert connections.metric == AnalyticsGauge.CONNECTIONS and connections.dimension == "Resp"
    assert connections.points[0].max == 20 and connections.points[1].sample_count == 0
    assert connections.projection is None
    database = gauges.series[1]
    assert database.node_id is None and database.points[0].last == 536870912
    assert database.projection is not None and database.projection.growth_bytes_per_day == 10485760.5
    assert database.projection.projected_full_utc == datetime(2027, 3, 1, tzinfo=timezone.utc)


def test_key_bearing_models() -> None:
    """Live uploads, slow requests, and top keys carry key, key_base64, and key_bytes."""
    live = AnalyticsLiveResponse.from_wire(fixture("live.json"))
    assert live.connections[1].protocol == AnalyticsProtocol.WEBSOCKET and live.connections[0].peak_last_hour == 20
    assert live.websocket_subscriptions == 3
    assert live.resp_clients[0].client == "redis-py" and live.resp_clients[0].commands_per_second == 120.5
    text, binary = live.multipart_uploads
    assert text.key == "videos/a.mp4" and text.key_bytes == b"videos/a.mp4"
    assert binary.key is None and binary.key_bytes == b"\xff\x00ab" and binary.expires_utc is None
    assert live.capacity.disk_total_bytes == 1099511627776 and live.capacity.memory_limit_bytes is None
    assert live.capacity.object_count == 120000

    slow = AnalyticsSlowRequestPage.from_wire(fixture("slow-requests.json"))
    first, second = slow.entries
    assert first.protocol == AnalyticsProtocol.REST and first.operation == "GET /v1.0/containers/{container}/object"
    assert first.status_class == AnalyticsStatusClass.SUCCESS and first.total_ms == 412.7 and first.client == "curl"
    assert first.created_utc == datetime(2026, 12, 6, 10, 15, 2, 123000, tzinfo=timezone.utc)
    assert second.status_class == AnalyticsStatusClass.SERVER_ERROR and second.key_bytes == b"\x00\x01\x02"
    assert second.client is None

    top = AnalyticsTopKeysResponse.from_wire(fixture("top-keys.json"))
    assert top.applicable and top.sample_rate == 100
    assert (top.keys[0].key, top.keys[0].estimated_count, top.keys[0].error_bound) == ("session:42", 5300, 100)
    assert top.keys[1].key is None and top.keys[1].key_bytes == b"\xff\x00"
    assert top.keys[2].key == "" and top.keys[2].key_bytes == b""

    off = AnalyticsTopKeysResponse.from_wire(fixture("top-keys-off.json"))
    assert not off.applicable and off.keys == []


def test_s3_operations_status_codes_and_error_kinds() -> None:
    """S24.5: the catalog lists the S3 operations, the status breakdown 412 and 304, and the error-kind breakdown
    (whose rows also carry SuccessCount and ContainerId, and the window BucketSeconds) parses."""
    catalog = AnalyticsCatalog.from_wire(fixture("catalog.json"))
    # FP14: NFS and SMB are protocols of their own.
    assert catalog.protocols[-2:] == [AnalyticsProtocol.NFS, AnalyticsProtocol.SMB]
    files = [o.operation for o in catalog.operations if o.protocol in (AnalyticsProtocol.NFS, AnalyticsProtocol.SMB)]
    assert files == ["READ", "CREATE"]
    s3 = {o.operation for o in catalog.operations if o.protocol == AnalyticsProtocol.S3}
    assert s3 >= {
        "ObjectRead",
        "ObjectReadPart",
        "ObjectExists",
        "ObjectExistsPart",
        "ObjectWrite",
        "PostObject",
        "CreateMultipartUpload",
        "UploadPart",
        "GetBucketAcl",
        "GetObjectAcl",
        "GetBucketOwnershipControls",
    }
    assert catalog.operations[0].protocol == AnalyticsProtocol.RESP and catalog.operations[0].operation == "GET"

    codes = AnalyticsBreakdownResponse.from_wire(fixture("breakdown-status-code.json"))
    assert {"412", "304"} <= {row.value for row in codes.rows}

    kinds = AnalyticsBreakdownResponse.from_wire(fixture("breakdown-error-kind.json"))
    assert [row.value for row in kinds.rows] == [
        "PreconditionFailed",
        "AccessControlListNotSupported",
        "InvalidPartNumber",
    ]
    assert kinds.rows[0].count == 3 and kinds.rows[0].client_error_count == 3 and kinds.rows[0].error_rate == 1
    assert kinds.bucket_minutes == 15


def test_catalog_and_settings() -> None:
    """The catalog, the settings block, and the flat settings update parse and serialize."""
    catalog = AnalyticsCatalog.from_wire(fixture("catalog.json"))
    assert catalog.mode == "Memory" and catalog.enabled and len(catalog.protocols) == 8
    assert catalog.operations[0].protocol == AnalyticsProtocol.RESP and catalog.operations[0].operation == "GET"
    assert catalog.containers == ["cache", "media"]
    assert [t.bucket_minutes for t in catalog.tiers] == [1, 15, 60, 360]
    assert catalog.tiers[0].retention_hours == 26 and catalog.tiers[2].oldest_bucket_utc is None
    assert catalog.max_bytes == 67108864 and catalog.series_count == 48 and catalog.overflowed_series == 0
    assert catalog.settings.capture_keys and catalog.settings.exclude_paths == ["/v1.0/admin/analytics*"]
    mixed = AnalyticsCatalog.from_wire({"Containers": [{"Name": "a"}, {"ContainerName": "b"}, "c"]})
    assert mixed.containers == ["a", "b", "c"]

    settings = ServerSettings.from_wire(fixture("settings.json"))
    assert settings.analytics.flush_interval_seconds == 15 and settings.analytics.memory_max_bytes == 67108864
    assert settings.applied_live == ["Analytics.CaptureKeys"]
    assert settings.restart_required == ["Analytics.RecorderStripes"]
    older = ServerSettings.from_wire({"Mode": "Durable"})
    assert older.analytics == AnalyticsSettings()
    assert older.analytics.enabled and older.analytics.capture_keys and older.analytics.minute_retention_hours == 26

    update = SettingsUpdateRequest(
        analytics_capture_keys=False,
        analytics_slow_request_threshold_ms=250,
        analytics_exclude_paths=["/v1.0/api/health"],
    )
    assert update.to_wire() == {
        "AnalyticsCaptureKeys": False,
        "AnalyticsSlowRequestThresholdMs": 250,
        "AnalyticsExcludePaths": ["/v1.0/api/health"],
    }


def test_lenient_enums() -> None:
    """Unknown or numeric enum values read as None instead of failing the response."""
    series = AnalyticsSeriesResponse.from_wire(
        {
            "Metric": "REQUESTS",
            "Resolution": "Fortnight",
            "Series": [{"Name": "x", "Protocol": "Gopher", "StatusClass": 2, "Points": []}],
        }
    )
    assert series.metric == AnalyticsMetric.REQUESTS
    assert series.resolution is None
    assert series.series[0].protocol is None and series.series[0].status_class is None


# ------------------------------------------------------------------------------- WebSockets


async def test_websocket_analytics_operation() -> None:
    """The WebSocket client sends the Analytics operation and parses each view's result."""
    received: list[dict[str, Any]] = []

    async def serve(socket: Any) -> None:
        async for message in socket:
            request = json.loads(message)
            received.append(request)
            view = (request.get("Body") or {}).get("View", "Catalog")
            await socket.send(
                json.dumps(
                    {
                        "RequestId": request["RequestId"],
                        "Operation": "Analytics",
                        "Success": True,
                        "StatusCode": 200,
                        "Result": fixture(VIEW_FIXTURES[view]),
                    }
                )
            )

    async with websockets.serve(serve, "127.0.0.1", 0) as server:
        port = list(server.sockets)[0].getsockname()[1]
        async with AsyncPepperXWebsocketClient(f"ws://127.0.0.1:{port}/") as ws:
            series = await ws.analytics_series("throughput", AnalyticsQuery(range="week", node="node-a"))
            assert received[-1]["Operation"] == "Analytics"
            assert received[-1]["Body"] == {"View": "Series", "Metric": "throughput", "Range": "week", "Node": "node-a"}
            assert len(series.series) == 3
            assert len((await ws.analytics_breakdown(AnalyticsGroupBy.OPERATION)).rows) == 2
            assert received[-1]["Body"]["GroupBy"] == "operation"
            assert len((await ws.analytics_histogram("ttfb")).bins) == 4
            assert len((await ws.analytics_gauges(["Connections"])).series) == 2
            assert received[-1]["Body"]["Metric"] == "Connections"
            assert (await ws.analytics_live(7)).multipart_upload_count == 2
            assert received[-1]["Body"]["MaxUploads"] == 7
            assert len((await ws.analytics_slow_requests()).entries) == 2
            assert (await ws.analytics_top_keys()).keys[1].key_bytes == b"\xff\x00"
            assert (await ws.analytics_catalog()).enabled
            assert received[-1]["Body"] == {"View": "Catalog"}


# ------------------------------------------------------------------------------- live


def _analytics_supported() -> ServerMode | None:
    """The node's mode when it serves the analytics routes, else None."""
    if live_skip_reason() is not None:
        return None
    try:
        with live_client(timeout=3.0) as client:
            client.analytics_catalog()
            return client.server_mode()
    except Exception:
        return None


MODE = _analytics_supported()
requires_analytics = pytest.mark.skipif(
    MODE is None, reason=live_skip_reason() or f"No node at {REST_URL} serving /v1.0/admin/analytics yet (M25)"
)


@pytest.fixture()
def client() -> Any:
    with live_client(timeout=60.0) as c:
        yield c


@requires_analytics
def test_live_series_each_metric_and_range(client: PepperXClient) -> None:
    """Series for each metric answers with every bucket present; ranges pick their tier."""
    client.health()
    for metric in AnalyticsMetric:
        hour = client.analytics_series(metric, AnalyticsQuery(range="hour", group_by="protocol"))
        assert hour.resolution == AnalyticsResolution.MINUTE and hour.bucket_minutes == 1
        assert all(len(s.points) >= 60 for s in hour.series)
    assert client.analytics_series("requests", AnalyticsQuery(range="month")).bucket_minutes == 360
    # A reset discards the whole minute it happens in, so a count right after another suite's reset can be 0;
    # check the filter instead: only REST groups come back.
    rest = client.analytics_series("requests", AnalyticsQuery(range="hour", protocols=["Rest"], group_by="protocol"))
    assert all(s.protocol == AnalyticsProtocol.REST for s in rest.series)


@requires_analytics
def test_live_breakdown(client: PepperXClient) -> None:
    """Breakdown shares sum to 100% unless `limit` cut rows (no `(other)` row); status-code rows carry a value."""
    rows = client.analytics_breakdown("operation", AnalyticsQuery(range="day"), "count", 50).rows
    share = sum(r.share_percent for r in rows)
    assert share < 101
    assert not rows or len(rows) >= 50 or abs(share - 100) < 1
    assert len(client.analytics_breakdown("operation", AnalyticsQuery(range="day"), "p99", 5).rows) <= 5
    assert all(r.value for r in client.analytics_breakdown("statusCode", AnalyticsQuery(range="day")).rows)
    assert all(r.value for r in client.analytics_breakdown("errorKind", AnalyticsQuery(range="day")).rows)
    every = client.analytics_series("errors", AnalyticsQuery(range="day")).totals.count
    assert client.analytics_series("errors", AnalyticsQuery(range="day", exclude_status=[404])).totals.count <= every


@requires_analytics
def test_live_histogram(client: PepperXClient) -> None:
    """Histograms have at most 120 bins and the right unit."""
    total = client.analytics_histogram("total", AnalyticsQuery(range="day"))
    assert total.unit == "ms" and len(total.bins) <= 120
    assert client.analytics_histogram("responseBytes").unit == "bytes"


@requires_analytics
def test_live_gauges(client: PepperXClient) -> None:
    """Connection and capacity gauges answer."""
    connections = client.analytics_gauges("Connections", AnalyticsQuery(range="hour", group_by="protocol"))
    assert all(s.metric == AnalyticsGauge.CONNECTIONS for s in connections.series)
    capacity = "MemoryUsedBytes" if MODE == ServerMode.MEMORY else "DatabaseBytes"
    client.analytics_gauges([capacity, "ObjectCount"], AnalyticsQuery(range="day"))


@requires_analytics
def test_live_live(client: PepperXClient) -> None:
    """Live honors max_uploads and reports the capacity fields of the mode."""
    live = client.analytics_live(10)
    assert len(live.multipart_uploads) <= 10
    if MODE == ServerMode.MEMORY:
        assert (live.capacity.memory_limit_bytes or 0) > 0 and live.capacity.disk_total_bytes is None
    else:
        assert (live.capacity.database_bytes or 0) > 0


@requires_analytics
def test_live_slow_requests(client: PepperXClient) -> None:
    """Slow requests answer newest first."""
    entries = client.analytics_slow_requests(10).entries
    assert len(entries) <= 10
    stamps = [e.created_utc for e in entries if e.created_utc]
    assert stamps == sorted(stamps, reverse=True)


@requires_analytics
def test_live_top_keys(client: PepperXClient) -> None:
    """Top keys follow CaptureKeys."""
    settings = client.read_settings()
    top = client.analytics_top_keys(limit=20)
    assert top.applicable == settings.analytics.capture_keys
    if not top.applicable:
        assert top.keys == []
    assert all(k.key_bytes is not None for k in top.keys)


@requires_analytics
def test_live_catalog(client: PepperXClient) -> None:
    """The catalog lists four tiers and, in Memory mode, the bound."""
    catalog = client.analytics_catalog()
    assert [t.bucket_minutes for t in catalog.tiers] == [1, 15, 60, 360]
    if MODE == ServerMode.MEMORY:
        assert (catalog.max_bytes or 0) > 0


@requires_analytics
async def test_live_websocket() -> None:
    """The WebSocket Analytics operation answers with the REST body."""
    async with live_ws() as ws:
        assert (await ws.analytics_series("requests", AnalyticsQuery(range="hour"))).bucket_minutes == 1
        assert len((await ws.analytics_catalog()).tiers) == 4


@requires_analytics
def test_live_errors(client: PepperXClient) -> None:
    """Range with a window and an unconfirmed reset are refused with 400."""
    now = datetime.now(timezone.utc)
    with pytest.raises(PepperXError) as both:
        client.analytics_series("requests", AnalyticsQuery(range="day", from_utc=now - timedelta(hours=2), to_utc=now))
    assert both.value.status_code == 400
    with pytest.raises(PepperXError) as unconfirmed:
        client.reset_analytics(False)
    assert unconfirmed.value.status_code == 400


@requires_analytics
def test_live_settings_round_trip(client: PepperXClient) -> None:
    """Analytics settings round-trip through the settings API."""
    original = client.read_settings().analytics.slow_request_threshold_ms
    try:
        updated = client.update_settings(SettingsUpdateRequest(analytics_slow_request_threshold_ms=original + 1))
        assert updated.analytics.slow_request_threshold_ms == original + 1
        assert "Analytics.SlowRequestThresholdMs" in updated.applied_live
    finally:
        client.update_settings(SettingsUpdateRequest(analytics_slow_request_threshold_ms=original))


@requires_analytics
def test_live_reset_last(client: PepperXClient) -> None:
    """Reset with confirmation clears stored analytics (runs last in this module)."""
    assert client.reset_analytics(True).deleted_rows >= 0
