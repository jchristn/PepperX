"""NFS exports for the REST clients: the folders of containers that NFS clients mount, kept on the controller
(``/v1.0/admin/nfs/exports``). See "NFS exports" in docs/REST_API.md.

An export is saved even while NFS is off; ``warnings`` on the answer to create and update says so, and warns about
``0.0.0.0/0`` or ``::/0`` networks and ``squash`` ``NONE``.
"""

from __future__ import annotations

from collections.abc import AsyncIterator, Iterator
from dataclasses import replace
from typing import Any

from .models import EnumerationResult, NfsExport, NfsExportQuery, NfsExportRequest
from .storage import _page, _segment, _StorageRequest

_PATH = "/v1.0/admin/nfs/exports"


def _create(request: NfsExportRequest) -> _StorageRequest:
    return _StorageRequest("POST", _PATH, "NfsExportCreate", body=request.to_wire())


def _enumerate(query: NfsExportQuery | None) -> _StorageRequest:
    return _StorageRequest("POST", f"{_PATH}/enumerate", "NfsExportList", body=(query or NfsExportQuery()).to_wire())


def _read(id: str) -> _StorageRequest:
    return _StorageRequest("GET", f"{_PATH}/{_segment(id)}", "NfsExportRead", key=id)


def _update(id: str, request: NfsExportRequest) -> _StorageRequest:
    return _StorageRequest("PUT", f"{_PATH}/{_segment(id)}", "NfsExportUpdate", key=id, body=request.to_wire())


def _delete(id: str) -> _StorageRequest:
    return _StorageRequest("DELETE", f"{_PATH}/{_segment(id)}", "NfsExportDelete", key=id)


def _advance(query: NfsExportQuery, result: EnumerationResult[NfsExport]) -> bool:
    """Point ``query`` at the page after ``result``; False when there is none."""
    if result.end_of_results or not result.objects:
        return False
    query.skip = 0 if result.continuation_token else query.skip + len(result.objects)
    query.continuation_token = result.continuation_token
    return True


class NfsExportMethods:
    """NFS exports for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def create_nfs_export(self, request: NfsExportRequest) -> NfsExport:
        """Create an NFS export (``POST /v1.0/admin/nfs/exports``); the answer carries ``warnings``. Raises
        :class:`~pepperx.NotADirectoryError` when ``path`` names a file, and :class:`~pepperx.PepperXError` for an
        invalid field (400, ``Context.Field`` in the body), a missing container or folder (404), or a taken name or TLS
        without a certificate (409)."""
        return NfsExport.from_wire(self._storage(_create(request)))

    def enumerate_nfs_exports(self, query: NfsExportQuery | None = None) -> EnumerationResult[NfsExport]:
        """List NFS exports, ordered by name (``POST /v1.0/admin/nfs/exports/enumerate``, the body form of
        ``GET /v1.0/admin/nfs/exports?container=&prefix=``)."""
        return _page(self._storage(_enumerate(query)), NfsExport.from_wire)

    def iterate_nfs_exports(self, query: NfsExportQuery | None = None) -> Iterator[NfsExport]:
        """Every NFS export that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else NfsExportQuery()
        while True:
            result = self.enumerate_nfs_exports(page)
            yield from result.objects
            if not _advance(page, result):
                return

    def read_nfs_export(self, id: str) -> NfsExport | None:
        """Read an NFS export (``GET /v1.0/admin/nfs/exports/{id}``), or None when it does not exist."""
        data = self._storage(_read(id), missing=True)
        return None if data is None else NfsExport.from_wire(data)

    def update_nfs_export(self, id: str, request: NfsExportRequest) -> NfsExport:
        """Replace an NFS export (``PUT /v1.0/admin/nfs/exports/{id}``). Every field is saved, so start from
        :meth:`NfsExportRequest.from_export` to change only some. Raises as :meth:`create_nfs_export`, and 404 when the
        export does not exist."""
        return NfsExport.from_wire(self._storage(_update(id, request)))

    def delete_nfs_export(self, id: str) -> bool:
        """Delete an NFS export (``DELETE /v1.0/admin/nfs/exports/{id}``). Returns False when it did not exist. The
        container and its data are not touched."""
        return self._storage(_delete(id), missing=True) is not None


class AsyncNfsExportMethods:
    """NFS exports for the asynchronous REST client, as :class:`NfsExportMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def create_nfs_export(self, request: NfsExportRequest) -> NfsExport:
        """Create an NFS export; as :meth:`NfsExportMethods.create_nfs_export`."""
        return NfsExport.from_wire(await self._storage(_create(request)))

    async def enumerate_nfs_exports(self, query: NfsExportQuery | None = None) -> EnumerationResult[NfsExport]:
        """List NFS exports, ordered by name; as :meth:`NfsExportMethods.enumerate_nfs_exports`."""
        return _page(await self._storage(_enumerate(query)), NfsExport.from_wire)

    async def iterate_nfs_exports(self, query: NfsExportQuery | None = None) -> AsyncIterator[NfsExport]:
        """Every NFS export that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else NfsExportQuery()
        while True:
            result = await self.enumerate_nfs_exports(page)
            for item in result.objects:
                yield item
            if not _advance(page, result):
                return

    async def read_nfs_export(self, id: str) -> NfsExport | None:
        """Read an NFS export, or None when it does not exist."""
        data = await self._storage(_read(id), missing=True)
        return None if data is None else NfsExport.from_wire(data)

    async def update_nfs_export(self, id: str, request: NfsExportRequest) -> NfsExport:
        """Replace an NFS export; as :meth:`NfsExportMethods.update_nfs_export`."""
        return NfsExport.from_wire(await self._storage(_update(id, request)))

    async def delete_nfs_export(self, id: str) -> bool:
        """Delete an NFS export. Returns False when it did not exist."""
        return await self._storage(_delete(id), missing=True) is not None
