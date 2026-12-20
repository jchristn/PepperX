"""Unit tests for the Warden management client (W18.2): request shapes, paging, parsing, and errors.

They answer through ``httpx.MockTransport``; no server is needed.
"""

from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable

import httpx
import pytest

from pepperx import (
    API_KEY_HEADER,
    ApiError,
    AsyncWardenManagementClient,
    PepperXError,
    WardenAuditEventType,
    WardenAuditQuery,
    WardenAuthMode,
    WardenCredentialRequest,
    WardenEnumerationOrder,
    WardenEnumerationQuery,
    WardenError,
    WardenManagementClient,
    WardenPrincipalType,
    WardenProtectionPolicyPublicationRequest,
    WardenProtocol,
    WardenPublicationScope,
    WardenRequestHistoryQuery,
    WardenResourceType,
    WardenS3ProtocolSettings,
    WardenTenantNukeResult,
    WardenUser,
    WardenUserRequest,
    error_type_for_status,
)

Handler = Callable[[httpx.Request], httpx.Response]


def user_json(i: int) -> dict[str, Any]:
    return {"id": f"usr_{i}", "tenantId": "ten_a", "email": f"u{i}@x.test", "isTenantAdmin": i == 0}


def page_json(objects: list[Any], token: str | None, end: bool) -> dict[str, Any]:
    return {
        "success": True,
        "maxResults": 2,
        "skip": 0,
        "continuationToken": token,
        "endOfResults": end,
        "totalRecords": 5,
        "recordsRemaining": 0,
        "totalMs": 0.5,
        "objects": objects,
    }


class Recorder:
    """Records requests and answers them with ``handler``."""

    def __init__(self, handler: Handler) -> None:
        self.handler = handler
        self.requests: list[httpx.Request] = []

    def __call__(self, request: httpx.Request) -> httpx.Response:
        request.read()
        self.requests.append(request)
        return self.handler(request)

    def body(self, index: int = -1) -> Any:
        return json.loads(self.requests[index].content)


def sync_client(handler: Handler, **kwargs: Any) -> tuple[WardenManagementClient, Recorder]:
    recorder = Recorder(handler)
    client = WardenManagementClient("http://127.0.0.1:9000", **kwargs)
    auth = client._http.auth
    client._http = httpx.Client(base_url=client.base_url, transport=httpx.MockTransport(recorder), auth=auth)
    return client, recorder


def paged_users(request: httpx.Request) -> httpx.Response:
    """Five users in pages of two, by continuation token."""
    if request.method == "POST":
        token = json.loads(request.content).get("continuationToken")
    else:
        token = request.url.params.get("continuationToken")
    start = int(token) if token else 0
    end = min(start + 2, 5)
    return httpx.Response(
        200, json=page_json([user_json(i) for i in range(start, end)], str(end) if end < 5 else None, end >= 5)
    )


def test_create_and_update_omit_unset_fields() -> None:
    client, recorder = sync_client(lambda r: httpx.Response(201, json=user_json(1)))
    user = client.tenant("ten_a").users.create(WardenUserRequest(email="u1@x.test", password="p", is_tenant_admin=True))
    assert isinstance(user, WardenUser) and user.id == "usr_1"
    request = recorder.requests[-1]
    assert request.method == "PUT" and request.url.path == "/v1.0/tenants/ten_a/users"
    assert recorder.body() == {"email": "u1@x.test", "password": "p", "isTenantAdmin": True}

    client.tenant("ten_a").users.update("usr_1", WardenUserRequest(first_name="New"))
    assert recorder.requests[-1].url.path == "/v1.0/tenants/ten_a/users/usr_1"
    assert recorder.body() == {"firstName": "New"}


def test_requests_serialize_enums_and_dates() -> None:
    body = WardenCredentialRequest(
        user_id="usr_1",
        auth_mode=WardenAuthMode.SIGNED_REQUEST,
        expires_utc=datetime(2030, 1, 2, 3, 4, 5, tzinfo=timezone.utc),
    ).to_wire()
    assert body == {"userId": "usr_1", "authMode": "signedRequest", "expiresUtc": "2030-01-02T03:04:05.000000Z"}
    query = WardenAuditQuery(
        event_types=[WardenAuditEventType.TENANT_NUKED, "userNuked"],
        tenant_id="ten_a",
        max_results=5,
        ordering=WardenEnumerationOrder.CREATED_ASCENDING,
    )
    assert query.to_params() == {
        "maxResults": "5",
        "ordering": "createdAscending",
        "tenantId": "ten_a",
        "eventType": "tenantNuked,userNuked",
    }
    assert query.to_wire()["eventTypes"] == ["tenantNuked", "userNuked"]


def test_list_sends_query_parameters_and_enumerate_a_body() -> None:
    client, recorder = sync_client(paged_users)
    page = client.tenant("ten_a").users.list(WardenEnumerationQuery(max_results=2, search="u"))
    assert [u.id for u in page.objects] == ["usr_0", "usr_1"] and page.continuation_token == "2"
    assert page.total_records == 5 and not page.end_of_results and page.total_ms == 0.5
    assert dict(recorder.requests[-1].url.params) == {"maxResults": "2", "search": "u"}

    client.tenant("ten_a").users.enumerate(WardenEnumerationQuery(max_results=2, continuation_token="2"))
    assert recorder.requests[-1].url.path == "/v1.0/tenants/ten_a/users/enumerate"
    assert recorder.body() == {"maxResults": 2, "continuationToken": "2"}


def test_all_follows_tokens_once() -> None:
    client, recorder = sync_client(paged_users)
    ids = [u.id for u in client.tenant("ten_a").users.all(WardenEnumerationQuery(max_results=2))]
    assert ids == [f"usr_{i}" for i in range(5)]
    assert len(recorder.requests) == 3 and all(r.method == "POST" for r in recorder.requests)


@pytest.mark.parametrize(
    "pages",
    [
        [page_json([user_json(0)], "same", False), page_json([user_json(1)], "same", False)],
        [page_json([user_json(0)], None, False)],
        [page_json([user_json(0)], "next", False), page_json([], "again", False)],
    ],
    ids=["repeated-token", "missing-token", "empty-page"],
)
def test_all_never_loops_forever(pages: list[dict[str, Any]]) -> None:
    answers = iter(pages + [page_json([user_json(9)], "more", False)] * 5)
    client, recorder = sync_client(lambda r: httpx.Response(200, json=next(answers)))
    records = list(client.tenant("ten_a").users.all())
    assert len(recorder.requests) == len(pages)
    assert len(records) == sum(len(p["objects"]) for p in pages)


def test_read_returns_none_on_404_and_delete_raises() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(404, json={"error": "NotFound", "message": "Tenant not found.", "requestId": "req-1"})

    client, _ = sync_client(handler)
    assert client.tenants.read("ten_x") is None
    with pytest.raises(WardenError) as caught:
        client.tenants.delete("ten_x")
    error = caught.value
    assert isinstance(error, PepperXError)
    assert (error.code, error.status_code, error.error_type, error.request_id) == (
        "NotFound",
        404,
        ApiError.NOT_FOUND,
        "req-1",
    )
    assert error.message == "Tenant not found." and "NotFound (404)" in str(error)


def test_error_types_follow_status() -> None:
    expected = {
        400: ApiError.BAD_REQUEST,
        401: ApiError.NOT_AUTHORIZED,
        403: ApiError.FORBIDDEN,
        404: ApiError.NOT_FOUND,
        409: ApiError.CONFLICT,
        413: ApiError.TOO_LARGE,
        429: ApiError.TOO_MANY_REQUESTS,
        501: ApiError.NOT_IMPLEMENTED,
        503: ApiError.INTERNAL_ERROR,
    }
    for status, error_type in expected.items():
        assert error_type_for_status(status) == error_type
    details = {"reason": "no grant", "requiredPermission": "Read"}

    def handler(request: httpx.Request) -> httpx.Response:
        body = {
            "error": "AuthorizationDenied",
            "message": "Denied.",
            "requestId": "r",
            "traceId": "t",
            "details": details,
        }
        return httpx.Response(403, json=body)

    client, _ = sync_client(handler)
    with pytest.raises(WardenError) as caught:
        client.tenants.list()
    assert caught.value.error_type == ApiError.FORBIDDEN and caught.value.code == "AuthorizationDenied"
    assert caught.value.trace_id == "t" and caught.value.details == details and caught.value.nuke_result is None


def test_error_without_a_json_body() -> None:
    client, _ = sync_client(lambda r: httpx.Response(502, text="bad gateway"))
    with pytest.raises(WardenError) as caught:
        client.who_am_i()
    assert caught.value.code == "InternalError" and caught.value.status_code == 502


def test_tenant_nuke_requires_and_sends_the_confirmation() -> None:
    result = {"tenantId": "ten_a", "completed": True, "usersDeleted": 2, "remainingContainers": []}
    client, recorder = sync_client(lambda r: httpx.Response(200, json=result))
    with pytest.raises(ValueError):
        client.tenants.nuke("ten_a", "")
    assert not recorder.requests
    nuked = client.tenants.nuke("ten_a", "ten_a")
    assert nuked.completed and nuked.users_deleted == 2
    request = recorder.requests[-1]
    assert request.method == "DELETE" and request.url.path == "/v1.0/tenants/ten_a/nuke"
    assert dict(request.url.params) == {"confirm": "ten_a"}


def test_tenant_nuke_incomplete_exposes_the_partial_result() -> None:
    details = {
        "tenantId": "ten_a",
        "completed": False,
        "remainingContainers": [{"containerId": "ctr_1", "name": "c", "backendName": "b", "state": "deleting"}],
    }

    def handler(request: httpx.Request) -> httpx.Response:
        body = {"error": "TenantNukeIncomplete", "message": "Retry.", "requestId": "r", "details": details}
        return httpx.Response(503, json=body)

    client, _ = sync_client(handler)
    with pytest.raises(WardenError) as caught:
        client.tenants.nuke("ten_a", "ten_a")
    partial = caught.value.nuke_result
    assert isinstance(partial, WardenTenantNukeResult) and not partial.completed
    assert partial.remaining_containers[0].backend_name == "b"


def test_credential_create_returns_the_secret() -> None:
    answer = {
        "credential": {"id": "crd_1", "accessKey": "ak", "secretKeyLast4": "1234", "authMode": "hybrid"},
        "secretKey": "secret-1234",
    }
    client, recorder = sync_client(lambda r: httpx.Response(201, json=answer))
    secret = client.tenant("ten_a").credentials.create(WardenCredentialRequest(user_id="usr_1", name="ci"))
    assert secret.secret_key == "secret-1234" and secret.credential.auth_mode == WardenAuthMode.HYBRID
    assert recorder.body() == {"userId": "usr_1", "name": "ci"}
    rotated = client.tenant("ten_a").credentials.rotate("crd_1")
    assert rotated.credential.access_key == "ak"
    assert recorder.requests[-1].url.path == "/v1.0/tenants/ten_a/credentials/crd_1/rotate"


def test_builtin_roles_are_an_array() -> None:
    roles = [{"id": "rol_builtin_viewer", "name": "Viewer", "isBuiltIn": True}, {"id": "rol_x", "name": "Editor"}]
    client, _ = sync_client(lambda r: httpx.Response(200, json=roles))
    assert [r.name for r in client.tenant("ten_a").roles.built_in()] == ["Viewer", "Editor"]


def test_unknown_enum_values_are_kept() -> None:
    permission = {"id": "p", "permissionType": "maybe", "resourceTypes": ["container", "spaceship"]}
    client, _ = sync_client(lambda r: httpx.Response(200, json=permission))
    read = client.tenant("ten_a").permissions.read("p")
    assert read is not None and read.permission_type == "maybe"
    assert read.resource_types == [WardenResourceType.CONTAINER, "spaceship"]
    assert read.raw["permissionType"] == "maybe"


def test_ready_returns_the_body_on_503_without_credentials() -> None:
    body = {"ready": False, "draining": True, "checks": [{"name": "nodes", "ready": False, "detail": "0 of 1"}]}
    client, recorder = sync_client(lambda r: httpx.Response(503, json=body), api_key="k")
    ready = client.ready()
    assert not ready.ready and ready.draining and ready.checks[0].detail == "0 of 1"
    assert API_KEY_HEADER not in recorder.requests[-1].headers


def test_api_key_header_and_exclusivity() -> None:
    client, recorder = sync_client(lambda r: httpx.Response(200, json={"principalType": "administrator"}), api_key="k")
    assert client.who_am_i().principal_type == WardenPrincipalType.ADMINISTRATOR
    assert recorder.requests[-1].headers[API_KEY_HEADER] == "k"
    with pytest.raises(ValueError):
        WardenManagementClient("http://127.0.0.1:9000", {"token": "t"}, api_key="k")


def test_session_auth_signs_in_on_the_management_port() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1.0/token":
            return httpx.Response(200, json={"token": "tok", "expiresUtc": "2099-01-01T00:00:00Z"})
        return httpx.Response(200, json={"isAdmin": True})

    client, recorder = sync_client(handler, auth={"email": "a@x.test", "password": "p"})
    assert client.who_am_i().is_admin
    login, whoami = recorder.requests
    assert str(login.url) == "http://127.0.0.1:9000/v1.0/token" and "x-tenant-guid" not in login.headers
    assert whoami.headers["authorization"] == "Bearer tok"


def test_token_helpers() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "GET" and request.url.path == "/v1.0/token":
            ok = request.headers["authorization"] == "Bearer good"
            return httpx.Response(200 if ok else 401, json={"valid": True} if ok else {"error": "NotAuthorized"})
        if request.method == "DELETE":
            return httpx.Response(204)
        return httpx.Response(200, json={"token": "new", "expiresUtc": "2099-01-01T00:00:00Z", "tenantId": "ten_a"})

    client, recorder = sync_client(handler, api_key="k")
    assert client.validate_token("good") and not client.validate_token("bad")
    issued = client.issue_token("u@x.test", "p", "ten_a")
    assert issued.token == "new" and recorder.requests[-1].headers["x-tenant-guid"] == "ten_a"
    assert API_KEY_HEADER not in recorder.requests[-1].headers
    assert client.refresh_token("old").token == "new"
    assert recorder.requests[-1].url.path == "/v1.0/token/refresh"
    client.revoke_token("old")
    assert recorder.requests[-1].method == "DELETE"


def test_request_history_summary_and_delete_matching() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path.endswith("/summary"):
            return httpx.Response(200, json={"totalCount": 3, "buckets": [{"successCount": 3}]})
        return httpx.Response(200, json={"deletedCount": 4})

    client, recorder = sync_client(handler)
    start = datetime(2026, 1, 1, tzinfo=timezone.utc)
    summary = client.request_history.summary(
        15, start, datetime(2026, 1, 2, tzinfo=timezone.utc), WardenRequestHistoryQuery(status_code=200, max_results=9)
    )
    assert summary.total_count == 3 and summary.buckets[0].success_count == 3
    assert dict(recorder.requests[-1].url.params) == {
        "statusCode": "200",
        "bucketMinutes": "15",
        "fromUtc": "2026-01-01T00:00:00.000000Z",
        "toUtc": "2026-01-02T00:00:00.000000Z",
    }
    assert client.request_history.delete_matching(WardenRequestHistoryQuery(method="GET")) == 4
    assert recorder.requests[-1].method == "DELETE" and dict(recorder.requests[-1].url.params) == {"method": "GET"}


async def test_async_client_pages_and_errors() -> None:
    recorder = Recorder(paged_users)
    client = AsyncWardenManagementClient("http://127.0.0.1:9000", api_key="k")
    await client._http.aclose()
    client._http = httpx.AsyncClient(
        base_url=client.base_url, transport=httpx.MockTransport(recorder), headers={API_KEY_HEADER: "k"}
    )
    ids = [u.id async for u in client.tenant("ten_a").users.all(WardenEnumerationQuery(max_results=2))]
    assert ids == [f"usr_{i}" for i in range(5)] and len(recorder.requests) == 3
    page = await client.tenant("ten_a").users.list()
    assert page.total_records == 5
    recorder.handler = lambda r: httpx.Response(409, json={"error": "Protected", "message": "No."})
    with pytest.raises(WardenError) as caught:
        await client.tenants.delete("default")
    assert caught.value.error_type == ApiError.CONFLICT and caught.value.code == "Protected"
    await client.close()


# ------------------------------------------------------------------------------------------- S3 settings and filters

FIXTURES = Path(__file__).resolve().parents[2] / "fixtures" / "warden"


def warden_fixture(name: str) -> Any:
    return json.loads((FIXTURES / name).read_text(encoding="utf-8"))


def settings_handler(request: httpx.Request) -> httpx.Response:
    if request.method == "GET":
        return httpx.Response(200, json=warden_fixture("settings.json"))
    body = json.loads(request.content)
    domains = body.get("dataPlane", {}).get("s3Protocol", {}).get("baseDomains") or []
    if "bad domain!" in domains:
        return httpx.Response(400, json=warden_fixture("settings-invalid-base-domain.json")["Body"])
    return httpx.Response(
        200,
        json={
            "settings": warden_fixture("settings.json"),
            "appliedLive": ["DataPlane.S3Protocol.PostObjectEnabled"],
            "restartRequired": [],
            "warnings": [],
            "persisted": True,
        },
    )


def test_s3_settings_read_and_update() -> None:
    client, recorder = sync_client(settings_handler, api_key="k")
    s3 = client.get_s3_settings()
    assert isinstance(s3, WardenS3ProtocolSettings)
    assert s3.regions == ["us-west-1"] and s3.service == "s3" and s3.clock_skew_seconds == 900
    assert s3.max_presigned_expiry_seconds == 604800 and s3.list_buffer_limit_bytes == 8388608
    assert s3.error_buffer_limit_bytes == 65536 and s3.delete_objects_body_limit_bytes == 4194304
    assert s3.base_domains == ["s3.localhost"] and s3.post_object_enabled is True
    assert recorder.requests[-1].method == "GET" and recorder.requests[-1].url.path == "/v1.0/settings"
    assert client.get_overridden_fields() == ["Bootstrap.AdministratorEmail", "Bootstrap.AdministratorPassword"]

    result = client.update_s3_settings(WardenS3ProtocolSettings(post_object_enabled=False))
    assert recorder.requests[-1].method == "PUT"
    assert recorder.body() == {"dataPlane": {"s3Protocol": {"postObjectEnabled": False}}}
    assert result.applied_live == ["DataPlane.S3Protocol.PostObjectEnabled"] and result.persisted
    client.update_s3_settings(s3)
    sent = recorder.body()["dataPlane"]["s3Protocol"]
    assert "raw" not in sent and sent["baseDomains"] == ["s3.localhost"] and sent["clockSkewSeconds"] == 900

    with pytest.raises(WardenError) as caught:
        client.update_s3_settings(WardenS3ProtocolSettings(base_domains=["bad domain!"]))
    error = caught.value
    assert error.status_code == 400 and error.code == "InvalidSettings" and error.error_type == ApiError.BAD_REQUEST
    assert list(error.field_errors) == ["DataPlane.S3Protocol.BaseDomains"]
    assert "not a domain name" in error.field_errors["DataPlane.S3Protocol.BaseDomains"]
    assert error.details[0]["field"] == "DataPlane.S3Protocol.BaseDomains"


async def test_async_s3_settings() -> None:
    recorder = Recorder(settings_handler)
    client = AsyncWardenManagementClient("http://127.0.0.1:9000", api_key="k")
    await client._http.aclose()
    client._http = httpx.AsyncClient(base_url=client.base_url, transport=httpx.MockTransport(recorder))
    assert (await client.get_s3_settings()).base_domains == ["s3.localhost"]
    assert "Bootstrap.AdministratorEmail" in await client.get_overridden_fields()
    result = await client.update_s3_settings(WardenS3ProtocolSettings(regions=["us-west-1", "us-east-1"]))
    assert recorder.body() == {"dataPlane": {"s3Protocol": {"regions": ["us-west-1", "us-east-1"]}}}
    assert result.persisted
    await client.close()


def test_audit_s3_filters() -> None:
    query = WardenAuditQuery(
        protocol=WardenProtocol.S3, request_type="ContainerCreate", status_code=200, session_id="s1"
    )
    assert query.to_params() == {
        "sessionId": "s1",
        "requestType": "ContainerCreate",
        "statusCode": "200",
        "protocol": "S3",
    }
    assert query.to_wire() == {"sessionId": "s1", "protocol": "S3", "requestType": "ContainerCreate", "statusCode": 200}
    assert WardenAuditQuery(protocol=WardenProtocol.WEBSOCKET).to_params() == {"protocol": "WebSocket"}
    assert WardenAuditQuery(protocol="mcpHttp").to_wire() == {"protocol": "McpHttp"}

    client, recorder = sync_client(lambda r: httpx.Response(200, json=warden_fixture("audit-s3-filtered.json")))
    page = client.tenant("ten_a").audit.list(query)
    assert dict(recorder.requests[-1].url.params) == query.to_params()
    assert recorder.requests[-1].url.path == "/v1.0/tenants/ten_a/audit"
    assert page.total_records == 2 and all(r.protocol == WardenProtocol.S3 for r in page.objects)
    assert all(r.request_type == "ContainerCreate" and r.status_code == 200 for r in page.objects)
    assert page.objects[0].event_type == WardenAuditEventType.CONTAINER_PROVISIONED
    client.audit.enumerate(WardenAuditQuery(protocol="S3", request_type="ObjectWrite", status_code=412))
    assert recorder.requests[-1].url.path == "/v1.0/audit/enumerate"
    assert recorder.body() == {"protocol": "S3", "requestType": "ObjectWrite", "statusCode": 412}


# ------------------------------------------------------------------------------------ protection policies


def test_protection_policies_are_published_and_listed() -> None:
    seen: list[tuple[str, str, Any]] = []
    publication = {"policyId": "pol_1", "policyName": "archive", "scope": "tenants", "tenantIds": ["ten_a"]}
    offered = {"id": "pol_1", "name": "archive", "scheme": "erasureCoding", "dataShards": 4, "parityShards": 2}

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append((request.method, request.url.path, json.loads(request.content) if request.content else None))
        if request.url.path.endswith("/publication"):
            return httpx.Response(200, json=publication)
        return httpx.Response(200, json=page_json([offered], None, True))

    warden, _ = sync_client(handler, api_key="k")
    with warden:
        scope = WardenPublicationScope.TENANTS
        request = WardenProtectionPolicyPublicationRequest(scope=scope, tenant_ids=["ten_a"])
        published = warden.publish_policy("pol_1", request)
        assert published.scope == scope and published.tenant_ids == ["ten_a"]
        assert warden.policy_publication("pol_1").policy_name == "archive"
        policy = next(iter(warden.tenant("ten_a").protection_policies.all()))
        assert (policy.scheme, policy.data_shards, policy.copies) == ("erasureCoding", 4, None)
        with pytest.raises(ValueError):
            warden.policy_publication("")
    path = "/v1.0/protection-policies/pol_1/publication"
    assert seen[:2] == [("PUT", path, {"scope": "tenants", "tenantIds": ["ten_a"]}), ("GET", path, None)]
