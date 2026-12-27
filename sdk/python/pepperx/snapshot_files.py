"""Snapshots as folders and files for the REST clients: what NFS clients see in ``.snapshot`` and SMB clients as
previous versions. See the Node filesystem API section of docs/REST_API.md."""

from __future__ import annotations

from typing import Any
from urllib.parse import quote

from .files import MAX_RANGE_BYTES, ObjectRef, _FileRequest, _FileResponse, _fs, _named_query, _read_result, _ref
from .keys import KeyLike
from .models import FileReadResult, FolderSnapshot, SnapshotFile, SnapshotFileList
from .snapshots import _snapshot


def _get(container: str, path: str, raw: bool = False) -> _FileRequest:
    return _FileRequest("GET", path, "", container, {}, raw=raw)


def _folder_snapshots(container: str, object_id: ObjectRef) -> _FileRequest:
    return _get(container, _fs(container, f"/objects/{_ref(object_id)}/snapshots"))


def _at(
    container: str, snapshot: str, what: str, path: KeyLike, node_id: str | None, query: str = "", raw: bool = False
) -> _FileRequest:
    if node_id is not None and len(path) > 0:
        raise ValueError("Give path or node_id, not both.")
    where = _named_query("path", path) if node_id is None else "node=" + quote(node_id, safe="")
    return _get(container, _snapshot(container, snapshot, f"/fs/{what}?{where}{query}"), raw)


def _payload(response: _FileResponse | None) -> Any:
    if response is None:
        raise RuntimeError("The transport returned no answer.")
    return response.payload


class SnapshotFileMethods:
    """Snapshots as folders and files for the synchronous REST client."""

    def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        """Send one request. With ``missing``, a 404 returns None; any other failure raises."""
        raise NotImplementedError

    def list_folder_snapshots(self, container: str, object_id: ObjectRef) -> list[FolderSnapshot]:
        """The snapshots that hold a live folder, newest first, with the path it had in each
        (``GET .../fs/objects/{id}/snapshots``): what NFS shows in ``.snapshot`` and SMB as previous versions. Raises
        :class:`~pepperx.StaleObjectError` or :class:`~pepperx.NotADirectoryError`."""
        response = self._file(_folder_snapshots(container, object_id))
        return [FolderSnapshot.from_wire(item) for item in _payload(response)]

    def read_snapshot_file(
        self, container: str, snapshot: str, path: KeyLike = "", node_id: str | None = None
    ) -> SnapshotFile | None:
        """What a snapshot holds at a path (``""`` is the root folder) or at the ``node_id`` of an entry: kind, size,
        attributes as they were, and a link's target. None when there is no such snapshot or it does not hold it."""
        response = self._file(_at(container, snapshot, "entry", path, node_id), missing=True)
        return None if response is None else SnapshotFile.from_wire(response.payload)

    def list_snapshot_files(
        self,
        container: str,
        snapshot: str,
        path: KeyLike = "",
        node_id: str | None = None,
        max_results: int = 100,
        continuation_token: str | None = None,
    ) -> SnapshotFileList:
        """List a folder of a snapshot by page, in byte order. Raises :class:`~pepperx.NotADirectoryError` for
        anything else."""
        query = f"&maxResults={max(1, min(max_results, 1000))}"
        if continuation_token:
            query += "&continuationToken=" + quote(continuation_token, safe="")
        response = self._file(_at(container, snapshot, "entries", path, node_id, query))
        return SnapshotFileList.from_wire(_payload(response))

    def read_snapshot_file_data(
        self,
        container: str,
        snapshot: str,
        path: KeyLike = "",
        offset: int = 0,
        count: int | None = None,
        node_id: str | None = None,
    ) -> FileReadResult | None:
        """Read up to ``count`` bytes of a file as a snapshot holds it. A read past the end returns no bytes with
        ``eof`` True. None when there is no such snapshot or it does not hold the file. The answer has no ETag, object
        ID, or change counter. A folder raises :class:`~pepperx.IsADirectoryError`."""
        if offset < 0:
            raise ValueError("offset must not be negative.")
        if count is not None and not 0 <= count <= MAX_RANGE_BYTES:
            raise ValueError(f"count must be 0 to {MAX_RANGE_BYTES}.")
        query = f"&offset={offset}" + ("" if count is None else f"&count={count}")
        response = self._file(_at(container, snapshot, "data", path, node_id, query, raw=True), missing=True)
        return None if response is None else _read_result(response, offset)


class AsyncSnapshotFileMethods:
    """Snapshots as folders and files for the asynchronous REST client, as :class:`SnapshotFileMethods`."""

    async def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        """Send one request. With ``missing``, a 404 returns None; any other failure raises."""
        raise NotImplementedError

    async def list_folder_snapshots(self, container: str, object_id: ObjectRef) -> list[FolderSnapshot]:
        """The snapshots that hold a live folder, newest first, with the path it had in each
        (``GET .../fs/objects/{id}/snapshots``): what NFS shows in ``.snapshot`` and SMB as previous versions. Raises
        :class:`~pepperx.StaleObjectError` or :class:`~pepperx.NotADirectoryError`."""
        response = await self._file(_folder_snapshots(container, object_id))
        return [FolderSnapshot.from_wire(item) for item in _payload(response)]

    async def read_snapshot_file(
        self, container: str, snapshot: str, path: KeyLike = "", node_id: str | None = None
    ) -> SnapshotFile | None:
        """What a snapshot holds at a path (``""`` is the root folder) or at the ``node_id`` of an entry: kind, size,
        attributes as they were, and a link's target. None when there is no such snapshot or it does not hold it."""
        response = await self._file(_at(container, snapshot, "entry", path, node_id), missing=True)
        return None if response is None else SnapshotFile.from_wire(response.payload)

    async def list_snapshot_files(
        self,
        container: str,
        snapshot: str,
        path: KeyLike = "",
        node_id: str | None = None,
        max_results: int = 100,
        continuation_token: str | None = None,
    ) -> SnapshotFileList:
        """List a folder of a snapshot by page, in byte order. Raises :class:`~pepperx.NotADirectoryError` for
        anything else."""
        query = f"&maxResults={max(1, min(max_results, 1000))}"
        if continuation_token:
            query += "&continuationToken=" + quote(continuation_token, safe="")
        response = await self._file(_at(container, snapshot, "entries", path, node_id, query))
        return SnapshotFileList.from_wire(_payload(response))

    async def read_snapshot_file_data(
        self,
        container: str,
        snapshot: str,
        path: KeyLike = "",
        offset: int = 0,
        count: int | None = None,
        node_id: str | None = None,
    ) -> FileReadResult | None:
        """Read up to ``count`` bytes of a file as a snapshot holds it. A read past the end returns no bytes with
        ``eof`` True. None when there is no such snapshot or it does not hold the file. The answer has no ETag, object
        ID, or change counter. A folder raises :class:`~pepperx.IsADirectoryError`."""
        if offset < 0:
            raise ValueError("offset must not be negative.")
        if count is not None and not 0 <= count <= MAX_RANGE_BYTES:
            raise ValueError(f"count must be 0 to {MAX_RANGE_BYTES}.")
        query = f"&offset={offset}" + ("" if count is None else f"&count={count}")
        response = await self._file(_at(container, snapshot, "data", path, node_id, query, raw=True), missing=True)
        return None if response is None else _read_result(response, offset)
