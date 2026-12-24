"""Key renames for the REST clients: the keys the 0.7.0 migration renamed because they could not be file paths, ordered
by container then old key. See the Key renames section of docs/REST_API.md.

A Memory-mode node has nothing to migrate and lists none. A record whose old key was not text has ``old_key`` None and
``old_key_base64`` set.
"""

from __future__ import annotations

from collections.abc import AsyncIterator, Iterator
from dataclasses import replace
from typing import Any
from urllib.parse import quote

from .models import EnumerationResult, KeyRename, KeyRenameQuery
from .storage import _next_page, _page, _StorageRequest

_PATH = "/v1.0/admin/key-renames"
_CSV = "text/csv"
CSV_HEADER = "container,old_key,old_key_base64,new_key,rule,renamed_utc"
"""The header row of :meth:`KeyRenameMethods.export_key_renames_csv`."""


def _enumerate(query: KeyRenameQuery | None) -> _StorageRequest:
    return _StorageRequest("POST", f"{_PATH}/enumerate", "", body=(query or KeyRenameQuery()).to_wire())


def _csv_path(query: KeyRenameQuery | None) -> str:
    params = (query or KeyRenameQuery()).to_params()
    if not params:
        return _PATH
    return _PATH + "?" + "&".join(f"{name}={quote(value, safe='')}" for name, value in params)


class KeyRenameMethods:
    """Key renames for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def _get_text(self, path: str, accept: str) -> str:
        """Send a GET with an ``Accept`` header and return the body as text."""
        raise NotImplementedError

    def enumerate_key_renames(self, query: KeyRenameQuery | None = None) -> EnumerationResult[KeyRename]:
        """List the keys the 0.7.0 migration renamed (``POST /v1.0/admin/key-renames/enumerate``)."""
        return _page(self._storage(_enumerate(query)), KeyRename.from_wire)

    def iterate_key_renames(self, query: KeyRenameQuery | None = None) -> Iterator[KeyRename]:
        """Every key rename that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else KeyRenameQuery()
        while True:
            result = self.enumerate_key_renames(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def export_key_renames_csv(self, query: KeyRenameQuery | None = None) -> str:
        """Every key rename that matches the filters as CSV (``GET /v1.0/admin/key-renames`` with
        ``Accept: text/csv``), unpaged, header row first (:data:`CSV_HEADER`). Only ``container``, ``rule``,
        ``created_after_utc``, and ``created_before_utc`` apply; paging is ignored."""
        return self._get_text(_csv_path(query), _CSV)


class AsyncKeyRenameMethods:
    """Key renames for the asynchronous REST client, as :class:`KeyRenameMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def _get_text(self, path: str, accept: str) -> str:
        """Send a GET with an ``Accept`` header and return the body as text."""
        raise NotImplementedError

    async def enumerate_key_renames(self, query: KeyRenameQuery | None = None) -> EnumerationResult[KeyRename]:
        """List the keys the 0.7.0 migration renamed (``POST /v1.0/admin/key-renames/enumerate``)."""
        return _page(await self._storage(_enumerate(query)), KeyRename.from_wire)

    async def iterate_key_renames(self, query: KeyRenameQuery | None = None) -> AsyncIterator[KeyRename]:
        """Every key rename that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else KeyRenameQuery()
        while True:
            result = await self.enumerate_key_renames(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def export_key_renames_csv(self, query: KeyRenameQuery | None = None) -> str:
        """Every key rename that matches the filters as CSV, unpaged, header row first; as
        :meth:`KeyRenameMethods.export_key_renames_csv`."""
        return await self._get_text(_csv_path(query), _CSV)
