"""Tests for settings for the whole cluster in the Python SDK.

The unit tests need no controller: they run the exchanges of ``sdk/fixtures/settings/cluster-settings.json`` over an
``httpx.MockTransport``, with the sync and the async client. The live test runs against ``PEPPERX_URL`` and needs a
Durable controller. It sets the value that the controller already has, and releases it again.
"""

from __future__ import annotations

import asyncio
import inspect
import json
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client, live_skip_reason, node_admin_skip_reason

from pepperx import (
    ApiError,
    AsyncPepperXClient,
    ClusterSettings,
    ControllerSettingsState,
    NotSupportedInModeError,
    PepperXClient,
    PepperXError,
    ServerMode,
    ServerSettings,
    SettingsState,
    SettingsUpdateRequest,
    StorageNodeSettingsState,
)

FIXTURE_PATH = Path(__file__).resolve().parents[2] / "fixtures" / "settings" / "cluster-settings.json"
FIXTURE: dict[str, Any] = json.loads(FIXTURE_PATH.read_text(encoding="utf-8"))
NAME = "DistributedRepairConcurrency"


class Caller:
    """Calls a method of the sync or the async client, which get the answer of one exchange."""

    def __init__(self, kind: str, exchange: str) -> None:
        self.kind = kind
        self.answer = FIXTURE[exchange]
        self.requests: list[httpx.Request] = []

    def __call__(self, method: str, *args: Any) -> Any:
        async def run() -> Any:
            client = (PepperXClient if self.kind == "sync" else AsyncPepperXClient)("http://test")
            transport = httpx.MockTransport(self.handle)
            http = httpx.Client if self.kind == "sync" else httpx.AsyncClient
            client._http = http(base_url="http://test", transport=transport)  # type: ignore[assignment]
            result = getattr(client, method)(*args)
            return await result if inspect.isawaitable(result) else result

        return asyncio.run(run())

    def handle(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        return httpx.Response(self.answer["StatusCode"], json=self.answer["Response"])

    def check_request(self) -> None:
        request = self.requests[-1]
        assert (request.method, request.url.raw_path.decode()) == (self.answer["Method"], self.answer["Path"])


@pytest.fixture(params=["sync", "async"])
def kind(request: pytest.FixtureRequest) -> str:
    return str(request.param)


def check_cluster(cluster: ClusterSettings | None) -> None:
    assert cluster is not None
    assert cluster.revision == 7 and cluster.updated_by == "nod_1"
    assert cluster.updated_utc == datetime(2026, 12, 19, 10, 15, tzinfo=timezone.utc)
    assert cluster.settings == FIXTURE["Read"]["Response"]["Settings"]
    assert [c.state for c in cluster.controllers] == [*SettingsState, "Rehearsing"]
    assert cluster.controllers[0].state is SettingsState.APPLIED
    assert cluster.controllers[0] == ControllerSettingsState(
        "nod_1", "controller-1", SettingsState.APPLIED, ["RequestHistory.RetentionDays"], None
    )
    assert cluster.controllers[2].error == "DistributedRepairConcurrency: 8 is out of range."
    assert cluster.storage_nodes == [
        StorageNodeSettingsState("stn_1", "storage-1", SettingsState.APPLIED, None),
        StorageNodeSettingsState("stn_2", "storage-2", SettingsState.FAILED, "It does not answer."),
    ]


def test_update(kind: str) -> None:
    """An update sends scope=cluster and only the fields that are set."""
    call = Caller(kind, "Update")
    update = SettingsUpdateRequest(log_minimum_severity="Info", distributed_repair_concurrency=8)
    settings = call("update_cluster_settings", update)
    call.check_request()
    assert json.loads(call.requests[0].content) == FIXTURE["Update"]["Body"]
    assert settings.distributed.repair_concurrency == 8
    assert settings.set_for_cluster == list(FIXTURE["Read"]["Response"]["Settings"])
    check_cluster(settings.cluster)


def test_read(kind: str) -> None:
    """Every field is read, and a state that the SDK does not know stays its string."""
    call = Caller(kind, "Read")
    check_cluster(call("read_cluster_settings"))
    call.check_request()


def test_nothing_set(kind: str) -> None:
    cluster = Caller(kind, "ReadNothingSet")("read_cluster_settings")
    assert (cluster.revision, cluster.settings, cluster.updated_utc, cluster.updated_by) == (0, {}, None, None)
    assert len(cluster.controllers) == 1 and cluster.storage_nodes == []
    older = ServerSettings.from_wire({"Mode": "Durable"})
    assert older.set_for_cluster == [] and older.cluster is None


def test_release(kind: str) -> None:
    """A setting is released by the name of the server or of the field."""
    call = Caller(kind, "Release")
    for name in (NAME, "distributed_repair_concurrency"):
        left = call("release_cluster_setting", name)
        call.check_request()
        assert left.revision == 8 and left.settings == {"LogMinimumSeverity": "Info"}
    call("release_cluster_setting", "a/b?c")
    assert call.requests[-1].url.raw_path == b"/v1.0/admin/settings/cluster/a%2Fb%3Fc"
    with pytest.raises(ValueError, match="name is required"):
        call("release_cluster_setting", "")

    missing = Caller(kind, "ReleaseNotSet")
    assert missing("release_cluster_setting", "log_minimum_severity") is None
    missing.check_request()


def test_refused(kind: str) -> None:
    """A local change is a conflict, and Memory mode has no settings for the cluster."""
    local = Caller(kind, "LocalConflict")
    with pytest.raises(PepperXError, match=NAME) as conflict:
        local("update_settings", SettingsUpdateRequest(distributed_repair_concurrency=9))
    local.check_request()
    assert conflict.value.error_type is ApiError.CONFLICT and conflict.value.status_code == 409

    memory = Caller(kind, "MemoryMode")
    for method, args in (
        ("update_cluster_settings", [SettingsUpdateRequest()]),
        ("read_cluster_settings", []),
        ("release_cluster_setting", [NAME]),
    ):
        with pytest.raises(NotSupportedInModeError):
            memory(method, *args)


SKIP_REASON = live_skip_reason() or node_admin_skip_reason()


@pytest.mark.skipif(SKIP_REASON is not None, reason=SKIP_REASON or "")
def test_live_lifecycle() -> None:
    """Set, read, refuse a local change, and release."""
    with live_client(timeout=30.0) as client:
        if client.health_info().mode is ServerMode.MEMORY:
            pytest.skip("settings for the whole cluster need Durable mode")
        before = client.read_settings()
        if NAME in before.set_for_cluster:
            pytest.skip(f"{NAME} is already set for this cluster")
        value = before.distributed.repair_concurrency
        revision = client.read_cluster_settings().revision
        try:
            updated = client.update_cluster_settings(SettingsUpdateRequest(distributed_repair_concurrency=value))
            assert NAME in updated.set_for_cluster
            assert updated.cluster is not None and updated.cluster.revision > revision

            cluster = client.read_cluster_settings()
            assert cluster.settings[NAME] == value
            assert cluster.updated_utc is not None and cluster.updated_by == before.node_id
            own = next(c for c in cluster.controllers if c.node_id == before.node_id)
            assert own.state is SettingsState.APPLIED and own.error is None

            with pytest.raises(PepperXError) as conflict:
                other = 2 if value == 1 else 1
                client.update_settings(SettingsUpdateRequest(distributed_repair_concurrency=other))
            assert conflict.value.error_type is ApiError.CONFLICT
        finally:
            left = client.release_cluster_setting(NAME)
            assert left is not None and NAME not in left.settings
        assert client.release_cluster_setting(NAME) is None
        after = client.read_settings()
        assert NAME not in after.set_for_cluster and after.distributed.repair_concurrency == value
