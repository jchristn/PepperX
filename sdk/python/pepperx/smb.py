"""File sharing for the REST and WebSocket clients: SMB shares and SMB accounts (``/v1.0/admin/smb/shares`` and
``/v1.0/admin/smb/accounts``). See "NFS exports, SMB shares, SMB accounts" in design/files/DX.md.

Shares and accounts work whether or not ``Smb.Enabled`` is set; a change reaches this controller's listener at once and
the other controllers shortly after. Shares are addressed by ID (``shr_...``), accounts by name, ignoring case. Over
WebSockets the envelope's ``Key`` is the share ID or the account name and the body is the REST body.
"""

from __future__ import annotations

from collections.abc import AsyncIterator, Iterator
from dataclasses import replace
from typing import Any

from .models import (
    EnumerationResult,
    SmbAccount,
    SmbAccountPasswordResult,
    SmbAccountQuery,
    SmbAccountRequest,
    SmbShare,
    SmbShareQuery,
    SmbShareRequest,
)
from .storage import _next_page, _page, _segment, _StorageRequest

_SHARES = "/v1.0/admin/smb/shares"
_ACCOUNTS = "/v1.0/admin/smb/accounts"


def _create_share(request: SmbShareRequest) -> _StorageRequest:
    return _StorageRequest("POST", _SHARES, "SmbShareCreate", body=request.to_wire())


def _enumerate_shares(query: SmbShareQuery | None) -> _StorageRequest:
    return _StorageRequest("POST", f"{_SHARES}/enumerate", "SmbShareList", body=(query or SmbShareQuery()).to_wire())


def _read_share(id: str) -> _StorageRequest:
    return _StorageRequest("GET", f"{_SHARES}/{_segment(id)}", "SmbShareRead", key=id)


def _update_share(id: str, request: SmbShareRequest) -> _StorageRequest:
    return _StorageRequest("PUT", f"{_SHARES}/{_segment(id)}", "SmbShareUpdate", key=id, body=request.to_wire())


def _delete_share(id: str) -> _StorageRequest:
    return _StorageRequest("DELETE", f"{_SHARES}/{_segment(id)}", "SmbShareDelete", key=id)


def _create_account(request: SmbAccountRequest) -> _StorageRequest:
    return _StorageRequest("POST", _ACCOUNTS, "SmbAccountCreate", body=request.to_wire())


def _enumerate_accounts(query: SmbAccountQuery | None) -> _StorageRequest:
    return _StorageRequest(
        "POST", f"{_ACCOUNTS}/enumerate", "SmbAccountList", body=(query or SmbAccountQuery()).to_wire()
    )


def _read_account(name: str) -> _StorageRequest:
    return _StorageRequest("GET", f"{_ACCOUNTS}/{_segment(name)}", "SmbAccountRead", key=name)


def _update_account(name: str, request: SmbAccountRequest) -> _StorageRequest:
    return _StorageRequest("PUT", f"{_ACCOUNTS}/{_segment(name)}", "SmbAccountUpdate", key=name, body=request.to_wire())


def _delete_account(name: str) -> _StorageRequest:
    return _StorageRequest("DELETE", f"{_ACCOUNTS}/{_segment(name)}", "SmbAccountDelete", key=name)


def _password(name: str, body: dict[str, Any]) -> _StorageRequest:
    return _StorageRequest(
        "PUT", f"{_ACCOUNTS}/{_segment(name)}/password", "SmbAccountSetPassword", key=name, body=body
    )


class SmbMethods:
    """SMB shares and accounts for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def create_smb_share(self, request: SmbShareRequest) -> SmbShare:
        """Create an SMB share (``POST /v1.0/admin/smb/shares``). ``container_name`` and ``client_networks`` are
        required. ``warnings`` says when clients cannot connect yet (SMB off, guests off) or when the share is lost on
        restart (Memory mode). Raises :class:`~pepperx.NotADirectoryError` when ``path`` is a file, and
        :class:`~pepperx.PepperXError` for a field that is not valid (400), a container, folder, or account that does
        not exist (404), or a name another share has, ignoring case (409)."""
        return SmbShare.from_wire(self._storage(_create_share(request)))

    def enumerate_smb_shares(self, query: SmbShareQuery | None = None) -> EnumerationResult[SmbShare]:
        """List SMB shares ordered by name, ignoring case (``POST /v1.0/admin/smb/shares/enumerate``)."""
        return _page(self._storage(_enumerate_shares(query)), SmbShare.from_wire)

    def iterate_smb_shares(self, query: SmbShareQuery | None = None) -> Iterator[SmbShare]:
        """Every SMB share that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else SmbShareQuery()
        while True:
            result = self.enumerate_smb_shares(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_smb_share(self, id: str) -> SmbShare | None:
        """Read an SMB share, with the folder's current path and the last client that connected, or None when it does
        not exist (``GET /v1.0/admin/smb/shares/{id}``)."""
        data = self._storage(_read_share(id), missing=True)
        return None if data is None else SmbShare.from_wire(data)

    def update_smb_share(self, id: str, request: SmbShareRequest) -> SmbShare:
        """Replace an SMB share (``PUT /v1.0/admin/smb/shares/{id}``). Every field is replaced; one left at its default
        takes that default. Connected clients see a changed ``read_only``, ``write_through_always``, or folder at their
        next request; a new name or access rule applies to the next connection."""
        return SmbShare.from_wire(self._storage(_update_share(id, request)))

    def delete_smb_share(self, id: str) -> bool:
        """Delete an SMB share (``DELETE /v1.0/admin/smb/shares/{id}``). The files stay. Returns False when it did not
        exist."""
        return self._storage(_delete_share(id), missing=True) is not None

    def create_smb_account(self, request: SmbAccountRequest) -> SmbAccount:
        """Create an SMB account (``POST /v1.0/admin/smb/accounts``). ``name`` is required. Without ``password`` the
        account cannot sign in until one is set. Raises :class:`~pepperx.PepperXError` for a field that is not valid or
        a password that is too short (400), or a name that is taken, ignoring case, or defined in ``Smb.Accounts``
        (409)."""
        return SmbAccount.from_wire(self._storage(_create_account(request)))

    def enumerate_smb_accounts(self, query: SmbAccountQuery | None = None) -> EnumerationResult[SmbAccount]:
        """List SMB accounts ordered by name, ignoring case (``POST /v1.0/admin/smb/accounts/enumerate``): accounts
        from ``Smb.Accounts`` (``SETTINGS``) and accounts made over the API (``API``)."""
        return _page(self._storage(_enumerate_accounts(query)), SmbAccount.from_wire)

    def iterate_smb_accounts(self, query: SmbAccountQuery | None = None) -> Iterator[SmbAccount]:
        """Every SMB account that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else SmbAccountQuery()
        while True:
            result = self.enumerate_smb_accounts(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_smb_account(self, name: str) -> SmbAccount | None:
        """Read an SMB account by name, ignoring case, or None when it does not exist
        (``GET /v1.0/admin/smb/accounts/{name}``)."""
        data = self._storage(_read_account(name), missing=True)
        return None if data is None else SmbAccount.from_wire(data)

    def update_smb_account(self, name: str, request: SmbAccountRequest) -> SmbAccount:
        """Replace an SMB account's ``uid``, ``gid``, and ``groups`` (``PUT /v1.0/admin/smb/accounts/{name}``). The
        password is kept; change it with :meth:`set_smb_account_password`. Raises :class:`~pepperx.PepperXError` with
        409 for an account defined in ``Smb.Accounts``."""
        return SmbAccount.from_wire(self._storage(_update_account(name, request)))

    def delete_smb_account(self, name: str) -> bool:
        """Delete an SMB account (``DELETE /v1.0/admin/smb/accounts/{name}``). Sessions already signed in keep working
        until they end. Returns False when it did not exist; raises :class:`~pepperx.PepperXError` with 409 for an
        account defined in ``Smb.Accounts``."""
        return self._storage(_delete_account(name), missing=True) is not None

    def set_smb_account_password(self, name: str, password: str) -> SmbAccountPasswordResult:
        """Set an SMB account's password (``PUT /v1.0/admin/smb/accounts/{name}/password`` with ``{"Password"}``). The
        answer's ``password`` is None. Raises :class:`~pepperx.PepperXError` for a password that is too short (400)."""
        return SmbAccountPasswordResult.from_wire(self._storage(_password(name, {"Password": password})))

    def generate_smb_account_password(self, name: str) -> SmbAccountPasswordResult:
        """Generate a password for an SMB account (``PUT /v1.0/admin/smb/accounts/{name}/password`` with
        ``{"Generate": true}``). The password is in the answer this once and never again."""
        return SmbAccountPasswordResult.from_wire(self._storage(_password(name, {"Generate": True})))


class AsyncSmbMethods:
    """SMB shares and accounts for the asynchronous REST and WebSocket clients, as :class:`SmbMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def create_smb_share(self, request: SmbShareRequest) -> SmbShare:
        """Create an SMB share; as :meth:`SmbMethods.create_smb_share`."""
        return SmbShare.from_wire(await self._storage(_create_share(request)))

    async def enumerate_smb_shares(self, query: SmbShareQuery | None = None) -> EnumerationResult[SmbShare]:
        """List SMB shares ordered by name, ignoring case; as :meth:`SmbMethods.enumerate_smb_shares`."""
        return _page(await self._storage(_enumerate_shares(query)), SmbShare.from_wire)

    async def iterate_smb_shares(self, query: SmbShareQuery | None = None) -> AsyncIterator[SmbShare]:
        """Every SMB share that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else SmbShareQuery()
        while True:
            result = await self.enumerate_smb_shares(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_smb_share(self, id: str) -> SmbShare | None:
        """Read an SMB share, or None when it does not exist; as :meth:`SmbMethods.read_smb_share`."""
        data = await self._storage(_read_share(id), missing=True)
        return None if data is None else SmbShare.from_wire(data)

    async def update_smb_share(self, id: str, request: SmbShareRequest) -> SmbShare:
        """Replace an SMB share; as :meth:`SmbMethods.update_smb_share`."""
        return SmbShare.from_wire(await self._storage(_update_share(id, request)))

    async def delete_smb_share(self, id: str) -> bool:
        """Delete an SMB share; False when it did not exist. As :meth:`SmbMethods.delete_smb_share`."""
        return await self._storage(_delete_share(id), missing=True) is not None

    async def create_smb_account(self, request: SmbAccountRequest) -> SmbAccount:
        """Create an SMB account; as :meth:`SmbMethods.create_smb_account`."""
        return SmbAccount.from_wire(await self._storage(_create_account(request)))

    async def enumerate_smb_accounts(self, query: SmbAccountQuery | None = None) -> EnumerationResult[SmbAccount]:
        """List SMB accounts ordered by name, ignoring case; as :meth:`SmbMethods.enumerate_smb_accounts`."""
        return _page(await self._storage(_enumerate_accounts(query)), SmbAccount.from_wire)

    async def iterate_smb_accounts(self, query: SmbAccountQuery | None = None) -> AsyncIterator[SmbAccount]:
        """Every SMB account that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else SmbAccountQuery()
        while True:
            result = await self.enumerate_smb_accounts(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_smb_account(self, name: str) -> SmbAccount | None:
        """Read an SMB account, or None when it does not exist; as :meth:`SmbMethods.read_smb_account`."""
        data = await self._storage(_read_account(name), missing=True)
        return None if data is None else SmbAccount.from_wire(data)

    async def update_smb_account(self, name: str, request: SmbAccountRequest) -> SmbAccount:
        """Replace an SMB account's IDs; as :meth:`SmbMethods.update_smb_account`."""
        return SmbAccount.from_wire(await self._storage(_update_account(name, request)))

    async def delete_smb_account(self, name: str) -> bool:
        """Delete an SMB account; False when it did not exist. As :meth:`SmbMethods.delete_smb_account`."""
        return await self._storage(_delete_account(name), missing=True) is not None

    async def set_smb_account_password(self, name: str, password: str) -> SmbAccountPasswordResult:
        """Set an SMB account's password; as :meth:`SmbMethods.set_smb_account_password`."""
        return SmbAccountPasswordResult.from_wire(await self._storage(_password(name, {"Password": password})))

    async def generate_smb_account_password(self, name: str) -> SmbAccountPasswordResult:
        """Generate a password for an SMB account, shown this once; as
        :meth:`SmbMethods.generate_smb_account_password`."""
        return SmbAccountPasswordResult.from_wire(await self._storage(_password(name, {"Generate": True})))
