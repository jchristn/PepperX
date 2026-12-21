"""Container snapshots and clones for the REST clients: take, list, read, and delete snapshots; browse their objects;
roll a container back; restore some keys; clone a snapshot or a live container; and manage snapshot schedules. See the
Snapshots section of docs/REST_API.md.

Snapshots need Durable mode: a node without a metadata database raises :class:`~pepperx.NotSupportedInModeError`.
Reads return None and deletes False when the snapshot, schedule, or container does not exist.
"""

from __future__ import annotations

from collections.abc import Iterable
from typing import Any, Callable, TypeVar
from urllib.parse import quote

from .keys import KeyLike, key_query
from .models import (
    CloneCreateRequest,
    CloneRecord,
    ContainerLineage,
    ContainerSnapshotSpace,
    EnumerationResult,
    Snapshot,
    SnapshotCreateRequest,
    SnapshotListRequest,
    SnapshotObjectListRequest,
    SnapshotObjectRecord,
    SnapshotRestoreRequest,
    SnapshotRestoreResult,
    SnapshotRollbackRequest,
    SnapshotRollbackResult,
    SnapshotSchedule,
    SnapshotScheduleListRequest,
    SnapshotScheduleRequest,
)
from .storage import _page, _StorageRequest

T = TypeVar("T")


def _segment(value: str, what: str) -> str:
    """A name or identifier as a path segment."""
    if not value:
        raise ValueError(f"{what} is required.")
    return quote(value, safe="")


def _query(params: list[tuple[str, str]]) -> str:
    """``?a=1&b=2`` with every value percent-encoded."""
    return "?" + "&".join(f"{name}={quote(value, safe='')}" for name, value in params) if params else ""


def _container(container: str, suffix: str = "") -> str:
    return f"/v1.0/containers/{_segment(container, 'A container name')}{suffix}"


def _snapshot(container: str, snapshot: str, suffix: str = "") -> str:
    return _container(container, f"/snapshots/{_segment(snapshot, 'A snapshot name or identifier')}{suffix}")


def _schedule(container: str, schedule: str) -> str:
    return _container(container, f"/snapshot-schedules/{_segment(schedule, 'A schedule name')}")


def _by_id(id: str) -> str:
    return f"/v1.0/snapshots/{_segment(id, 'A snapshot identifier')}"


def _version(version_id: str | None) -> str:
    return "" if version_id is None else "&versionId=" + quote(version_id, safe="")


def snapshot_object_path(container: str, snapshot: str, key: KeyLike, version_id: str | None = None) -> str:
    """The path that reads an object as a snapshot holds it."""
    return _snapshot(container, snapshot, f"/object?{key_query(key)}{_version(version_id)}")


def _all_params(request: SnapshotListRequest | None, containers: Iterable[str] | None) -> list[tuple[str, str]]:
    params = (request or SnapshotListRequest()).to_params()
    if containers is not None:
        names = list(containers)
        if names:
            params.append(("containers", ",".join(names)))
    return params


def _get(path: str) -> _StorageRequest:
    return _StorageRequest("GET", path, "")


def _send(method: str, path: str, body: dict[str, Any] | None = None) -> _StorageRequest:
    return _StorageRequest(method, path, "", body=body)


def _map(data: Any, build: Callable[[dict[str, Any]], T]) -> T | None:
    return None if data is None else build(data)


class SnapshotMethods:
    """Snapshots and clones for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def create_snapshot(self, container: str, request: SnapshotCreateRequest | None = None) -> Snapshot:
        """Take a snapshot of a container (``POST /v1.0/containers/{container}/snapshots``). No payload is copied;
        writers wait at most ``Snapshots.MaxCaptureStallMs`` while the instant is fixed. Returns once it is ready."""
        body = (request or SnapshotCreateRequest()).to_wire()
        return Snapshot.from_wire(self._storage(_send("POST", _container(container, "/snapshots"), body)))

    def list_snapshots(self, container: str, request: SnapshotListRequest | None = None) -> EnumerationResult[Snapshot]:
        """List a container's snapshots, newest first, including those of a deleted container that had this name."""
        path = _container(container, "/snapshots") + _query((request or SnapshotListRequest()).to_params())
        return _page(self._storage(_get(path)), Snapshot.from_wire)

    def list_all_snapshots(
        self, request: SnapshotListRequest | None = None, containers: Iterable[str] | None = None
    ) -> EnumerationResult[Snapshot]:
        """List every container's snapshots, newest first (``GET /v1.0/snapshots``); with ``containers``, only those
        of these container names (at most 1000)."""
        return _page(
            self._storage(_get("/v1.0/snapshots" + _query(_all_params(request, containers)))), Snapshot.from_wire
        )

    def read_snapshot(self, container: str, snapshot: str) -> Snapshot | None:
        """Read a snapshot by name or identifier, or None when there is none."""
        return _map(self._storage(_get(_snapshot(container, snapshot)), missing=True), Snapshot.from_wire)

    def read_snapshot_by_id(self, id: str) -> Snapshot | None:
        """Read a snapshot by identifier (``snp_...``), or None when there is none."""
        return _map(self._storage(_get(_by_id(id)), missing=True), Snapshot.from_wire)

    def delete_snapshot(self, container: str, snapshot: str) -> bool:
        """Delete a snapshot; payloads only it held are reclaimed. False when there was none. Raises
        :class:`~pepperx.PepperXError` (``CLONE_IN_PROGRESS``) while a clone copies from it."""
        return self._storage(_send("DELETE", _snapshot(container, snapshot)), missing=True) is not None

    def delete_snapshot_by_id(self, id: str) -> bool:
        """Delete a snapshot by identifier. False when there was none."""
        return self._storage(_send("DELETE", _by_id(id)), missing=True) is not None

    def list_snapshot_objects(
        self, container: str, snapshot: str, request: SnapshotObjectListRequest | None = None
    ) -> EnumerationResult[SnapshotObjectRecord]:
        """List a snapshot's objects in key order (records, no payload). Objects whose expiry has passed are left
        out."""
        path = _snapshot(container, snapshot, "/objects") + _query((request or SnapshotObjectListRequest()).to_params())
        return _page(self._storage(_get(path)), SnapshotObjectRecord.from_wire)

    def read_snapshot_object_metadata(
        self, container: str, snapshot: str, key: KeyLike, version_id: str | None = None
    ) -> SnapshotObjectRecord | None:
        """Read the record of an object in a snapshot, or None when the snapshot or the key is not there."""
        path = _snapshot(container, snapshot, f"/object/metadata?{key_query(key)}{_version(version_id)}")
        return _map(self._storage(_get(path), missing=True), SnapshotObjectRecord.from_wire)

    def rollback_snapshot(
        self, container: str, snapshot: str, request: SnapshotRollbackRequest | None = None
    ) -> SnapshotRollbackResult:
        """Make the container match the snapshot. With ``preserve_current`` (the default) a safety snapshot is taken
        first, so the rollback can be undone by rolling back to it."""
        body = (request or SnapshotRollbackRequest()).to_wire()
        return SnapshotRollbackResult.from_wire(
            self._storage(_send("POST", _snapshot(container, snapshot, "/rollback"), body))
        )

    def restore_snapshot(
        self, container: str, snapshot: str, request: SnapshotRestoreRequest | None = None
    ) -> SnapshotRestoreResult:
        """Restore some or all of a snapshot's current objects, into the container or into ``target_container``."""
        body = (request or SnapshotRestoreRequest()).to_wire()
        return SnapshotRestoreResult.from_wire(
            self._storage(_send("POST", _snapshot(container, snapshot, "/restore"), body))
        )

    def clone_snapshot(self, container: str, snapshot: str, request: CloneCreateRequest) -> CloneRecord:
        """Create a new container (``request.name``) as an independent full copy of the snapshot. Returns at once
        with state ``COPYING``, or with ``wait`` once the copy finishes."""
        return CloneRecord.from_wire(
            self._storage(_send("POST", _snapshot(container, snapshot, "/clone"), request.to_wire()))
        )

    def clone_container(self, container: str, request: CloneCreateRequest) -> CloneRecord:
        """Create a new container (``request.name``) as an independent full copy of this container now."""
        return CloneRecord.from_wire(self._storage(_send("POST", _container(container, "/clone"), request.to_wire())))

    def read_clone(self, container: str) -> CloneRecord | None:
        """Read the clone record of a container made by a clone, or None when it is not a clone."""
        return _map(self._storage(_get(_container(container, "/clone")), missing=True), CloneRecord.from_wire)

    def read_snapshot_space(self, container: str) -> ContainerSnapshotSpace | None:
        """How a container's space divides among live data and its snapshots, or None when there is no container."""
        return _map(
            self._storage(_get(_container(container, "/snapshot-space")), missing=True),
            ContainerSnapshotSpace.from_wire,
        )

    def read_lineage(self, container: str) -> ContainerLineage | None:
        """What a container was cloned from and the clones made from it, or None when there is no container."""
        return _map(self._storage(_get(_container(container, "/lineage")), missing=True), ContainerLineage.from_wire)

    def list_snapshot_schedules(
        self, container: str, request: SnapshotScheduleListRequest | None = None
    ) -> EnumerationResult[SnapshotSchedule]:
        """List a container's snapshot schedules by name."""
        path = _container(container, "/snapshot-schedules") + _query(
            (request or SnapshotScheduleListRequest()).to_params()
        )
        return _page(self._storage(_get(path)), SnapshotSchedule.from_wire)

    def put_snapshot_schedule(
        self, container: str, schedule: str, request: SnapshotScheduleRequest
    ) -> SnapshotSchedule:
        """Create or replace a schedule."""
        return SnapshotSchedule.from_wire(
            self._storage(_send("PUT", _schedule(container, schedule), request.to_wire()))
        )

    def read_snapshot_schedule(self, container: str, schedule: str) -> SnapshotSchedule | None:
        """Read a schedule with its next and last run, or None when there is none."""
        return _map(self._storage(_get(_schedule(container, schedule)), missing=True), SnapshotSchedule.from_wire)

    def delete_snapshot_schedule(self, container: str, schedule: str) -> bool:
        """Delete a schedule; the snapshots it took stay. False when there was none."""
        return self._storage(_send("DELETE", _schedule(container, schedule)), missing=True) is not None


class AsyncSnapshotMethods:
    """Snapshots and clones for the asynchronous REST client. Each method is the one of :class:`SnapshotMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def create_snapshot(self, container: str, request: SnapshotCreateRequest | None = None) -> Snapshot:
        """Take a snapshot of a container."""
        body = (request or SnapshotCreateRequest()).to_wire()
        return Snapshot.from_wire(await self._storage(_send("POST", _container(container, "/snapshots"), body)))

    async def list_snapshots(
        self, container: str, request: SnapshotListRequest | None = None
    ) -> EnumerationResult[Snapshot]:
        """List a container's snapshots, newest first."""
        path = _container(container, "/snapshots") + _query((request or SnapshotListRequest()).to_params())
        return _page(await self._storage(_get(path)), Snapshot.from_wire)

    async def list_all_snapshots(
        self, request: SnapshotListRequest | None = None, containers: Iterable[str] | None = None
    ) -> EnumerationResult[Snapshot]:
        """List every container's snapshots, newest first."""
        data = await self._storage(_get("/v1.0/snapshots" + _query(_all_params(request, containers))))
        return _page(data, Snapshot.from_wire)

    async def read_snapshot(self, container: str, snapshot: str) -> Snapshot | None:
        """Read a snapshot by name or identifier, or None."""
        return _map(await self._storage(_get(_snapshot(container, snapshot)), missing=True), Snapshot.from_wire)

    async def read_snapshot_by_id(self, id: str) -> Snapshot | None:
        """Read a snapshot by identifier, or None."""
        return _map(await self._storage(_get(_by_id(id)), missing=True), Snapshot.from_wire)

    async def delete_snapshot(self, container: str, snapshot: str) -> bool:
        """Delete a snapshot. False when there was none."""
        return await self._storage(_send("DELETE", _snapshot(container, snapshot)), missing=True) is not None

    async def delete_snapshot_by_id(self, id: str) -> bool:
        """Delete a snapshot by identifier. False when there was none."""
        return await self._storage(_send("DELETE", _by_id(id)), missing=True) is not None

    async def list_snapshot_objects(
        self, container: str, snapshot: str, request: SnapshotObjectListRequest | None = None
    ) -> EnumerationResult[SnapshotObjectRecord]:
        """List a snapshot's objects in key order."""
        path = _snapshot(container, snapshot, "/objects") + _query((request or SnapshotObjectListRequest()).to_params())
        return _page(await self._storage(_get(path)), SnapshotObjectRecord.from_wire)

    async def read_snapshot_object_metadata(
        self, container: str, snapshot: str, key: KeyLike, version_id: str | None = None
    ) -> SnapshotObjectRecord | None:
        """Read the record of an object in a snapshot, or None."""
        path = _snapshot(container, snapshot, f"/object/metadata?{key_query(key)}{_version(version_id)}")
        return _map(await self._storage(_get(path), missing=True), SnapshotObjectRecord.from_wire)

    async def rollback_snapshot(
        self, container: str, snapshot: str, request: SnapshotRollbackRequest | None = None
    ) -> SnapshotRollbackResult:
        """Make the container match the snapshot."""
        body = (request or SnapshotRollbackRequest()).to_wire()
        data = await self._storage(_send("POST", _snapshot(container, snapshot, "/rollback"), body))
        return SnapshotRollbackResult.from_wire(data)

    async def restore_snapshot(
        self, container: str, snapshot: str, request: SnapshotRestoreRequest | None = None
    ) -> SnapshotRestoreResult:
        """Restore some or all of a snapshot's current objects."""
        body = (request or SnapshotRestoreRequest()).to_wire()
        data = await self._storage(_send("POST", _snapshot(container, snapshot, "/restore"), body))
        return SnapshotRestoreResult.from_wire(data)

    async def clone_snapshot(self, container: str, snapshot: str, request: CloneCreateRequest) -> CloneRecord:
        """Create a new container as a full copy of the snapshot."""
        data = await self._storage(_send("POST", _snapshot(container, snapshot, "/clone"), request.to_wire()))
        return CloneRecord.from_wire(data)

    async def clone_container(self, container: str, request: CloneCreateRequest) -> CloneRecord:
        """Create a new container as a full copy of this container now."""
        return CloneRecord.from_wire(
            await self._storage(_send("POST", _container(container, "/clone"), request.to_wire()))
        )

    async def read_clone(self, container: str) -> CloneRecord | None:
        """Read the clone record of a container made by a clone, or None."""
        return _map(await self._storage(_get(_container(container, "/clone")), missing=True), CloneRecord.from_wire)

    async def read_snapshot_space(self, container: str) -> ContainerSnapshotSpace | None:
        """How a container's space divides among live data and its snapshots, or None."""
        data = await self._storage(_get(_container(container, "/snapshot-space")), missing=True)
        return _map(data, ContainerSnapshotSpace.from_wire)

    async def read_lineage(self, container: str) -> ContainerLineage | None:
        """What a container was cloned from and the clones made from it, or None."""
        return _map(
            await self._storage(_get(_container(container, "/lineage")), missing=True), ContainerLineage.from_wire
        )

    async def list_snapshot_schedules(
        self, container: str, request: SnapshotScheduleListRequest | None = None
    ) -> EnumerationResult[SnapshotSchedule]:
        """List a container's snapshot schedules by name."""
        path = _container(container, "/snapshot-schedules") + _query(
            (request or SnapshotScheduleListRequest()).to_params()
        )
        return _page(await self._storage(_get(path)), SnapshotSchedule.from_wire)

    async def put_snapshot_schedule(
        self, container: str, schedule: str, request: SnapshotScheduleRequest
    ) -> SnapshotSchedule:
        """Create or replace a schedule."""
        return SnapshotSchedule.from_wire(
            await self._storage(_send("PUT", _schedule(container, schedule), request.to_wire()))
        )

    async def read_snapshot_schedule(self, container: str, schedule: str) -> SnapshotSchedule | None:
        """Read a schedule, or None."""
        return _map(await self._storage(_get(_schedule(container, schedule)), missing=True), SnapshotSchedule.from_wire)

    async def delete_snapshot_schedule(self, container: str, schedule: str) -> bool:
        """Delete a schedule. False when there was none."""
        return await self._storage(_send("DELETE", _schedule(container, schedule)), missing=True) is not None
