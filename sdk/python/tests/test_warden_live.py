"""End-to-end tests for the Warden management client (W18.3).

They run against the node and Warden that the ``warden_stack`` fixture (``conftest.py``) starts, and skip when
``dotnet`` is missing or ``PEPPERX_WARDEN_TESTS=0``.
"""

from __future__ import annotations

import time
import uuid
from collections.abc import Iterator
from datetime import datetime, timedelta, timezone
from typing import Any

import httpx
import pytest
from conftest import WardenStack
from live import check_s3_example_result, load_s3_example

from pepperx import (
    ApiError,
    AsyncWardenManagementClient,
    PepperXAuth,
    PepperXClient,
    PepperXError,
    WardenAuditEventType,
    WardenAuditQuery,
    WardenAuditRecord,
    WardenAuthMode,
    WardenContainerState,
    WardenCredentialRequest,
    WardenCredentialScopeAssignmentRequest,
    WardenEnumerationOrder,
    WardenEnumerationQuery,
    WardenError,
    WardenManagementClient,
    WardenOperationType,
    WardenPermissionRequest,
    WardenPermissionType,
    WardenPrincipalType,
    WardenProtocol,
    WardenRequestHistoryQuery,
    WardenResourceScope,
    WardenResourceType,
    WardenRolePermissionMapRequest,
    WardenRoleRequest,
    WardenS3ProtocolSettings,
    WardenTenantRequest,
    WardenUser,
    WardenUserRequest,
    WardenUserRoleAssignmentRequest,
    WardenUserRoleMapRequest,
)

PASSWORD = "Sdk-Password-123!"


def unique(prefix: str) -> str:
    """A name no other test uses."""
    return f"{prefix}{uuid.uuid4().hex[:10]}"


class Session:
    """Opens management clients and closes them at the end of a test."""

    def __init__(self, stack: WardenStack) -> None:
        self.stack = stack
        self.opened: list[WardenManagementClient] = []

    def client(self, auth: Any = None, api_key: str | None = None) -> WardenManagementClient:
        client = WardenManagementClient(self.stack.management_url, auth, api_key=api_key)
        self.opened.append(client)
        return client

    def admin_key(self) -> WardenManagementClient:
        return self.client(api_key=self.stack.api_key)

    def admin_login(self) -> WardenManagementClient:
        return self.client({"email": self.stack.admin_email, "password": self.stack.admin_password})

    def user(self, tenant_id: str, email: str) -> WardenManagementClient:
        return self.client({"email": email, "password": PASSWORD, "tenant_id": tenant_id})

    def close(self) -> None:
        for client in self.opened:
            client.close()


@pytest.fixture
def s(warden_stack: WardenStack) -> Iterator[Session]:
    session = Session(warden_stack)
    yield session
    session.close()


def new_tenant(admin: WardenManagementClient, prefix: str = "t") -> str:
    return admin.tenants.create(WardenTenantRequest(name=unique(prefix))).id


def new_user(
    admin: WardenManagementClient,
    tenant_id: str,
    *,
    is_admin: bool | None = None,
    is_tenant_admin: bool | None = None,
) -> WardenUser:
    request = WardenUserRequest(
        email=unique("u") + "@sdk.test",
        password=PASSWORD,
        first_name="Py",
        last_name="Test",
        is_admin=is_admin,
        is_tenant_admin=is_tenant_admin,
    )
    return admin.tenant(tenant_id).users.create(request)


def assign(admin: WardenManagementClient, tenant_id: str, user_id: str, role_name: str) -> None:
    admin.tenant(tenant_id).user_role_assignments.create(
        WardenUserRoleAssignmentRequest(user_id=user_id, role_name=role_name, resource_scope=WardenResourceScope.TENANT)
    )


def expect_error(status: int, call: Any, *args: Any) -> WardenError:
    with pytest.raises(WardenError) as caught:
        call(*args)
    assert caught.value.status_code == status, str(caught.value)
    return caught.value


# ------------------------------------------------------------------------------------------- health and tokens


def test_health_ready_openapi(s: Session) -> None:
    client = s.client()
    health = client.health()
    assert health.status and health.product == "PepperX.Warden"
    ready = client.ready()
    assert ready.ready and not ready.draining and {c.name for c in ready.checks} >= {"database"}, ready
    assert "/v1.0/tenants" in client.open_api()["paths"]


def test_admin_session_refresh_whoami_logout(s: Session) -> None:
    admin = s.admin_login()
    me = admin.who_am_i()
    assert me.principal_type == WardenPrincipalType.ADMINISTRATOR and me.is_admin and me.email == s.stack.admin_email
    assert admin.auth is not None
    first = admin.auth.token
    assert first and admin.validate_token(first)

    # The authenticator's own refresh, against the management port.
    refreshed = admin.auth.refresh()
    assert refreshed.token != first and admin.auth.token == refreshed.token
    assert not admin.validate_token(first)

    # An explicit refresh through the token helpers, on a separate session.
    issued = admin.issue_token(s.stack.admin_email, s.stack.admin_password)
    explicit = admin.refresh_token(issued.token)
    assert explicit.token != issued.token and admin.validate_token(explicit.token)
    assert not admin.validate_token(issued.token)
    details = admin.token_details(explicit.token)
    assert details.principal_type == WardenPrincipalType.ADMINISTRATOR and details.tenant_id is None
    admin.revoke_token(explicit.token)
    assert not admin.validate_token(explicit.token)

    # Logout revokes the client's own session.
    assert admin.who_am_i().is_admin
    current = admin.auth.token
    assert current is not None
    admin.logout()
    assert admin.auth.token is None
    assert not admin.validate_token(current)
    with PepperXClient(s.stack.management_url) as raw:
        assert not raw.validate_token(current)


def test_tenant_user_login_and_revoked_token_401(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    user = new_user(admin, tenant_id)
    issued = admin.issue_token(user.email, PASSWORD, tenant_id)
    assert issued.tenant_id == tenant_id and admin.validate_token(issued.token)
    details = admin.token_details(issued.token)
    assert details.user_id == user.id and details.tenant_id == tenant_id and not details.is_admin

    with s.client({"token": issued.token}) as bearer:
        assert bearer.who_am_i().user_id == user.id
        admin.revoke_token(issued.token)
        error = expect_error(401, bearer.who_am_i)
        assert error.error_type == ApiError.NOT_AUTHORIZED


def test_admin_api_key(s: Session) -> None:
    admin = s.admin_key()
    me = admin.who_am_i()
    assert me.is_admin and me.full_access
    assert any(t.id == "default" for t in admin.tenants.all())
    with pytest.raises(ValueError):
        WardenManagementClient(s.stack.management_url, {"token": "x"}, api_key=s.stack.api_key)
    with s.client(api_key="not-the-key") as wrong:
        expect_error(401, wrong.who_am_i)


# ------------------------------------------------------------------------------------------- CRUD


def test_tenant_crud(s: Session) -> None:
    admin = s.admin_login()
    name = unique("crud")
    tenant = admin.tenants.create(WardenTenantRequest(name=name, region="us-west-1"))
    assert tenant.name == name and tenant.region == "us-west-1" and tenant.active
    assert admin.tenants.read(tenant.id) == tenant
    updated = admin.tenants.update(tenant.id, WardenTenantRequest(name=name + "-x"))
    assert updated.name == name + "-x" and updated.region == "us-west-1"
    assert tenant.id in {t.id for t in admin.tenants.all(WardenEnumerationQuery(search=name))}
    admin.tenants.delete(tenant.id)
    assert admin.tenants.read(tenant.id) is None
    expect_error(404, admin.tenants.delete, tenant.id)


def test_accounts_and_administrators(s: Session) -> None:
    admin = s.admin_key()
    accounts = admin.accounts.list()
    assert any(a.id == "acc_default" and a.is_protected for a in accounts.objects)
    administrators = list(admin.administrators.all())
    assert any(a.email == s.stack.admin_email and a.is_protected for a in administrators)
    conflict = expect_error(409, admin.administrators.delete, administrators[0].id)
    assert conflict.error_type == ApiError.CONFLICT


def test_user_crud(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    users = admin.tenant(tenant_id).users
    user = new_user(admin, tenant_id)
    assert user.tenant_id == tenant_id and not user.is_admin and not user.is_tenant_admin
    assert users.read(user.id) == user
    renamed = users.update(user.id, WardenUserRequest(first_name="Renamed"))
    assert renamed.first_name == "Renamed" and renamed.email == user.email
    users.delete(user.id)
    assert users.read(user.id) is None


def test_credential_secret_rotate_last4(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    user = new_user(admin, tenant_id)
    credentials = admin.tenant(tenant_id).credentials
    created = credentials.create(
        WardenCredentialRequest(user_id=user.id, name="ci", auth_mode=WardenAuthMode.SIGNED_REQUEST)
    )
    secret = created.secret_key
    credential = created.credential
    assert secret and credential.access_key and credential.secret_key_last4 == secret[-4:]
    assert credential.auth_mode == WardenAuthMode.SIGNED_REQUEST and credential.user_id == user.id

    read = credentials.read(credential.id)
    assert read is not None and read.access_key == credential.access_key
    assert "secretKey" not in read.raw and secret not in str(read.raw)

    rotated = credentials.rotate(credential.id)
    assert rotated.secret_key and rotated.secret_key != secret
    assert rotated.credential.secret_key_last4 == rotated.secret_key[-4:]

    updated = credentials.update(credential.id, WardenCredentialRequest(name="renamed", auth_mode="hybrid"))
    assert updated.name == "renamed" and updated.auth_mode == WardenAuthMode.HYBRID
    assert [c.id for c in credentials.all()] == [credential.id]
    credentials.delete(credential.id)
    assert credentials.read(credential.id) is None


def test_roles_permissions_and_maps(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    scope = admin.tenant(tenant_id)

    built_in = scope.roles.built_in()
    names = {r.name for r in built_in}
    assert {"TenantAdmin", "Editor", "Viewer", "Auditor"} <= names and all(r.is_built_in for r in built_in)

    role = scope.roles.create(WardenRoleRequest(name=unique("role"), description="first"))
    assert role.description == "first" and not role.is_built_in
    role = scope.roles.update(role.id, WardenRoleRequest(description="second"))
    assert role.description == "second"

    permission = scope.permissions.create(
        WardenPermissionRequest(
            name=unique("perm"),
            permission_type=WardenPermissionType.PERMIT,
            resource_types=[WardenResourceType.CONTAINER, WardenResourceType.OBJECT],
            operation_types=[WardenOperationType.READ],
        )
    )
    assert permission.resource_types == [WardenResourceType.CONTAINER, WardenResourceType.OBJECT]
    assert permission.operation_types == [WardenOperationType.READ]
    permission = scope.permissions.update(permission.id, WardenPermissionRequest(operation_types=["read", "write"]))
    assert permission.operation_types == [WardenOperationType.READ, WardenOperationType.WRITE]
    assert permission.permission_type == WardenPermissionType.PERMIT

    mapping = scope.role_permission_maps.create(
        WardenRolePermissionMapRequest(role_id=role.id, permission_id=permission.id)
    )
    assert mapping.role_id == role.id and scope.role_permission_maps.read(mapping.id) == mapping

    clone = scope.roles.clone(role.id, WardenRoleRequest(name=unique("clone")))
    assert clone.id != role.id and clone.name.startswith("clone")

    user = new_user(admin, tenant_id)
    user_map = scope.user_role_maps.create(WardenUserRoleMapRequest(user_id=user.id, role_id=role.id))
    assert user_map.user_id == user.id and user_map.role_id == role.id
    assignment = scope.user_role_assignments.create(
        WardenUserRoleAssignmentRequest(user_id=user.id, role_name="Viewer", resource_scope="tenant")
    )
    assert assignment.resource_scope == WardenResourceScope.TENANT and assignment.role_name == "Viewer"
    assignment = scope.user_role_assignments.update(assignment.id, WardenUserRoleAssignmentRequest(active=False))
    assert not assignment.active

    credential = scope.credentials.create(WardenCredentialRequest(user_id=user.id, name="ci")).credential
    grant = scope.credential_scope_assignments.create(
        WardenCredentialScopeAssignmentRequest(
            credential_id=credential.id, role_name="Viewer", resource_scope=WardenResourceScope.TENANT
        )
    )
    assert grant.credential_id == credential.id and grant.resource_scope == WardenResourceScope.TENANT
    assert [g.id for g in scope.credential_scope_assignments.all()] == [grant.id]

    for collection, record_id in (
        (scope.credential_scope_assignments, grant.id),
        (scope.user_role_assignments, assignment.id),
        (scope.user_role_maps, user_map.id),
        (scope.role_permission_maps, mapping.id),
        (scope.permissions, permission.id),
        (scope.roles, clone.id),
        (scope.roles, role.id),
    ):
        collection.delete(record_id)
        assert collection.read(record_id) is None


def test_sessions_list_and_revoke(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    user = new_user(admin, tenant_id)
    member = s.user(tenant_id, user.email)
    assert member.who_am_i().user_id == user.id
    assert member.auth is not None and member.auth.token
    token = member.auth.token

    sessions = list(admin.tenant(tenant_id).sessions.all())
    mine = [x for x in sessions if x.user_id == user.id]
    assert len(mine) == 1 and mine[0].principal_type == WardenPrincipalType.USER
    assert admin.tenant(tenant_id).sessions.list().total_records == len(sessions)

    admin.tenant(tenant_id).sessions.revoke(mine[0].id)
    assert not admin.validate_token(token)

    # Revoking every session of a user.
    second = admin.issue_token(user.email, PASSWORD, tenant_id)
    admin.tenant(tenant_id).users.revoke_sessions(user.id)
    assert not admin.validate_token(second.token)


# ------------------------------------------------------------------------------------------- paging


def test_paging_list_enumerate_all(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    created = {new_user(admin, tenant_id).id for _ in range(5)}
    users = admin.tenant(tenant_id).users

    def walk(fetch: Any) -> list[str]:
        ids: list[str] = []
        query = WardenEnumerationQuery(max_results=2, ordering=WardenEnumerationOrder.CREATED_ASCENDING)
        for _ in range(10):
            page = fetch(query)
            assert len(page.objects) <= 2 and page.total_records == 5
            ids.extend(u.id for u in page.objects)
            if page.end_of_results or not page.continuation_token:
                break
            query = WardenEnumerationQuery(
                max_results=2,
                ordering=WardenEnumerationOrder.CREATED_ASCENDING,
                continuation_token=page.continuation_token,
            )
        return ids

    by_get = walk(users.list)
    by_post = walk(users.enumerate)
    assert by_get == by_post
    assert len(by_get) == 5 and set(by_get) == created

    streamed = [u.id for u in users.all(WardenEnumerationQuery(max_results=2))]
    assert len(streamed) == 5 and set(streamed) == created
    assert (
        users.list(WardenEnumerationQuery(max_results=2)).objects
        == users.enumerate(WardenEnumerationQuery(max_results=2)).objects
    )


# --------------------------------------------------------------------------------------- permissions, audit, history


def test_effective_permissions(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    user = new_user(admin, tenant_id)
    before = admin.tenant(tenant_id).users.permissions(user.id)
    assert before.principal_id == user.id and not before.permissions

    assign(admin, tenant_id, user.id, "Editor")
    after = admin.tenant(tenant_id).users.permissions(user.id)
    assert after.principal_type == WardenPrincipalType.USER and after.permissions
    assert "Editor" in after.roles or any(p.role == "Editor" for p in after.permissions)

    credential = (
        admin.tenant(tenant_id).credentials.create(WardenCredentialRequest(user_id=user.id, name="ci")).credential
    )
    assert not admin.tenant(tenant_id).credentials.permissions(credential.id).permissions
    admin.tenant(tenant_id).credential_scope_assignments.create(
        WardenCredentialScopeAssignmentRequest(credential_id=credential.id, role_name="Viewer", resource_scope="tenant")
    )
    granted = admin.tenant(tenant_id).credentials.permissions(credential.id)
    assert granted.principal_type == WardenPrincipalType.CREDENTIAL and granted.permissions


def test_audit_reads(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    new_user(admin, tenant_id)

    created = admin.audit.list(
        WardenAuditQuery(event_types=[WardenAuditEventType.TENANT_CREATED], resource_id=tenant_id)
    )
    assert created.total_records == 1
    record = created.objects[0]
    assert record.event_type == WardenAuditEventType.TENANT_CREATED and record.resource_id == tenant_id
    assert admin.audit.read(record.id) == record
    assert admin.audit.read("aud_missing") is None

    tenant_audit = list(admin.tenant(tenant_id).audit.all(WardenAuditQuery(max_results=2)))
    assert any(r.event_type == WardenAuditEventType.USER_CREATED for r in tenant_audit)
    assert all(r.tenant_id == tenant_id for r in tenant_audit)
    by_body = admin.tenant(tenant_id).audit.enumerate(WardenAuditQuery(event_types=["userCreated"]))
    assert by_body.total_records == 1

    victim = by_body.objects[0]
    admin.tenant(tenant_id).audit.delete(victim.id)
    assert admin.tenant(tenant_id).audit.read(victim.id) is None
    assert admin.tenant(tenant_id).audit.delete_matching(WardenAuditQuery(event_types=["userNuked"])) == 0
    assert admin.audit.prune(datetime(2000, 1, 1, tzinfo=timezone.utc)) == 0


def test_request_history_reads(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    admin.tenant(tenant_id).users.list()

    def tenant_history() -> Any:
        return admin.request_history.list(WardenRequestHistoryQuery(tenant_id=tenant_id, max_results=10))

    page = tenant_history()
    for _ in range(40):
        if page.total_records:
            break
        time.sleep(0.25)
        page = tenant_history()
    assert page.total_records >= 1
    entry = page.objects[0]
    assert entry.tenant_id == tenant_id and entry.status_code == 200 and entry.method == "GET"
    full = admin.request_history.read(entry.id)
    assert full is not None and full.id == entry.id and full.path == entry.path
    assert admin.request_history.read("req_missing") is None

    by_body = admin.request_history.enumerate(WardenRequestHistoryQuery(tenant_id=tenant_id, method="GET"))
    assert {e.id for e in by_body.objects} >= {entry.id}

    now = datetime.now(timezone.utc)
    summary = admin.request_history.summary(5, now - timedelta(hours=1), now + timedelta(minutes=5))
    assert summary.total_count >= 1 and summary.buckets
    assert summary.total_count == summary.total_success + summary.total_failure
    assert admin._http.get("/v1.0/api/request-history/summary", params={"bucketMinutes": "5"}).status_code == 400

    admin.request_history.delete(entry.id)
    assert admin.request_history.read(entry.id) is None
    assert admin.request_history.delete_matching(WardenRequestHistoryQuery(path_contains=unique("nothing"))) == 0


def test_container_findings_and_settings(s: Session) -> None:
    admin = s.admin_key()
    findings = admin.container_findings(refresh=True)
    assert findings.success and findings.total_records == len(list(admin.all_container_findings()))
    settings = admin.get_settings()
    assert settings["management"]["port"] == int(s.stack.management_url.rsplit(":", 1)[1])
    assert settings["auth"]["adminApiKeys"] == ["[redacted]"]
    retention = settings["requestHistory"]["retentionDays"]
    result = admin.update_settings({"requestHistory": {"retentionDays": retention}})
    assert result.settings["requestHistory"]["retentionDays"] == retention
    assert isinstance(result.applied_live, list) and isinstance(result.restart_required, list)


# ------------------------------------------------------------------------------------------- data plane


def _data_plane_credential(admin: WardenManagementClient, mode: WardenAuthMode) -> tuple[str, str, str]:
    tenant_id = new_tenant(admin, "dp")
    user = new_user(admin, tenant_id)
    assign(admin, tenant_id, user.id, "TenantAdmin")
    secret = admin.tenant(tenant_id).credentials.create(
        WardenCredentialRequest(user_id=user.id, name="data", auth_mode=mode)
    )
    admin.tenant(tenant_id).credential_scope_assignments.create(
        WardenCredentialScopeAssignmentRequest(
            credential_id=secret.credential.id, role_name="TenantAdmin", resource_scope=WardenResourceScope.TENANT
        )
    )
    return tenant_id, secret.credential.access_key, secret.secret_key


def test_signed_data_plane_requests(s: Session) -> None:
    admin = s.admin_key()
    tenant_id, access_key, secret_key = _data_plane_credential(admin, WardenAuthMode.SIGNED_REQUEST)
    auth = PepperXAuth(access_key=access_key, secret_key=secret_key, tenant_id=tenant_id, sign=True)
    name = unique("photos")
    with PepperXClient(s.stack.rest_url, auth=auth) as client:
        container = client.create_container(name)
        assert container.name == name
        client.write_object(name, "2026/cat.txt", b"meow", content_type="text/plain")
        read = client.read_object(name, "2026/cat.txt")
        assert read is not None and read.data == b"meow"

    containers = admin.tenant(tenant_id).containers
    listed = [c for c in containers.all() if c.name == name]
    assert len(listed) == 1 and listed[0].state == WardenContainerState.ACTIVE
    entry = containers.read(listed[0].id)
    assert entry is not None and entry.backend_name == listed[0].backend_name
    assert containers.set_resp_index(entry.id, 3).resp_index == 3
    containers.release(entry.id)
    assert containers.read(entry.id) is None

    # Adopt a container made on the node directly (Warden's own backend names cannot be adopted).
    backend = unique("legacy")
    with PepperXClient(s.stack.node_url) as node:
        node.create_container(backend)
    adopted = containers.adopt(backend, unique("adopted"))
    assert adopted.backend_name == backend and adopted.tenant_id == tenant_id
    assert containers.read(adopted.id) == adopted

    bad = PepperXAuth(access_key=access_key, secret_key=secret_key + "x", tenant_id=tenant_id, sign=True)
    with PepperXClient(s.stack.rest_url, auth=bad) as client:
        with pytest.raises(PepperXError) as caught:
            client.read_container(name)
        assert caught.value.status_code == 401
        assert caught.value.error_type == ApiError.NOT_AUTHORIZED


def test_direct_access_key_data_plane(s: Session) -> None:
    admin = s.admin_key()
    tenant_id, access_key, secret_key = _data_plane_credential(admin, WardenAuthMode.HYBRID)
    name = unique("direct")
    auth = {"access_key": access_key, "secret_key": secret_key, "tenant_id": tenant_id}
    with PepperXClient(s.stack.rest_url, auth=auth) as client:
        client.create_container(name)
        client.write_object(name, "k", b"v")
        read = client.read_object(name, "k")
        assert read is not None and read.data == b"v"
    with PepperXClient(s.stack.rest_url, auth={**auth, "secret_key": "wrong"}) as client:
        with pytest.raises(PepperXError) as caught:
            client.read_container(name)
        assert caught.value.status_code == 401
        assert caught.value.error_type == ApiError.NOT_AUTHORIZED


# ------------------------------------------------------------------------------------------- S3 through Warden


def _wait_for_audit(
    scope: Any, query: WardenAuditQuery, predicate: Any, timeout: float = 10.0
) -> list[WardenAuditRecord]:
    """The records ``query`` lists once one of them satisfies ``predicate`` (audit writes may lag the request)."""
    deadline = time.monotonic() + timeout
    while True:
        records = list(scope.audit.list(query).objects)
        if any(predicate(r) for r in records) or time.monotonic() >= deadline:
            return records
        time.sleep(0.2)


@pytest.mark.parametrize("addressing", ["path", "virtual"])
def test_s3_example_through_warden(s: Session, addressing: str) -> None:
    """The boto3 example through Warden's S3 data plane, path-style and virtual-hosted (``s3.localhost``), with the
    PepperX REST client reading the S3-written object back with the same credential; then the audit filters."""
    client_error = pytest.importorskip("botocore.exceptions").ClientError
    admin = s.admin_key()
    tenant_id, access_key, secret_key = _data_plane_credential(admin, WardenAuthMode.HYBRID)
    endpoint = s.stack.s3_url if addressing == "path" else s.stack.s3_virtual_url
    example = load_s3_example()
    rest_auth = {"access_key": access_key, "secret_key": secret_key, "tenant_id": tenant_id}
    with PepperXClient(s.stack.rest_url, auth=rest_auth) as rest:
        seen = example.run(endpoint, access_key, secret_key, "us-west-1", addressing, rest, lambda line: None)
    check_s3_example_result(seen, with_rest=True)
    bucket = seen["bucket"]

    scope = admin.tenant(tenant_id)
    created_query = WardenAuditQuery(protocol=WardenProtocol.S3, request_type="ContainerCreate", status_code=200)
    created = _wait_for_audit(scope, created_query, lambda r: bucket in (r.status_description or ""))
    assert any(bucket in (r.status_description or "") for r in created), created
    assert all(r.protocol == WardenProtocol.S3 and r.request_type == "ContainerCreate" for r in created)
    assert all(r.status_code == 200 for r in created)

    # Warden audits data-plane decisions it denies (a permitted PutObject leaves no record), so a credential without
    # a scope assignment tries one: denied with 403 and audited as ObjectWrite.
    s3 = example.s3_client(endpoint, access_key, secret_key, "us-west-1", addressing)
    s3.create_bucket(Bucket=bucket)
    user_id = next(iter(scope.users.all())).id
    unscoped = scope.credentials.create(WardenCredentialRequest(user_id=user_id, name="unscoped", auth_mode="hybrid"))
    denied_client = example.s3_client(
        endpoint, unscoped.credential.access_key, unscoped.secret_key, "us-west-1", addressing
    )
    with pytest.raises(client_error) as denied:
        denied_client.put_object(Bucket=bucket, Key="nope", Body=b"x")
    assert example.status_of(denied.value) == 403
    s3.delete_bucket(Bucket=bucket)
    write_query = WardenAuditQuery(protocol="S3", request_type="ObjectWrite", status_code=403)
    writes = _wait_for_audit(scope, write_query, lambda r: r.credential_id == unscoped.credential.id)
    assert any(r.credential_id == unscoped.credential.id for r in writes), writes
    assert all(r.request_type == "ObjectWrite" and r.status_code == 403 for r in writes)
    by_body = scope.audit.enumerate(write_query)
    assert [r.id for r in by_body.objects] == [r.id for r in writes]
    assert scope.audit.list(WardenAuditQuery(protocol="S3", request_type="ObjectWrite", status_code=200)).objects == []
    rest_only = scope.audit.list(WardenAuditQuery(protocol=WardenProtocol.REST, request_type="ContainerCreate"))
    assert all(r.protocol == WardenProtocol.REST for r in rest_only.objects)
    system = admin.audit.list(WardenAuditQuery(tenant_id=tenant_id, protocol="S3", request_type="ContainerCreate"))
    assert any(bucket in (r.status_description or "") for r in system.objects)

    bad = httpx.get(
        s.stack.management_url + "/v1.0/audit", params={"statusCode": "abc"}, headers={"x-api-key": s.stack.api_key}
    )
    assert bad.status_code == 400


def test_s3_settings(s: Session) -> None:
    """Read the S3 data plane settings, change one live and restore it, and see a bad base domain refused."""
    admin = s.admin_key()
    original = admin.get_s3_settings()
    assert original.base_domains == ["s3.localhost"] and original.regions and original.post_object_enabled is True
    assert isinstance(admin.get_overridden_fields(), list)
    try:
        result = admin.update_s3_settings(WardenS3ProtocolSettings(post_object_enabled=False))
        assert any("S3Protocol" in field for field in result.applied_live), result
        assert admin.get_s3_settings().post_object_enabled is False
    finally:
        admin.update_s3_settings(WardenS3ProtocolSettings(post_object_enabled=True))
    restored = admin.get_s3_settings()
    assert restored.post_object_enabled is True and restored.base_domains == original.base_domains

    error = expect_error(400, admin.update_s3_settings, WardenS3ProtocolSettings(base_domains=["bad domain!"]))
    assert error.code == "InvalidSettings" and "DataPlane.S3Protocol.BaseDomains" in error.field_errors
    assert admin.get_s3_settings().base_domains == ["s3.localhost"]


async def test_async_s3_settings(warden_stack: WardenStack) -> None:
    async with AsyncWardenManagementClient(warden_stack.management_url, api_key=warden_stack.api_key) as admin:
        settings = await admin.get_s3_settings()
        assert settings.base_domains == ["s3.localhost"] and settings.service == "s3"
        result = await admin.update_s3_settings(
            WardenS3ProtocolSettings(clock_skew_seconds=settings.clock_skew_seconds)
        )
        assert result.persisted is not None


# ------------------------------------------------------------------------------------------- nukes and escalation


def test_tenant_nuke_rules(s: Session) -> None:
    admin = s.admin_key()
    target = new_tenant(admin, "nuke")
    flag_admin = new_user(admin, target, is_tenant_admin=True)
    role_admin = new_user(admin, target)
    assign(admin, target, role_admin.id, "TenantAdmin")
    flag = s.user(target, flag_admin.email)
    rbac = s.user(target, role_admin.email)
    outsider_tenant = new_tenant(admin, "out")
    outsider = s.user(outsider_tenant, new_user(admin, outsider_tenant, is_tenant_admin=True).email)

    denied = expect_error(403, flag.tenants.nuke, target, target)
    assert denied.error_type == ApiError.FORBIDDEN
    expect_error(403, rbac.tenants.nuke, target, target)
    expect_error(404, outsider.tenants.nuke, target, target)
    with pytest.raises(ValueError):
        admin.tenants.nuke(target, "")
    wrong = expect_error(400, admin.tenants.nuke, target, outsider_tenant)
    assert wrong.error_type == ApiError.BAD_REQUEST
    protected = expect_error(409, admin.tenants.nuke, "default", "default")
    assert protected.code == "Protected" and protected.error_type == ApiError.CONFLICT
    assert admin.tenants.read(target) is not None

    assert flag.auth is not None and flag.auth.token
    flag_token = flag.auth.token
    result = admin.tenants.nuke(target, target)
    assert result.completed and result.tenant_id == target and result.users_deleted == 2
    assert result.user_role_assignments_deleted == 1 and result.audit_record_id
    assert admin.tenants.read(target) is None
    assert not admin.validate_token(flag_token)
    record = admin.audit.read(result.audit_record_id)
    assert record is not None and record.event_type == WardenAuditEventType.TENANT_NUKED
    expect_error(404, admin.tenants.nuke, target, target)

    # A signed-in Administrator principal may nuke too.
    other = new_tenant(admin, "byroot")
    assert s.admin_login().tenants.nuke(other, other).completed


def test_user_nuke_rules(s: Session) -> None:
    admin = s.admin_key()
    a = new_tenant(admin, "ua")
    b = new_tenant(admin, "ub")
    tenant_admin_user = new_user(admin, a, is_tenant_admin=True)
    target = new_user(admin, a)
    role_admin_user = new_user(admin, a)
    assign(admin, a, role_admin_user.id, "TenantAdmin")
    system_user = new_user(admin, a, is_admin=True)
    other_user = new_user(admin, b)
    credential = admin.tenant(a).credentials.create(WardenCredentialRequest(user_id=target.id, name="ci")).credential
    target_session = s.user(a, target.email)
    assert target_session.who_am_i().user_id == target.id
    assert target_session.auth is not None and target_session.auth.token
    target_token = target_session.auth.token

    tenant_admin = s.user(a, tenant_admin_user.email)
    role_admin = s.user(a, role_admin_user.email)
    expect_error(403, role_admin.tenant(a).users.nuke, target.id)
    expect_error(404, tenant_admin.tenant(b).users.nuke, other_user.id)
    expect_error(403, tenant_admin.tenant(a).users.nuke, tenant_admin_user.id)
    expect_error(403, tenant_admin.tenant(a).users.nuke, system_user.id)
    expect_error(404, tenant_admin.tenant(a).users.nuke, "usr_missing")

    result = tenant_admin.tenant(a).users.nuke(target.id)
    assert result.user_id == target.id and result.tenant_id == a and result.credentials_deleted == 1
    assert result.sessions_deleted >= 1
    assert admin.tenant(a).users.read(target.id) is None
    assert admin.tenant(a).credentials.read(credential.id) is None
    assert not admin.validate_token(target_token)

    assert admin.tenant(a).users.nuke(system_user.id).user_id == system_user.id
    assert admin.tenant(b).users.read(other_user.id) is not None


def test_is_admin_and_is_tenant_admin_rules(s: Session) -> None:
    admin = s.admin_key()
    a = new_tenant(admin, "esc")
    flag_user = new_user(admin, a, is_tenant_admin=True)
    rbac_user = new_user(admin, a)
    assign(admin, a, rbac_user.id, "TenantAdmin")
    plain_user = new_user(admin, a)
    flag = s.user(a, flag_user.email)
    rbac = s.user(a, rbac_user.email)
    plain = s.user(a, plain_user.email)

    assert flag.who_am_i().is_tenant_admin
    assert not rbac.who_am_i().is_tenant_admin

    promote_admin = WardenUserRequest(is_admin=True)
    expect_error(403, flag.tenant(a).users.update, plain_user.id, promote_admin)
    expect_error(403, flag.tenant(a).users.update, flag_user.id, promote_admin)
    expect_error(403, rbac.tenant(a).users.update, plain_user.id, promote_admin)
    expect_error(
        403,
        flag.tenant(a).users.create,
        WardenUserRequest(email=unique("x") + "@sdk.test", password=PASSWORD, is_admin=True),
    )
    granted = admin.tenant(a).users.update(plain_user.id, promote_admin)
    assert granted.is_admin
    assert not admin.tenant(a).users.update(plain_user.id, WardenUserRequest(is_admin=False)).is_admin

    promote_tenant_admin = WardenUserRequest(is_tenant_admin=True)
    expect_error(403, rbac.tenant(a).users.update, plain_user.id, promote_tenant_admin)
    expect_error(403, rbac.tenant(a).users.update, rbac_user.id, promote_tenant_admin)
    expect_error(403, plain.tenant(a).users.update, plain_user.id, promote_tenant_admin)
    promoted = flag.tenant(a).users.update(plain_user.id, promote_tenant_admin)
    assert promoted.is_tenant_admin
    assert rbac.tenant(a).users.create(WardenUserRequest(email=unique("ok") + "@sdk.test", password=PASSWORD)).id

    # A tenant administrator's credential is not a tenant administrator.
    secret = admin.tenant(a).credentials.create(WardenCredentialRequest(user_id=flag_user.id, name="ci"))
    with s.client({"access_key": secret.credential.access_key, "secret_key": secret.secret_key, "tenant_id": a}) as key:
        expect_error(403, key.tenant(a).users.update, rbac_user.id, promote_tenant_admin)


def test_error_mapping(s: Session) -> None:
    admin = s.admin_key()
    tenant_id = new_tenant(admin)
    user = new_user(admin, tenant_id)
    member = s.user(tenant_id, user.email)

    forbidden = expect_error(403, member.tenants.list)
    assert forbidden.error_type == ApiError.FORBIDDEN and forbidden.code in ("AuthorizationDenied", "Forbidden")
    assert forbidden.request_id and isinstance(forbidden, PepperXError)

    missing = expect_error(404, admin.tenant(tenant_id).users.update, "usr_missing", WardenUserRequest(first_name="x"))
    assert missing.error_type == ApiError.NOT_FOUND and missing.code == "NotFound" and missing.request_id

    conflict = expect_error(409, admin.tenants.delete, "default")
    assert conflict.error_type == ApiError.CONFLICT and conflict.code in ("Protected", "Conflict")

    duplicate = expect_error(
        409, admin.tenant(tenant_id).users.create, WardenUserRequest(email=user.email, password=PASSWORD)
    )
    assert duplicate.error_type == ApiError.CONFLICT

    bad = expect_error(400, admin.tenant(tenant_id).users.create, WardenUserRequest(first_name="no email"))
    assert bad.error_type == ApiError.BAD_REQUEST and bad.message


# ------------------------------------------------------------------------------------------- async


async def test_async_client(warden_stack: WardenStack) -> None:
    auth = {"email": warden_stack.admin_email, "password": warden_stack.admin_password}
    async with AsyncWardenManagementClient(warden_stack.management_url, auth) as admin:
        assert (await admin.health()).product == "PepperX.Warden"
        assert (await admin.ready()).ready
        assert (await admin.who_am_i()).is_admin
        tenant = await admin.tenants.create(WardenTenantRequest(name=unique("async")))
        scope = admin.tenant(tenant.id)
        ids = set()
        for _ in range(3):
            user = await scope.users.create(
                WardenUserRequest(email=unique("a") + "@sdk.test", password=PASSWORD, first_name="A")
            )
            ids.add(user.id)
        streamed = [u.id async for u in scope.users.all(WardenEnumerationQuery(max_results=1))]
        assert sorted(streamed) == sorted(ids)
        page = await scope.users.list(WardenEnumerationQuery(max_results=2))
        assert page.total_records == 3 and len(page.objects) == 2
        assert len(await scope.roles.built_in()) > 0
        secret = await scope.credentials.create(WardenCredentialRequest(user_id=next(iter(ids)), name="ci"))
        assert secret.secret_key and secret.credential.secret_key_last4 == secret.secret_key[-4:]
        with pytest.raises(WardenError) as caught:
            await admin.tenants.nuke(tenant.id, "default")
        assert caught.value.status_code == 400
        result = await admin.tenants.nuke(tenant.id, tenant.id)
        assert result.completed and result.users_deleted == 3
        assert await admin.tenants.read(tenant.id) is None
        await admin.logout()
