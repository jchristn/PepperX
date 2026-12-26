"""Tests for the node filesystem API in the Python SDK (``/v1.0/containers/{container}/fs``).

The tests need no node: they answer from ``sdk/fixtures/files/filesystem.json`` over an ``httpx.MockTransport`` (REST)
and a scripted WebSocket client, and check each request's method, path, query, headers, and body.
"""

from __future__ import annotations

import asyncio
import base64
import builtins
import io
import json
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Union

import httpx
import pytest

from pepperx import (
    AlreadyExistsError,
    ApiError,
    AsyncFileReader,
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    FileAttributesUpdate,
    FileEntryCreateRequest,
    FileEntryQuery,
    FileEntryReference,
    FileKind,
    FileLinkRequest,
    FileReader,
    FileRenameRequest,
    InvalidKeyError,
    InvalidKeyReason,
    IsADirectoryError,
    LockConflictError,
    NotADirectoryError,
    NotAFileError,
    PepperXClient,
    PepperXError,
    PreconditionFailedError,
    RenameCycleError,
    ShareModeConflictError,
    StaleObjectError,
    StorageJobState,
    TooManyLinksError,
    ValueType,
    WriteBufferFullError,
    create_error,
)

FIXTURE: dict[str, Any] = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "files" / "filesystem.json").read_text(encoding="utf-8")
)
ERRORS: dict[str, dict[str, Any]] = FIXTURE["errors"]

ERROR_TYPES: dict[str, type[PepperXError]] = {
    "StaleObject": StaleObjectError,
    "AlreadyExists": AlreadyExistsError,
    "NotADirectory": NotADirectoryError,
    "IsADirectory": IsADirectoryError,
    "NotAFile": NotAFileError,
    "RenameCycle": RenameCycleError,
    "NotEmpty": PepperXError,
    "LockConflict": LockConflictError,
    "InvalidKey": InvalidKeyError,
}

FS = "/v1.0/containers/shop/fs"
Body = Union[dict[str, Any], list[Any], bytes, str, None]


class Answer:
    """One scripted HTTP answer."""

    def __init__(self, status: int, body: Body = None, headers: dict[str, str] | None = None) -> None:
        self.status = status
        self.body = body
        self.headers = dict(headers or {})


class Recorder:
    """An ``httpx`` handler that records requests and answers them in order (the last answer repeats)."""

    def __init__(self, *answers: Answer) -> None:
        self.answers = list(answers)
        self.requests: list[httpx.Request] = []

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        answer = self.answers[min(len(self.requests) - 1, len(self.answers) - 1)]
        headers = dict(answer.headers)
        if isinstance(answer.body, (dict, list)):
            content = json.dumps(answer.body).encode()
            headers.setdefault("Content-Type", "application/json")
        elif isinstance(answer.body, str):
            content = answer.body.encode()
        else:
            content = answer.body or b""
            headers.setdefault("Content-Type", "application/octet-stream")
        return httpx.Response(answer.status, content=content, headers=headers)

    def line(self, index: int = 0) -> str:
        request = self.requests[index]
        return f"{request.method} {request.url.raw_path.decode()}"

    def json(self, index: int = 0) -> Any:
        return json.loads(self.requests[index].content) if self.requests[index].content else None

    def header(self, name: str, index: int = 0) -> str | None:
        return self.requests[index].headers.get(name)


def ok(body: Body, status: int = 200, headers: dict[str, str] | None = None) -> Answer:
    return Answer(status, body, headers)


def error(code: str) -> Answer:
    body = ERRORS[code]
    return Answer(body["StatusCode"], body)


def data_answer(data: bytes, eof: bool, object_id: int = 4182, etag: str = '"c-43"', counter: int = 43) -> Answer:
    return Answer(
        200,
        data,
        {
            "x-pepperx-eof": "true" if eof else "false",
            "ETag": etag,
            "x-pepperx-change-counter": str(counter),
            "x-pepperx-object-id": str(object_id),
        },
    )


def sync_client(handler: Recorder) -> PepperXClient:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_client(handler: Recorder) -> AsyncPepperXClient:
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def entry_wire(object_id: int, name: str, size: int | None = None, kind: str = "File") -> dict[str, Any]:
    attributes = None if size is None else {"ObjectId": object_id, "Kind": kind, "SizeBytes": size, "LinkCount": 1}
    return {
        "Name": name,
        "NameBase64": None,
        "Path": name,
        "ObjectId": object_id,
        "Kind": kind,
        "Attributes": attributes,
    }


def check_file_object(actual: Any, wire: dict[str, Any]) -> None:
    assert actual.object_id == wire["ObjectId"]
    assert actual.container_name == wire["ContainerName"]
    assert actual.kind is FileKind(wire["Kind"])
    assert actual.size_bytes == wire["SizeBytes"]
    assert actual.content_type == wire["ContentType"]
    assert actual.etag == wire["ETag"]
    assert actual.version_id == wire["VersionId"]
    assert actual.symlink_target is None
    assert actual.value_type is None
    attributes = wire["FileAttributes"]
    assert actual.file_attributes is not None
    assert actual.file_attributes.mode == attributes["Mode"]
    assert actual.file_attributes.uid == attributes["Uid"]
    assert actual.file_attributes.gid == attributes["Gid"]
    assert actual.file_attributes.link_count == attributes["LinkCount"]
    assert actual.file_attributes.change_counter == attributes["ChangeCounter"]


# ------------------------------------------------------------------------------------------ models


def test_file_object_maps_every_field() -> None:
    """Every field of the fixture's FileObject is mapped, timestamps as aware UTC datetimes."""
    handler = Recorder(ok(FIXTURE["fileObject"]))
    with sync_client(handler) as client:
        found = client.read_file_object("shop", 4182)
    assert handler.line() == f"GET {FS}/objects/4182"
    assert found is not None
    check_file_object(found, FIXTURE["fileObject"])
    assert found.file_attributes is not None
    assert found.file_attributes.birth_utc == datetime(2026, 12, 22, 8, 0, 11, tzinfo=timezone.utc)
    assert found.file_attributes.dos_attributes == ["Archive"]
    assert found.file_attributes.kind == "File"


def test_unknown_kind_and_value_type_stay_strings() -> None:
    """A kind this SDK does not know stays its string; a structured value's type is parsed."""
    wire = dict(FIXTURE["fileObject"], Kind="Socket", ValueType="Hash")
    handler = Recorder(ok(wire))
    with sync_client(handler) as client:
        found = client.read_file_object("shop", 4182)
    assert found is not None
    assert found.kind == "Socket"
    assert found.value_type is ValueType.HASH


def test_request_models_serialize_only_what_is_set() -> None:
    """Request models send PascalCase, an int mode as four octal digits, and defaults for the booleans."""
    create = FileEntryCreateRequest(name="q1.csv", mode=0o640, uid=1000)
    assert create.to_wire() == {
        "Name": "q1.csv",
        "Kind": "File",
        "Mode": "0640",
        "Uid": 1000,
        "CreateParents": False,
        "Exclusive": True,
    }
    update = FileAttributesUpdate(
        mode="0600",
        size_bytes=0,
        modified_utc=datetime(2026, 12, 23, 10, 0, 0, tzinfo=timezone.utc),
        modified_to_server_time=True,
        dos_attributes=["Hidden"],
    )
    assert update.to_wire() == {
        "Mode": "0600",
        "SizeBytes": 0,
        "ModifiedUtc": "2026-12-23T10:00:00Z",
        "DosAttributes": ["Hidden"],
        "ModifiedToServerTime": True,
    }
    assert FileAttributesUpdate().to_wire() == {}
    assert FileEntryQuery(max_results=5000, prefix="q", include_attributes=True).to_wire() == {
        "MaxResults": 1000,
        "Skip": 0,
        "Prefix": "q",
        "IncludeAttributes": True,
    }
    assert FileRenameRequest(source_parent_id=1, source_name="a", target_path="b").to_wire() == {
        "SourceParentId": 1,
        "SourceName": "a",
        "TargetPath": "b",
        "Replace": False,
    }
    assert FileLinkRequest(object_id=4182, target_parent_id=9, target_name="c.csv").to_wire() == {
        "ObjectId": 4182,
        "TargetParentId": 9,
        "TargetName": "c.csv",
    }


def test_file_kind_members() -> None:
    assert FileKind.DIRECTORY.value == "Directory"
    assert FileKind.STRUCTURED_VALUE.value == "StructuredValue"
    assert [kind.value for kind in FileKind] == [
        "File",
        "Directory",
        "Symlink",
        "StructuredValue",
        "Fifo",
        "CharacterDevice",
        "BlockDevice",
        "Socket",
    ]


# ------------------------------------------------------------------------------------------ errors


@pytest.mark.parametrize("code", sorted(ERRORS))
def test_fixture_errors_raise_their_types(code: str) -> None:
    """Every error body of the fixture raises its typed exception, a PepperXError, with the server's message."""
    handler = Recorder(error(code))
    with sync_client(handler) as client, pytest.raises(PepperXError) as raised:
        client.update_file_attributes("shop", 4182, FileAttributesUpdate(mode="0644"))
    assert type(raised.value) is ERROR_TYPES[code]
    assert raised.value.error_type is ApiError(code)
    assert raised.value.status_code == ERRORS[code]["StatusCode"]
    assert raised.value.message == ERRORS[code]["Message"]


def test_builtin_directory_errors() -> None:
    """IsADirectoryError and NotADirectoryError are also the built-ins of the same names."""
    assert issubclass(IsADirectoryError, builtins.IsADirectoryError)
    assert issubclass(NotADirectoryError, builtins.NotADirectoryError)
    handler = Recorder(error("IsADirectory"))
    with sync_client(handler) as client, pytest.raises(builtins.IsADirectoryError):
        client.read_file("shop", 77)


def test_error_context_fields() -> None:
    """StaleObject carries the object ID, LockConflict its holder, and InvalidKey its key, reason, and part."""
    stale = create_error(ApiError.STALE_OBJECT, 404, "gone", json.dumps(ERRORS["StaleObject"]))
    assert isinstance(stale, StaleObjectError)
    assert stale.object_id == 4182
    lock = create_error(ApiError.LOCK_CONFLICT, 409, "locked", json.dumps(ERRORS["LockConflict"]))
    assert isinstance(lock, LockConflictError)
    assert lock.holder is not None
    assert lock.holder.client_id == "nfs-7f3a"
    assert lock.holder.owner == "pid-4412"
    assert lock.holder.offset == 0
    assert lock.holder.length == 4096
    assert lock.holder.instance_id == "warden-a"
    assert create_error(ApiError.LOCK_CONFLICT, 409, "locked").holder is None  # type: ignore[attr-defined]
    invalid = create_error(ApiError.INVALID_KEY, 400, "bad", json.dumps(ERRORS["InvalidKey"]))
    assert isinstance(invalid, InvalidKeyError)
    assert invalid.key == "reports//q1.csv"
    assert invalid.reason is InvalidKeyReason.EMPTY_PART
    assert isinstance(create_error(ApiError.SHARE_MODE_CONFLICT, 409, "open"), ShareModeConflictError)
    assert isinstance(create_error(ApiError.TOO_MANY_LINKS, 409, "links"), TooManyLinksError)


def test_write_buffer_full_carries_retry_after() -> None:
    """A 503 WriteBufferFull raises WriteBufferFullError with the Retry-After header in seconds."""
    body = {"Error": "WriteBufferFull", "Message": "The write-back buffer is full.", "StatusCode": 503}
    handler = Recorder(Answer(503, body, {"Retry-After": "1"}))
    with sync_client(handler) as client, pytest.raises(WriteBufferFullError) as raised:
        client.write_file("shop", 4182, 0, b"x", stable=False)
    assert raised.value.retry_after == 1.0
    assert raised.value.status_code == 503
    no_header = Recorder(Answer(503, body))
    with sync_client(no_header) as client, pytest.raises(WriteBufferFullError) as raised:
        client.write_file("shop", 4182, 0, b"x")
    assert raised.value.retry_after is None


# ----------------------------------------------------------------------------------------- resolve


def test_resolve_path() -> None:
    """The path goes percent-encoded in ?path=; the resolution and its object are mapped."""
    handler = Recorder(ok(FIXTURE["resolution"]))
    with sync_client(handler) as client:
        found = client.resolve_path("shop", "reports/2026/q1 a.csv", follow_symlinks=True)
    assert handler.line() == f"GET {FS}/resolve?path=reports%2F2026%2Fq1%20a.csv&followSymlinks=true"
    assert found is not None
    assert found.path == "reports/2026/q1.csv"
    assert found.parent_id == 77
    assert found.name == "q1.csv"
    assert found.object.object_id == 4182
    assert found.object.kind is FileKind.FILE
    assert found.object.file_attributes is not None
    assert found.object.file_attributes.mode == "0644"


def test_resolve_path_bytes_and_root() -> None:
    """A path that is not UTF-8 goes as ?pathBase64=; the empty path is the root."""
    handler = Recorder(ok(FIXTURE["resolution"]))
    with sync_client(handler) as client:
        client.resolve_path("shop", b"a/\xff")
        client.resolve_path("shop")
    assert handler.line(0) == f"GET {FS}/resolve?pathBase64=YS%2F%2F"
    assert handler.line(1) == f"GET {FS}/resolve?path="


def test_resolve_path_missing_is_none_and_not_a_directory_raises() -> None:
    missing = {"Error": "NotFound", "Message": "'a/b' was not found.", "StatusCode": 404, "Context": {}}
    with sync_client(Recorder(Answer(404, missing))) as client:
        assert client.resolve_path("shop", "a/b") is None
    with sync_client(Recorder(error("NotADirectory"))) as client, pytest.raises(NotADirectoryError):
        client.resolve_path("shop", "reports/2026/q1.csv/x")


# ---------------------------------------------------------------------------------------- objects


def test_read_file_object_root_and_stale() -> None:
    """``"root"`` addresses the root folder; a StaleObject 404 reads as None."""
    handler = Recorder(ok(FIXTURE["fileObject"]), error("StaleObject"))
    with sync_client(handler) as client:
        assert client.read_file_object("shop", "root") is not None
        assert client.read_file_object("shop", 4182) is None
    assert handler.line(0) == f"GET {FS}/objects/root"


def test_object_ids_are_checked() -> None:
    with sync_client(Recorder(ok({}))) as client:
        for bad in (0, -1, "folder", True):
            with pytest.raises((ValueError, TypeError)):
                client.read_file_object("shop", bad)  # type: ignore[arg-type]


def test_update_file_attributes() -> None:
    """PATCH sends the set fields and If-Match; a failed condition raises PreconditionFailedError."""
    handler = Recorder(ok(FIXTURE["fileObject"]))
    with sync_client(handler) as client:
        updated = client.update_file_attributes(
            "shop", 4182, FileAttributesUpdate(size_bytes=0, mode=0o600), if_match='"c-43"'
        )
    assert handler.line() == f"PATCH {FS}/objects/4182"
    assert handler.json() == {"Mode": "0600", "SizeBytes": 0}
    assert handler.header("If-Match") == '"c-43"'
    check_file_object(updated, FIXTURE["fileObject"])

    failed = {"Error": "PreconditionFailed", "Message": "ETag mismatch.", "StatusCode": 412}
    without = Recorder(Answer(412, failed))
    with sync_client(without) as client, pytest.raises(PreconditionFailedError):
        client.update_file_attributes("shop", 4182, FileAttributesUpdate(uid=1))
    assert without.header("If-Match") is None
    with sync_client(Recorder(error("StaleObject"))) as client, pytest.raises(StaleObjectError):
        client.update_file_attributes("shop", 4182, FileAttributesUpdate(uid=1))


# ---------------------------------------------------------------------------------------- listing


def test_enumerate_entries() -> None:
    """The query goes in the body of the enumerate route; entries and their attributes are mapped."""
    handler = Recorder(ok(FIXTURE["fileEntryPage"]))
    with sync_client(handler) as client:
        page = client.enumerate_entries("shop", 77, FileEntryQuery(max_results=2, include_attributes=True))
    assert handler.line() == f"POST {FS}/objects/77/entries/enumerate"
    assert handler.json() == {"MaxResults": 2, "Skip": 0, "IncludeAttributes": True}
    assert page.continuation_token == "bjpxMS1zdW1tYXJ5LnBkZg"
    assert page.end_of_results is False
    assert page.records_remaining == 1
    folder, file = page.objects
    assert folder.name == "drafts"
    assert folder.kind is FileKind.DIRECTORY
    assert folder.path == "reports/2026/drafts"
    assert folder.attributes is not None
    assert folder.attributes.mode == "0755"
    assert folder.attributes.link_count == 2
    assert file.object_id == 4180
    assert file.attributes is not None
    assert file.attributes.size_bytes == 2516582
    assert file.attributes.modified_utc == datetime(2026, 12, 23, 10, 11, 40, tzinfo=timezone.utc)


def test_iterate_entries_follows_the_continuation_token() -> None:
    """Every page is read, each with the previous page's token; the caller's query is not modified."""
    handler = Recorder(ok(FIXTURE["fileEntryPage"]), ok(FIXTURE["fileEntryLastPage"]))
    query = FileEntryQuery(max_results=2, prefix="q")
    with sync_client(handler) as client:
        names = [entry.name for entry in client.iterate_entries("shop", 77, query)]
    assert names == ["drafts", "q1-summary.pdf", "q1.csv"]
    assert len(handler.requests) == 2
    assert "ContinuationToken" not in handler.json(0)
    assert handler.json(1) == {
        "MaxResults": 2,
        "Skip": 0,
        "Prefix": "q",
        "ContinuationToken": "bjpxMS1zdW1tYXJ5LnBkZg",
    }
    assert query.continuation_token is None
    assert FIXTURE["fileEntryLastPage"]["Objects"][0]["Attributes"] is None


def test_enumerate_entries_of_a_file_raises() -> None:
    with sync_client(Recorder(error("NotADirectory"))) as client, pytest.raises(NotADirectoryError):
        client.enumerate_entries("shop", 4182)


# --------------------------------------------------------------------------------------- creating


def test_create_entry() -> None:
    """POST sends the create request; the new entry is returned; an existing name raises AlreadyExistsError."""
    created = entry_wire(4182, "q1.csv", 0)
    handler = Recorder(ok(created, 201))
    with sync_client(handler) as client:
        entry = client.create_entry("shop", 77, FileEntryCreateRequest(name="q1.csv", mode="0644"))
    assert handler.line() == f"POST {FS}/objects/77/entries"
    assert handler.json() == {
        "Name": "q1.csv",
        "Kind": "File",
        "Mode": "0644",
        "CreateParents": False,
        "Exclusive": True,
    }
    assert entry.object_id == 4182
    assert entry.attributes is not None
    assert entry.attributes.size_bytes == 0

    with sync_client(Recorder(error("AlreadyExists"))) as client, pytest.raises(AlreadyExistsError) as raised:
        client.create_entry("shop", 77, FileEntryCreateRequest(name="q1.csv"))
    assert "already exists" in raised.value.message


def test_create_symlink() -> None:
    handler = Recorder(ok(entry_wire(5000, "latest", 0, "Symlink"), 201))
    with sync_client(handler) as client:
        entry = client.create_entry(
            "shop", "root", FileEntryCreateRequest(name="latest", kind=FileKind.SYMLINK, symlink_target="q1.csv")
        )
    assert handler.json()["SymlinkTarget"] == "q1.csv"
    assert handler.json()["Kind"] == "Symlink"
    assert entry.kind is FileKind.SYMLINK


def test_create_device() -> None:
    wire = entry_wire(5001, "null", 0, "CharacterDevice")
    wire["Attributes"] = {"Mode": "0666", "DeviceMajor": 1, "DeviceMinor": 3}
    handler = Recorder(ok(wire, 201))
    with sync_client(handler) as client:
        entry = client.create_entry(
            "shop",
            "root",
            FileEntryCreateRequest(name="null", kind=FileKind.CHARACTER_DEVICE, device_major=1, device_minor=3),
        )
    assert handler.json()["Kind"] == "CharacterDevice"
    assert (handler.json()["DeviceMajor"], handler.json()["DeviceMinor"]) == (1, 3)
    assert entry.kind is FileKind.CHARACTER_DEVICE
    assert entry.attributes is not None
    assert (entry.attributes.device_major, entry.attributes.device_minor) == (1, 3)


def test_create_directories() -> None:
    """mkdir -p: one non-exclusive create of the path below the root, then the folder's object."""
    folder = dict(FIXTURE["fileObject"], ObjectId=77, Kind="Directory", SizeBytes=0)
    handler = Recorder(ok(entry_wire(77, "2026", 0, "Directory"), 201), ok(folder))
    with sync_client(handler) as client:
        found = client.create_directories("shop", "/reports/2026/", mode="0750")
    assert handler.line(0) == f"POST {FS}/objects/root/entries"
    assert handler.json(0) == {
        "Path": "reports/2026",
        "Kind": "Directory",
        "Mode": "0750",
        "CreateParents": True,
        "Exclusive": False,
    }
    assert handler.line(1) == f"GET {FS}/objects/77"
    assert found.object_id == 77
    assert found.kind is FileKind.DIRECTORY


# --------------------------------------------------------------------------------------- removing


def test_remove_entry() -> None:
    """DELETE names the entry in the query; True on 204, False on 404; a full folder raises NotEmpty."""
    handler = Recorder(Answer(204))
    with sync_client(handler) as client:
        assert client.remove_entry("shop", 77, "old files", FileKind.DIRECTORY) is True
    assert handler.line() == f"DELETE {FS}/objects/77/entries?name=old%20files&expectKind=Directory"

    missing = {"Error": "NotFound", "Message": "no entry", "StatusCode": 404}
    with sync_client(Recorder(Answer(404, missing))) as client:
        assert client.remove_entry("shop", 77, "gone") is False
    binary = Recorder(Answer(204))
    with sync_client(binary) as client:
        client.remove_entry("shop", 77, b"\xfe")
    assert binary.line() == f"DELETE {FS}/objects/77/entries?nameBase64=%2Fg%3D%3D"

    with sync_client(Recorder(error("NotEmpty"))) as client, pytest.raises(PepperXError) as raised:
        client.remove_entry("shop", "root", "reports")
    assert raised.value.error_type is ApiError.NOT_EMPTY
    with sync_client(Recorder(error("IsADirectory"))) as client, pytest.raises(IsADirectoryError):
        client.remove_entry("shop", 1, "reports", "File")


# ---------------------------------------------------------------------------------- delete, zip


ENTRIES = ["reports/2025", b"caf\xe9", FileEntryReference(parent_id=9, name="q1.csv", expect_kind=FileKind.FILE)]
ENTRIES_BODY = {
    "Entries": [
        {"Path": "reports/2025"},
        {"PathBase64": "Y2Fm6Q=="},
        {"ParentId": 9, "Name": "q1.csv", "ExpectKind": "File"},
    ]
}
JOB = "job_mz1m2b3c_Hq7Wn4KxR2d"


def running(deleted: int) -> dict[str, Any]:
    return {**FIXTURE["deleteStatus"], "State": "Running", "Deleted": deleted, "CompletedUtc": None}


def test_delete_files() -> None:
    handler = Recorder(Answer(202, running(500)), ok(FIXTURE["deleteStatus"]))
    with sync_client(handler) as client:
        started = client.delete_files("shop", ENTRIES)
        ended = client.read_file_delete("shop", JOB)
        client.cancel_file_delete("shop", JOB)
        with pytest.raises(TypeError):
            client.delete_files("shop", "reports")  # type: ignore[arg-type]
    assert handler.line(0) == f"POST {FS}/delete"
    assert handler.json(0) == ENTRIES_BODY
    assert handler.line(1) == f"GET {FS}/delete/{JOB}"
    assert handler.line(2) == f"DELETE {FS}/delete/{JOB}"
    assert started.job_id == JOB and started.state is StorageJobState.RUNNING and started.deleted == 500
    assert started.completed_utc is None
    assert ended is not None and ended.state is StorageJobState.COMPLETED and ended.failed == 2
    assert ended.completed_utc == datetime(2026, 12, 26, 10, 0, 41, 250000, tzinfo=timezone.utc)
    assert ended.failures[0].error is ApiError.SHARE_MODE_CONFLICT and ended.failures[0].path_bytes is None
    assert ended.failures[1].path_bytes == b"reports/caf\xe9"


def test_wait_for_file_delete() -> None:
    handler = Recorder(ok(running(1)), ok(running(2)), ok(FIXTURE["deleteStatus"]))
    seen: list[int] = []
    with sync_client(handler) as client:
        ended = client.wait_for_file_delete(
            "shop", JOB, poll_interval=0.001, on_progress=lambda status: seen.append(status.deleted)
        )
    assert ended.state is StorageJobState.COMPLETED and seen == [1, 2, 18500]
    with sync_client(Recorder(ok(running(1)))) as client, pytest.raises(TimeoutError):
        client.wait_for_file_delete("shop", JOB, timeout=0.01, poll_interval=0.005)
    with sync_client(Recorder(error("StaleObject"))) as client:
        assert client.read_file_delete("shop", JOB) is None
        with pytest.raises(PepperXError) as missing:
            client.wait_for_file_delete("shop", JOB)
    assert missing.value.status_code == 404


async def test_async_wait_for_file_delete() -> None:
    handler = Recorder(Answer(202, running(1)), ok(running(2)), ok(FIXTURE["deleteStatus"]))
    async with async_client(handler) as client:
        started = await client.delete_files("shop", ENTRIES)
        ended = await client.wait_for_file_delete("shop", started.job_id, poll_interval=0.001)
        assert (await client.cancel_file_delete("shop", JOB)).deleted == 18500
    assert handler.json(0) == ENTRIES_BODY and ended.deleted == 18500


class _Chunks(httpx.SyncByteStream, httpx.AsyncByteStream):
    def __init__(self, *chunks: bytes) -> None:
        self.chunks = chunks

    def __iter__(self) -> Any:
        yield from self.chunks

    async def __aiter__(self) -> Any:
        for chunk in self.chunks:
            yield chunk


async def test_iterate_zip() -> None:
    requests: list[httpx.Request] = []

    def answer(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return httpx.Response(200, stream=_Chunks(b"PK", b"rest"))

    with sync_client(answer) as client:
        assert list(client.iterate_zip("shop", ENTRIES)) == [b"PK", b"rest"]
    async with async_client(answer) as client:
        assert [chunk async for chunk in client.iterate_zip("shop", [""])] == [b"PK", b"rest"]
    assert f"{requests[0].method} {requests[0].url.path}" == f"POST {FS}/zip"
    assert json.loads(requests[0].content) == ENTRIES_BODY
    assert json.loads(requests[1].content) == {"Entries": [{"Path": ""}]}
    with sync_client(Recorder(error("StaleObject"))) as client, pytest.raises(StaleObjectError):
        list(client.iterate_zip("shop", ["gone"]))


# ---------------------------------------------------------------------------------- rename, link


def test_rename_and_rename_path() -> None:
    handler = Recorder(ok(FIXTURE["renameResult"]))
    with sync_client(handler) as client:
        moved = client.rename(
            "shop",
            FileRenameRequest(source_parent_id=1, source_name="reports", target_parent_id=1, target_name="archive"),
        )
        client.rename_path("shop", "reports", "archive/2026-reports", replace=True)
    assert handler.line(0) == f"POST {FS}/rename"
    assert handler.json(0) == {
        "SourceParentId": 1,
        "SourceName": "reports",
        "TargetParentId": 1,
        "TargetName": "archive",
        "Replace": False,
    }
    assert handler.json(1) == {"SourcePath": "reports", "TargetPath": "archive/2026-reports", "Replace": True}
    assert moved.object_id == 77
    assert moved.parent_id == 1
    assert moved.name == "archive"
    assert moved.path == "archive"
    assert moved.replaced_object_id is None

    with sync_client(Recorder(error("RenameCycle"))) as client, pytest.raises(RenameCycleError):
        client.rename_path("shop", "reports", "reports/2026/old")


def test_link() -> None:
    linked = entry_wire(4182, "latest.csv", 18634)
    linked["Attributes"]["LinkCount"] = 2
    handler = Recorder(ok(linked, 201))
    with sync_client(handler) as client:
        entry = client.link("shop", FileLinkRequest(object_id=4182, target_path="latest.csv"))
    assert handler.line() == f"POST {FS}/link"
    assert handler.json() == {"ObjectId": 4182, "TargetPath": "latest.csv"}
    assert entry.attributes is not None
    assert entry.attributes.link_count == 2

    too_many = {"Error": "TooManyLinks", "Message": "too many names", "StatusCode": 409}
    with sync_client(Recorder(Answer(409, too_many))) as client, pytest.raises(TooManyLinksError):
        client.link("shop", FileLinkRequest(object_id=4182, target_path="x"))


# ------------------------------------------------------------------------------------------ bytes


def test_read_file() -> None:
    """The query form with offset and count; the bytes, eof, ETag, and change counter come from the answer."""
    handler = Recorder(data_answer(b"1,A-100,3", eof=False))
    with sync_client(handler) as client:
        part = client.read_file("shop", 4182, offset=11, count=9)
    assert handler.line() == f"GET {FS}/objects/4182/data?offset=11&count=9"
    assert part is not None
    assert part.data == b"1,A-100,3"
    assert part.eof is False
    assert part.etag == '"c-43"'
    assert part.change_counter == 43
    assert part.object_id == 4182
    assert part.offset == 11
    assert part.size_bytes is None


def test_read_file_past_the_end_and_missing() -> None:
    """A read past the end is no bytes with eof; count None is left out; a stale ID reads as None."""
    handler = Recorder(data_answer(b"", eof=True), error("StaleObject"))
    with sync_client(handler) as client:
        part = client.read_file("shop", 4182, offset=1 << 40)
        assert client.read_file("shop", 4182) is None
    assert handler.line(0) == f"GET {FS}/objects/4182/data?offset=1099511627776"
    assert part is not None
    assert part.data == b""
    assert part.eof is True
    with sync_client(Recorder(ok({}))) as client:
        with pytest.raises(ValueError):
            client.read_file("shop", 4182, offset=-1)
        with pytest.raises(ValueError):
            client.read_file("shop", 4182, count=67108865)


def test_write_file() -> None:
    """PUT sends the raw bytes with offset and stable in the query, and If-Match when given."""
    handler = Recorder(ok(FIXTURE["writeResult"]))
    with sync_client(handler) as client:
        written = client.write_file("shop", 4182, 8192, b"\x00\x01chunk", if_match='"c-43"')
        client.write_file("shop", 4182, 0, b"x", stable=False)
    assert handler.line(0) == f"PUT {FS}/objects/4182/data?offset=8192&stable=true"
    assert handler.requests[0].content == b"\x00\x01chunk"
    assert handler.header("Content-Type") == "application/octet-stream"
    assert handler.header("If-Match") == '"c-43"'
    assert handler.line(1) == f"PUT {FS}/objects/4182/data?offset=0&stable=false"
    assert handler.header("If-Match", 1) is None
    wire = FIXTURE["writeResult"]
    assert written.object_id == wire["ObjectId"]
    assert written.offset == wire["Offset"]
    assert written.bytes_written == wire["BytesWritten"]
    assert written.size_bytes == wire["SizeBytes"]
    assert written.committed is True
    assert written.write_verifier == wire["WriteVerifier"]
    assert written.change_counter == wire["ChangeCounter"]
    assert written.version_id == "null"

    with sync_client(Recorder(error("NotAFile"))) as client, pytest.raises(NotAFileError):
        client.write_file("shop", 9, 0, b"x")


def test_commit_file() -> None:
    handler = Recorder(ok(FIXTURE["commitResponse"]))
    with sync_client(handler) as client:
        committed = client.commit_file("shop", 4182)
    assert handler.line() == f"POST {FS}/objects/4182/commit"
    assert handler.requests[0].content == b""
    wire = FIXTURE["commitResponse"]
    assert committed.object_id == 4182
    assert committed.committed is True
    assert committed.write_verifier == wire["WriteVerifier"]
    assert committed.change_counter == 45
    assert committed.version_id == wire["VersionId"]
    assert committed.size_bytes == 12288


def test_open_file_reads_and_seeks() -> None:
    """open_file stats the file, then each read is one ranged request from the position."""
    file = dict(FIXTURE["fileObject"], SizeBytes=11)
    handler = Recorder(
        ok(file),
        data_answer(b"hello", eof=False),
        data_answer(b"world", eof=True),
        data_answer(b" world", eof=True),
    )
    with sync_client(handler) as client:
        reader = client.open_file("shop", 4182)
        assert isinstance(reader, FileReader)
        assert reader.readable() and reader.seekable() and not reader.writable()
        assert reader.size == 11
        assert reader.read(5) == b"hello"
        assert reader.tell() == 5
        assert reader.seek(-5, io.SEEK_END) == 6
        assert reader.read() == b"world"
        reader.seek(5)
        assert reader.read() == b" world"
        reader.close()
        with pytest.raises(ValueError):
            reader.read(1)
    assert handler.line(0) == f"GET {FS}/objects/4182"
    assert handler.line(1) == f"GET {FS}/objects/4182/data?offset=0&count=5"
    assert handler.line(2).startswith(f"GET {FS}/objects/4182/data?offset=6&count=")
    assert handler.line(3).startswith(f"GET {FS}/objects/4182/data?offset=5&count=")


def test_open_file_buffered_and_stale() -> None:
    """The reader works under io.BufferedReader; a stale ID raises StaleObjectError at open."""
    handler = Recorder(ok(dict(FIXTURE["fileObject"], SizeBytes=12)), data_answer(b"line1\nline2\n", eof=True))
    with sync_client(handler) as client:
        with io.BufferedReader(client.open_file("shop", 4182)) as buffered:
            assert buffered.readline() == b"line1\n"
            assert buffered.readline() == b"line2\n"
    with sync_client(Recorder(error("StaleObject"))) as client, pytest.raises(StaleObjectError):
        client.open_file("shop", 4182)


# ------------------------------------------------------------------------------------ path helpers


def test_write_file_by_path_new_file() -> None:
    """A non-exclusive create of the path with its parents, then one stable write at 0."""
    handler = Recorder(ok(entry_wire(4182, "q1.csv", 0), 201), ok(FIXTURE["writeResult"]))
    with sync_client(handler) as client:
        written = client.write_file_by_path("shop", "reports/2026/q1.csv", b"id,sku\n")
    assert handler.line(0) == f"POST {FS}/objects/root/entries"
    assert handler.json(0) == {
        "Path": "reports/2026/q1.csv",
        "Kind": "File",
        "CreateParents": True,
        "Exclusive": False,
    }
    assert handler.line(1) == f"PUT {FS}/objects/4182/data?offset=0&stable=true"
    assert handler.requests[1].content == b"id,sku\n"
    assert len(handler.requests) == 2
    assert written.change_counter == FIXTURE["writeResult"]["ChangeCounter"]


def test_write_file_by_path_cuts_a_longer_file() -> None:
    """An existing file longer than the data is cut to zero before the write."""
    handler = Recorder(ok(entry_wire(4182, "q1.csv", 500)), ok(FIXTURE["fileObject"]), ok(FIXTURE["writeResult"]))
    with sync_client(handler) as client:
        client.write_file_by_path("shop", "q1.csv", b"short", create_parents=False)
    assert handler.json(0)["CreateParents"] is False
    assert handler.line(1) == f"PATCH {FS}/objects/4182"
    assert handler.json(1) == {"SizeBytes": 0}
    assert handler.line(2) == f"PUT {FS}/objects/4182/data?offset=0&stable=true"


def test_read_file_by_path() -> None:
    """Resolve following links, then read the object; a missing path is None."""
    handler = Recorder(ok(FIXTURE["resolution"]), data_answer(b"id,sku", eof=False))
    with sync_client(handler) as client:
        part = client.read_file_by_path("shop", "reports/2026/q1.csv", offset=0, count=6)
    assert handler.line(0) == f"GET {FS}/resolve?path=reports%2F2026%2Fq1.csv&followSymlinks=true"
    assert handler.line(1) == f"GET {FS}/objects/4182/data?offset=0&count=6"
    assert part is not None
    assert part.data == b"id,sku"
    missing = {"Error": "NotFound", "Message": "no", "StatusCode": 404}
    one = Recorder(Answer(404, missing))
    with sync_client(one) as client:
        assert client.read_file_by_path("shop", "nope") is None
    assert len(one.requests) == 1


def test_state_routes_are_not_offered() -> None:
    """The internal /fs/state routes stay out of the SDK."""
    names = [name for name in dir(PepperXClient) if not name.startswith("_")]
    assert not [name for name in names if "lock" in name or "grant" in name or "state_client" in name]


# ------------------------------------------------------------------------------------------ async


def test_async_client_mirrors_the_sync_client() -> None:
    async def scenario() -> None:
        handler = Recorder(
            ok(FIXTURE["resolution"]),
            ok(FIXTURE["fileEntryPage"]),
            ok(FIXTURE["fileEntryLastPage"]),
            ok(FIXTURE["writeResult"]),
            ok(FIXTURE["commitResponse"]),
            data_answer(b"abc", eof=True),
            Answer(204),
            error("StaleObject"),
        )
        async with async_client(handler) as client:
            found = await client.resolve_path("shop", "reports/2026/q1.csv")
            assert found is not None and found.object.object_id == 4182
            names = [entry.name async for entry in client.iterate_entries("shop", 77, FileEntryQuery(max_results=2))]
            assert names == ["drafts", "q1-summary.pdf", "q1.csv"]
            written = await client.write_file("shop", 4182, 0, b"abc", stable=False)
            assert written.bytes_written == 4096
            committed = await client.commit_file("shop", 4182)
            assert committed.change_counter == 45
            part = await client.read_file("shop", 4182, 0, 3)
            assert part is not None and part.data == b"abc" and part.eof
            assert await client.remove_entry("shop", 77, "q1.csv") is True
            assert await client.read_file_object("shop", 4182) is None
        assert handler.json(2)["ContinuationToken"] == "bjpxMS1zdW1tYXJ5LnBkZg"
        assert handler.line(3) == f"PUT {FS}/objects/4182/data?offset=0&stable=false"
        assert handler.line(6) == f"DELETE {FS}/objects/77/entries?name=q1.csv"

    asyncio.run(scenario())


def test_async_open_file_and_helpers() -> None:
    async def scenario() -> None:
        handler = Recorder(
            ok(dict(FIXTURE["fileObject"], SizeBytes=6)),
            data_answer(b"abc", eof=False),
            data_answer(b"def", eof=True),
            ok(entry_wire(77, "2026", 0, "Directory"), 201),
            ok(dict(FIXTURE["fileObject"], ObjectId=77, Kind="Directory")),
            ok(entry_wire(4182, "q1.csv", 0), 201),
            ok(FIXTURE["writeResult"]),
            ok(FIXTURE["renameResult"]),
            ok(entry_wire(4182, "b", 1), 201),
            ok(FIXTURE["fileObject"]),
            ok(FIXTURE["resolution"]),
            data_answer(b"x", eof=True),
        )
        async with async_client(handler) as client:
            async with await client.open_file("shop", 4182) as reader:
                assert isinstance(reader, AsyncFileReader)
                assert await reader.read(3) == b"abc"
                assert reader.tell() == 3
                assert await reader.read() == b"def"
                reader.seek(0)
                assert reader.tell() == 0
            assert reader.closed
            folder = await client.create_directories("shop", "reports/2026")
            assert folder.kind is FileKind.DIRECTORY
            await client.write_file_by_path("shop", "q1.csv", b"x")
            await client.rename_path("shop", "a", "b")
            await client.link("shop", FileLinkRequest(object_id=4182, target_path="b"))
            await client.update_file_attributes("shop", 4182, FileAttributesUpdate(mode="0644"), if_match='"c-1"')
            part = await client.read_file_by_path("shop", "q1.csv")
            assert part is not None and part.data == b"x"
        assert handler.line(3) == f"POST {FS}/objects/root/entries"
        assert handler.header("If-Match", 9) == '"c-1"'

    asyncio.run(scenario())


def test_async_errors_are_typed() -> None:
    async def scenario() -> None:
        async with async_client(Recorder(error("LockConflict"))) as client:
            with pytest.raises(LockConflictError) as raised:
                await client.write_file("shop", 4182, 0, b"x")
            assert raised.value.holder is not None
            assert raised.value.holder.client_id == "nfs-7f3a"

    asyncio.run(scenario())


# -------------------------------------------------------------------------------------- websocket


class ScriptedWebsocketClient(AsyncPepperXWebsocketClient):
    """A WebSocket client whose envelopes go to a list and whose answers come from one."""

    def __init__(self, *answers: dict[str, Any]) -> None:
        super().__init__("ws://127.0.0.1:1/")
        self.answers = list(answers)
        self.sent: list[dict[str, Any]] = []

    async def _send(
        self,
        operation: str,
        container: Any = None,
        key: Any = None,
        body: Any = None,
        version_id: Any = None,
        snapshot: Any = None,
        data_base64: Any = None,
    ) -> dict[str, Any]:
        envelope: dict[str, Any] = {"Operation": operation, "Container": container, "Body": body}
        if data_base64 is not None:
            envelope["DataBase64"] = data_base64
        self.sent.append(envelope)
        return self.answers.pop(0)


def ws_ok(result: Any, status: int = 200, **extra: Any) -> dict[str, Any]:
    return {"Success": True, "StatusCode": status, "Result": result, **extra}


def ws_failed(code: str) -> dict[str, Any]:
    body = ERRORS[code]
    return {"Success": False, "StatusCode": body["StatusCode"], "Error": body}


def test_websocket_operations() -> None:
    """Each method sends its operation with the container in the envelope and the fields in Body."""

    async def scenario() -> None:
        client = ScriptedWebsocketClient(
            ws_ok(FIXTURE["resolution"]),
            ws_ok(FIXTURE["fileObject"]),
            ws_ok(FIXTURE["fileObject"]),
            ws_ok(FIXTURE["fileEntryPage"]),
            ws_ok(entry_wire(4182, "q1.csv", 0), 201),
            {"Success": True, "StatusCode": 204},
            ws_ok(FIXTURE["renameResult"]),
            ws_ok(entry_wire(4182, "two", 1), 201),
            ws_ok(
                {"ObjectId": 4182, "Offset": 6, "BytesRead": 5, "Eof": True, "SizeBytes": 11, "ETag": '"c-2"'},
                DataBase64=base64.b64encode(b"world").decode(),
            ),
            ws_ok(dict(FIXTURE["writeResult"], Committed=False)),
            ws_ok(FIXTURE["commitResponse"]),
            ws_ok(FIXTURE["deleteStatus"]),
            ws_ok(FIXTURE["deleteStatus"]),
            ws_ok(FIXTURE["deleteStatus"]),
        )
        found = await client.resolve_path("shop", "a/b/f3", follow_symlinks=True)
        assert found is not None and found.parent_id == 77
        assert (await client.read_file_object("shop", 4182)) is not None
        await client.update_file_attributes("shop", 4182, FileAttributesUpdate(size_bytes=3, mode="0600"), '"c-1"')
        page = await client.enumerate_entries("shop", "root", FileEntryQuery(max_results=2, continuation_token="t"))
        assert len(page.objects) == 2
        await client.create_entry(
            "shop", "root", FileEntryCreateRequest(path="a/b", kind=FileKind.DIRECTORY, create_parents=True)
        )
        assert await client.remove_entry("shop", 9, "y.txt", FileKind.FILE) is True
        await client.rename_path("shop", "x", "z")
        await client.link("shop", FileLinkRequest(object_id=4182, target_path="two"))
        part = await client.read_file("shop", 4182, 6, 100)
        assert part is not None
        assert part.data == b"world" and part.eof and part.size_bytes == 11 and part.etag == '"c-2"'
        written = await client.write_file("shop", 4182, 0, b"hello world", stable=False)
        assert written.committed is False
        committed = await client.commit_file("shop", 4182)
        assert committed.committed is True
        deleted = await client.delete_files("shop", ENTRIES)
        assert deleted.failures[0].path == "reports/2025/open.xlsx"
        assert (await client.wait_for_file_delete("shop", deleted.job_id)).deleted == 18500
        await client.cancel_file_delete("shop", deleted.job_id)

        sent = client.sent
        assert sent[11]["Body"] == ENTRIES_BODY
        assert sent[12]["Body"] == sent[13]["Body"] == {"JobId": JOB}
        assert [envelope["Operation"] for envelope in sent] == [
            "FileResolve",
            "FileObjectRead",
            "FileAttributesUpdate",
            "FileEntryList",
            "FileEntryCreate",
            "FileEntryDelete",
            "FileRename",
            "FileLink",
            "FileDataRead",
            "FileDataWrite",
            "FileCommit",
            "FileDelete",
            "FileDeleteRead",
            "FileDeleteCancel",
        ]
        assert all(envelope["Container"] == "shop" for envelope in sent)
        assert sent[0]["Body"] == {"Path": "a/b/f3", "FollowSymlinks": True}
        assert sent[1]["Body"] == {"ObjectId": 4182}
        assert sent[2]["Body"] == {"ObjectId": 4182, "IfMatch": '"c-1"', "Mode": "0600", "SizeBytes": 3}
        assert sent[3]["Body"] == {"ObjectId": "root", "MaxResults": 2, "Skip": 0, "ContinuationToken": "t"}
        assert sent[4]["Body"] == {
            "ObjectId": "root",
            "Path": "a/b",
            "Kind": "Directory",
            "CreateParents": True,
            "Exclusive": True,
        }
        assert sent[5]["Body"] == {"ObjectId": 9, "Name": "y.txt", "ExpectKind": "File"}
        assert sent[6]["Body"] == {"SourcePath": "x", "TargetPath": "z", "Replace": False}
        assert sent[7]["Body"] == {"ObjectId": 4182, "TargetPath": "two"}
        assert sent[8]["Body"] == {"ObjectId": 4182, "Offset": 6, "Count": 100}
        assert sent[9]["Body"] == {"ObjectId": 4182, "Offset": 0, "Stable": False}
        assert base64.b64decode(sent[9]["DataBase64"]) == b"hello world"
        assert "DataBase64" not in sent[8]
        assert sent[10]["Body"] == {"ObjectId": 4182}

    asyncio.run(scenario())


def test_websocket_missing_and_errors() -> None:
    """Over WebSockets too: reads return None on 404, removes False, and errors raise their types."""

    async def scenario() -> None:
        missing = {"Success": False, "StatusCode": 404, "Error": {"Error": "NotFound", "Message": "no"}}
        client = ScriptedWebsocketClient(
            missing,
            ws_failed("StaleObject"),
            ws_failed("StaleObject"),
            missing,
            ws_failed("RenameCycle"),
            ws_failed("LockConflict"),
            ws_ok({"ObjectId": 4182, "Offset": 0, "BytesRead": 0, "Eof": True}),
        )
        assert await client.resolve_path("shop", "z/y.txt") is None
        assert await client.read_file_object("shop", 999999999) is None
        assert await client.read_file("shop", 999999999) is None
        assert await client.remove_entry("shop", "root", "gone") is False
        with pytest.raises(RenameCycleError):
            await client.rename_path("shop", "z", "z/inner")
        with pytest.raises(LockConflictError) as raised:
            await client.write_file("shop", 4182, 0, b"x")
        assert raised.value.holder is not None and raised.value.holder.length == 4096
        empty = await client.read_file("shop", 4182)
        assert empty is not None and empty.data == b"" and empty.eof
        assert client.sent[6]["Body"] == {"ObjectId": 4182, "Offset": 0}

    asyncio.run(scenario())


SNAPSHOT_FS = "/v1.0/containers/shop/snapshots/nightly-2026-12-23/fs"


class _Snapshots:
    """An httpx handler that records request targets and answers one response."""

    def __init__(self, status: int = 200, body: Any = None, data: bytes = b"", headers: Any = None) -> None:
        self.paths: list[str] = []
        self.status, self.body, self.data, self.headers = status, body, data, headers

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.paths.append(request.url.raw_path.decode("ascii"))
        if self.body is None:
            return httpx.Response(self.status, content=self.data, headers=self.headers)
        return httpx.Response(self.status, json=self.body)


def _both(handler: _Snapshots, call: Any) -> list[Any]:
    """Run ``call(client)`` on the synchronous and the asynchronous client and return both results."""

    async def run() -> Any:
        async with async_client(handler) as client:  # type: ignore[arg-type]
            return await call(client)

    with sync_client(handler) as client:  # type: ignore[arg-type]
        first = call(client)
    return [first, asyncio.run(run())]


def test_folder_snapshots() -> None:
    handler = _Snapshots(body=FIXTURE["folderSnapshots"])
    for found in _both(handler, lambda c: c.list_folder_snapshots("shop", 77)):
        assert [(s.snapshot_id, s.name, s.path) for s in found] == [
            ("snp_01kd8t3v5n9q", "nightly-2026-12-23", "reports/2026"),
            ("snp_01kd5m7c2r4w", "before-rename", "reports/old"),
        ]
        assert found[0].as_of_utc == datetime(2026, 12, 23, 1, 0, 0, 421000, tzinfo=timezone.utc)
        assert found[0].expires_utc == datetime(2026, 12, 30, 1, tzinfo=timezone.utc)
        assert found[1].expires_utc is None
    assert handler.paths == ["/v1.0/containers/shop/fs/objects/77/snapshots"] * 2
    with pytest.raises(StaleObjectError):
        _both(_Snapshots(404, FIXTURE["errors"]["StaleObject"]), lambda c: c.list_folder_snapshots("shop", 77))


def test_snapshot_file() -> None:
    wire = FIXTURE["snapshotFile"]
    handler = _Snapshots(body=wire)
    snapshot = "nightly-2026-12-23"
    for file in _both(handler, lambda c: c.read_snapshot_file("shop", snapshot, "reports/2026/latest")):
        assert (file.node_id, file.name, file.path) == (wire["NodeId"], "latest", "reports/2026/latest")
        assert (file.kind, file.object_id, file.expires_utc) == (FileKind.SYMLINK, 4190, None)
        assert (file.attributes.symlink_target, file.attributes.mode) == ("q1.csv", "0777")
    with sync_client(handler) as client:  # type: ignore[arg-type]
        client.read_snapshot_file("shop", snapshot)
        client.read_snapshot_file("shop", snapshot, node_id=wire["NodeId"])
        client.read_snapshot_file("shop", snapshot, b"a\xff")
        with pytest.raises(ValueError):
            client.read_snapshot_file("shop", snapshot, "a", node_id=wire["NodeId"])
    assert handler.paths[1:] == [
        SNAPSHOT_FS + "/entry?path=reports%2F2026%2Flatest",
        SNAPSHOT_FS + "/entry?path=",
        SNAPSHOT_FS + "/entry?node=" + wire["NodeId"],
        SNAPSHOT_FS + "/entry?pathBase64=Yf8%3D",
    ]
    missing = _Snapshots(404, FIXTURE["errors"]["StaleObject"])
    assert _both(missing, lambda c: c.read_snapshot_file("shop", snapshot, "gone")) == [None, None]


def test_snapshot_file_list() -> None:
    handler = _Snapshots(body=FIXTURE["snapshotFileList"])
    pages = _both(
        handler,
        lambda c: c.list_snapshot_files(
            "shop", "nightly-2026-12-23", "reports/2026", max_results=1, continuation_token="a b"
        ),
    )
    for page in pages:
        assert (page.snapshot_id, page.path, page.max_results) == ("snp_01kd8t3v5n9q", "reports/2026", 1)
        assert (page.continuation_token, page.end_of_results) == ("czpxMS5jc3Y", False)
        assert [(f.name, f.object_id, f.attributes.size_bytes) for f in page.objects] == [("q1.csv", 4182, 18)]
        assert page.objects[0].expires_utc == datetime(2027, 1, 1, tzinfo=timezone.utc)
    assert set(handler.paths) == {SNAPSHOT_FS + "/entries?path=reports%2F2026&maxResults=1&continuationToken=a%20b"}
    with pytest.raises(NotADirectoryError):
        _both(
            _Snapshots(409, FIXTURE["errors"]["NotADirectory"]),
            lambda c: c.list_snapshot_files("shop", "nightly-2026-12-23", "a"),
        )


def test_snapshot_file_data() -> None:
    handler = _Snapshots(data=b"abc", headers={"x-pepperx-eof": "true"})
    for read in _both(handler, lambda c: c.read_snapshot_file_data("shop", "nightly-2026-12-23", "q1.csv", 15, 100)):
        assert (read.data, read.eof, read.offset, read.etag, read.object_id) == (b"abc", True, 15, None, 0)
    assert set(handler.paths) == {SNAPSHOT_FS + "/data?path=q1.csv&offset=15&count=100"}
    missing = _Snapshots(404, FIXTURE["errors"]["StaleObject"])
    assert _both(missing, lambda c: c.read_snapshot_file_data("shop", "nightly-2026-12-23", "x")) == [None, None]
    with pytest.raises(IsADirectoryError):
        _both(
            _Snapshots(409, FIXTURE["errors"]["IsADirectory"]),
            lambda c: c.read_snapshot_file_data("shop", "nightly-2026-12-23"),
        )
    with sync_client(handler) as client, pytest.raises(ValueError):  # type: ignore[arg-type]
        client.read_snapshot_file_data("shop", "nightly-2026-12-23", "x", -1)
