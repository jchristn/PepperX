"""Tests for object versioning in the Python SDK.

The unit tests need no node: REST responses come from an ``httpx.MockTransport`` and WebSocket responses from an
in-process server. The live tests run against ``PEPPERX_URL`` and ``PEPPERX_WS_URL`` and skip when no node answers or it
requires authentication that is not configured (see ``live.py``); the versioned-container ones also need
``PEPPERX_VERSIONING=1`` (a node with the versioning engine).
"""

from __future__ import annotations

import json
import os
import uuid
from collections.abc import Iterator
from typing import Any, Callable
from urllib.parse import parse_qs, urlsplit

import httpx
import pytest
import websockets
from live import live_client as new_live_client
from live import live_skip_reason, live_ws

from pepperx import (
    NULL_VERSION_ID,
    ApiError,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    BackupCreateRequest,
    Container,
    ContainerRetention,
    HashValue,
    InvalidVersioningTransitionError,
    MethodNotAllowedError,
    NoSuchVersionError,
    ObjectDeleteResult,
    ObjectMetadata,
    ObjectVersionPage,
    ObjectVersionQuery,
    ObjectWriteResult,
    PepperXClient,
    PepperXError,
    Statistics,
    ValueEnvelope,
    ValueType,
    VersioningState,
    WardenAuditEventType,
    WardenAuditRecord,
    WardenResourceType,
    WardenTenantNukeResult,
    classify_error,
    create_error,
    error_type_for_status,
)

V1 = "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1"
V2 = "0mj2b6z5k1a1b2c3d4e5f6g7h8i9j0k1"
V3 = "0mj2b6z5k2a1b2c3d4e5f6g7h8i9j0k1"


def entry(key: str, version_id: str, latest: bool = False, marker: bool = False) -> dict[str, Any]:
    """One version page entry, as the server writes it."""
    return {
        "Key": key,
        "VersionId": version_id,
        "IsLatest": latest,
        "IsDeleteMarker": marker,
        "SizeBytes": 0 if marker else 12,
        "Etag": None if marker else "9e107d9d372bb6826bd81d3542a419d6",
        "Sha256": None if marker else "ab" * 32,
        "ContentType": None if marker else "text/plain",
        "ValueType": "String",
        "VersionSequence": 41,
        "CreatedUtc": "2026-12-11T18:00:00.000Z",
        "NoncurrentSinceUtc": None if latest else "2026-12-11T18:05:00.000Z",
    }


def page(
    versions: list[dict[str, Any]], next_key: str | None = None, next_version: str | None = None
) -> dict[str, Any]:
    """A version page, truncated when a next marker is given."""
    return {
        "Prefix": None,
        "Delimiter": None,
        "KeyMarker": None,
        "VersionIdMarker": None,
        "NextKeyMarker": next_key,
        "NextVersionIdMarker": next_version,
        "MaxResults": 2,
        "IsTruncated": next_key is not None,
        "CommonPrefixes": [],
        "Versions": versions,
    }


def error(code: str, status: int, message: str = "x") -> httpx.Response:
    """A PepperX REST error response."""
    return httpx.Response(status, json={"Error": code, "Message": message, "StatusCode": status})


Handler = Callable[[httpx.Request], httpx.Response]


def rest_client(handler: Handler) -> PepperXClient:
    """A REST client whose transport is ``handler``."""
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def query_of(request: httpx.Request) -> dict[str, str]:
    """The request's query parameters, one value each."""
    return {k: v[0] for k, v in parse_qs(urlsplit(str(request.url)).query, keep_blank_values=True).items()}


# ------------------------------------------------------------------------------------------- models


def test_container_carries_versioning_fields() -> None:
    container = Container.from_wire(
        {
            "Name": "docs",
            "VersioningState": "Enabled",
            "NoncurrentVersionExpirationDays": 30,
            "NewerNoncurrentVersions": None,
            "ExpiredObjectDeleteMarkerCleanup": True,
            "NoncurrentVersionCount": 4,
            "NoncurrentBytes": 48,
            "DeleteMarkerCount": 1,
        }
    )
    assert container.versioning_state == VersioningState.ENABLED
    assert container.noncurrent_version_expiration_days == 30
    assert container.newer_noncurrent_versions is None
    assert container.expired_object_delete_marker_cleanup is True
    assert (container.noncurrent_version_count, container.noncurrent_bytes, container.delete_marker_count) == (4, 48, 1)
    legacy = Container.from_wire({"Name": "old"})
    assert legacy.versioning_state == VersioningState.UNVERSIONED and legacy.delete_marker_count == 0


def test_versioning_state_parses_case_insensitively() -> None:
    assert VersioningState.parse("suspended") == VersioningState.SUSPENDED
    assert VersioningState.parse(None) == VersioningState.UNVERSIONED
    assert VersioningState.parse("Something") == VersioningState.UNVERSIONED


def test_statistics_carry_version_counters() -> None:
    stats = Statistics.from_wire(
        {"Containers": [{"Name": "a", "NoncurrentVersionCount": 2, "NoncurrentBytes": 10, "DeleteMarkerCount": 3}]}
    )
    assert stats.containers[0].noncurrent_version_count == 2
    assert stats.containers[0].delete_marker_count == 3


def test_object_metadata_and_write_result_carry_version_fields() -> None:
    metadata = ObjectMetadata.from_wire(
        {
            "Key": "a.txt",
            "VersionId": V1,
            "IsDeleteMarker": False,
            "IsLatest": False,
            "VersionSequence": 7,
            "NoncurrentSinceUtc": "2026-12-11T18:05:00Z",
        }
    )
    assert metadata.version_id == V1 and metadata.version_sequence == 7 and not metadata.is_latest
    assert metadata.noncurrent_since_utc is not None and metadata.noncurrent_since_utc.minute == 5
    assert ObjectMetadata.from_wire({"Key": "b"}).version_id == NULL_VERSION_ID
    assert ObjectWriteResult.from_wire({"Key": "a.txt", "VersionId": V2}).version_id == V2
    assert ObjectWriteResult.from_wire({"Key": "a.txt"}).version_id == "null"


def test_version_page_parses_entries_and_binary_keys() -> None:
    raw = page([entry("a.txt", V2, latest=True), entry("a.txt", V1)], "a.txt", V1)
    raw["Versions"].append({"Key": None, "KeyBase64": "/wA=", "VersionId": "null", "IsDeleteMarker": True})
    raw["ExpiresUtc"] = None
    parsed = ObjectVersionPage.from_wire(raw)
    assert parsed.is_truncated and parsed.next_key_marker == "a.txt" and parsed.next_version_id_marker == V1
    first = parsed.versions[0]
    assert first.is_latest and first.etag and first.size_bytes == 12 and first.noncurrent_since_utc is None
    assert parsed.versions[1].noncurrent_since_utc is not None
    binary = parsed.versions[2]
    assert binary.key is None and binary.key_bytes == b"\xff\x00" and binary.is_delete_marker
    assert binary.version_id == NULL_VERSION_ID and binary.etag is None


def test_next_query_keeps_the_filter_and_moves_the_markers() -> None:
    query = ObjectVersionQuery(prefix="logs/", delimiter="/", max_results=2)
    truncated = ObjectVersionPage.from_wire(page([], "logs/a", V1))
    following = truncated.next_query(query)
    assert following is not None
    assert (following.prefix, following.delimiter, following.max_results) == ("logs/", "/", 2)
    assert (following.key_marker, following.version_id_marker) == ("logs/a", V1)
    assert ObjectVersionPage.from_wire(page([])).next_query(query) is None


def test_query_and_retention_wire_shapes() -> None:
    query = ObjectVersionQuery(prefix="p", key_marker="k", version_id_marker=V1, max_results=5)
    assert query.to_wire() == {"Prefix": "p", "KeyMarker": "k", "VersionIdMarker": V1, "MaxResults": 5}
    assert query.to_params() == {"prefix": "p", "keyMarker": "k", "versionIdMarker": V1, "maxResults": 5}
    assert ObjectVersionQuery().to_wire() == {}
    retention = ContainerRetention(noncurrent_version_expiration_days=30)
    assert retention.to_wire() == {
        "NoncurrentVersionExpirationDays": 30,
        "NewerNoncurrentVersions": None,
        "ExpiredObjectDeleteMarkerCleanup": False,
    }
    assert ContainerRetention.from_wire(retention.to_wire()) == retention


def test_backup_request_includes_versions_only_when_asked() -> None:
    assert "IncludeVersions" not in BackupCreateRequest(container="docs").to_wire()
    assert BackupCreateRequest(container="docs", include_versions=True).to_wire()["IncludeVersions"] is True


def test_delete_result_from_rest_headers() -> None:
    marker = ObjectDeleteResult.from_headers({"x-pepperx-version-id": V3, "x-pepperx-delete-marker": "true"}, None)
    assert marker.deleted and marker.delete_marker_created and marker.is_delete_marker
    assert marker.version_id == V3 and marker.delete_marker_version_id == V3
    removed = ObjectDeleteResult.from_headers({"x-pepperx-version-id": V1}, V1)
    assert removed.deleted and not removed.delete_marker_created and not removed.is_delete_marker
    undeleted = ObjectDeleteResult.from_headers({"x-pepperx-version-id": V3, "x-pepperx-delete-marker": "true"}, V3)
    assert undeleted.is_delete_marker and not undeleted.delete_marker_created
    unversioned = ObjectDeleteResult.from_headers({"x-pepperx-version-id": "null"}, None)
    assert unversioned.version_id == "null" and not unversioned.is_delete_marker


def test_delete_result_from_websocket_json() -> None:
    result = ObjectDeleteResult.from_wire(
        {
            "Deleted": True,
            "VersionId": V1,
            "IsDeleteMarker": False,
            "DeleteMarkerCreated": False,
            "DeleteMarkerVersionId": None,
            "PromotedVersionId": V2,
        }
    )
    assert result.deleted and result.promoted_version_id == V2


# ------------------------------------------------------------------------------------------- errors


def test_versioning_errors_are_typed() -> None:
    assert isinstance(create_error(classify_error("NoSuchVersion", 404), 404, "x"), NoSuchVersionError)
    assert isinstance(create_error(classify_error("MethodNotAllowed", 405), 405, "x"), MethodNotAllowedError)
    transition = create_error(classify_error("InvalidVersioningTransition", 400), 400, "x")
    assert isinstance(transition, InvalidVersioningTransitionError) and isinstance(transition, PepperXError)
    assert error_type_for_status(405) == ApiError.METHOD_NOT_ALLOWED


def test_warden_object_version_enums() -> None:
    assert WardenResourceType("ObjectVersion") == WardenResourceType.OBJECT_VERSION
    assert WardenResourceType.OBJECT_VERSION.value == "objectVersion"
    assert WardenAuditEventType("ObjectVersionDeleted") == WardenAuditEventType.OBJECT_VERSION_DELETED


def test_warden_snapshot_enums() -> None:
    assert WardenResourceType("Snapshot") == WardenResourceType.SNAPSHOT
    assert WardenResourceType("SnapshotContent") == WardenResourceType.SNAPSHOT_CONTENT
    assert WardenResourceType.SNAPSHOT_CONTENT.value == "snapshotContent"


def test_warden_script_enums() -> None:
    assert WardenResourceType("Script") == WardenResourceType.SCRIPT
    assert WardenAuditEventType("ScriptManaged") == WardenAuditEventType.SCRIPT_MANAGED
    result = WardenTenantNukeResult.from_wire({"tenantId": "ten_1", "scriptFailures": ["node-1: refused"]})
    assert result.script_failures == ["node-1: refused"]
    assert WardenTenantNukeResult.from_wire({"tenantId": "ten_1"}).script_failures == []
    assert WardenAuditRecord.from_wire({"id": "aud_1", "details": "#!lua name=lib"}).details == "#!lua name=lib"


# ------------------------------------------------------------------------------------------- REST


def test_rest_versioning_and_retention_routes() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        path = request.url.path
        if path.endswith("/versioning"):
            if request.method == "PUT":
                state = json.loads(request.content)["State"]
                if state == "Unversioned":
                    return error("InvalidVersioningTransition", 400)
                return httpx.Response(200, json={"State": state})
            return httpx.Response(200, json={"State": "Suspended"})
        if path.endswith("/retention"):
            body = json.loads(request.content) if request.method == "PUT" else {"NewerNoncurrentVersions": 5}
            return httpx.Response(200, json=body)
        return error("NotFound", 404)

    with rest_client(handler) as client:
        assert client.set_container_versioning("my docs", VersioningState.ENABLED) == VersioningState.ENABLED
        assert seen[-1].method == "PUT" and seen[-1].url.raw_path == b"/v1.0/containers/my%20docs/versioning"
        assert json.loads(seen[-1].content) == {"State": "Enabled"}
        assert client.set_container_versioning("docs", "Suspended") == VersioningState.SUSPENDED
        assert client.read_container_versioning("docs") == VersioningState.SUSPENDED
        with pytest.raises(InvalidVersioningTransitionError):
            client.set_container_versioning("docs", VersioningState.UNVERSIONED)

        stored = client.set_container_retention("docs", ContainerRetention(30, None, True))
        assert stored == ContainerRetention(30, None, True)
        assert json.loads(seen[-1].content)["ExpiredObjectDeleteMarkerCleanup"] is True
        assert client.read_container_retention("docs").newer_noncurrent_versions == 5


def test_rest_version_id_on_object_routes() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        version = query_of(request).get("versionId")
        if version == "missing":
            return error("NoSuchVersion", 404) if request.method != "HEAD" else httpx.Response(404)
        if version == "marker":
            headers = {"x-pepperx-delete-marker": "true", "x-pepperx-version-id": "marker"}
            if request.method == "HEAD":
                return httpx.Response(405, headers=headers)
            if request.url.path.endswith("/metadata"):
                body = {"Key": "a.txt", "VersionId": V3, "IsDeleteMarker": True}
                return httpx.Response(200, headers=headers, json=body)
            return httpx.Response(405, headers=headers, json={"Error": "MethodNotAllowed", "Message": "marker"})
        if query_of(request).get("key") == "gone.txt":
            return error("NotFound", 404)
        if query_of(request).get("key") == "user:42":
            headers = {
                "content-type": "application/vnd.pepperx.value+json",
                "x-pepperx-value-type": "Hash",
                "x-pepperx-version": "7",
                "x-pepperx-member-count": "1",
                "x-pepperx-version-id": version or V2,
            }
            body = b'{"Type":"Hash","Encoding":"Utf8","Count":1,"Value":{"name":"Ada"}}'
            return httpx.Response(200, headers=headers, content=body)
        if request.url.path.endswith("/metadata"):
            if request.method == "PUT":
                return httpx.Response(200, json={"Key": "a.txt", "VersionId": V2})
            return httpx.Response(200, json={"Key": "a.txt", "VersionId": version or V2, "IsLatest": version is None})
        if request.method == "GET":
            return httpx.Response(200, content=b"old", headers={"x-pepperx-version-id": version or V2})
        return httpx.Response(200)

    with rest_client(handler) as client:
        read = client.read_object("docs", "a.txt", version_id=V1)
        assert read is not None and read.data == b"old" and read.version_id == V1
        assert query_of(seen[-1]) == {"key": "a.txt", "versionId": V1}
        current = client.read_object("docs", "a.txt")
        assert current is not None and current.version_id == V2 and "versionId" not in query_of(seen[-1])
        assert client.read_object("docs", "a.txt", version_id="null") is not None
        assert query_of(seen[-1])["versionId"] == "null"

        structured = client.read_object("docs", "user:42", version_id=V1)
        assert structured is not None and structured.version_id == V1
        assert (structured.value_type, structured.version, structured.member_count) == (ValueType.HASH, 7, 1)
        envelope = ValueEnvelope.parse(structured.data)
        assert isinstance(envelope, HashValue) and envelope.fields == {"name": "Ada"}

        assert client.read_object("docs", "gone.txt") is None
        with pytest.raises(NoSuchVersionError):
            client.read_object("docs", "a.txt", version_id="missing")
        with pytest.raises(MethodNotAllowedError):
            client.read_object("docs", "a.txt", version_id="marker")

        metadata = client.read_object_metadata("docs", "a.txt", version_id=V1)
        assert metadata is not None and metadata.version_id == V1 and not metadata.is_latest
        marker = client.read_object_metadata("docs", "a.txt", version_id="marker")
        assert marker is not None and marker.is_delete_marker
        with pytest.raises(NoSuchVersionError):
            client.read_object_metadata("docs", "a.txt", version_id="missing")

        assert client.object_exists("docs", "a.txt", version_id=V1) is True
        assert seen[-1].method == "HEAD" and query_of(seen[-1])["versionId"] == V1
        assert client.object_exists("docs", "a.txt", version_id="marker") is False
        assert client.object_exists("docs", "a.txt", version_id="missing") is False

        updated = client.update_object_metadata("docs", "a.txt", tags={"t": "1"}, version_id=V2)
        assert updated.version_id == V2 and query_of(seen[-1])["versionId"] == V2


def test_rest_delete_exposes_markers_and_versions() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        params = query_of(request)
        if params.get("key") == "gone.txt":
            return error("NotFound", 404)
        version = params.get("versionId")
        if version == "missing":
            return error("NoSuchVersion", 404)
        if version is None:
            return httpx.Response(204, headers={"x-pepperx-version-id": V3, "x-pepperx-delete-marker": "true"})
        headers = {"x-pepperx-version-id": version}
        if version == V3:
            headers["x-pepperx-delete-marker"] = "true"
        return httpx.Response(204, headers=headers)

    with rest_client(handler) as client:
        marker = client.delete_object_with_result("docs", "a.txt")
        assert marker.deleted and marker.delete_marker_created and marker.version_id == V3
        assert seen[-1].method == "DELETE" and "versionId" not in query_of(seen[-1])
        removed = client.delete_object_with_result("docs", "a.txt", version_id=V1)
        assert removed.version_id == V1 and not removed.is_delete_marker and not removed.delete_marker_created
        undeleted = client.delete_object_with_result("docs", "a.txt", version_id=V3)
        assert undeleted.is_delete_marker and not undeleted.delete_marker_created
        assert client.delete_object("docs", "a.txt", version_id=V1) is True
        assert client.delete_object("docs", "gone.txt") is False
        assert client.delete_object_with_result("docs", "gone.txt").deleted is False
        with pytest.raises(NoSuchVersionError):
            client.delete_object("docs", "a.txt", version_id="missing")


def test_rest_restore_and_backup() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.url.path.endswith("/object/restore"):
            params = query_of(request)
            if params["versionId"] == "marker":
                return error("MethodNotAllowed", 405)
            return httpx.Response(
                200, json={"Key": params["key"], "SourceVersionId": params["versionId"], "VersionId": V3}
            )
        if request.url.path == "/v1.0/backups":
            return httpx.Response(200, json={"Id": "bkp_1", "State": "Completed"})
        return error("NotFound", 404)

    with rest_client(handler) as client:
        restored = client.restore_version("docs", "a b.txt", V1)
        assert (restored.key, restored.source_version_id, restored.version_id) == ("a b.txt", V1, V3)
        assert seen[-1].method == "POST" and query_of(seen[-1]) == {"key": "a b.txt", "versionId": V1}
        with pytest.raises(MethodNotAllowedError):
            client.restore_version("docs", "a.txt", "marker")
        client.create_backup(BackupCreateRequest(container="docs", include_versions=True))
        assert json.loads(seen[-1].content) == {"Container": "docs", "IncludeVersions": True}


def test_rest_listing_and_paging() -> None:
    seen: list[httpx.Request] = []
    pages = {
        None: page([entry("a.txt", V2, latest=True), entry("a.txt", V1)], "a.txt", V1),
        V1: page([entry("a.txt.bak", V3, latest=True), entry("b.txt", V1, latest=True)], "b.txt", V1),
        "b": page([entry("c.txt", V2, latest=True, marker=True)]),
    }

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.method == "GET":
            return httpx.Response(200, json=pages[query_of(request).get("versionIdMarker")])
        body = json.loads(request.content)
        marker = body.get("VersionIdMarker")
        if body.get("KeyMarker") == "b.txt":
            marker = "b"
        return httpx.Response(200, json=pages[marker])

    with rest_client(handler) as client:
        first = client.list_versions("docs", ObjectVersionQuery(prefix="a", delimiter="/", max_results=2))
        assert seen[-1].method == "GET" and seen[-1].url.path == "/v1.0/containers/docs/versions"
        assert query_of(seen[-1]) == {"prefix": "a", "delimiter": "/", "maxResults": "2"}
        assert first.is_truncated and len(first.versions) == 2

        second = client.enumerate_versions("docs", ObjectVersionQuery(key_marker="a.txt", version_id_marker=V1))
        assert seen[-1].method == "POST" and seen[-1].url.path == "/v1.0/containers/docs/versions/enumerate"
        assert json.loads(seen[-1].content) == {"KeyMarker": "a.txt", "VersionIdMarker": V1}
        assert second.versions[0].key == "a.txt.bak"

        seen.clear()
        everything = list(client.iterate_versions("docs", ObjectVersionQuery(max_results=2)))
        assert [v.key for v in everything] == ["a.txt", "a.txt", "a.txt.bak", "b.txt", "c.txt"]
        assert len(seen) == 3
        assert json.loads(seen[1].content) == {"KeyMarker": "a.txt", "VersionIdMarker": V1, "MaxResults": 2}
        assert everything[-1].is_delete_marker

        history = client.list_object_versions("docs", "a.txt")
        assert [v.version_id for v in history] == [V2, V1]
        assert json.loads(seen[3].content) == {"Prefix": "a.txt"}


async def test_async_rest_versioning() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        path = request.url.path
        if path.endswith("/versioning"):
            return httpx.Response(200, json={"State": "Enabled"})
        if path.endswith("/versions/enumerate"):
            marker = json.loads(request.content).get("VersionIdMarker")
            if marker is None:
                return httpx.Response(200, json=page([entry("a.txt", V2, latest=True)], "a.txt", V2))
            return httpx.Response(200, json=page([entry("a.txt", V1)]))
        if path.endswith("/object/restore"):
            return httpx.Response(200, json={"Key": "a.txt", "SourceVersionId": V1, "VersionId": V3})
        if request.method == "DELETE":
            return httpx.Response(204, headers={"x-pepperx-version-id": V3, "x-pepperx-delete-marker": "true"})
        if request.method == "HEAD":
            return httpx.Response(200)
        return httpx.Response(200, content=b"v1", headers={"x-pepperx-version-id": V1})

    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    async with client:
        assert await client.set_container_versioning("docs", VersioningState.ENABLED) == VersioningState.ENABLED
        history = await client.list_object_versions("docs", "a.txt")
        assert [v.version_id for v in history] == [V2, V1]
        read = await client.read_object("docs", "a.txt", version_id=V1)
        assert read is not None and read.version_id == V1
        assert await client.object_exists("docs", "a.txt", version_id=V1)
        deleted = await client.delete_object_with_result("docs", "a.txt")
        assert deleted.delete_marker_created and deleted.version_id == V3
        assert (await client.restore_version("docs", "a.txt", V1)).version_id == V3


# ------------------------------------------------------------------------------------------- WebSockets


async def test_websocket_versioning_operations() -> None:
    received: list[dict[str, Any]] = []

    def result_for(request: dict[str, Any]) -> tuple[int, Any]:
        operation = request["Operation"]
        body = request.get("Body") or {}
        if operation in ("ContainerVersioningRead", "ContainerVersioningUpdate"):
            return 200, {"State": body.get("State", "Enabled")}
        if operation in ("ContainerRetentionRead", "ContainerRetentionUpdate"):
            return 200, body or {"NoncurrentVersionExpirationDays": 7}
        if operation == "ObjectVersionList":
            if body.get("VersionIdMarker") is None:
                return 200, page([entry("a.txt", V2, latest=True)], "a.txt", V2)
            return 200, page([entry("a.txt", V1)])
        if operation == "ObjectVersionRestore":
            return 200, {"Key": request["Key"], "SourceVersionId": request["VersionId"], "VersionId": V3}
        if operation == "ObjectDelete":
            created = request.get("VersionId") is None
            return 204, {
                "Deleted": True,
                "VersionId": V3 if created else request["VersionId"],
                "IsDeleteMarker": created,
                "DeleteMarkerCreated": created,
                "DeleteMarkerVersionId": V3 if created else None,
                "PromotedVersionId": None if created else V2,
            }
        if operation == "ObjectReadMetadata":
            return 200, {"Key": request["Key"], "VersionId": request.get("VersionId"), "IsDeleteMarker": True}
        return 200, {"VersionId": request.get("VersionId"), "ContentType": "text/plain"}

    async def serve(socket: Any) -> None:
        async for message in socket:
            request = json.loads(message)
            received.append(request)
            if request.get("VersionId") == "missing":
                reply: dict[str, Any] = {
                    "RequestId": request["RequestId"],
                    "Success": False,
                    "StatusCode": 404,
                    "Error": {"Error": "NoSuchVersion", "Message": "no such version", "StatusCode": 404},
                }
            else:
                status, result = result_for(request)
                reply = {"RequestId": request["RequestId"], "Success": True, "StatusCode": status, "Result": result}
                if request["Operation"] == "ObjectRead":
                    reply["DataBase64"] = "djE="
            await socket.send(json.dumps(reply))

    async with websockets.serve(serve, "127.0.0.1", 0) as server:
        port = list(server.sockets)[0].getsockname()[1]
        async with AsyncPepperXWebsocketClient(f"ws://127.0.0.1:{port}/") as ws:
            assert await ws.set_container_versioning("docs", VersioningState.ENABLED) == VersioningState.ENABLED
            assert received[-1]["Operation"] == "ContainerVersioningUpdate"
            assert received[-1]["Container"] == "docs" and received[-1]["Body"] == {"State": "Enabled"}
            assert await ws.read_container_versioning("docs") == VersioningState.ENABLED

            retention = await ws.set_container_retention("docs", ContainerRetention(None, 5, True))
            assert retention == ContainerRetention(None, 5, True)
            assert received[-1]["Body"]["NewerNoncurrentVersions"] == 5
            assert (await ws.read_container_retention("docs")).noncurrent_version_expiration_days == 7

            history = await ws.list_object_versions("docs", "a.txt")
            assert [v.version_id for v in history] == [V2, V1]
            assert received[-2]["Operation"] == "ObjectVersionList" and received[-2]["Key"] == "a.txt"
            assert received[-1]["Body"] == {"KeyMarker": "a.txt", "VersionIdMarker": V2}

            listing = await ws.list_versions("docs", ObjectVersionQuery(prefix="a", max_results=10))
            assert "Key" not in received[-1] and received[-1]["Body"] == {"Prefix": "a", "MaxResults": 10}
            assert listing.is_truncated

            assert await ws.read_object("docs", "a.txt", version_id=V1) == b"v1"
            assert received[-1]["VersionId"] == V1
            read = await ws.read_object_result("docs", "a.txt", version_id=V1)
            assert read is not None and read.version_id == V1
            marker = await ws.read_object_metadata("docs", "a.txt", version_id=V3)
            assert marker is not None and marker.is_delete_marker and received[-1]["VersionId"] == V3
            with pytest.raises(NoSuchVersionError):
                await ws.read_object("docs", "a.txt", version_id="missing")

            created = await ws.delete_object_with_result("docs", "a.txt")
            assert created.delete_marker_created and created.delete_marker_version_id == V3
            assert "VersionId" not in received[-1]
            removed = await ws.delete_object_with_result("docs", "a.txt", version_id=V1)
            assert removed.promoted_version_id == V2 and received[-1]["VersionId"] == V1
            assert await ws.delete_object("docs", "a.txt") is True

            restored = await ws.restore_version("docs", "a.txt", V1)
            assert received[-1]["Operation"] == "ObjectVersionRestore" and received[-1]["VersionId"] == V1
            assert restored.version_id == V3 and restored.source_version_id == V1


# ------------------------------------------------------------------------------------------- live

SKIP_REASON = live_skip_reason()
requires_node = pytest.mark.skipif(SKIP_REASON is not None, reason=SKIP_REASON or "")
requires_engine = pytest.mark.skipif(
    os.environ.get("PEPPERX_VERSIONING") != "1",
    reason="Set PEPPERX_VERSIONING=1 to run against a node with the versioning engine (S3_VERSIONING_PLAN.md V1 to V3)",
)


@pytest.fixture
def live_client() -> Iterator[PepperXClient]:
    """A synchronous client bound to the node under test."""
    with new_live_client() as instance:
        yield instance


@pytest.fixture
def live_container(live_client: PepperXClient) -> Iterator[str]:
    """A container created for the test and removed afterward."""
    name = "pyv" + uuid.uuid4().hex[:17]
    live_client.create_container(name)
    try:
        yield name
    finally:
        live_client.delete_container(name, force=True)


@requires_node
def test_live_unversioned_container(live_client: PepperXClient, live_container: str) -> None:
    """An unversioned container reports its state and lists every object as version null."""
    assert live_client.read_container_versioning(live_container) == VersioningState.UNVERSIONED
    written = live_client.write_object(live_container, "a.txt", b"one")
    assert written.version_id == NULL_VERSION_ID
    history = live_client.list_object_versions(live_container, "a.txt")
    assert [v.version_id for v in history] == [NULL_VERSION_ID]
    deleted = live_client.delete_object_with_result(live_container, "a.txt")
    assert deleted.deleted and not deleted.delete_marker_created

    retention = live_client.set_container_retention(live_container, ContainerRetention(30, 5, True))
    assert retention == ContainerRetention(30, 5, True)
    assert live_client.read_container_retention(live_container) == retention
    with pytest.raises(PepperXError):
        live_client.set_container_retention(live_container, ContainerRetention(0))


@requires_engine
@requires_node
def test_live_versioned_lifecycle(live_client: PepperXClient, live_container: str) -> None:
    """Enable, overwrite, list, read an old version, delete to a marker, undelete, and restore."""
    assert live_client.set_container_versioning(live_container, VersioningState.ENABLED) == VersioningState.ENABLED
    container = live_client.read_container(live_container)
    assert container is not None and container.versioning_state == VersioningState.ENABLED

    first = live_client.write_object(live_container, "doc.txt", b"one", content_type="text/plain")
    second = live_client.write_object(live_container, "doc.txt", b"two", content_type="text/plain")
    assert first.version_id != NULL_VERSION_ID and second.version_id != first.version_id

    history = live_client.list_object_versions(live_container, "doc.txt")
    assert [v.version_id for v in history] == [second.version_id, first.version_id]
    assert history[0].is_latest and not history[1].is_latest

    old = live_client.read_object(live_container, "doc.txt", version_id=first.version_id)
    assert old is not None and old.data == b"one" and old.version_id == first.version_id
    metadata = live_client.read_object_metadata(live_container, "doc.txt", version_id=first.version_id)
    assert metadata is not None and not metadata.is_latest

    marker = live_client.delete_object_with_result(live_container, "doc.txt")
    assert marker.delete_marker_created and marker.version_id
    assert live_client.read_object(live_container, "doc.txt") is None
    with pytest.raises(MethodNotAllowedError):
        live_client.read_object(live_container, "doc.txt", version_id=marker.version_id)

    undeleted = live_client.delete_object_with_result(live_container, "doc.txt", version_id=marker.version_id)
    assert undeleted.is_delete_marker
    current = live_client.read_object(live_container, "doc.txt")
    assert current is not None and current.data == b"two"

    restored = live_client.restore_version(live_container, "doc.txt", first.version_id)
    assert restored.source_version_id == first.version_id
    current = live_client.read_object(live_container, "doc.txt")
    assert current is not None and current.data == b"one" and current.version_id == restored.version_id

    with pytest.raises(NoSuchVersionError):
        live_client.read_object(live_container, "doc.txt", version_id="0" * 32)
    with pytest.raises(InvalidVersioningTransitionError):
        live_client.set_container_versioning(live_container, VersioningState.UNVERSIONED)
    assert live_client.set_container_versioning(live_container, VersioningState.SUSPENDED) == VersioningState.SUSPENDED


@requires_engine
@requires_node
def test_live_structured_version_reads_envelope(live_client: PepperXClient, live_container: str) -> None:
    """A hash written twice keeps its first value as a noncurrent version, read by ID as its envelope."""
    live_client.set_container_versioning(live_container, VersioningState.ENABLED)
    live_client.write_value(live_container, "user:42", HashValue(fields={"name": "Ada"}))
    live_client.write_value(live_container, "user:42", HashValue(fields={"name": "Ada Lovelace"}))

    # The version IDs come from the listing: newest first, the first write now noncurrent.
    history = live_client.list_object_versions(live_container, "user:42")
    assert len(history) == 2 and history[0].is_latest and not history[1].is_latest
    first = history[1]
    assert first.version_id != NULL_VERSION_ID and first.version_id != history[0].version_id
    assert first.value_type == ValueType.HASH

    old = live_client.read_object(live_container, "user:42", version_id=first.version_id)
    assert old is not None and old.version_id == first.version_id
    assert old.value_type == ValueType.HASH
    assert (old.content_type or "").startswith("application/vnd.pepperx.value+json")
    envelope = ValueEnvelope.parse(old.data)
    assert isinstance(envelope, HashValue) and envelope.fields == {"name": "Ada"}

    current = live_client.read_object(live_container, "user:42")
    assert current is not None
    current_envelope = ValueEnvelope.parse(current.data)
    assert isinstance(current_envelope, HashValue) and current_envelope.fields == {"name": "Ada Lovelace"}


@requires_engine
@requires_node
async def test_live_websocket_versioning(live_client: PepperXClient, live_container: str) -> None:
    """The WebSocket client enables versioning, lists a key's history, and restores a version."""
    async with live_ws() as ws:
        assert await ws.set_container_versioning(live_container, VersioningState.ENABLED) == VersioningState.ENABLED
        first = await ws.write_object(live_container, "w.txt", b"one")
        await ws.write_object(live_container, "w.txt", b"two")
        history = await ws.list_object_versions(live_container, "w.txt")
        assert len(history) == 2 and history[-1].version_id == first.version_id
        assert await ws.read_object(live_container, "w.txt", version_id=first.version_id) == b"one"
        restored = await ws.restore_version(live_container, "w.txt", first.version_id)
        assert await ws.read_object(live_container, "w.txt") == b"one"
        deleted = await ws.delete_object_with_result(live_container, "w.txt")
        assert deleted.delete_marker_created and deleted.version_id != restored.version_id
