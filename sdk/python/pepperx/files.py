"""The node filesystem API for the REST and WebSocket clients: paths, folders, names, attributes, byte ranges, and
commits over the same objects every other protocol serves. See docs/FILESYSTEM_API.md.

Folders and objects are addressed by numeric object ID, which stays the same across renames; ``"root"`` names the
container's root folder. Resolve a path to an ID with :meth:`FileMethods.resolve_path`, or use the path helpers.
``read_*`` and ``resolve_path`` return None for a 404, ``remove_entry`` returns False, and every other method raises.
"""

from __future__ import annotations

import asyncio
import base64
import inspect
import io
import os
import time
from collections.abc import AsyncIterator, Callable, Iterable, Iterator, Mapping
from dataclasses import dataclass, field, replace
from typing import Any, Union
from urllib.parse import quote

from .errors import PepperXError, create_error
from .keys import KeyLike, key_fields, key_text, key_to_base64
from .models import (
    ApiError,
    EnumerationResult,
    FileAttributesUpdate,
    FileCommitResponse,
    FileDeleteStatus,
    FileEntry,
    FileEntryCreateRequest,
    FileEntryQuery,
    FileEntryReference,
    FileKind,
    FileLinkRequest,
    FileObject,
    FileReadResult,
    FileRenameRequest,
    FileRenameResult,
    FileResolution,
    FileWriteResult,
    StorageJobState,
)
from .storage import _page

ObjectRef = Union[int, str]
"""A folder or object: its numeric object ID, or ``"root"`` for the container's root folder."""

ROOT = "root"
"""The container's root folder, wherever an object ID is taken."""

MAX_RANGE_BYTES = 67108864
"""The most bytes one read or write moves (64 MiB, ``Files.MaxRangeWriteBytes``)."""

_EOF_HEADER = "x-pepperx-eof"
_CHANGE_COUNTER_HEADER = "x-pepperx-change-counter"
_OBJECT_ID_HEADER = "x-pepperx-object-id"


@dataclass
class _FileRequest:
    """One filesystem request, in the terms of both transports.

    ``path`` is the REST path with its query; ``body`` is the REST JSON body; ``websocket_body`` is the WebSocket
    ``Body``; ``content`` is the raw bytes of a write (REST body, WebSocket ``DataBase64``); ``raw`` marks a REST answer
    that is bytes rather than JSON.
    """

    method: str
    path: str
    operation: str
    container: str
    websocket_body: dict[str, Any]
    body: dict[str, Any] | None = None
    content: bytes | None = None
    headers: dict[str, str] = field(default_factory=dict)
    raw: bool = False


@dataclass
class _FileResponse:
    """A successful answer: the JSON payload (for a byte read, the read's fields), and the bytes of a read."""

    status: int
    payload: Any
    data: bytes = b""


def _ref(object_id: ObjectRef) -> str:
    """An object ID as a path segment."""
    if isinstance(object_id, bool):
        raise TypeError("An object ID is an int or 'root'.")
    if isinstance(object_id, int):
        if object_id <= 0:
            raise ValueError("An object ID is a positive number.")
        return str(object_id)
    if isinstance(object_id, str) and object_id.lower() == ROOT:
        return ROOT
    if isinstance(object_id, str) and object_id.isdigit():
        return object_id
    raise ValueError(f"An object ID is a positive number or 'root'; got {object_id!r}.")


def _ws_ref(object_id: ObjectRef) -> int | str:
    """An object ID for a WebSocket body: a number, or ``"root"``."""
    text = _ref(object_id)
    return ROOT if text == ROOT else int(text)


def _fs(container: str, suffix: str) -> str:
    """A path below ``/v1.0/containers/{container}/fs``."""
    if not container:
        raise ValueError("container is required.")
    return f"/v1.0/containers/{quote(container, safe='')}/fs{suffix}"


def _named_query(name: str, value: KeyLike) -> str:
    """``name=<text>`` for a value that is valid UTF-8, otherwise ``nameBase64=<base64>``."""
    text = key_text(value)
    if text is not None:
        return f"{name}={quote(text, safe='')}"
    return f"{name}Base64={quote(key_to_base64(value), safe='')}"


def _kind_value(kind: FileKind | str) -> str:
    return kind.value if isinstance(kind, FileKind) else str(kind)


def _resolve(container: str, path: KeyLike, follow_symlinks: bool) -> _FileRequest:
    query = _named_query("path", path)
    if follow_symlinks:
        query += "&followSymlinks=true"
    body: dict[str, Any] = key_fields(path, "Path")
    if follow_symlinks:
        body["FollowSymlinks"] = True
    return _FileRequest("GET", _fs(container, "/resolve?" + query), "FileResolve", container, body)


def _read_object(container: str, object_id: ObjectRef) -> _FileRequest:
    return _FileRequest(
        "GET",
        _fs(container, f"/objects/{_ref(object_id)}"),
        "FileObjectRead",
        container,
        {"ObjectId": _ws_ref(object_id)},
    )


def _update(container: str, object_id: ObjectRef, update: FileAttributesUpdate, if_match: str | None) -> _FileRequest:
    body = update.to_wire()
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(object_id)}
    if if_match is not None:
        websocket_body["IfMatch"] = if_match
    websocket_body.update(body)
    headers = {"If-Match": if_match} if if_match is not None else {}
    return _FileRequest(
        "PATCH", _fs(container, f"/objects/{_ref(object_id)}"), "FileAttributesUpdate", container, websocket_body,
        body=body, headers=headers,
    )  # fmt: skip


def _enumerate(container: str, folder_id: ObjectRef, query: FileEntryQuery | None) -> _FileRequest:
    body = (query or FileEntryQuery()).to_wire()
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(folder_id), **body}
    return _FileRequest(
        "POST", _fs(container, f"/objects/{_ref(folder_id)}/entries/enumerate"), "FileEntryList", container,
        websocket_body, body=body,
    )  # fmt: skip


def _create(container: str, parent_id: ObjectRef, request: FileEntryCreateRequest) -> _FileRequest:
    body = request.to_wire()
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(parent_id), **body}
    return _FileRequest(
        "POST", _fs(container, f"/objects/{_ref(parent_id)}/entries"), "FileEntryCreate", container, websocket_body,
        body=body,
    )  # fmt: skip


def _remove(container: str, parent_id: ObjectRef, name: KeyLike, expect_kind: FileKind | str | None) -> _FileRequest:
    query = _named_query("name", name)
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(parent_id), **key_fields(name, "Name")}
    if expect_kind is not None:
        kind = _kind_value(expect_kind)
        query += "&expectKind=" + quote(kind, safe="")
        websocket_body["ExpectKind"] = kind
    return _FileRequest(
        "DELETE", _fs(container, f"/objects/{_ref(parent_id)}/entries?{query}"), "FileEntryDelete", container,
        websocket_body,
    )  # fmt: skip


def _rename(container: str, request: FileRenameRequest) -> _FileRequest:
    body = request.to_wire()
    return _FileRequest("POST", _fs(container, "/rename"), "FileRename", container, dict(body), body=body)


def _link(container: str, request: FileLinkRequest) -> _FileRequest:
    body = request.to_wire()
    return _FileRequest("POST", _fs(container, "/link"), "FileLink", container, dict(body), body=body)


def entries_body(entries: Iterable[KeyLike | FileEntryReference]) -> dict[str, Any]:
    """The body of a delete or a zip archive; a plain str or bytes is a path."""
    if isinstance(entries, (str, bytes, bytearray, FileEntryReference)):
        raise TypeError("entries is a list of paths or FileEntryReference objects, not one of them.")
    return {
        "Entries": [
            (entry if isinstance(entry, FileEntryReference) else FileEntryReference(path=entry)).to_wire()
            for entry in entries
        ]
    }


def zip_path(container: str) -> str:
    """The route of a zip archive."""
    return _fs(container, "/zip")


def _delete_files(container: str, entries: Iterable[KeyLike | FileEntryReference]) -> _FileRequest:
    body = entries_body(entries)
    return _FileRequest("POST", _fs(container, "/delete"), "FileDelete", container, dict(body), body=body)


def _file_delete(method: str, operation: str, container: str, job_id: str) -> _FileRequest:
    if not job_id:
        raise ValueError("job_id is required.")
    return _FileRequest(
        method, _fs(container, "/delete/" + quote(job_id, safe="")), operation, container, {"JobId": job_id}
    )


class _DeleteWait:
    """When to read a delete again, and when to give up."""

    def __init__(self, job_id: str, timeout: float | None, poll_interval: float) -> None:
        if poll_interval <= 0:
            raise ValueError("poll_interval must be positive.")
        if timeout is not None and timeout < 0:
            raise ValueError("timeout must not be negative.")
        self._job_id = job_id
        self._timeout = timeout
        self._interval = poll_interval
        self._deadline = None if timeout is None else time.monotonic() + timeout

    def found(self, status: FileDeleteStatus | None) -> FileDeleteStatus:
        """The status, or the not-found error."""
        if status is None:
            raise create_error(ApiError.NOT_FOUND, 404, f"The container has no delete '{self._job_id}'.")
        return status

    def delay(self, status: FileDeleteStatus) -> float | None:
        """Seconds until the next read, None when the delete has ended, or :class:`TimeoutError`."""
        if status.state not in (StorageJobState.QUEUED, StorageJobState.RUNNING):
            return None
        if self._deadline is None:
            return self._interval
        left = self._deadline - time.monotonic()
        if left <= 0:
            raise TimeoutError(f"Delete '{self._job_id}' has not ended after {self._timeout} s. It goes on.")
        return min(self._interval, left)


def _read_data(container: str, object_id: ObjectRef, offset: int, count: int | None) -> _FileRequest:
    if offset < 0:
        raise ValueError("offset must not be negative.")
    if count is not None and not 0 <= count <= MAX_RANGE_BYTES:
        raise ValueError(f"count must be 0 to {MAX_RANGE_BYTES}.")
    query = f"offset={offset}" + ("" if count is None else f"&count={count}")
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(object_id), "Offset": offset}
    if count is not None:
        websocket_body["Count"] = count
    return _FileRequest(
        "GET", _fs(container, f"/objects/{_ref(object_id)}/data?{query}"), "FileDataRead", container, websocket_body,
        raw=True,
    )  # fmt: skip


def _write_data(
    container: str, object_id: ObjectRef, offset: int, data: bytes, stable: bool, if_match: str | None
) -> _FileRequest:
    if offset < 0:
        raise ValueError("offset must not be negative.")
    content = bytes(data)
    stable_text = "true" if stable else "false"
    websocket_body: dict[str, Any] = {"ObjectId": _ws_ref(object_id), "Offset": offset, "Stable": stable}
    headers = {"Content-Type": "application/octet-stream"}
    if if_match is not None:
        websocket_body["IfMatch"] = if_match
        headers["If-Match"] = if_match
    return _FileRequest(
        "PUT", _fs(container, f"/objects/{_ref(object_id)}/data?offset={offset}&stable={stable_text}"),
        "FileDataWrite", container, websocket_body, content=content, headers=headers,
    )  # fmt: skip


def _commit(container: str, object_id: ObjectRef) -> _FileRequest:
    return _FileRequest(
        "POST", _fs(container, f"/objects/{_ref(object_id)}/commit"), "FileCommit", container,
        {"ObjectId": _ws_ref(object_id)},
    )  # fmt: skip


def _directories(path: str, mode: str | int | None) -> FileEntryCreateRequest:
    if not path:
        raise ValueError("path is required.")
    return FileEntryCreateRequest(
        path=path.strip("/"), kind=FileKind.DIRECTORY, create_parents=True, exclusive=False, mode=mode
    )


def _file_at(path: KeyLike, create_parents: bool) -> FileEntryCreateRequest:
    fields = key_fields(path, "Path")
    return FileEntryCreateRequest(
        path=fields.get("Path"), path_base64=fields.get("PathBase64"), kind=FileKind.FILE,
        create_parents=create_parents, exclusive=False,
    )  # fmt: skip


def _read_result(response: _FileResponse, offset: int) -> FileReadResult:
    payload: Mapping[str, Any] = response.payload if isinstance(response.payload, Mapping) else {}
    return FileReadResult(
        data=response.data,
        eof=bool(payload.get("Eof", False)),
        etag=payload.get("ETag"),
        object_id=payload.get("ObjectId", 0) or 0,
        offset=payload.get("Offset", offset),
        change_counter=payload.get("ChangeCounter"),
        size_bytes=payload.get("SizeBytes"),
    )


def _int_header(value: str | None) -> int | None:
    try:
        return int(value) if value is not None else None
    except ValueError:
        return None


def rest_read_payload(headers: Mapping[str, str], offset: int, data: bytes) -> dict[str, Any]:
    """The fields of a REST byte read, from its headers, in the shape of the WebSocket ``FileDataRead`` result."""
    return {
        "ObjectId": _int_header(headers.get(_OBJECT_ID_HEADER)) or 0,
        "Offset": offset,
        "BytesRead": len(data),
        "Eof": (headers.get(_EOF_HEADER) or "").strip().lower() == "true",
        "ETag": headers.get("ETag"),
        "ChangeCounter": _int_header(headers.get(_CHANGE_COUNTER_HEADER)),
    }


def websocket_data(response: Mapping[str, Any]) -> bytes:
    """The bytes of a WebSocket ``FileDataRead`` answer (top-level ``DataBase64``)."""
    payload = response.get("DataBase64")
    return base64.b64decode(payload) if payload else b""


def _stale(container: str, object_id: ObjectRef) -> PepperXError:
    return create_error(
        ApiError.STALE_OBJECT, 404,
        f"Object {object_id} no longer exists in container '{container}'. Resolve the path again.",
    )  # fmt: skip


def _seek_target(position: int, size: int, offset: int, whence: int) -> int:
    if whence == os.SEEK_SET:
        target = offset
    elif whence == os.SEEK_CUR:
        target = position + offset
    elif whence == os.SEEK_END:
        target = size + offset
    else:
        raise ValueError(f"Invalid whence ({whence}).")
    if target < 0:
        raise ValueError("Negative seek position.")
    return target


class FileReader(io.RawIOBase):
    """A file opened for reading with :meth:`FileMethods.open_file`: read-only and seekable, each read one ranged
    request. ``size`` is the file's size when it was opened; reads go to the end of the file as it is when they run.
    Wrap it in :class:`io.BufferedReader` for small reads."""

    def __init__(self, client: FileMethods, container: str, file: FileObject) -> None:
        super().__init__()
        self._client = client
        self._container = container
        self.file = file
        self.size = file.size_bytes
        self._position = 0
        self._eof = False

    def readable(self) -> bool:
        return True

    def seekable(self) -> bool:
        return True

    def tell(self) -> int:
        self._checkClosed()
        return self._position

    def seek(self, offset: int, whence: int = os.SEEK_SET) -> int:
        self._checkClosed()
        self._position = _seek_target(self._position, self.size, offset, whence)
        self._eof = False
        return self._position

    def readinto(self, buffer: Any) -> int:
        self._checkClosed()
        view = memoryview(buffer).cast("B")
        if len(view) == 0:
            return 0
        part = self._fetch(min(len(view), MAX_RANGE_BYTES))
        view[: len(part)] = part
        return len(part)

    def readall(self) -> bytes:
        self._checkClosed()
        chunks: list[bytes] = []
        while not self._eof:
            part = self._fetch(MAX_RANGE_BYTES)
            if not part:
                break
            chunks.append(part)
        return b"".join(chunks)

    def _fetch(self, count: int) -> bytes:
        result = self._client.read_file(self._container, self.file.object_id, self._position, count)
        if result is None:
            raise _stale(self._container, self.file.object_id)
        self._position += len(result.data)
        self._eof = result.eof
        if result.size_bytes is not None:
            self.size = result.size_bytes
        elif result.eof:
            self.size = max(self.size, self._position)
        return result.data


class AsyncFileReader:
    """A file opened for reading with :meth:`AsyncFileMethods.open_file`: read-only and seekable, as
    :class:`FileReader`, with ``await read()``. Use as an async context manager, or call :meth:`close`."""

    def __init__(self, client: AsyncFileMethods, container: str, file: FileObject) -> None:
        self._client = client
        self._container = container
        self.file = file
        self.size = file.size_bytes
        self._position = 0
        self._eof = False
        self.closed = False

    async def __aenter__(self) -> AsyncFileReader:
        return self

    async def __aexit__(self, *args: Any) -> None:
        self.close()

    def close(self) -> None:
        """Close the reader; it holds nothing on the server."""
        self.closed = True

    def readable(self) -> bool:
        return True

    def seekable(self) -> bool:
        return True

    def writable(self) -> bool:
        return False

    def tell(self) -> int:
        self._check()
        return self._position

    def seek(self, offset: int, whence: int = os.SEEK_SET) -> int:
        self._check()
        self._position = _seek_target(self._position, self.size, offset, whence)
        self._eof = False
        return self._position

    async def read(self, size: int = -1) -> bytes:
        """Read up to ``size`` bytes from the position (one request, at most 64 MiB); ``-1`` reads to the end."""
        self._check()
        if size == 0:
            return b""
        if size > 0:
            return await self._fetch(min(size, MAX_RANGE_BYTES))
        chunks: list[bytes] = []
        while not self._eof:
            part = await self._fetch(MAX_RANGE_BYTES)
            if not part:
                break
            chunks.append(part)
        return b"".join(chunks)

    def _check(self) -> None:
        if self.closed:
            raise ValueError("I/O operation on closed file.")

    async def _fetch(self, count: int) -> bytes:
        result = await self._client.read_file(self._container, self.file.object_id, self._position, count)
        if result is None:
            raise _stale(self._container, self.file.object_id)
        self._position += len(result.data)
        self._eof = result.eof
        if result.size_bytes is not None:
            self.size = result.size_bytes
        elif result.eof:
            self.size = max(self.size, self._position)
        return result.data


def _chunks(data: bytes) -> Iterator[tuple[int, bytes]]:
    """``data`` in writes of at most 64 MiB, with their offsets; one empty write for no data."""
    if not data:
        yield 0, b""
        return
    for start in range(0, len(data), MAX_RANGE_BYTES):
        yield start, data[start : start + MAX_RANGE_BYTES]


class FileMethods:
    """The node filesystem API for the synchronous REST client."""

    def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        """Send one request. With ``missing``, a 404 returns None; any other failure raises."""
        raise NotImplementedError

    def _must(self, request: _FileRequest) -> _FileResponse:
        response = self._file(request)
        if response is None:
            raise RuntimeError("The transport returned no answer.")
        return response

    def resolve_path(self, container: str, path: KeyLike = "", follow_symlinks: bool = False) -> FileResolution | None:
        """Resolve a path (``GET .../fs/resolve``) to its entry and object, or None when a part is missing. The path
        has no leading ``/``; ``""`` is the root. ``follow_symlinks`` follows links in every part, the last
        included; by default none are followed. A file in the middle raises :class:`~pepperx.NotADirectoryError`."""
        response = self._file(_resolve(container, path, follow_symlinks), missing=True)
        return None if response is None else FileResolution.from_wire(response.payload)

    def read_file_object(self, container: str, object_id: ObjectRef) -> FileObject | None:
        """An object's kind, size, ETag, and file attributes (``GET .../fs/objects/{id}``), or None when the ID no
        longer names anything."""
        response = self._file(_read_object(container, object_id), missing=True)
        return None if response is None else FileObject.from_wire(response.payload)

    def update_file_attributes(
        self, container: str, object_id: ObjectRef, update: FileAttributesUpdate, if_match: str | None = None
    ) -> FileObject:
        """Change attributes, truncate, or extend (``PATCH .../fs/objects/{id}``) and return the new object.
        ``if_match`` makes it conditional on the ETag (:class:`~pepperx.PreconditionFailedError`)."""
        return FileObject.from_wire(self._must(_update(container, object_id, update, if_match)).payload)

    def enumerate_entries(
        self, container: str, folder_id: ObjectRef = ROOT, query: FileEntryQuery | None = None
    ) -> EnumerationResult[FileEntry]:
        """One page of a folder's names (``POST .../fs/objects/{id}/entries/enumerate``). Pass the page's
        ``continuation_token`` in the next query, or use :meth:`iterate_entries`."""
        return _page(self._must(_enumerate(container, folder_id, query)).payload, FileEntry.from_wire)

    def iterate_entries(
        self, container: str, folder_id: ObjectRef = ROOT, query: FileEntryQuery | None = None
    ) -> Iterator[FileEntry]:
        """Every name in a folder, page by page, following ``continuation_token``. The query is not modified."""
        page = replace(query) if query else FileEntryQuery()
        while True:
            result = self.enumerate_entries(container, folder_id, page)
            yield from result.objects
            if result.end_of_results or not result.objects or not result.continuation_token:
                return
            page.continuation_token = result.continuation_token
            page.skip = 0

    def create_entry(self, container: str, parent_id: ObjectRef, request: FileEntryCreateRequest) -> FileEntry:
        """Create an empty file, a folder, or a link in a folder (``POST .../fs/objects/{id}/entries``) and return its
        entry with attributes. An existing name raises :class:`~pepperx.AlreadyExistsError` unless ``exclusive`` is
        False."""
        return FileEntry.from_wire(self._must(_create(container, parent_id, request)).payload)

    def create_directories(self, container: str, path: str, mode: str | int | None = None) -> FileObject:
        """Create a folder and any missing folders above it (``mkdir -p``) and return the folder. A folder that
        exists already is returned as it is."""
        entry = self.create_entry(container, ROOT, _directories(path, mode))
        found = self.read_file_object(container, entry.object_id)
        if found is None:
            raise _stale(container, entry.object_id)
        return found

    def remove_entry(
        self, container: str, parent_id: ObjectRef, name: KeyLike, expect_kind: FileKind | str | None = None
    ) -> bool:
        """Remove a name from a folder (``DELETE .../fs/objects/{id}/entries``); False when it does not exist.
        ``expect_kind`` (``FILE`` or ``DIRECTORY``) refuses the other kind. A folder must be empty."""
        return self._file(_remove(container, parent_id, name, expect_kind), missing=True) is not None

    def rename(self, container: str, request: FileRenameRequest) -> FileRenameResult:
        """Rename or move a name inside the container (``POST .../fs/rename``)."""
        return FileRenameResult.from_wire(self._must(_rename(container, request)).payload)

    def rename_path(
        self, container: str, source_path: str, target_path: str, replace: bool = False
    ) -> FileRenameResult:
        """Rename or move ``source_path`` to ``target_path``; ``replace`` renames over an existing file or empty
        folder."""
        return self.rename(
            container, FileRenameRequest(source_path=source_path, target_path=target_path, replace=replace)
        )

    def delete_files(self, container: str, entries: Iterable[KeyLike | FileEntryReference]) -> FileDeleteStatus:
        """Delete files, links, and folders with everything in them (``POST .../fs/delete``): 1 to 1000 paths, or
        :class:`~pepperx.FileEntryReference` objects. The delete goes on in the server by itself. The answer comes when
        it has ended, or after 2 seconds with ``state`` ``QUEUED`` or ``RUNNING``: then use
        :meth:`wait_for_file_delete`. A name that cannot be deleted is left and listed in ``failures``, and everything
        else goes. A malformed entry raises :class:`~pepperx.PepperXError` and nothing is deleted."""
        return FileDeleteStatus.from_wire(self._must(_delete_files(container, entries)).payload)

    def read_file_delete(self, container: str, job_id: str) -> FileDeleteStatus | None:
        """How far a delete is (``GET .../fs/delete/{jobId}``), or None when the container has no such delete."""
        response = self._file(_file_delete("GET", "FileDeleteRead", container, job_id), missing=True)
        return None if response is None else FileDeleteStatus.from_wire(response.payload)

    def cancel_file_delete(self, container: str, job_id: str) -> FileDeleteStatus:
        """Stop a delete (``DELETE .../fs/delete/{jobId}``), within about a second. What is deleted stays deleted, and
        the rest stays. One that has ended is returned as it is."""
        request = _file_delete("DELETE", "FileDeleteCancel", container, job_id)
        return FileDeleteStatus.from_wire(self._must(request).payload)

    def wait_for_file_delete(
        self,
        container: str,
        job_id: str,
        timeout: float | None = None,
        poll_interval: float = 1.0,
        on_progress: Callable[[FileDeleteStatus], Any] | None = None,
    ) -> FileDeleteStatus:
        """Read a delete until it has ended: ``COMPLETED``, ``CANCELLED``, or ``FAILED``; check ``state`` and
        ``failed``. Times are in seconds; without ``timeout`` it waits as long as it takes. ``on_progress`` is called
        with the status after every read. Raises :class:`TimeoutError` when the delete has not ended in time (it goes
        on), and :class:`~pepperx.PepperXError` with status 404 when the container has no such delete."""
        wait = _DeleteWait(job_id, timeout, poll_interval)
        while True:
            status = wait.found(self.read_file_delete(container, job_id))
            if on_progress is not None:
                on_progress(status)
            delay = wait.delay(status)
            if delay is None:
                return status
            time.sleep(delay)

    def link(self, container: str, request: FileLinkRequest) -> FileEntry:
        """Give a file another name (``POST .../fs/link``) and return the new entry."""
        return FileEntry.from_wire(self._must(_link(container, request)).payload)

    def read_file(
        self, container: str, object_id: ObjectRef, offset: int = 0, count: int | None = None
    ) -> FileReadResult | None:
        """Read up to ``count`` bytes from ``offset`` (``GET .../fs/objects/{id}/data``); ``count`` None reads up to
        64 MiB. A read at or past the end returns the bytes there with ``eof`` True. None when the ID no longer names
        anything."""
        response = self._file(_read_data(container, object_id, offset, count), missing=True)
        return None if response is None else _read_result(response, offset)

    def open_file(self, container: str, object_id: ObjectRef) -> FileReader:
        """Open a file for reading as a seekable, read-only file-like object. Raises
        :class:`~pepperx.StaleObjectError` when the ID no longer names anything."""
        found = self.read_file_object(container, object_id)
        if found is None:
            raise _stale(container, object_id)
        return FileReader(self, container, found)

    def write_file(
        self,
        container: str,
        object_id: ObjectRef,
        offset: int,
        data: bytes,
        stable: bool = True,
        if_match: str | None = None,
    ) -> FileWriteResult:
        """Write bytes at ``offset`` (``PUT .../fs/objects/{id}/data``), at most 64 MiB. Past the end leaves a hole.
        ``stable`` (the default) commits before answering; False buffers the write on the controller that took it,
        which :meth:`commit_file` on the same controller commits. A full buffer raises
        :class:`~pepperx.WriteBufferFullError`."""
        request = _write_data(container, object_id, offset, data, stable, if_match)
        return FileWriteResult.from_wire(self._must(request).payload)

    def commit_file(self, container: str, object_id: ObjectRef) -> FileCommitResponse:
        """Commit this controller's buffered writes of a file (``POST .../fs/objects/{id}/commit``)."""
        return FileCommitResponse.from_wire(self._must(_commit(container, object_id)).payload)

    def write_file_by_path(
        self, container: str, path: KeyLike, data: bytes, create_parents: bool = True
    ) -> FileWriteResult:
        """Make the file at ``path`` hold ``data``: create it (and, with ``create_parents``, its folders) when it is
        missing, cut it to the new length when it is longer, and write. Data over 64 MiB goes in several stable writes,
        and the last one's result is returned."""
        entry = self.create_entry(container, ROOT, _file_at(path, create_parents))
        previous = entry.attributes.size_bytes if entry.attributes is not None else None
        if previous is None or previous > len(data):
            self.update_file_attributes(container, entry.object_id, FileAttributesUpdate(size_bytes=0))
        result = FileWriteResult()
        for offset, part in _chunks(bytes(data)):
            result = self.write_file(container, entry.object_id, offset, part)
        return result

    def read_file_by_path(
        self, container: str, path: KeyLike, offset: int = 0, count: int | None = None
    ) -> FileReadResult | None:
        """Read bytes of the file at ``path``, following links; None when the path does not exist."""
        resolution = self.resolve_path(container, path, follow_symlinks=True)
        if resolution is None:
            return None
        return self.read_file(container, resolution.object.object_id, offset, count)


class AsyncFileMethods:
    """The node filesystem API for the asynchronous REST and WebSocket clients, as :class:`FileMethods`."""

    async def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        """Send one request. With ``missing``, a 404 returns None; any other failure raises."""
        raise NotImplementedError

    async def _must(self, request: _FileRequest) -> _FileResponse:
        response = await self._file(request)
        if response is None:
            raise RuntimeError("The transport returned no answer.")
        return response

    async def resolve_path(
        self, container: str, path: KeyLike = "", follow_symlinks: bool = False
    ) -> FileResolution | None:
        """Resolve a path to its entry and object, or None when a part is missing; as
        :meth:`FileMethods.resolve_path`."""
        response = await self._file(_resolve(container, path, follow_symlinks), missing=True)
        return None if response is None else FileResolution.from_wire(response.payload)

    async def read_file_object(self, container: str, object_id: ObjectRef) -> FileObject | None:
        """An object's kind, size, ETag, and file attributes, or None when the ID no longer names anything."""
        response = await self._file(_read_object(container, object_id), missing=True)
        return None if response is None else FileObject.from_wire(response.payload)

    async def update_file_attributes(
        self, container: str, object_id: ObjectRef, update: FileAttributesUpdate, if_match: str | None = None
    ) -> FileObject:
        """Change attributes, truncate, or extend, and return the new object; as
        :meth:`FileMethods.update_file_attributes`."""
        return FileObject.from_wire((await self._must(_update(container, object_id, update, if_match))).payload)

    async def enumerate_entries(
        self, container: str, folder_id: ObjectRef = ROOT, query: FileEntryQuery | None = None
    ) -> EnumerationResult[FileEntry]:
        """One page of a folder's names."""
        return _page((await self._must(_enumerate(container, folder_id, query))).payload, FileEntry.from_wire)

    async def iterate_entries(
        self, container: str, folder_id: ObjectRef = ROOT, query: FileEntryQuery | None = None
    ) -> AsyncIterator[FileEntry]:
        """Every name in a folder, page by page, following ``continuation_token``. The query is not modified."""
        page = replace(query) if query else FileEntryQuery()
        while True:
            result = await self.enumerate_entries(container, folder_id, page)
            for entry in result.objects:
                yield entry
            if result.end_of_results or not result.objects or not result.continuation_token:
                return
            page.continuation_token = result.continuation_token
            page.skip = 0

    async def create_entry(self, container: str, parent_id: ObjectRef, request: FileEntryCreateRequest) -> FileEntry:
        """Create an empty file, a folder, or a link in a folder and return its entry."""
        return FileEntry.from_wire((await self._must(_create(container, parent_id, request))).payload)

    async def create_directories(self, container: str, path: str, mode: str | int | None = None) -> FileObject:
        """Create a folder and any missing folders above it (``mkdir -p``) and return the folder."""
        entry = await self.create_entry(container, ROOT, _directories(path, mode))
        found = await self.read_file_object(container, entry.object_id)
        if found is None:
            raise _stale(container, entry.object_id)
        return found

    async def remove_entry(
        self, container: str, parent_id: ObjectRef, name: KeyLike, expect_kind: FileKind | str | None = None
    ) -> bool:
        """Remove a name from a folder; False when it does not exist."""
        return await self._file(_remove(container, parent_id, name, expect_kind), missing=True) is not None

    async def rename(self, container: str, request: FileRenameRequest) -> FileRenameResult:
        """Rename or move a name inside the container."""
        return FileRenameResult.from_wire((await self._must(_rename(container, request))).payload)

    async def rename_path(
        self, container: str, source_path: str, target_path: str, replace: bool = False
    ) -> FileRenameResult:
        """Rename or move ``source_path`` to ``target_path``."""
        return await self.rename(
            container, FileRenameRequest(source_path=source_path, target_path=target_path, replace=replace)
        )

    async def delete_files(self, container: str, entries: Iterable[KeyLike | FileEntryReference]) -> FileDeleteStatus:
        """Delete files, links, and folders with everything in them; as :meth:`FileMethods.delete_files`."""
        return FileDeleteStatus.from_wire((await self._must(_delete_files(container, entries))).payload)

    async def read_file_delete(self, container: str, job_id: str) -> FileDeleteStatus | None:
        """How far a delete is, or None when the container has no such delete."""
        response = await self._file(_file_delete("GET", "FileDeleteRead", container, job_id), missing=True)
        return None if response is None else FileDeleteStatus.from_wire(response.payload)

    async def cancel_file_delete(self, container: str, job_id: str) -> FileDeleteStatus:
        """Stop a delete; what is deleted stays deleted."""
        request = _file_delete("DELETE", "FileDeleteCancel", container, job_id)
        return FileDeleteStatus.from_wire((await self._must(request)).payload)

    async def wait_for_file_delete(
        self,
        container: str,
        job_id: str,
        timeout: float | None = None,
        poll_interval: float = 1.0,
        on_progress: Callable[[FileDeleteStatus], Any] | None = None,
    ) -> FileDeleteStatus:
        """Read a delete until it has ended; as :meth:`FileMethods.wait_for_file_delete`. ``on_progress`` is awaited
        when it returns an awaitable."""
        wait = _DeleteWait(job_id, timeout, poll_interval)
        while True:
            status = wait.found(await self.read_file_delete(container, job_id))
            if on_progress is not None:
                reported = on_progress(status)
                if inspect.isawaitable(reported):
                    await reported
            delay = wait.delay(status)
            if delay is None:
                return status
            await asyncio.sleep(delay)

    async def link(self, container: str, request: FileLinkRequest) -> FileEntry:
        """Give a file another name and return the new entry."""
        return FileEntry.from_wire((await self._must(_link(container, request))).payload)

    async def read_file(
        self, container: str, object_id: ObjectRef, offset: int = 0, count: int | None = None
    ) -> FileReadResult | None:
        """Read up to ``count`` bytes from ``offset``; None when the ID no longer names anything."""
        response = await self._file(_read_data(container, object_id, offset, count), missing=True)
        return None if response is None else _read_result(response, offset)

    async def open_file(self, container: str, object_id: ObjectRef) -> AsyncFileReader:
        """Open a file for reading as a seekable, read-only reader with ``await read()``."""
        found = await self.read_file_object(container, object_id)
        if found is None:
            raise _stale(container, object_id)
        return AsyncFileReader(self, container, found)

    async def write_file(
        self,
        container: str,
        object_id: ObjectRef,
        offset: int,
        data: bytes,
        stable: bool = True,
        if_match: str | None = None,
    ) -> FileWriteResult:
        """Write bytes at ``offset``; as :meth:`FileMethods.write_file`."""
        request = _write_data(container, object_id, offset, data, stable, if_match)
        return FileWriteResult.from_wire((await self._must(request)).payload)

    async def commit_file(self, container: str, object_id: ObjectRef) -> FileCommitResponse:
        """Commit this controller's buffered writes of a file."""
        return FileCommitResponse.from_wire((await self._must(_commit(container, object_id))).payload)

    async def write_file_by_path(
        self, container: str, path: KeyLike, data: bytes, create_parents: bool = True
    ) -> FileWriteResult:
        """Make the file at ``path`` hold ``data``; as :meth:`FileMethods.write_file_by_path`."""
        entry = await self.create_entry(container, ROOT, _file_at(path, create_parents))
        previous = entry.attributes.size_bytes if entry.attributes is not None else None
        if previous is None or previous > len(data):
            await self.update_file_attributes(container, entry.object_id, FileAttributesUpdate(size_bytes=0))
        result = FileWriteResult()
        for offset, part in _chunks(bytes(data)):
            result = await self.write_file(container, entry.object_id, offset, part)
        return result

    async def read_file_by_path(
        self, container: str, path: KeyLike, offset: int = 0, count: int | None = None
    ) -> FileReadResult | None:
        """Read bytes of the file at ``path``, following links; None when the path does not exist."""
        resolution = await self.resolve_path(container, path, follow_symlinks=True)
        if resolution is None:
            return None
        return await self.read_file(container, resolution.object.object_id, offset, count)
