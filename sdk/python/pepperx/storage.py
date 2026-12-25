"""Storage administration for the REST and WebSocket clients: cluster members, storage nodes, volumes, protection
policies, jobs, files without a database row, and rebalance plans. See the Storage section of docs/REST_API.md.

In Memory mode everything can be read, and every change raises :class:`~pepperx.NotSupportedInModeError`.
"""

from __future__ import annotations

import asyncio
import inspect
import time
from collections.abc import AsyncIterator, Iterator
from dataclasses import dataclass, replace
from typing import Any, Callable, TypeVar
from urllib.parse import quote

from .errors import create_error
from .models import (
    ApiError,
    ClusterMember,
    ClusterQuery,
    ContainerProtection,
    ContainerProtectionRequest,
    EnumerationQuery,
    EnumerationResult,
    Job,
    JobKindInfo,
    JobQuery,
    JobSchedule,
    JobScheduleUpdateRequest,
    JobSummary,
    LivenessLoop,
    OrphanPurgeRequest,
    OrphanShard,
    OrphanShardQuery,
    ProtectionPolicy,
    ProtectionPolicyQuery,
    ProtectionPolicyRequest,
    RebalanceMove,
    RebalanceMoveQuery,
    RebalancePlan,
    RebalancePlanQuery,
    StorageHealth,
    StorageJob,
    StorageJobQuery,
    StorageJobState,
    StorageNode,
    StorageNodeQuery,
    StorageVolume,
    StorageVolumeQuery,
    UnreadableObject,
    UnreadableObjectQuery,
)

T = TypeVar("T")

_ENDED = (StorageJobState.COMPLETED, StorageJobState.FAILED, StorageJobState.CANCELLED)


@dataclass(frozen=True)
class _StorageRequest:
    """One request, in the terms of both transports. ``websocket_body`` has the fields that REST takes in the query."""

    method: str
    path: str
    operation: str
    key: str | None = None
    container: str | None = None
    body: dict[str, Any] | None = None
    websocket_body: dict[str, Any] | None = None


def _segment(value: str) -> str:
    """An identifier or container name as a path segment."""
    if not value:
        raise ValueError("An identifier is required.")
    return quote(value, safe="")


def _tolerance(percent: int | None) -> dict[str, Any]:
    """The body that creates a rebalance plan."""
    return {} if percent is None else {"TolerancePercent": percent}


def _page(payload: dict[str, Any], build: Callable[[dict[str, Any]], T]) -> EnumerationResult[T]:
    """Map a page of records."""
    return EnumerationResult(
        success=payload.get("Success", True),
        max_results=payload.get("MaxResults", 100),
        continuation_token=payload.get("ContinuationToken"),
        end_of_results=payload.get("EndOfResults", True),
        total_records=payload.get("TotalRecords", 0),
        records_remaining=payload.get("RecordsRemaining", 0),
        objects=[build(item) for item in payload.get("Objects") or []],
    )


def _next_page(query: EnumerationQuery, result: EnumerationResult[Any]) -> bool:
    """Point ``query`` at the page after ``result``; False when there is none."""
    if result.end_of_results or not result.objects:
        return False
    # Lists in another order than by creation give no token.
    query.skip = 0 if result.continuation_token else query.skip + len(result.objects)
    query.continuation_token = result.continuation_token
    return True


def _deadline(timeout: float | None, poll_interval: float) -> float | None:
    """When to stop waiting, on the monotonic clock."""
    if poll_interval <= 0:
        raise ValueError("poll_interval must be positive.")
    if timeout is None:
        return None
    if timeout < 0:
        raise ValueError("timeout must not be negative.")
    return time.monotonic() + timeout


def _found(id: str, job: StorageJob | None) -> StorageJob:
    """The job, or the not-found error."""
    if job is None:
        raise create_error(ApiError.NOT_FOUND, 404, f"Storage job '{id}' was not found.")
    return job


def _next_delay(job: StorageJob, deadline: float | None, timeout: float | None, poll_interval: float) -> float:
    """Seconds until the next read, or :class:`TimeoutError` when the time is up."""
    if deadline is None:
        return poll_interval
    left = deadline - time.monotonic()
    if left <= 0:
        state = job.state.value if isinstance(job.state, StorageJobState) else job.state
        raise TimeoutError(f"Storage job '{job.id}' is still {state} after {timeout} s.")
    return min(poll_interval, left)


class StorageMethods:
    """Storage administration for the synchronous REST client."""

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    def enumerate_cluster(self, query: ClusterQuery | None = None) -> EnumerationResult[ClusterMember]:
        """List controllers and storage nodes together, with version, liveness, and for storage nodes state and
        capacity (``POST /v1.0/admin/cluster/enumerate``)."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST", "/v1.0/admin/cluster/enumerate", "AdminCluster", body=(query or ClusterQuery()).to_wire()
                )
            ),
            ClusterMember.from_wire,
        )

    def storage_health(self) -> StorageHealth:
        """Read whether stored data is safe (``GET /v1.0/admin/storage/health``): status and summary, then the numbers
        behind them. A controller computes it at most once per health interval."""
        return StorageHealth.from_wire(
            self._storage(_StorageRequest("GET", "/v1.0/admin/storage/health", "StorageHealth"))
        )

    def enumerate_unreadable_objects(
        self, query: UnreadableObjectQuery | None = None
    ) -> EnumerationResult[UnreadableObject]:
        """List the objects that cannot be read because too few of their shards are available
        (``POST /v1.0/admin/storage/unreadable/enumerate``). Those with ``is_lost`` do not come back by themselves:
        restore them from a copy, or delete them."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/unreadable/enumerate",
                    "UnreadableObjectList",
                    body=(query or UnreadableObjectQuery()).to_wire(),
                )
            ),
            UnreadableObject.from_wire,
        )

    def iterate_unreadable_objects(self, query: UnreadableObjectQuery | None = None) -> Iterator[UnreadableObject]:
        """Every unreadable object that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else UnreadableObjectQuery()
        while True:
            result = self.enumerate_unreadable_objects(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def enumerate_orphan_shards(self, query: OrphanShardQuery | None = None) -> EnumerationResult[OrphanShard]:
        """List files on storage nodes that no database row names (``POST /v1.0/admin/storage/orphans/enumerate``).
        Nothing deletes them by itself: after the database was restored from a backup they may be data."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/orphans/enumerate",
                    "OrphanShardList",
                    body=(query or OrphanShardQuery()).to_wire(),
                )
            ),
            OrphanShard.from_wire,
        )

    def iterate_orphan_shards(self, query: OrphanShardQuery | None = None) -> Iterator[OrphanShard]:
        """Every file without a database row that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else OrphanShardQuery()
        while True:
            result = self.enumerate_orphan_shards(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def purge_orphan_shards(self, request: OrphanPurgeRequest) -> StorageJob:
        """Delete files that no database row names, as a job (``POST /v1.0/admin/storage/orphans/purge``). This cannot
        be undone. After a database restore, rehydrate with mode ``Repair`` first. Raises
        :class:`~pepperx.DataLossConfirmationRequiredError` when ``confirm`` is not True; the message says how many
        files there are."""
        return StorageJob.from_wire(
            self._storage(
                _StorageRequest("POST", "/v1.0/admin/storage/orphans/purge", "OrphanShardPurge", body=request.to_wire())
            )
        )

    def enumerate_storage_nodes(self, query: StorageNodeQuery | None = None) -> EnumerationResult[StorageNode]:
        """List storage nodes (``POST /v1.0/admin/storage/nodes/enumerate``). Retired ones are left out unless the
        query asks for them."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/nodes/enumerate",
                    "StorageNodeList",
                    body=(query or StorageNodeQuery()).to_wire(),
                )
            ),
            StorageNode.from_wire,
        )

    def iterate_storage_nodes(self, query: StorageNodeQuery | None = None) -> Iterator[StorageNode]:
        """Every storage node that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageNodeQuery()
        while True:
            result = self.enumerate_storage_nodes(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_storage_node(self, id: str) -> StorageNode | None:
        """Read a storage node, or None when it does not exist (``GET /v1.0/admin/storage/nodes/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/nodes/{_segment(id)}", "StorageNodeRead", key=id), missing=True
        )
        return None if data is None else StorageNode.from_wire(data)

    def drain_storage_node(self, id: str) -> StorageJob:
        """Stop placing data on a storage node and move what it has to others, as a job (``POST
        /v1.0/admin/storage/nodes/{id}/drain``). Draining it again returns the job that runs. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when the others could not hold the policies in use."""
        return StorageJob.from_wire(
            self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/nodes/{_segment(id)}/drain", "StorageNodeDrain", key=id)
            )
        )

    def undrain_storage_node(self, id: str) -> StorageNode:
        """Take a storage node back into use and cancel its drain (``POST /v1.0/admin/storage/nodes/{id}/undrain``).
        Data that moved stays where it is."""
        return StorageNode.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/nodes/{_segment(id)}/undrain", "StorageNodeUndrain", key=id
                )
            )
        )

    def retire_storage_node(self, id: str, confirm_data_loss: bool = False) -> StorageNode:
        """Remove a storage node from the cluster for good (``POST /v1.0/admin/storage/nodes/{id}/retire``): one that
        is drained, or one that is down. ``confirm_data_loss`` gives up what only it holds. Raises
        :class:`~pepperx.DataLossConfirmationRequiredError` when data on it is not rebuilt elsewhere."""
        suffix = "?confirmDataLoss=true" if confirm_data_loss else ""
        return StorageNode.from_wire(
            self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/nodes/{_segment(id)}/retire{suffix}",
                    "StorageNodeRetire",
                    key=id,
                    websocket_body={"ConfirmDataLoss": confirm_data_loss},
                )
            )
        )

    def enumerate_storage_volumes(self, query: StorageVolumeQuery | None = None) -> EnumerationResult[StorageVolume]:
        """List volumes (``POST /v1.0/admin/storage/volumes/enumerate``). Retired ones are left out unless the query
        asks for them."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/volumes/enumerate",
                    "StorageVolumeList",
                    body=(query or StorageVolumeQuery()).to_wire(),
                )
            ),
            StorageVolume.from_wire,
        )

    def iterate_storage_volumes(self, query: StorageVolumeQuery | None = None) -> Iterator[StorageVolume]:
        """Every volume that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageVolumeQuery()
        while True:
            result = self.enumerate_storage_volumes(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_storage_volume(self, id: str) -> StorageVolume | None:
        """Read a volume, or None when it does not exist (``GET /v1.0/admin/storage/volumes/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/volumes/{_segment(id)}", "StorageVolumeRead", key=id),
            missing=True,
        )
        return None if data is None else StorageVolume.from_wire(data)

    def drain_storage_volume(self, id: str) -> StorageJob:
        """Stop placing data on a volume and move what it has to others, as a job (``POST
        /v1.0/admin/storage/volumes/{id}/drain``). Draining it again returns the job that runs. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when the others could not hold the policies in use."""
        return StorageJob.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/volumes/{_segment(id)}/drain", "StorageVolumeDrain", key=id
                )
            )
        )

    def undrain_storage_volume(self, id: str) -> StorageVolume:
        """Take a volume back into use and cancel its drain (``POST /v1.0/admin/storage/volumes/{id}/undrain``). Data
        that moved stays where it is."""
        return StorageVolume.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/volumes/{_segment(id)}/undrain", "StorageVolumeUndrain", key=id
                )
            )
        )

    def retire_storage_volume(self, id: str, confirm_data_loss: bool = False) -> StorageVolume:
        """Remove a volume from the cluster for good (``POST /v1.0/admin/storage/volumes/{id}/retire``): one that is
        drained, or one that failed or whose storage node is down. ``confirm_data_loss`` gives up what only it
        holds. Raises :class:`~pepperx.DataLossConfirmationRequiredError` when data on it is not rebuilt elsewhere."""
        suffix = "?confirmDataLoss=true" if confirm_data_loss else ""
        return StorageVolume.from_wire(
            self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/volumes/{_segment(id)}/retire{suffix}",
                    "StorageVolumeRetire",
                    key=id,
                    websocket_body={"ConfirmDataLoss": confirm_data_loss},
                )
            )
        )

    def create_protection_policy(self, request: ProtectionPolicyRequest) -> ProtectionPolicy:
        """Create a protection policy (``POST /v1.0/admin/storage/policies``): copies, or erasure coding. ``name`` is
        required. Raises :class:`~pepperx.PolicyUnsatisfiableError` when there are fewer failure domains than
        shards."""
        return ProtectionPolicy.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", "/v1.0/admin/storage/policies", "ProtectionPolicyCreate", body=request.to_wire()
                )
            )
        )

    def enumerate_protection_policies(
        self, query: ProtectionPolicyQuery | None = None
    ) -> EnumerationResult[ProtectionPolicy]:
        """List protection policies with what uses them (``POST /v1.0/admin/storage/policies/enumerate``)."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/policies/enumerate",
                    "ProtectionPolicyList",
                    body=(query or ProtectionPolicyQuery()).to_wire(),
                )
            ),
            ProtectionPolicy.from_wire,
        )

    def read_protection_policy(self, id: str) -> ProtectionPolicy | None:
        """Read a protection policy, or None when it does not exist (``GET /v1.0/admin/storage/policies/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/policies/{_segment(id)}", "ProtectionPolicyRead", key=id),
            missing=True,
        )
        return None if data is None else ProtectionPolicy.from_wire(data)

    def update_protection_policy(self, id: str, request: ProtectionPolicyRequest) -> ProtectionPolicy:
        """Change the given fields of a protection policy (``PUT /v1.0/admin/storage/policies/{id}``). New writes
        follow it at once. Data that is there keeps its protection unless ``reprotect`` is True. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when there are fewer failure domains than shards."""
        return ProtectionPolicy.from_wire(
            self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/admin/storage/policies/{_segment(id)}",
                    "ProtectionPolicyUpdate",
                    key=id,
                    body=request.to_wire(),
                )
            )
        )

    def delete_protection_policy(self, id: str) -> bool:
        """Delete a protection policy that nothing uses (``DELETE /v1.0/admin/storage/policies/{id}``). Returns False
        when it did not exist."""
        return (
            self._storage(
                _StorageRequest(
                    "DELETE", f"/v1.0/admin/storage/policies/{_segment(id)}", "ProtectionPolicyDelete", key=id
                ),
                missing=True,
            )
            is not None
        )

    def read_container_protection(self, container: str) -> ContainerProtection | None:
        """Read which protection policy a container follows, and how much of it is stored that way, or None when the
        container does not exist (``GET /v1.0/containers/{container}/protection``)."""
        data = self._storage(
            _StorageRequest(
                "GET",
                f"/v1.0/containers/{_segment(container)}/protection",
                "ContainerProtectionRead",
                container=container,
            ),
            missing=True,
        )
        return None if data is None else ContainerProtection.from_wire(data)

    def set_container_protection(self, container: str, request: ContainerProtectionRequest) -> ContainerProtection:
        """Replace the protection of a container (``PUT /v1.0/containers/{container}/protection``). Objects that are
        there keep theirs unless ``reprotect`` is True. Raises :class:`~pepperx.PolicyUnsatisfiableError` when the
        storage nodes cannot hold the policy."""
        return ContainerProtection.from_wire(
            self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/containers/{_segment(container)}/protection",
                    "ContainerProtectionUpdate",
                    container=container,
                    body=request.to_wire(),
                )
            )
        )

    def enumerate_storage_jobs(self, query: StorageJobQuery | None = None) -> EnumerationResult[StorageJob]:
        """List background work on stored data (``POST /v1.0/admin/storage/jobs/enumerate``). Without ``parent_job_id``
        it lists jobs that belong to no other one; with it, the single extents of that job."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/jobs/enumerate",
                    "StorageJobList",
                    body=(query or StorageJobQuery()).to_wire(),
                )
            ),
            StorageJob.from_wire,
        )

    def iterate_storage_jobs(self, query: StorageJobQuery | None = None) -> Iterator[StorageJob]:
        """Every storage job that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageJobQuery()
        while True:
            result = self.enumerate_storage_jobs(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_storage_job(self, id: str) -> StorageJob | None:
        """Read a storage job with its progress, or None when it does not exist (``GET
        /v1.0/admin/storage/jobs/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/jobs/{_segment(id)}", "StorageJobRead", key=id), missing=True
        )
        return None if data is None else StorageJob.from_wire(data)

    def retry_storage_job(self, id: str) -> StorageJob:
        """Queue what a failed or cancelled job did not finish (``POST /v1.0/admin/storage/jobs/{id}/retry``)."""
        return StorageJob.from_wire(
            self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/jobs/{_segment(id)}/retry", "StorageJobRetry", key=id)
            )
        )

    def cancel_storage_job(self, id: str) -> StorageJob:
        """Stop a job that re-protects data or purges files (``POST /v1.0/admin/storage/jobs/{id}/cancel``). A drain is
        stopped by undraining, a rebalance through its plan, and a repair not at all."""
        return StorageJob.from_wire(
            self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/jobs/{_segment(id)}/cancel", "StorageJobCancel", key=id)
            )
        )

    def wait_for_storage_job(
        self,
        id: str,
        timeout: float | None = None,
        poll_interval: float = 2.0,
        on_progress: Callable[[StorageJob], Any] | None = None,
    ) -> StorageJob:
        """Read a storage job until it has ended: ``COMPLETED``, ``FAILED``, or ``CANCELLED``. It returns the job
        whatever its state; check ``state``. Times are in seconds; without ``timeout`` it waits as long as it takes.
        ``on_progress`` is called with the job after every read.

        Raises :class:`TimeoutError` when the job has not ended in time (it goes on), and
        :class:`~pepperx.PepperXError` with status 404 when there is no such job."""
        deadline = _deadline(timeout, poll_interval)
        while True:
            job = _found(id, self.read_storage_job(id))
            if on_progress is not None:
                on_progress(job)
            if job.state in _ENDED:
                return job
            time.sleep(_next_delay(job, deadline, timeout, poll_interval))

    def list_jobs(self, query: JobQuery | None = None) -> EnumerationResult[Job]:
        """List jobs of every kind with the filters in the query string (``GET /v1.0/admin/jobs``). Without
        ``parent_job_id``, only jobs that are not a part of another are listed. Over WebSockets it is ``JobList``."""
        query = query or JobQuery()
        return _page(
            self._storage(
                _StorageRequest(
                    "GET", "/v1.0/admin/jobs" + query.to_query_string(), "JobList", websocket_body=query.to_wire()
                )
            ),
            Job.from_wire,
        )

    def enumerate_jobs(self, query: JobQuery | None = None) -> EnumerationResult[Job]:
        """List jobs of every kind (``POST /v1.0/admin/jobs/enumerate``). Unknown members are refused with 400."""
        return _page(
            self._storage(
                _StorageRequest("POST", "/v1.0/admin/jobs/enumerate", "JobList", body=(query or JobQuery()).to_wire())
            ),
            Job.from_wire,
        )

    def iterate_jobs(self, query: JobQuery | None = None) -> Iterator[Job]:
        """Every job that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else JobQuery()
        while True:
            result = self.enumerate_jobs(page)
            yield from result.objects
            if not _next_page(page, result):
                return

    def read_job(self, id: str) -> Job | None:
        """Read a job of any kind, or None when it does not exist (``GET /v1.0/admin/jobs/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/jobs/{_segment(id)}", "JobRead", key=id), missing=True
        )
        return None if data is None else Job.from_wire(data)

    def cancel_job(self, id: str) -> Job:
        """Cancel a job (``POST /v1.0/admin/jobs/{id}/cancel``). A running job stops after the batch in hand. Raises
        :class:`PepperXError` with 404 when there is no such job, and 409 ``Conflict`` when its kind cannot be cancelled
        or it is already Completed or Cancelled."""
        return Job.from_wire(
            self._storage(_StorageRequest("POST", f"/v1.0/admin/jobs/{_segment(id)}/cancel", "JobCancel", key=id))
        )

    def retry_job(self, id: str) -> Job:
        """Queue a Failed job again, from where it stopped (``POST /v1.0/admin/jobs/{id}/retry``; 202 Accepted).
        Raises :class:`PepperXError` with 404 when there is no such job, and 409 ``Conflict`` when it is not Failed."""
        return Job.from_wire(
            self._storage(_StorageRequest("POST", f"/v1.0/admin/jobs/{_segment(id)}/retry", "JobRetry", key=id))
        )

    def read_job_summary(self) -> JobSummary:
        """Read the open jobs at a glance (``GET /v1.0/admin/jobs/summary``): pending, failed, lag, and each kind."""
        return JobSummary.from_wire(self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/summary", "JobSummary")))

    def list_job_kinds(self) -> list[JobKindInfo]:
        """List the job kinds of the registry (``GET /v1.0/admin/jobs/kinds``)."""
        data = self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/kinds", "JobKindList"))
        return [JobKindInfo.from_wire(item) for item in data or []]

    def list_job_schedules(self) -> list[JobSchedule]:
        """List the job schedules (``GET /v1.0/admin/jobs/schedules``)."""
        data = self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/schedules", "JobScheduleList"))
        return [JobSchedule.from_wire(item) for item in data or []]

    def read_job_schedule(self, id_or_name: str) -> JobSchedule | None:
        """Read a job schedule by identifier (jsc_) or name, or None when it does not exist
        (``GET /v1.0/admin/jobs/schedules/{idOrName}``)."""
        data = self._storage(
            _StorageRequest(
                "GET", f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}", "JobScheduleRead", key=id_or_name
            ),
            missing=True,
        )
        return None if data is None else JobSchedule.from_wire(data)

    def update_job_schedule(self, id_or_name: str, request: JobScheduleUpdateRequest) -> JobSchedule:
        """Change a job schedule (``PUT /v1.0/admin/jobs/schedules/{idOrName}``): enable or disable it, set its interval
        or its cron expression, or return it to its defaults. Raises :class:`PepperXError` with 400 when the change is
        empty, gives both an interval and a cron expression, or a value is malformed or out of range, and 404 when there
        is no such schedule."""
        return JobSchedule.from_wire(
            self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}",
                    "JobScheduleUpdate",
                    key=id_or_name,
                    body=request.to_wire(),
                )
            )
        )

    def run_job_schedule(self, id_or_name: str) -> Job:
        """Run a job schedule now (``POST /v1.0/admin/jobs/schedules/{idOrName}/run``; 202 Accepted): the job it
        enqueued."""
        return Job.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}/run", "JobScheduleRun", key=id_or_name
                )
            )
        )

    def list_liveness_loops(self) -> list[LivenessLoop]:
        """List the liveness loops of the controller that answers (``GET /v1.0/admin/jobs/liveness``)."""
        data = self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/liveness", "LivenessList"))
        return [LivenessLoop.from_wire(item) for item in data or []]

    def create_rebalance_plan(self, tolerance_percent: int | None = None) -> RebalancePlan:
        """Work out how to even out the volumes (``POST /v1.0/admin/storage/rebalance/plans``). Nothing moves. Read the
        plan until it is ``READY``, then execute it. ``tolerance_percent`` is the difference allowed between the
        fullest and the emptiest volume, 1 to 50; the default is the setting of the node."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/rebalance/plans",
                    "RebalancePlanCreate",
                    body=_tolerance(tolerance_percent),
                )
            )
        )

    def enumerate_rebalance_plans(self, query: RebalancePlanQuery | None = None) -> EnumerationResult[RebalancePlan]:
        """List rebalance plans (``POST /v1.0/admin/storage/rebalance/plans/enumerate``)."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/rebalance/plans/enumerate",
                    "RebalancePlanList",
                    body=(query or RebalancePlanQuery()).to_wire(),
                )
            ),
            RebalancePlan.from_wire,
        )

    def read_rebalance_plan(self, id: str) -> RebalancePlan | None:
        """Read a rebalance plan, or None when it does not exist (``GET /v1.0/admin/storage/rebalance/plans/{id}``)."""
        data = self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}", "RebalancePlanRead", key=id),
            missing=True,
        )
        return None if data is None else RebalancePlan.from_wire(data)

    def execute_rebalance_plan(self, id: str) -> RebalancePlan:
        """Start the moves of a plan that is ``READY`` (``POST /v1.0/admin/storage/rebalance/plans/{id}/execute``)."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/execute",
                    "RebalancePlanExecute",
                    key=id,
                )
            )
        )

    def pause_rebalance_plan(self, id: str) -> RebalancePlan:
        """Pause a running plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/pause``). Moves in progress finish."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/pause", "RebalancePlanPause", key=id
                )
            )
        )

    def resume_rebalance_plan(self, id: str) -> RebalancePlan:
        """Go on with a paused plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/resume``)."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/resume", "RebalancePlanResume", key=id
                )
            )
        )

    def cancel_rebalance_plan(self, id: str) -> RebalancePlan:
        """Give up a plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/cancel``). Completed moves stay."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/cancel", "RebalancePlanCancel", key=id
                )
            )
        )

    def retry_rebalance_plan(self, id: str) -> RebalancePlan:
        """Try the failed moves of a plan again (``POST /v1.0/admin/storage/rebalance/plans/{id}/retry``)."""
        return RebalancePlan.from_wire(
            self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/retry", "RebalancePlanRetry", key=id
                )
            )
        )

    def enumerate_rebalance_moves(
        self, id: str, query: RebalanceMoveQuery | None = None
    ) -> EnumerationResult[RebalanceMove]:
        """List the moves of a rebalance plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/moves/enumerate``)."""
        return _page(
            self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/moves/enumerate",
                    "RebalanceMoveList",
                    key=id,
                    body=(query or RebalanceMoveQuery()).to_wire(),
                )
            ),
            RebalanceMove.from_wire,
        )

    def iterate_rebalance_moves(self, id: str, query: RebalanceMoveQuery | None = None) -> Iterator[RebalanceMove]:
        """Every move of a rebalance plan that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else RebalanceMoveQuery()
        while True:
            result = self.enumerate_rebalance_moves(id, page)
            yield from result.objects
            if not _next_page(page, result):
                return


class AsyncStorageMethods:
    """Storage administration for the asynchronous REST and WebSocket clients, as :class:`StorageMethods`."""

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        """Send one request and return its result. With ``missing``, a 404 returns None."""
        raise NotImplementedError

    async def enumerate_cluster(self, query: ClusterQuery | None = None) -> EnumerationResult[ClusterMember]:
        """List controllers and storage nodes together, with version, liveness, and for storage nodes state and
        capacity (``POST /v1.0/admin/cluster/enumerate``)."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST", "/v1.0/admin/cluster/enumerate", "AdminCluster", body=(query or ClusterQuery()).to_wire()
                )
            ),
            ClusterMember.from_wire,
        )

    async def storage_health(self) -> StorageHealth:
        """Read whether stored data is safe (``GET /v1.0/admin/storage/health``): status and summary, then the numbers
        behind them. A controller computes it at most once per health interval."""
        return StorageHealth.from_wire(
            await self._storage(_StorageRequest("GET", "/v1.0/admin/storage/health", "StorageHealth"))
        )

    async def enumerate_unreadable_objects(
        self, query: UnreadableObjectQuery | None = None
    ) -> EnumerationResult[UnreadableObject]:
        """List the objects that cannot be read because too few of their shards are available
        (``POST /v1.0/admin/storage/unreadable/enumerate``). Those with ``is_lost`` do not come back by themselves:
        restore them from a copy, or delete them."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/unreadable/enumerate",
                    "UnreadableObjectList",
                    body=(query or UnreadableObjectQuery()).to_wire(),
                )
            ),
            UnreadableObject.from_wire,
        )

    async def iterate_unreadable_objects(
        self, query: UnreadableObjectQuery | None = None
    ) -> AsyncIterator[UnreadableObject]:
        """Every unreadable object that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else UnreadableObjectQuery()
        while True:
            result = await self.enumerate_unreadable_objects(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def enumerate_orphan_shards(self, query: OrphanShardQuery | None = None) -> EnumerationResult[OrphanShard]:
        """List files on storage nodes that no database row names (``POST /v1.0/admin/storage/orphans/enumerate``).
        Nothing deletes them by itself: after the database was restored from a backup they may be data."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/orphans/enumerate",
                    "OrphanShardList",
                    body=(query or OrphanShardQuery()).to_wire(),
                )
            ),
            OrphanShard.from_wire,
        )

    async def iterate_orphan_shards(self, query: OrphanShardQuery | None = None) -> AsyncIterator[OrphanShard]:
        """Every file without a database row that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else OrphanShardQuery()
        while True:
            result = await self.enumerate_orphan_shards(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def purge_orphan_shards(self, request: OrphanPurgeRequest) -> StorageJob:
        """Delete files that no database row names, as a job (``POST /v1.0/admin/storage/orphans/purge``). This cannot
        be undone. After a database restore, rehydrate with mode ``Repair`` first. Raises
        :class:`~pepperx.DataLossConfirmationRequiredError` when ``confirm`` is not True; the message says how many
        files there are."""
        return StorageJob.from_wire(
            await self._storage(
                _StorageRequest("POST", "/v1.0/admin/storage/orphans/purge", "OrphanShardPurge", body=request.to_wire())
            )
        )

    async def enumerate_storage_nodes(self, query: StorageNodeQuery | None = None) -> EnumerationResult[StorageNode]:
        """List storage nodes (``POST /v1.0/admin/storage/nodes/enumerate``). Retired ones are left out unless the
        query asks for them."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/nodes/enumerate",
                    "StorageNodeList",
                    body=(query or StorageNodeQuery()).to_wire(),
                )
            ),
            StorageNode.from_wire,
        )

    async def iterate_storage_nodes(self, query: StorageNodeQuery | None = None) -> AsyncIterator[StorageNode]:
        """Every storage node that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageNodeQuery()
        while True:
            result = await self.enumerate_storage_nodes(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_storage_node(self, id: str) -> StorageNode | None:
        """Read a storage node, or None when it does not exist (``GET /v1.0/admin/storage/nodes/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/nodes/{_segment(id)}", "StorageNodeRead", key=id), missing=True
        )
        return None if data is None else StorageNode.from_wire(data)

    async def drain_storage_node(self, id: str) -> StorageJob:
        """Stop placing data on a storage node and move what it has to others, as a job (``POST
        /v1.0/admin/storage/nodes/{id}/drain``). Draining it again returns the job that runs. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when the others could not hold the policies in use."""
        return StorageJob.from_wire(
            await self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/nodes/{_segment(id)}/drain", "StorageNodeDrain", key=id)
            )
        )

    async def undrain_storage_node(self, id: str) -> StorageNode:
        """Take a storage node back into use and cancel its drain (``POST /v1.0/admin/storage/nodes/{id}/undrain``).
        Data that moved stays where it is."""
        return StorageNode.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/nodes/{_segment(id)}/undrain", "StorageNodeUndrain", key=id
                )
            )
        )

    async def retire_storage_node(self, id: str, confirm_data_loss: bool = False) -> StorageNode:
        """Remove a storage node from the cluster for good (``POST /v1.0/admin/storage/nodes/{id}/retire``): one that
        is drained, or one that is down. ``confirm_data_loss`` gives up what only it holds. Raises
        :class:`~pepperx.DataLossConfirmationRequiredError` when data on it is not rebuilt elsewhere."""
        suffix = "?confirmDataLoss=true" if confirm_data_loss else ""
        return StorageNode.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/nodes/{_segment(id)}/retire{suffix}",
                    "StorageNodeRetire",
                    key=id,
                    websocket_body={"ConfirmDataLoss": confirm_data_loss},
                )
            )
        )

    async def enumerate_storage_volumes(
        self, query: StorageVolumeQuery | None = None
    ) -> EnumerationResult[StorageVolume]:
        """List volumes (``POST /v1.0/admin/storage/volumes/enumerate``). Retired ones are left out unless the query
        asks for them."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/volumes/enumerate",
                    "StorageVolumeList",
                    body=(query or StorageVolumeQuery()).to_wire(),
                )
            ),
            StorageVolume.from_wire,
        )

    async def iterate_storage_volumes(self, query: StorageVolumeQuery | None = None) -> AsyncIterator[StorageVolume]:
        """Every volume that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageVolumeQuery()
        while True:
            result = await self.enumerate_storage_volumes(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_storage_volume(self, id: str) -> StorageVolume | None:
        """Read a volume, or None when it does not exist (``GET /v1.0/admin/storage/volumes/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/volumes/{_segment(id)}", "StorageVolumeRead", key=id),
            missing=True,
        )
        return None if data is None else StorageVolume.from_wire(data)

    async def drain_storage_volume(self, id: str) -> StorageJob:
        """Stop placing data on a volume and move what it has to others, as a job (``POST
        /v1.0/admin/storage/volumes/{id}/drain``). Draining it again returns the job that runs. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when the others could not hold the policies in use."""
        return StorageJob.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/volumes/{_segment(id)}/drain", "StorageVolumeDrain", key=id
                )
            )
        )

    async def undrain_storage_volume(self, id: str) -> StorageVolume:
        """Take a volume back into use and cancel its drain (``POST /v1.0/admin/storage/volumes/{id}/undrain``). Data
        that moved stays where it is."""
        return StorageVolume.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/volumes/{_segment(id)}/undrain", "StorageVolumeUndrain", key=id
                )
            )
        )

    async def retire_storage_volume(self, id: str, confirm_data_loss: bool = False) -> StorageVolume:
        """Remove a volume from the cluster for good (``POST /v1.0/admin/storage/volumes/{id}/retire``): one that is
        drained, or one that failed or whose storage node is down. ``confirm_data_loss`` gives up what only it
        holds. Raises :class:`~pepperx.DataLossConfirmationRequiredError` when data on it is not rebuilt elsewhere."""
        suffix = "?confirmDataLoss=true" if confirm_data_loss else ""
        return StorageVolume.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/volumes/{_segment(id)}/retire{suffix}",
                    "StorageVolumeRetire",
                    key=id,
                    websocket_body={"ConfirmDataLoss": confirm_data_loss},
                )
            )
        )

    async def create_protection_policy(self, request: ProtectionPolicyRequest) -> ProtectionPolicy:
        """Create a protection policy (``POST /v1.0/admin/storage/policies``): copies, or erasure coding. ``name`` is
        required. Raises :class:`~pepperx.PolicyUnsatisfiableError` when there are fewer failure domains than
        shards."""
        return ProtectionPolicy.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", "/v1.0/admin/storage/policies", "ProtectionPolicyCreate", body=request.to_wire()
                )
            )
        )

    async def enumerate_protection_policies(
        self, query: ProtectionPolicyQuery | None = None
    ) -> EnumerationResult[ProtectionPolicy]:
        """List protection policies with what uses them (``POST /v1.0/admin/storage/policies/enumerate``)."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/policies/enumerate",
                    "ProtectionPolicyList",
                    body=(query or ProtectionPolicyQuery()).to_wire(),
                )
            ),
            ProtectionPolicy.from_wire,
        )

    async def read_protection_policy(self, id: str) -> ProtectionPolicy | None:
        """Read a protection policy, or None when it does not exist (``GET /v1.0/admin/storage/policies/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/policies/{_segment(id)}", "ProtectionPolicyRead", key=id),
            missing=True,
        )
        return None if data is None else ProtectionPolicy.from_wire(data)

    async def update_protection_policy(self, id: str, request: ProtectionPolicyRequest) -> ProtectionPolicy:
        """Change the given fields of a protection policy (``PUT /v1.0/admin/storage/policies/{id}``). New writes
        follow it at once. Data that is there keeps its protection unless ``reprotect`` is True. Raises
        :class:`~pepperx.PolicyUnsatisfiableError` when there are fewer failure domains than shards."""
        return ProtectionPolicy.from_wire(
            await self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/admin/storage/policies/{_segment(id)}",
                    "ProtectionPolicyUpdate",
                    key=id,
                    body=request.to_wire(),
                )
            )
        )

    async def delete_protection_policy(self, id: str) -> bool:
        """Delete a protection policy that nothing uses (``DELETE /v1.0/admin/storage/policies/{id}``). Returns False
        when it did not exist."""
        return (
            await self._storage(
                _StorageRequest(
                    "DELETE", f"/v1.0/admin/storage/policies/{_segment(id)}", "ProtectionPolicyDelete", key=id
                ),
                missing=True,
            )
            is not None
        )

    async def read_container_protection(self, container: str) -> ContainerProtection | None:
        """Read which protection policy a container follows, and how much of it is stored that way, or None when the
        container does not exist (``GET /v1.0/containers/{container}/protection``)."""
        data = await self._storage(
            _StorageRequest(
                "GET",
                f"/v1.0/containers/{_segment(container)}/protection",
                "ContainerProtectionRead",
                container=container,
            ),
            missing=True,
        )
        return None if data is None else ContainerProtection.from_wire(data)

    async def set_container_protection(
        self, container: str, request: ContainerProtectionRequest
    ) -> ContainerProtection:
        """Replace the protection of a container (``PUT /v1.0/containers/{container}/protection``). Objects that are
        there keep theirs unless ``reprotect`` is True. Raises :class:`~pepperx.PolicyUnsatisfiableError` when the
        storage nodes cannot hold the policy."""
        return ContainerProtection.from_wire(
            await self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/containers/{_segment(container)}/protection",
                    "ContainerProtectionUpdate",
                    container=container,
                    body=request.to_wire(),
                )
            )
        )

    async def enumerate_storage_jobs(self, query: StorageJobQuery | None = None) -> EnumerationResult[StorageJob]:
        """List background work on stored data (``POST /v1.0/admin/storage/jobs/enumerate``). Without ``parent_job_id``
        it lists jobs that belong to no other one; with it, the single extents of that job."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/jobs/enumerate",
                    "StorageJobList",
                    body=(query or StorageJobQuery()).to_wire(),
                )
            ),
            StorageJob.from_wire,
        )

    async def iterate_storage_jobs(self, query: StorageJobQuery | None = None) -> AsyncIterator[StorageJob]:
        """Every storage job that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else StorageJobQuery()
        while True:
            result = await self.enumerate_storage_jobs(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_storage_job(self, id: str) -> StorageJob | None:
        """Read a storage job with its progress, or None when it does not exist (``GET
        /v1.0/admin/storage/jobs/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/jobs/{_segment(id)}", "StorageJobRead", key=id), missing=True
        )
        return None if data is None else StorageJob.from_wire(data)

    async def retry_storage_job(self, id: str) -> StorageJob:
        """Queue what a failed or cancelled job did not finish (``POST /v1.0/admin/storage/jobs/{id}/retry``)."""
        return StorageJob.from_wire(
            await self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/jobs/{_segment(id)}/retry", "StorageJobRetry", key=id)
            )
        )

    async def cancel_storage_job(self, id: str) -> StorageJob:
        """Stop a job that re-protects data or purges files (``POST /v1.0/admin/storage/jobs/{id}/cancel``). A drain is
        stopped by undraining, a rebalance through its plan, and a repair not at all."""
        return StorageJob.from_wire(
            await self._storage(
                _StorageRequest("POST", f"/v1.0/admin/storage/jobs/{_segment(id)}/cancel", "StorageJobCancel", key=id)
            )
        )

    async def wait_for_storage_job(
        self,
        id: str,
        timeout: float | None = None,
        poll_interval: float = 2.0,
        on_progress: Callable[[StorageJob], Any] | None = None,
    ) -> StorageJob:
        """Read a storage job until it has ended: ``COMPLETED``, ``FAILED``, or ``CANCELLED``. It returns the job
        whatever its state; check ``state``. Times are in seconds; without ``timeout`` it waits as long as it takes.
        ``on_progress`` is called with the job after every read, and awaited when it returns an awaitable.

        Raises :class:`TimeoutError` when the job has not ended in time (it goes on), and
        :class:`~pepperx.PepperXError` with status 404 when there is no such job."""
        deadline = _deadline(timeout, poll_interval)
        while True:
            job = _found(id, await self.read_storage_job(id))
            if on_progress is not None:
                reported = on_progress(job)
                if inspect.isawaitable(reported):
                    await reported
            if job.state in _ENDED:
                return job
            await asyncio.sleep(_next_delay(job, deadline, timeout, poll_interval))

    async def list_jobs(self, query: JobQuery | None = None) -> EnumerationResult[Job]:
        """List jobs of every kind with the filters in the query string (``GET /v1.0/admin/jobs``). Without
        ``parent_job_id``, only jobs that are not a part of another are listed. Over WebSockets it is ``JobList``."""
        query = query or JobQuery()
        return _page(
            await self._storage(
                _StorageRequest(
                    "GET", "/v1.0/admin/jobs" + query.to_query_string(), "JobList", websocket_body=query.to_wire()
                )
            ),
            Job.from_wire,
        )

    async def enumerate_jobs(self, query: JobQuery | None = None) -> EnumerationResult[Job]:
        """List jobs of every kind (``POST /v1.0/admin/jobs/enumerate``). Unknown members are refused with 400."""
        return _page(
            await self._storage(
                _StorageRequest("POST", "/v1.0/admin/jobs/enumerate", "JobList", body=(query or JobQuery()).to_wire())
            ),
            Job.from_wire,
        )

    async def iterate_jobs(self, query: JobQuery | None = None) -> AsyncIterator[Job]:
        """Every job that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else JobQuery()
        while True:
            result = await self.enumerate_jobs(page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return

    async def read_job(self, id: str) -> Job | None:
        """Read a job of any kind, or None when it does not exist (``GET /v1.0/admin/jobs/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/jobs/{_segment(id)}", "JobRead", key=id), missing=True
        )
        return None if data is None else Job.from_wire(data)

    async def cancel_job(self, id: str) -> Job:
        """Cancel a job (``POST /v1.0/admin/jobs/{id}/cancel``). A running job stops after the batch in hand. Raises
        :class:`PepperXError` with 404 when there is no such job, and 409 ``Conflict`` when its kind cannot be cancelled
        or it is already Completed or Cancelled."""
        return Job.from_wire(
            await self._storage(_StorageRequest("POST", f"/v1.0/admin/jobs/{_segment(id)}/cancel", "JobCancel", key=id))
        )

    async def retry_job(self, id: str) -> Job:
        """Queue a Failed job again, from where it stopped (``POST /v1.0/admin/jobs/{id}/retry``; 202 Accepted).
        Raises :class:`PepperXError` with 404 when there is no such job, and 409 ``Conflict`` when it is not Failed."""
        return Job.from_wire(
            await self._storage(_StorageRequest("POST", f"/v1.0/admin/jobs/{_segment(id)}/retry", "JobRetry", key=id))
        )

    async def read_job_summary(self) -> JobSummary:
        """Read the open jobs at a glance (``GET /v1.0/admin/jobs/summary``): pending, failed, lag, and each kind."""
        return JobSummary.from_wire(
            await self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/summary", "JobSummary"))
        )

    async def list_job_kinds(self) -> list[JobKindInfo]:
        """List the job kinds of the registry (``GET /v1.0/admin/jobs/kinds``)."""
        data = await self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/kinds", "JobKindList"))
        return [JobKindInfo.from_wire(item) for item in data or []]

    async def list_job_schedules(self) -> list[JobSchedule]:
        """List the job schedules (``GET /v1.0/admin/jobs/schedules``)."""
        data = await self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/schedules", "JobScheduleList"))
        return [JobSchedule.from_wire(item) for item in data or []]

    async def read_job_schedule(self, id_or_name: str) -> JobSchedule | None:
        """Read a job schedule by identifier (jsc_) or name, or None when it does not exist
        (``GET /v1.0/admin/jobs/schedules/{idOrName}``)."""
        data = await self._storage(
            _StorageRequest(
                "GET", f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}", "JobScheduleRead", key=id_or_name
            ),
            missing=True,
        )
        return None if data is None else JobSchedule.from_wire(data)

    async def update_job_schedule(self, id_or_name: str, request: JobScheduleUpdateRequest) -> JobSchedule:
        """Change a job schedule (``PUT /v1.0/admin/jobs/schedules/{idOrName}``): enable or disable it, set its interval
        or its cron expression, or return it to its defaults. Raises :class:`PepperXError` with 400 when the change is
        empty, gives both an interval and a cron expression, or a value is malformed or out of range, and 404 when there
        is no such schedule."""
        return JobSchedule.from_wire(
            await self._storage(
                _StorageRequest(
                    "PUT",
                    f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}",
                    "JobScheduleUpdate",
                    key=id_or_name,
                    body=request.to_wire(),
                )
            )
        )

    async def run_job_schedule(self, id_or_name: str) -> Job:
        """Run a job schedule now (``POST /v1.0/admin/jobs/schedules/{idOrName}/run``; 202 Accepted): the job it
        enqueued."""
        return Job.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/jobs/schedules/{_segment(id_or_name)}/run", "JobScheduleRun", key=id_or_name
                )
            )
        )

    async def list_liveness_loops(self) -> list[LivenessLoop]:
        """List the liveness loops of the controller that answers (``GET /v1.0/admin/jobs/liveness``)."""
        data = await self._storage(_StorageRequest("GET", "/v1.0/admin/jobs/liveness", "LivenessList"))
        return [LivenessLoop.from_wire(item) for item in data or []]

    async def create_rebalance_plan(self, tolerance_percent: int | None = None) -> RebalancePlan:
        """Work out how to even out the volumes (``POST /v1.0/admin/storage/rebalance/plans``). Nothing moves. Read the
        plan until it is ``READY``, then execute it. ``tolerance_percent`` is the difference allowed between the
        fullest and the emptiest volume, 1 to 50; the default is the setting of the node."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/rebalance/plans",
                    "RebalancePlanCreate",
                    body=_tolerance(tolerance_percent),
                )
            )
        )

    async def enumerate_rebalance_plans(
        self, query: RebalancePlanQuery | None = None
    ) -> EnumerationResult[RebalancePlan]:
        """List rebalance plans (``POST /v1.0/admin/storage/rebalance/plans/enumerate``)."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    "/v1.0/admin/storage/rebalance/plans/enumerate",
                    "RebalancePlanList",
                    body=(query or RebalancePlanQuery()).to_wire(),
                )
            ),
            RebalancePlan.from_wire,
        )

    async def read_rebalance_plan(self, id: str) -> RebalancePlan | None:
        """Read a rebalance plan, or None when it does not exist (``GET /v1.0/admin/storage/rebalance/plans/{id}``)."""
        data = await self._storage(
            _StorageRequest("GET", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}", "RebalancePlanRead", key=id),
            missing=True,
        )
        return None if data is None else RebalancePlan.from_wire(data)

    async def execute_rebalance_plan(self, id: str) -> RebalancePlan:
        """Start the moves of a plan that is ``READY`` (``POST /v1.0/admin/storage/rebalance/plans/{id}/execute``)."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/execute",
                    "RebalancePlanExecute",
                    key=id,
                )
            )
        )

    async def pause_rebalance_plan(self, id: str) -> RebalancePlan:
        """Pause a running plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/pause``). Moves in progress finish."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/pause", "RebalancePlanPause", key=id
                )
            )
        )

    async def resume_rebalance_plan(self, id: str) -> RebalancePlan:
        """Go on with a paused plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/resume``)."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/resume", "RebalancePlanResume", key=id
                )
            )
        )

    async def cancel_rebalance_plan(self, id: str) -> RebalancePlan:
        """Give up a plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/cancel``). Completed moves stay."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/cancel", "RebalancePlanCancel", key=id
                )
            )
        )

    async def retry_rebalance_plan(self, id: str) -> RebalancePlan:
        """Try the failed moves of a plan again (``POST /v1.0/admin/storage/rebalance/plans/{id}/retry``)."""
        return RebalancePlan.from_wire(
            await self._storage(
                _StorageRequest(
                    "POST", f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/retry", "RebalancePlanRetry", key=id
                )
            )
        )

    async def enumerate_rebalance_moves(
        self, id: str, query: RebalanceMoveQuery | None = None
    ) -> EnumerationResult[RebalanceMove]:
        """List the moves of a rebalance plan (``POST /v1.0/admin/storage/rebalance/plans/{id}/moves/enumerate``)."""
        return _page(
            await self._storage(
                _StorageRequest(
                    "POST",
                    f"/v1.0/admin/storage/rebalance/plans/{_segment(id)}/moves/enumerate",
                    "RebalanceMoveList",
                    key=id,
                    body=(query or RebalanceMoveQuery()).to_wire(),
                )
            ),
            RebalanceMove.from_wire,
        )

    async def iterate_rebalance_moves(
        self, id: str, query: RebalanceMoveQuery | None = None
    ) -> AsyncIterator[RebalanceMove]:
        """Every move of a rebalance plan that matches the query, across pages. The query is not modified."""
        page = replace(query) if query else RebalanceMoveQuery()
        while True:
            result = await self.enumerate_rebalance_moves(id, page)
            for item in result.objects:
                yield item
            if not _next_page(page, result):
                return
