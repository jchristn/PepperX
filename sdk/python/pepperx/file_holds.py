"""Open files and byte-range locks of NFS and SMB clients for the REST and WebSocket clients
(``/v1.0/admin/files/holds``), and their release. The list covers every node, and Warden's NFS and SMB servers.

A release is meant for a client that is known to be gone: nothing checks that it is.
"""

from __future__ import annotations

from collections.abc import AsyncIterator, Iterator
from dataclasses import replace
from typing import Any

from .models import EnumerationResult, FileHold, FileHoldQuery, FileHoldReleaseRequest, FileHoldReleaseResult
from .storage import _next_page, _page, _StorageRequest

_HOLDS = "/v1.0/admin/files/holds"


def _enumerate(query: FileHoldQuery | None) -> _StorageRequest:
    body = (query or FileHoldQuery()).to_wire()
    return _StorageRequest("POST", f"{_HOLDS}/enumerate", "FileHoldEnumerate", body=body)


def _release(request: FileHoldReleaseRequest) -> _StorageRequest:
    return _StorageRequest("POST", f"{_HOLDS}/release", "FileHoldRelease", body=request.to_wire())


class FileHoldMethods:
    """Open files and locks of NFS and SMB clients for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def enumerate_file_holds(self, query: FileHoldQuery | None = None) -> EnumerationResult[FileHold]:
        """List the open files and byte-range locks of NFS and SMB clients, the oldest first
        (``POST /v1.0/admin/files/holds/enumerate``)."""
        return _page(self._storage(_enumerate(query)), FileHold.from_wire)

    def iterate_file_holds(self, query: FileHoldQuery | None = None) -> Iterator[FileHold]:
        """Every open file and lock that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else FileHoldQuery()
        while True:
            result = self.enumerate_file_holds(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def release_file_holds(self, request: FileHoldReleaseRequest) -> FileHoldReleaseResult:
        """Release one open file or lock (``id``), or everything a client holds (``client_id``)
        (``POST /v1.0/admin/files/holds/release``).

        Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its
        lock or open file without being asked, and another client may change the file. An open takes its locks along.
        The call takes up to about 10 seconds when another node or a Warden serves the client; what that server has not
        answered by then is ``PENDING``, and the server does it when it can. Raises :class:`~pepperx.PepperXError` when
        the request names neither or both of the two, or the client ID of 32 zeros (400), and when nothing matches any
        more (404)."""
        return FileHoldReleaseResult.from_wire(self._storage(_release(request)))


class AsyncFileHoldMethods:
    """Open files and locks of NFS and SMB clients for the asynchronous REST and WebSocket clients, as
    :class:`FileHoldMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def enumerate_file_holds(self, query: FileHoldQuery | None = None) -> EnumerationResult[FileHold]:
        """List open files and locks, the oldest first; as :meth:`FileHoldMethods.enumerate_file_holds`."""
        return _page(await self._storage(_enumerate(query)), FileHold.from_wire)

    async def iterate_file_holds(self, query: FileHoldQuery | None = None) -> AsyncIterator[FileHold]:
        """Every open file and lock that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else FileHoldQuery()
        while True:
            result = await self.enumerate_file_holds(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def release_file_holds(self, request: FileHoldReleaseRequest) -> FileHoldReleaseResult:
        """Release one open file or lock, or everything a client holds. Meant for a client that is known to be gone:
        nothing checks that it is, and a client that is still there loses its lock or open file without being asked. As
        :meth:`FileHoldMethods.release_file_holds`."""
        return FileHoldReleaseResult.from_wire(await self._storage(_release(request)))
