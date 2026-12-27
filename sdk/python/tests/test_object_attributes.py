"""Object attributes (user metadata, content headers, checksums) and conditional requests (S24).

The unit tests need no node: they load the contract fixtures in ``sdk/fixtures/objects``, answer REST requests from
them through ``httpx.MockTransport``, and answer WebSocket requests from an in-process server. The live tests run
against ``PEPPERX_URL`` and ``PEPPERX_WS_URL`` and skip when no node answers (see ``live.py``); the per-version test
also needs ``PEPPERX_VERSIONING=1``.
"""

from __future__ import annotations

import base64
import gzip
import json
import os
import uuid
from collections.abc import AsyncIterator, Iterator
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Callable

import httpx
import pytest
import websockets
from live import async_live_client, live_client, live_skip_reason, live_ws

from pepperx import (
    ApiError,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    ChecksumAlgorithm,
    ChecksumType,
    ConditionalWriteConflictError,
    FileAttributes,
    NoSuchVersionError,
    ObjectMetadata,
    ObjectWriteResult,
    PepperXClient,
    PepperXError,
    PreconditionFailedError,
    VersioningState,
    create_error,
)

FIXTURES = Path(__file__).resolve().parents[2] / "fixtures" / "objects"
ETAG = '"ccddd5b3b30a96131e643da414673113"'

Handler = Callable[[httpx.Request], httpx.Response]


def fixture(name: str) -> Any:
    """Load one contract fixture."""
    return json.loads((FIXTURES / name).read_text(encoding="utf-8"))


def exchange(name: str) -> httpx.Response:
    """A response built from a recorded ``{StatusCode, Headers, BodyText|Body}`` exchange."""
    recorded = fixture(name)
    headers = {k: v for k, v in recorded.get("Headers", {}).items() if k.lower() != "content-length"}
    if "Body" in recorded:
        content = json.dumps(recorded["Body"]).encode("utf-8")
    else:
        content = (recorded.get("BodyText") or "").encode("utf-8")
    return httpx.Response(recorded["StatusCode"], headers=headers, content=content)


def rest_client(handler: Handler) -> PepperXClient:
    """A REST client whose transport is ``handler``."""
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_rest_client(handler: Handler) -> AsyncPepperXClient:
    """An asynchronous REST client whose transport is ``handler``."""
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def write_result(request: httpx.Request) -> httpx.Response:
    """A ``201`` write result."""
    return httpx.Response(201, json={"Key": "report.pdf", "SizeBytes": 9, "VersionId": "null"})


# ------------------------------------------------------------------------------------------- models


def test_metadata_fixtures_parse_every_attribute() -> None:
    attributes = ObjectMetadata.from_wire(fixture("metadata-attributes.json"))
    assert attributes.user_metadata == {"mtime": "1765530000", "owner": "ada"}
    assert attributes.content_disposition == 'attachment; filename="q4.pdf"'
    assert attributes.content_encoding is None
    assert attributes.content_language == "en-US"
    assert attributes.cache_control == "max-age=3600"
    assert attributes.expires_header == "Thu, 31 Dec 2026 23:59:59 GMT"
    assert attributes.expires_utc is None, "ExpiresHeader is not the object's expiry"
    assert attributes.checksum_algorithm == ChecksumAlgorithm.CRC64NVME
    assert attributes.checksum_value == "B3VxqOi6MiI="
    assert attributes.checksum_type == ChecksumType.FULL_OBJECT
    assert attributes.part_count is None and attributes.etag is None

    multipart = ObjectMetadata.from_wire(fixture("metadata-multipart.json"))
    assert multipart.user_metadata == {"camera": "front"}
    assert multipart.checksum_algorithm == ChecksumAlgorithm.CRC32 and multipart.checksum_value == "4fn9rQ==-2"
    assert multipart.checksum_type == ChecksumType.COMPOSITE and multipart.part_count == 2
    assert multipart.etag == "30dcfd3901d1c613b7fb532281748544-2"
    assert multipart.content_disposition is None and multipart.cache_control is None

    non_ascii = ObjectMetadata.from_wire(fixture("metadata-non-ascii.json"))
    assert non_ascii.user_metadata == {"note": "café"} and non_ascii.content_disposition == "inline"


def test_checksum_enums_tolerate_unknown_values() -> None:
    parsed = ObjectMetadata.from_wire({"ChecksumAlgorithm": "crc32c", "ChecksumType": "SomethingNew"})
    assert parsed.checksum_algorithm == ChecksumAlgorithm.CRC32C
    assert parsed.checksum_type == "SomethingNew"
    legacy = ObjectMetadata.from_wire({"Key": "k"})
    assert legacy.user_metadata == {} and legacy.checksum_algorithm is None and legacy.part_count is None


def test_file_attributes_parse() -> None:
    metadata = ObjectMetadata.from_wire(fixture("metadata-file-attributes.json"))
    attributes = metadata.file_attributes
    assert attributes is not None
    assert attributes.object_id == 4182 and attributes.kind == "File" and attributes.mode == "0644"
    assert attributes.uid == 1000 and attributes.gid == 1000 and attributes.link_count == 1
    assert attributes.birth_utc == datetime(2026, 12, 22, 8, 0, 11, tzinfo=timezone.utc)
    assert attributes.modified_utc is not None and attributes.accessed_utc is not None
    assert attributes.changed_utc is not None
    assert attributes.change_counter == 43 and attributes.dos_attributes == ["Archive"]
    assert ObjectMetadata.from_wire(fixture("metadata-attributes.json")).file_attributes is None


def test_file_attributes_to_wire_sends_only_fields_set() -> None:
    modified = datetime(2026, 12, 23, 10, 0, 0, tzinfo=timezone.utc)
    assert FileAttributes(mode="0640", gid=2000, modified_utc=modified).to_wire() == {
        "Mode": "0640",
        "Gid": 2000,
        "ModifiedUtc": "2026-12-23T10:00:00Z",
    }
    assert FileAttributes(dos_attributes=[]).to_wire() == {"DosAttributes": []}


def test_write_result_carries_file_attributes() -> None:
    block = {"ObjectId": 4182, "Mode": "0640", "LinkCount": 2}
    wire = {"ExtentId": "ext_1", "Key": "k", "FileAttributes": block}
    attributes = ObjectWriteResult.from_wire(wire).file_attributes
    assert attributes is not None and (attributes.object_id, attributes.mode, attributes.link_count) == (4182, "0640", 2)
    assert ObjectWriteResult.from_wire({"ExtentId": "ext_1", "Key": "k"}).file_attributes is None


def test_precondition_failed_is_typed() -> None:
    error = create_error(ApiError.PRECONDITION_FAILED, 412, "no")
    assert isinstance(error, PreconditionFailedError) and isinstance(error, PepperXError)
    assert error.error_type == ApiError.PRECONDITION_FAILED and error.status_code == 412
    conflict = ConditionalWriteConflictError(ApiError.CONFLICT, 409, "race")
    assert isinstance(conflict, PepperXError) and conflict.error_type == ApiError.CONFLICT


# ------------------------------------------------------------------------------------------- REST reads


def test_rest_read_decodes_rfc2047_user_metadata() -> None:
    with rest_client(lambda request: exchange("read-rfc2047.json")) as client:
        read = client.read_object("fixtures", "accent")
    assert read is not None
    assert read.user_metadata == {
        "title": "café ☕ 東京",
        "q": "café au lait",
        "split": "café ☕",
        "bad": "=?UTF-8?B?not base64!?=",
        "plain": "ascii ok",
    }


def test_rest_read_carries_attributes() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return exchange("read-attributes.json")

    with rest_client(handler) as client:
        read = client.read_object("fixtures", "report.pdf")
    assert read is not None and not read.not_modified
    assert read.data == b"pdf-bytes" and read.content_type == "application/pdf"
    assert read.user_metadata == {"mtime": "1765530000", "owner": "ada"}
    assert read.content_disposition == 'attachment; filename="q4.pdf"'
    assert read.content_language == "en-US" and read.cache_control == "max-age=3600"
    assert read.expires_header == "Thu, 31 Dec 2026 23:59:59 GMT" and read.content_encoding is None
    assert read.etag == ETAG and read.version_id == "null"
    assert "if-none-match" not in seen[0].headers and "if-match" not in seen[0].headers


def test_rest_conditional_read_headers_and_not_modified() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return exchange("read-not-modified.json")

    since = datetime(2026, 12, 13, 2, 26, 1, tzinfo=timezone.utc)
    with rest_client(handler) as client:
        read = client.read_object("fixtures", "report.pdf", if_none_match=ETAG, if_modified_since=since)
        assert read is not None and read.not_modified
        assert read.data == b"" and read.etag == ETAG and read.version_id == "null"
        assert read.last_modified_utc == since
        assert seen[-1].headers["if-none-match"] == ETAG
        assert seen[-1].headers["if-modified-since"] == "Sun, 13 Dec 2026 02:26:01 GMT"

        # A naive datetime is UTC; an aware one is converted.
        client.read_object(
            "fixtures",
            "report.pdf",
            if_match="ccddd5b3b30a96131e643da414673113",
            if_unmodified_since=datetime(2026, 12, 13, 3, 26, 1, tzinfo=timezone(timedelta(hours=1))),
        )
        assert seen[-1].headers["if-match"] == "ccddd5b3b30a96131e643da414673113"
        assert seen[-1].headers["if-unmodified-since"] == "Sun, 13 Dec 2026 02:26:01 GMT"
        client.read_object("fixtures", "report.pdf", if_modified_since=datetime(2026, 12, 13, 2, 26, 1))
        assert seen[-1].headers["if-modified-since"] == "Sun, 13 Dec 2026 02:26:01 GMT"


def test_rest_conditional_read_failures() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.params["key"] == "missing":
            return httpx.Response(404, json={"Error": "NotFound", "Message": "no", "StatusCode": 404})
        if request.url.params["key"] == "bare":
            return httpx.Response(412)
        return exchange("read-precondition-failed.json")

    with rest_client(handler) as client:
        with pytest.raises(PreconditionFailedError) as caught:
            client.read_object("fixtures", "report.pdf", if_match='"other"')
        assert caught.value.status_code == 412 and caught.value.error_type == ApiError.PRECONDITION_FAILED
        assert "If-Match" in caught.value.message
        with pytest.raises(PreconditionFailedError):
            client.read_object("fixtures", "bare", if_match='"other"')  # the status alone maps to the typed error
        assert client.read_object("fixtures", "missing", if_match='"other"') is None


class _StreamingTransport(httpx.BaseTransport, httpx.AsyncBaseTransport):
    """Answers with a body that has not been read yet, as a network transport does (MockTransport pre-reads)."""

    def __init__(self, body: bytes, encoding: str) -> None:
        self.body = body
        self.encoding = encoding

    def _response(self) -> httpx.Response:
        headers = {"content-type": "text/plain", "content-encoding": self.encoding, "x-pepperx-value-type": "String"}
        return httpx.Response(200, headers=headers, stream=httpx.ByteStream(self.body))

    def handle_request(self, request: httpx.Request) -> httpx.Response:
        return self._response()

    async def handle_async_request(self, request: httpx.Request) -> httpx.Response:
        return self._response()


@pytest.mark.parametrize(
    ("body", "encoding"),
    [(b"not gzip at all", "gzip"), (gzip.compress(b"real gzip"), "gzip"), (b"plain", "identity"), (b"x", "br")],
)
async def test_rest_reads_return_stored_bytes_without_decoding(body: bytes, encoding: str) -> None:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=_StreamingTransport(body, encoding))
    with client:
        read = client.read_object("c", "k")
        assert read is not None and read.data == body and read.content_encoding == encoding
        value = client.read_value("c", "k")
        assert value is not None and value.data == body
    async_client = AsyncPepperXClient("http://test")
    async_client._http = httpx.AsyncClient(base_url="http://test", transport=_StreamingTransport(body, encoding))
    async with async_client:
        read = await async_client.read_object("c", "k")
        assert read is not None and read.data == body


# ------------------------------------------------------------------------------------------- REST writes


def test_rest_write_sends_attributes_and_conditions_as_headers() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return write_result(request)

    with rest_client(handler) as client:
        client.write_object(
            "fixtures",
            "report.pdf",
            b"pdf-bytes",
            content_type="application/pdf",
            user_metadata={"owner": "ada", "mtime": "1765530000"},
            content_disposition='attachment; filename="q4.pdf"',
            content_encoding="identity",
            content_language="en-US",
            cache_control="max-age=3600",
            expires_header="Thu, 31 Dec 2026 23:59:59 GMT",
            if_match=ETAG,
        )
        request = seen[-1]
        assert request.method == "PUT" and request.content == b"pdf-bytes"
        assert request.headers["x-pepperx-user-owner"] == "ada"
        assert request.headers["x-pepperx-user-mtime"] == "1765530000"
        assert request.headers["content-disposition"] == 'attachment; filename="q4.pdf"'
        assert request.headers["content-encoding"] == "identity"
        assert request.headers["content-language"] == "en-US"
        assert request.headers["cache-control"] == "max-age=3600"
        assert request.headers["expires"] == "Thu, 31 Dec 2026 23:59:59 GMT"
        assert request.headers["if-match"] == ETAG and "if-none-match" not in request.headers

        client.write_object_stream("fixtures", "lock", iter([b"a", b"b"]), if_none_match="*", user_metadata={"o": "1"})
        assert seen[-1].method == "PUT" and seen[-1].headers["if-none-match"] == "*"
        assert seen[-1].headers["x-pepperx-user-o"] == "1" and "nooverwrite" not in str(seen[-1].url)

        client.write_object("fixtures", "plain", b"v")
        assert not any(h.startswith("x-pepperx-user-") for h in seen[-1].headers)
        assert "if-match" not in seen[-1].headers and "content-disposition" not in seen[-1].headers


def test_rest_write_with_a_non_ascii_value_posts_json() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return write_result(request)

    with rest_client(handler) as client:
        client.write_object(
            "fixtures",
            "json1",
            b"{}",
            content_type="application/json",
            labels=["a"],
            tags={"t": "1"},
            metadata_object={"m": 1},
            ttl_seconds=60,
            user_metadata={"note": "café"},
            content_disposition="inline",
            if_none_match="*",
        )
        request = seen[-1]
        assert request.method == "POST" and request.url.path == "/v1.0/containers/fixtures/object"
        assert request.url.params["key"] == "json1"
        assert request.headers["if-none-match"] == "*"
        body = json.loads(request.content)
        assert body == {
            "ContentType": "application/json",
            "DataBase64": base64.b64encode(b"{}").decode(),
            "NoOverwrite": False,
            "Labels": ["a"],
            "Tags": {"t": "1"},
            "Object": {"m": 1},
            "TtlSeconds": 60,
            "UserMetadata": {"note": "café"},
            "ContentDisposition": "inline",
        }

        # A stream is buffered for the JSON form; a non-ASCII content header also switches.
        client.write_object_stream(
            "fixtures", "s", iter([b"ab", b"cd"]), content_disposition="inline; ü", no_overwrite=True
        )
        body = json.loads(seen[-1].content)
        assert seen[-1].method == "POST" and base64.b64decode(body["DataBase64"]) == b"abcd"
        assert body["ContentDisposition"] == "inline; ü" and body["NoOverwrite"] is True
        assert "nooverwrite" not in str(seen[-1].url)


def test_rest_write_conditions_are_validated_locally() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return write_result(request)

    with rest_client(handler) as client:
        with pytest.raises(ValueError):
            client.write_object("c", "k", b"v", if_none_match=ETAG)  # the server answers 501 for an ETag
        with pytest.raises(ValueError):
            client.write_object("c", "k", b"v", no_overwrite=True, if_none_match="*")
        with pytest.raises(ValueError):
            client.write_object("c", "k", b"v", no_overwrite=True, if_match=ETAG)
        with pytest.raises(ValueError):
            client.write_object("c", "k", b"v", if_match="")
    assert seen == []


@pytest.mark.parametrize(
    ("name", "conditions", "expected", "error_type"),
    [
        (
            "write-precondition-failed.json",
            {"if_none_match": "*"},
            PreconditionFailedError,
            ApiError.PRECONDITION_FAILED,
        ),
        ("write-conflict.json", {"if_match": ETAG}, ConditionalWriteConflictError, ApiError.CONFLICT),
        ("write-conflict.json", {"if_none_match": "*"}, ConditionalWriteConflictError, ApiError.CONFLICT),
        ("write-conflict.json", {}, PepperXError, ApiError.CONFLICT),
        ("write-conflict.json", {"no_overwrite": True}, PepperXError, ApiError.CONFLICT),
        ("write-if-match-missing.json", {"if_match": ETAG}, PepperXError, ApiError.NOT_FOUND),
        ("write-if-none-match-etag.json", {}, PepperXError, ApiError.NOT_IMPLEMENTED),
    ],
)
async def test_rest_write_errors_are_typed(
    name: str, conditions: dict[str, Any], expected: type[PepperXError], error_type: ApiError
) -> None:
    with rest_client(lambda request: exchange(name)) as client:
        with pytest.raises(PepperXError) as caught:
            client.write_object("fixtures", "report.pdf", b"v", **conditions)
    assert type(caught.value) is expected and caught.value.error_type == error_type
    assert caught.value.status_code == fixture(name)["StatusCode"]

    async with async_rest_client(lambda request: exchange(name)) as client:
        with pytest.raises(PepperXError) as caught_async:
            await client.write_object("fixtures", "report.pdf", b"v", **conditions)
    assert type(caught_async.value) is expected


async def test_async_rest_attributes_and_conditions() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.method == "GET":
            return exchange("read-not-modified.json" if "if-none-match" in request.headers else "read-attributes.json")
        return write_result(request)

    async with async_rest_client(handler) as client:
        await client.write_object("fixtures", "report.pdf", b"v", user_metadata={"owner": "ada"}, if_match=ETAG)
        assert seen[-1].method == "PUT" and seen[-1].headers["x-pepperx-user-owner"] == "ada"
        assert seen[-1].headers["if-match"] == ETAG
        await client.write_object("fixtures", "report.pdf", b"v", expires_header="jamais é")
        assert seen[-1].method == "POST" and json.loads(seen[-1].content)["ExpiresHeader"] == "jamais é"
        read = await client.read_object("fixtures", "report.pdf")
        assert read is not None and read.user_metadata["owner"] == "ada" and not read.not_modified
        cached = await client.read_object("fixtures", "report.pdf", if_none_match=ETAG)
        assert cached is not None and cached.not_modified and cached.data == b""
        with pytest.raises(ValueError):
            await client.write_object("fixtures", "report.pdf", b"v", if_none_match='"x"')


def test_update_object_metadata_sends_file_attributes() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"Key": "report.pdf", "VersionId": "null"})

    with rest_client(handler) as client:
        client.update_object_metadata("fixtures", "report.pdf", file_attributes=FileAttributes(mode="0640", uid=1001))
        body = json.loads(seen[-1].content)
        assert seen[-1].method == "PUT" and seen[-1].url.path.endswith("/object/metadata")
        assert body["FileAttributes"] == {"Mode": "0640", "Uid": 1001}
        assert "Labels" not in body
        client.update_object_metadata(
            "fixtures",
            "report.pdf",
            file_attributes={"mode": "0600", "Gid": 7, "DosAttributes": ["Hidden"], "uid": None},
        )
        assert json.loads(seen[-1].content)["FileAttributes"] == {"Mode": "0600", "Gid": 7, "DosAttributes": ["Hidden"]}
        client.update_object_metadata("fixtures", "report.pdf", labels=["a"])
        assert "FileAttributes" not in json.loads(seen[-1].content)


async def test_async_update_object_metadata_sends_file_attributes() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"Key": "report.pdf", "VersionId": "null"})

    async with async_rest_client(handler) as client:
        await client.update_object_metadata("fixtures", "report.pdf", file_attributes={"Mode": "0755"})
        assert json.loads(seen[-1].content)["FileAttributes"] == {"Mode": "0755"}


# ------------------------------------------------------------------------------------------- WebSockets


async def test_websocket_attributes_and_no_conditions() -> None:
    received: list[dict[str, Any]] = []

    async def serve(socket: Any) -> None:
        async for message in socket:
            request = json.loads(message)
            received.append(request)
            if request["Operation"] == "ObjectRead":
                reply = dict(fixture("ws-read-attributes.json"), RequestId=request["RequestId"])
            else:
                reply = {"RequestId": request["RequestId"], "Success": True, "StatusCode": 201, "Result": {}}
            await socket.send(json.dumps(reply))

    async with websockets.serve(serve, "127.0.0.1", 0) as server:
        port = list(server.sockets)[0].getsockname()[1]
        async with AsyncPepperXWebsocketClient(f"ws://127.0.0.1:{port}/") as ws:
            read = await ws.read_object_result("c", "ws.txt")
            assert read is not None and read.data == b"ws-bytes" and read.content_type == "text/plain"
            assert read.user_metadata == {"origin": "ws", "note": "café"}
            assert read.content_disposition == 'inline; filename="ws.txt"' and read.content_encoding == "identity"
            assert read.content_language == "de" and read.cache_control == "no-store"
            assert read.expires_header == "Fri, 01 Jan 2027 00:00:00 GMT" and read.version_id == "null"
            assert not read.not_modified

            await ws.write_object(
                "c",
                "ws.txt",
                b"ws-bytes",
                user_metadata={"note": "café"},
                content_disposition="inline",
                content_encoding="identity",
                content_language="de",
                cache_control="no-store",
                expires_header="Fri, 01 Jan 2027 00:00:00 GMT",
            )
            body = received[-1]["Body"]
            assert body["UserMetadata"] == {"note": "café"} and body["ContentDisposition"] == "inline"
            assert body["ContentEncoding"] == "identity" and body["ContentLanguage"] == "de"
            assert body["CacheControl"] == "no-store" and body["ExpiresHeader"] == "Fri, 01 Jan 2027 00:00:00 GMT"
            sent = len(received)
            with pytest.raises(ValueError):
                await ws.write_object("c", "ws.txt", b"v", if_match=ETAG)
            with pytest.raises(ValueError):
                await ws.write_object("c", "ws.txt", b"v", if_none_match="*")
            assert len(received) == sent, "a refused write sends nothing"


async def test_websocket_update_object_metadata() -> None:
    received: list[dict[str, Any]] = []

    async def serve(socket: Any) -> None:
        async for message in socket:
            request = json.loads(message)
            received.append(request)
            if request.get("Key") == "missing":
                reply = {
                    "RequestId": request["RequestId"],
                    "Success": False,
                    "StatusCode": 404,
                    "Error": {"Error": "NoSuchVersion", "Message": "No such version."},
                }
            else:
                reply = dict(fixture("ws-update-metadata.json"), RequestId=request["RequestId"])
            await socket.send(json.dumps(reply))

    async with websockets.serve(serve, "127.0.0.1", 0) as server:
        port = list(server.sockets)[0].getsockname()[1]
        async with AsyncPepperXWebsocketClient(f"ws://127.0.0.1:{port}/") as ws:
            result = await ws.update_object_metadata(
                "c",
                "report.pdf",
                labels=["final"],
                tags={"owner": "ops"},
                metadata_object={"pages": 3},
                file_attributes=FileAttributes(mode="0640", gid=2000, dos_attributes=["ReadOnly"]),
            )
            sent = received[-1]
            assert sent["Operation"] == "ObjectUpdateMetadata" and sent["Container"] == "c"
            assert sent["Key"] == "report.pdf" and "VersionId" not in sent and "KeyBase64" not in sent
            assert sent["Body"] == {
                "ClearObject": False,
                "Labels": ["final"],
                "Tags": {"owner": "ops"},
                "Object": {"pages": 3},
                "FileAttributes": {"Mode": "0640", "Gid": 2000, "DosAttributes": ["ReadOnly"]},
            }
            assert result.key == "report.pdf" and result.extent_id == "ext_mxm1q2r3_9hTxuX7phRJ"
            assert result.replaced and result.version == 9 and result.version_id == "null"

            await ws.update_object_metadata("c", b"\xff\x00A", tags={}, clear_object=True, version_id="v1")
            sent = received[-1]
            assert "Key" not in sent and sent["KeyBase64"] == "/wBB" and sent["VersionId"] == "v1"
            assert sent["Body"] == {"ClearObject": True, "Tags": {}}

            with pytest.raises(NoSuchVersionError):
                await ws.update_object_metadata("c", "missing", labels=[], version_id="v9")


# ------------------------------------------------------------------------------------------- live

SKIP_REASON = live_skip_reason()
requires_node = pytest.mark.skipif(SKIP_REASON is not None, reason=SKIP_REASON or "")
requires_engine = pytest.mark.skipif(
    os.environ.get("PEPPERX_VERSIONING") != "1", reason="set PEPPERX_VERSIONING=1 to run against the versioning engine"
)


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with live_client() as instance:
        yield instance


@pytest.fixture
def container(client: PepperXClient) -> Iterator[str]:
    name = "pyattr" + uuid.uuid4().hex[:14]
    client.create_container(name)
    try:
        yield name
    finally:
        client.delete_container(name, force=True)


@pytest.fixture
async def async_client() -> AsyncIterator[AsyncPepperXClient]:
    async with async_live_client() as instance:
        yield instance


@requires_node
def test_live_attributes_round_trip_over_rest(client: PepperXClient, container: str) -> None:
    client.write_object(
        container,
        "report.pdf",
        b"pdf-bytes",
        content_type="application/pdf",
        user_metadata={"Owner": "ada", "mtime": "1765530000"},
        content_disposition='attachment; filename="q4.pdf"',
        content_language="en-US",
        cache_control="max-age=3600",
        expires_header="Thu, 31 Dec 2026 23:59:59 GMT",
    )
    read = client.read_object(container, "report.pdf")
    assert read is not None and read.data == b"pdf-bytes" and not read.not_modified
    assert read.user_metadata == {"owner": "ada", "mtime": "1765530000"}, "names are stored lowercase"
    assert read.content_disposition == 'attachment; filename="q4.pdf"'
    assert read.content_language == "en-US" and read.cache_control == "max-age=3600"
    assert read.expires_header == "Thu, 31 Dec 2026 23:59:59 GMT" and read.expires_utc is None

    meta = client.read_object_metadata(container, "report.pdf")
    assert meta is not None and meta.user_metadata == {"owner": "ada", "mtime": "1765530000"}
    assert meta.content_disposition == 'attachment; filename="q4.pdf"' and meta.expires_header == read.expires_header
    assert meta.checksum_algorithm == ChecksumAlgorithm.CRC64NVME and meta.checksum_type == ChecksumType.FULL_OBJECT
    assert meta.checksum_value and meta.part_count is None

    # A write replaces them; a metadata update keeps them.
    client.update_object_metadata(container, "report.pdf", labels=["kept"])
    kept = client.read_object_metadata(container, "report.pdf")
    assert kept is not None and kept.user_metadata["owner"] == "ada"
    client.write_object(container, "report.pdf", b"v2")
    replaced = client.read_object_metadata(container, "report.pdf")
    assert replaced is not None and replaced.user_metadata == {} and replaced.content_disposition is None


@requires_node
def test_live_non_ascii_value_uses_json_and_survives(client: PepperXClient, container: str) -> None:
    client.write_object(container, "json1", b"{}", user_metadata={"note": "café"}, content_disposition="inline")
    meta = client.read_object_metadata(container, "json1")
    assert meta is not None and meta.user_metadata == {"note": "café"} and meta.content_disposition == "inline"
    read = client.read_object(container, "json1")
    assert read is not None and read.data == b"{}"
    # REST GET sends the non-ASCII value RFC 2047 encoded; the client decodes it.
    assert read.user_metadata["note"] == "café"


@requires_node
def test_live_stored_content_encoding_is_not_decoded(client: PepperXClient, container: str) -> None:
    real_gzip = gzip.compress(b"compressed by the writer")
    cases = {"identity": (b"identity body", "identity"), "gz": (real_gzip, "gzip"), "fake": (b"not gzip", "gzip")}
    for key, (body, encoding) in cases.items():
        client.write_object(container, key, body, content_type="application/octet-stream", content_encoding=encoding)
        read = client.read_object(container, key)
        assert read is not None and read.data == body and read.content_encoding == encoding, key
        value = client.read_value(container, key)
        assert value is not None and value.data == body, key


@requires_node
def test_live_conditional_writes(client: PepperXClient, container: str) -> None:
    client.write_object(container, "lock", b"owner-1", if_none_match="*")
    with pytest.raises(PreconditionFailedError) as caught:
        client.write_object(container, "lock", b"owner-2", if_none_match="*")
    assert caught.value.status_code == 412 and isinstance(caught.value, PepperXError)

    current = client.read_object(container, "lock")
    assert current is not None and current.etag
    client.write_object(container, "lock", b"owner-1 renewed", if_match=current.etag)
    with pytest.raises(PreconditionFailedError):
        client.write_object(container, "lock", b"stale", if_match=current.etag)
    unquoted = client.read_object(container, "lock")
    assert unquoted is not None and unquoted.data == b"owner-1 renewed" and unquoted.etag
    client.write_object(container, "lock", b"swapped", if_match=unquoted.etag.strip('"'))  # quotes are optional
    client.write_object(container, "lock", b"any", if_match="*")

    with pytest.raises(PepperXError) as missing:
        client.write_object(container, "absent", b"v", if_match=current.etag)
    assert missing.value.error_type == ApiError.NOT_FOUND and missing.value.status_code == 404
    assert client.read_object(container, "absent") is None

    # The JSON form carries the conditions too.
    with pytest.raises(PreconditionFailedError):
        client.write_object(container, "lock", b"v", if_none_match="*", user_metadata={"note": "ü"})


@requires_node
def test_live_conditional_reads(client: PepperXClient, container: str) -> None:
    client.write_object(container, "doc", b"body", content_type="text/plain")
    read = client.read_object(container, "doc")
    assert read is not None and read.etag and read.last_modified_utc

    cached = client.read_object(container, "doc", if_none_match=read.etag)
    assert cached is not None and cached.not_modified and cached.data == b""
    assert cached.etag == read.etag and cached.last_modified_utc == read.last_modified_utc and cached.version_id
    since = client.read_object(container, "doc", if_modified_since=read.last_modified_utc)
    assert since is not None and since.not_modified
    changed = client.read_object(container, "doc", if_none_match='"0123456789abcdef0123456789abcdef"')
    assert changed is not None and not changed.not_modified and changed.data == b"body"
    older = client.read_object(container, "doc", if_modified_since=read.last_modified_utc - timedelta(hours=1))
    assert older is not None and not older.not_modified

    with pytest.raises(PreconditionFailedError):
        client.read_object(container, "doc", if_match='"0123456789abcdef0123456789abcdef"')
    with pytest.raises(PreconditionFailedError):
        client.read_object(container, "doc", if_unmodified_since=read.last_modified_utc - timedelta(hours=1))
    matched = client.read_object(container, "doc", if_match=read.etag)
    assert matched is not None and matched.data == b"body"
    assert client.read_object(container, "missing", if_none_match=read.etag) is None


@requires_node
async def test_live_async_attributes_and_conditions(async_client: AsyncPepperXClient, container: str) -> None:
    await async_client.write_object(container, "a", b"async", user_metadata={"k": "v"}, if_none_match="*")
    with pytest.raises(PreconditionFailedError):
        await async_client.write_object(container, "a", b"again", if_none_match="*")
    read = await async_client.read_object(container, "a")
    assert read is not None and read.user_metadata == {"k": "v"} and read.etag
    cached = await async_client.read_object(container, "a", if_none_match=read.etag)
    assert cached is not None and cached.not_modified


@requires_node
async def test_live_websocket_attributes(client: PepperXClient, container: str) -> None:
    async with live_ws() as ws:
        await ws.write_object(
            container,
            "ws.txt",
            b"ws-bytes",
            content_type="text/plain",
            user_metadata={"origin": "ws", "note": "café"},
            content_disposition='inline; filename="ws.txt"',
            content_encoding="identity",
            content_language="de",
            cache_control="no-store",
            expires_header="Fri, 01 Jan 2027 00:00:00 GMT",
        )
        read = await ws.read_object_result(container, "ws.txt")
        assert read is not None and read.data == b"ws-bytes"
        assert read.user_metadata == {"origin": "ws", "note": "café"}
        assert read.content_disposition == 'inline; filename="ws.txt"' and read.content_encoding == "identity"
        assert read.content_language == "de" and read.cache_control == "no-store"
        assert read.expires_header == "Fri, 01 Jan 2027 00:00:00 GMT"
        meta = await ws.read_object_metadata(container, "ws.txt")
        assert meta is not None and meta.user_metadata["note"] == "café" and meta.checksum_value
        with pytest.raises(ValueError):
            await ws.write_object(container, "ws.txt", b"v", if_none_match="*")
    rest = client.read_object_metadata(container, "ws.txt")
    assert rest is not None and rest.content_language == "de"


@requires_engine
@requires_node
def test_live_attributes_are_kept_per_version(client: PepperXClient, container: str) -> None:
    client.set_container_versioning(container, VersioningState.ENABLED)
    first = client.write_object(container, "v.txt", b"one", user_metadata={"rev": "1"}, cache_control="no-cache")
    client.write_object(container, "v.txt", b"two", user_metadata={"rev": "2"})
    old = client.read_object(container, "v.txt", version_id=first.version_id)
    assert old is not None and old.user_metadata == {"rev": "1"} and old.cache_control == "no-cache"
    old_meta = client.read_object_metadata(container, "v.txt", version_id=first.version_id)
    assert old_meta is not None and old_meta.user_metadata == {"rev": "1"}
    current = client.read_object_metadata(container, "v.txt")
    assert current is not None and current.user_metadata == {"rev": "2"} and current.cache_control is None
    client.restore_version(container, "v.txt", first.version_id)
    restored = client.read_object_metadata(container, "v.txt")
    assert restored is not None and restored.user_metadata == {"rev": "1"} and restored.cache_control == "no-cache"


def test_websocket_read_result_carries_etag_and_file_attributes() -> None:
    """FP4.7: a WebSocket ObjectRead result carries the ETag (quoted here, as REST sends it) and the file attributes."""
    from pepperx.websocket import _ws_read_result

    result = _ws_read_result(
        {
            "DataBase64": base64.b64encode(b"abc").decode("ascii"),
            "Result": {
                "Etag": "000000000000004e0000000000000007-0",
                "FileAttributes": {"ObjectId": 78, "Mode": "0755", "LinkCount": 2, "ChangeCounter": 7},
            },
        }
    )
    assert result.data == b"abc"
    assert result.etag == '"000000000000004e0000000000000007-0"'
    assert result.file_attributes is not None
    assert result.file_attributes.object_id == 78
    assert result.file_attributes.mode == "0755"
    assert result.file_attributes.link_count == 2
    assert _ws_read_result({"Result": {}}).file_attributes is None
