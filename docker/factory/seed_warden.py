#!/usr/bin/env python3
"""Seed a PepperX.Warden stack with sample tenants, users, credentials, containers, and traffic.

Everything goes through Warden: identities through its management API (with the administrator API key), data
through its REST data port with the tenants' own credentials. Two tenants, acme and globex, get the same
container names with different contents, so you can see that the names are each tenant's own.

Per tenant:

  users        <tenant>-admin   tenant administrator (isTenantAdmin, TenantAdmin at tenant scope)
               <tenant>-editor  Editor at tenant scope
               <tenant>-viewer  Viewer at tenant scope, and nothing else
               <tenant>-publisher  Viewer at tenant scope, plus ReportPublisher on the "reports" container
  credentials  <tenant>-seed        owned by the administrator, TenantAdmin at tenant scope (used to seed data)
               <tenant>-ci          owned by the editor, Editor on the "builds" container only
               <tenant>-monitoring  owned by the viewer, Viewer at tenant scope
  role         ReportPublisher  a custom role (read containers, read and write objects), given to the publisher
                                on the "reports" container
  containers   reports, builds, assets, with objects whose contents name the tenant

Then it sends traffic with each credential (reads, writes, a few deliberate denials and misses), so the
dashboard's Home view and Request History have something to show.

It ends by printing the dashboard sign-in of the bootstrap system administrator (admin@pepperx.warden, with
WARDEN_BOOTSTRAP_PASSWORD from the environment or docker/.env), after checking that the password works.

Credentials are printed once and written to docker/warden/seed/credentials.local.json (git-ignored). Running the
script again is safe: existing records are reused, and a credential whose secret is not in that file is rotated
so the file always holds working secrets. Users keep their password if they already exist.

Uses only the standard library.

    python3 seed_warden.py [management-url] [rest-url] [--admin-key KEY] [--dashboard-url URL] [--output FILE]
                           [--no-traffic]

Defaults: http://127.0.0.1:9000, http://127.0.0.1:8000, the key from WARDEN_ADMIN_API_KEY or docker/.env,
http://127.0.0.1:<WARDEN_DASHBOARD_PORT> (3000), and docker/warden/seed/credentials.local.json.

Every password here is a public development default. Change them before the stack is reachable by anyone else.
"""

import argparse
import http.client
import json
import os
import sys
import time
import urllib.parse

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
DOCKER_DIR = os.path.dirname(SCRIPT_DIR)
DEFAULT_OUTPUT = os.path.join(DOCKER_DIR, "warden", "seed", "credentials.local.json")
DEFAULT_ADMIN_KEY = "pepperx-warden-dev-admin-key-not-for-production"
BOOTSTRAP_EMAIL = "admin@pepperx.warden"
DEFAULT_BOOTSTRAP_PASSWORD = "pepperx-warden-dev-password-not-for-production"

TENANTS = ["acme", "globex"]
CONTAINERS = ["reports", "builds", "assets"]
CI_CONTAINER = "builds"
CUSTOM_ROLE = "ReportPublisher"
CUSTOM_ROLE_CONTAINER = "reports"

# Objects per container: (key, content type, body template). {tenant} is replaced, so the same key holds
# different data in each tenant.
OBJECTS = {
    "reports": [
        ("2026/q4/summary.json", "application/json", '{"tenant": "{tenant}", "quarter": "2026-Q4", "revenue": {revenue}}'),
        ("2026/q4/notes.md", "text/markdown", "# {tenant} Q4 notes\n\nPrepared for {tenant} only.\n"),
    ],
    "builds": [
        ("main/build-1042.log", "text/plain", "{tenant} build 1042: compile ok, tests ok\n"),
        ("main/latest.txt", "text/plain", "{tenant}-build-1042\n"),
    ],
    "assets": [
        ("brand/logo.svg", "image/svg+xml", '<svg xmlns="http://www.w3.org/2000/svg"><text>{tenant}</text></svg>'),
        ("brand/colors.json", "application/json", '{"tenant": "{tenant}", "primary": "{color}"}'),
    ],
}
TENANT_VALUES = {
    "acme": {"revenue": "1250000", "color": "#d9480f"},
    "globex": {"revenue": "870000", "color": "#1971c2"},
}


class SeedError(Exception):
    """A request the seed cannot continue without failed."""


class Client:
    """Minimal JSON client over one keep-alive connection."""

    def __init__(self, base_url, headers=None):
        parsed = urllib.parse.urlparse(base_url)
        self.base_url = base_url.rstrip("/")
        self._host = parsed.hostname
        self._port = parsed.port or (443 if parsed.scheme == "https" else 80)
        self._secure = parsed.scheme == "https"
        self._headers = dict(headers or {})
        self._connect()

    def _connect(self):
        factory = http.client.HTTPSConnection if self._secure else http.client.HTTPConnection
        self._conn = factory(self._host, self._port, timeout=30)

    def raw(self, method, path, body=None, headers=None):
        merged = dict(self._headers)
        merged.update(headers or {})
        if body is not None and not isinstance(body, (bytes, bytearray)):
            body = json.dumps(body).encode("utf-8")
            merged.setdefault("Content-Type", "application/json")
        if body is None and method in ("PUT", "POST"):
            body = b""
        try:
            self._conn.request(method, path, body, merged)
            response = self._conn.getresponse()
            return response.status, response.read()
        except (http.client.HTTPException, OSError):
            # A dropped keep-alive connection is not a seeding failure; reconnect and retry once.
            self._connect()
            self._conn.request(method, path, body, merged)
            response = self._conn.getresponse()
            return response.status, response.read()

    def call(self, method, path, body=None, expect=(200, 201, 204)):
        status, payload = self.raw(method, path, body)
        if status not in expect:
            raise SeedError(f"{method} {self.base_url}{path}: {status} {payload[:300].decode('utf-8', 'replace')}")
        if not payload:
            return None
        return json.loads(payload)

    def list_all(self, path, query=None):
        """Every record of a collection, following continuation tokens."""
        params = dict(query or {})
        params["maxResults"] = 1000
        records = []
        while True:
            page = self.call("GET", path + "?" + urllib.parse.urlencode(params))
            records.extend(page.get("objects") or [])
            if page.get("endOfResults", True) or not page.get("continuationToken"):
                return records
            params["continuationToken"] = page["continuationToken"]


def env_file_value(name):
    """A value from docker/.env, or None."""
    path = os.path.join(DOCKER_DIR, ".env")
    if not os.path.isfile(path):
        return None
    value = None
    with open(path, "r", encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if line.startswith(name + "="):
                value = line[len(name) + 1:]
    return value


def setting(name, default):
    """A setting from the environment, then docker/.env, then the default. An empty value is kept."""
    value = os.environ.get(name)
    if value is None:
        value = env_file_value(name)
    return default if value is None else value


def check_sign_in(management_url, email, password):
    """Whether the administrator can sign in with this password. The session is revoked at once."""
    client = Client(management_url)
    status, payload = client.raw("POST", "/v1.0/token", None, {"x-email": email, "x-password": password})
    if status != 200:
        return False
    try:
        token = json.loads(payload).get("token")
    except ValueError:
        token = None
    if token:
        client.raw("DELETE", "/v1.0/token", None, {"Authorization": "Bearer " + token})
    return True


def print_dashboard_sign_in(management_url, dashboard_url):
    password = setting("WARDEN_BOOTSTRAP_PASSWORD", DEFAULT_BOOTSTRAP_PASSWORD)
    print()
    print(f"Dashboard: {dashboard_url}")
    if not password:
        print(f"  system administrator  {BOOTSTRAP_EMAIL}: Warden generated the password at first start, in")
        print("  /app/data/bootstrap-admin.txt of the replica that created it (WARDEN_BOOTSTRAP_PASSWORD is empty)")
        return
    try:
        works = check_sign_in(management_url, BOOTSTRAP_EMAIL, password)
    except (OSError, http.client.HTTPException):
        works = None
    if works is False:
        print(f"  system administrator  {BOOTSTRAP_EMAIL:<25} refused WARDEN_BOOTSTRAP_PASSWORD")
        print("  WARDEN_BOOTSTRAP_PASSWORD applies only when Warden first starts on an")
        print("  empty database, and this one already had an administrator. Use its password, change it with the")
        print("  administrator API key, or run factory/reset.sh --warden.")
    else:
        print(f"  system administrator  {BOOTSTRAP_EMAIL:<25} password {password}")
    print("  The seeded users above sign in to the same dashboard.")
    print("  Public development defaults: change every password before the stack is reachable by anyone else.")


def load_previous(path):
    """The credentials file from an earlier run, or an empty one."""
    if not os.path.isfile(path):
        return {}
    try:
        with open(path, "r", encoding="utf-8") as handle:
            return json.load(handle)
    except (OSError, ValueError):
        return {}


def previous_secret(previous, tenant, name):
    for entry in (previous.get("tenants", {}).get(tenant, {}).get("credentials") or []):
        if entry.get("name") == name:
            return entry.get("secretKey")
    return None


def ensure_tenant(admin, name):
    for tenant in admin.list_all("/v1.0/tenants", {"search": name}):
        if tenant.get("name") == name:
            return tenant, False
    return admin.call("PUT", "/v1.0/tenants", {"name": name, "region": "us-west-1"}), True


def ensure_user(admin, tenant_id, email, first, last, password, is_tenant_admin):
    base = f"/v1.0/tenants/{tenant_id}/users"
    for user in admin.list_all(base, {"search": email}):
        if user.get("email", "").lower() == email.lower():
            return user, False
    body = {
        "firstName": first,
        "lastName": last,
        "email": email,
        "password": password,
        "isTenantAdmin": is_tenant_admin,
    }
    return admin.call("PUT", base, body), True


def ensure_user_assignment(admin, tenant_id, user_id, role_id=None, role_name=None, scope="Tenant", resource_id=None):
    base = f"/v1.0/tenants/{tenant_id}/userroleassignments"
    for existing in admin.list_all(base, {"userId": user_id}):
        same_role = (role_id and existing.get("roleId") == role_id) or (
            role_name and (existing.get("roleName") or "").lower() == role_name.lower())
        if same_role and (existing.get("resourceScope") or "").lower() == scope.lower() \
                and existing.get("resourceId") == resource_id:
            return existing
    body = {"userId": user_id, "resourceScope": scope}
    if role_id:
        body["roleId"] = role_id
    else:
        body["roleName"] = role_name
    if resource_id:
        body["resourceId"] = resource_id
    return admin.call("PUT", base, body)


def ensure_credential_grant(admin, tenant_id, credential_id, role_name, scope="Tenant", resource_id=None):
    base = f"/v1.0/tenants/{tenant_id}/credentialscopeassignments"
    for existing in admin.list_all(base, {"credentialId": credential_id}):
        if (existing.get("roleName") or "").lower() == role_name.lower() \
                and (existing.get("resourceScope") or "").lower() == scope.lower() \
                and existing.get("resourceId") == resource_id:
            return existing
    body = {"credentialId": credential_id, "roleName": role_name, "resourceScope": scope}
    if resource_id:
        body["resourceId"] = resource_id
    return admin.call("PUT", base, body)


def ensure_credential(admin, tenant_id, user_id, name, known_secret):
    """The credential and a working secret: created, reused (when the file has its secret), or rotated."""
    base = f"/v1.0/tenants/{tenant_id}/credentials"
    for credential in admin.list_all(base, {"userId": user_id}):
        if credential.get("name") != name:
            continue
        if known_secret and known_secret.endswith(credential.get("secretKeyLast4") or "\0"):
            return credential, known_secret, "reused"
        rotated = admin.call("POST", f"{base}/{credential['id']}/rotate")
        return rotated["credential"], rotated["secretKey"], "rotated"
    created = admin.call("PUT", base, {"userId": user_id, "name": name, "authMode": "Hybrid"})
    return created["credential"], created["secretKey"], "created"


def ensure_custom_role(admin, tenant_id):
    base = f"/v1.0/tenants/{tenant_id}"
    role = None
    for existing in admin.list_all(base + "/roles", {"search": CUSTOM_ROLE}):
        if existing.get("name") == CUSTOM_ROLE:
            role = existing
            break
    if role is None:
        role = admin.call("PUT", base + "/roles", {
            "name": CUSTOM_ROLE,
            "description": "Reads its containers and publishes objects to them (seed sample)",
        })

    permission_name = "report-publisher-objects"
    permission = None
    for existing in admin.list_all(base + "/permissions", {"search": permission_name}):
        if existing.get("name") == permission_name:
            permission = existing
            break
    if permission is None:
        permission = admin.call("PUT", base + "/permissions", {
            "name": permission_name,
            "permissionType": "Permit",
            "resourceTypes": ["Container", "Object"],
            "operationTypes": ["Read", "Create", "Update"],
        })

    maps = admin.list_all(base + "/rolepermissionmaps", {"roleId": role["id"], "permissionId": permission["id"]})
    if not any(m.get("roleId") == role["id"] and m.get("permissionId") == permission["id"] for m in maps):
        admin.call("PUT", base + "/rolepermissionmaps", {"roleId": role["id"], "permissionId": permission["id"]})
    return role


def credential_client(rest_url, access_key, secret_key):
    return Client(rest_url, {"x-access-key": access_key, "x-secret-key": secret_key})


def ensure_container(data, name):
    status, payload = data.raw("PUT", "/v1.0/containers", {"Name": name, "Tags": {"seeded": "true"}})
    if status not in (200, 201, 409):
        raise SeedError(f"create container {name}: {status} {payload[:300].decode('utf-8', 'replace')}")


def put_objects(data, tenant):
    count = 0
    values = dict(TENANT_VALUES.get(tenant, {}), tenant=tenant)
    for container, objects in OBJECTS.items():
        for key, content_type, template in objects:
            body = template
            for name, value in values.items():
                body = body.replace("{" + name + "}", value)
            path = f"/v1.0/containers/{container}/object?key={urllib.parse.quote(key)}"
            status, payload = data.raw("PUT", path, body.encode("utf-8"), {
                "Content-Type": content_type,
                "x-pepperx-labels": f"seed,{tenant}",
            })
            if status not in (200, 201):
                raise SeedError(f"put {container}/{key}: {status} {payload[:300].decode('utf-8', 'replace')}")
            count += 1
    return count


def container_ids(admin, tenant_id):
    return {c["name"]: c["id"] for c in admin.list_all(f"/v1.0/tenants/{tenant_id}/containers")}


def traffic(rest_url, credentials):
    """Reads, writes, and a few deliberate refusals with each credential. Returns the request count."""
    sent = 0
    for _ in range(10):
        for entry in credentials:
            data = credential_client(rest_url, entry["accessKey"], entry["secretKey"])
            requests = [
                ("GET", "/v1.0/containers"),
                ("POST", "/v1.0/containers/enumerate"),
                ("GET", "/v1.0/containers/reports/object?key=2026%2Fq4%2Fsummary.json"),
                ("GET", "/v1.0/containers/builds/object?key=main%2Flatest.txt"),
                ("GET", "/v1.0/containers/assets/object?key=absent.json"),   # 404
                ("GET", "/v1.0/containers/no-such-container"),               # 404
            ]
            if entry["role"] in ("ci", "seed"):
                requests.append(("PUT", "/v1.0/containers/builds/object?key=main%2Fheartbeat.txt"))
            else:
                # Denied: the viewer's monitoring credential cannot write.
                requests.append(("PUT", "/v1.0/containers/assets/object?key=denied.txt"))
            for method, path in requests:
                body = None
                if method == "POST":
                    body = {"MaxResults": 10}
                elif method == "PUT":
                    body = b"seed traffic\n"
                data.raw(method, path, body)
                sent += 1
    return sent


def seed_tenant(admin, rest_url, tenant_name, previous):
    domain = f"{tenant_name}.example"
    password = f"{tenant_name}-password-not-for-production"
    tenant, created = ensure_tenant(admin, tenant_name)
    tenant_id = tenant["id"]
    print(f"  tenant {tenant_name} ({tenant_id}){' created' if created else ''}")

    users = {}
    for role, first, is_admin, role_name in (
            ("admin", "Ada", True, "TenantAdmin"),
            ("editor", "Ed", False, "Editor"),
            ("viewer", "Vi", False, "Viewer"),
            ("publisher", "Pat", False, "Viewer")):
        email = f"{role}@{domain}"
        user, made = ensure_user(admin, tenant_id, email, first, tenant_name.capitalize(), password, is_admin)
        ensure_user_assignment(admin, tenant_id, user["id"], role_name=role_name)
        users[role] = user
        print(f"    user {email} ({role_name}){' created' if made else ''}")

    # The seed credential creates the containers and objects, so it comes first.
    credentials = []
    seed_cred, seed_secret, how = ensure_credential(
        admin, tenant_id, users["admin"]["id"], f"{tenant_name}-seed", previous_secret(previous, tenant_name, f"{tenant_name}-seed"))
    ensure_credential_grant(admin, tenant_id, seed_cred["id"], "TenantAdmin")
    credentials.append({"name": seed_cred["name"], "role": "seed", "owner": users["admin"]["email"],
                        "grant": "TenantAdmin, tenant", "accessKey": seed_cred["accessKey"], "secretKey": seed_secret})
    print(f"    credential {seed_cred['name']} ({how})")

    data = credential_client(rest_url, seed_cred["accessKey"], seed_secret)
    for name in CONTAINERS:
        ensure_container(data, name)
    objects = put_objects(data, tenant_name)
    print(f"    containers {', '.join(CONTAINERS)}; {objects} objects")

    ids = container_ids(admin, tenant_id)
    for name in (CI_CONTAINER, CUSTOM_ROLE_CONTAINER):
        if name not in ids:
            raise SeedError(f"container {name} is not in tenant {tenant_name}'s registry")

    role = ensure_custom_role(admin, tenant_id)
    # The custom role goes to its own user, so viewer@ stays a plain viewer (the dashboard badges a user who may
    # write objects anywhere as an operator).
    ensure_user_assignment(admin, tenant_id, users["publisher"]["id"], role_id=role["id"], scope="Resource",
                           resource_id=ids[CUSTOM_ROLE_CONTAINER])
    # Earlier versions of this seed gave the custom role to the viewer; take it back on a re-run.
    for stale in admin.list_all(f"/v1.0/tenants/{tenant_id}/userroleassignments", {"userId": users["viewer"]["id"]}):
        if stale.get("roleId") == role["id"]:
            admin.call("DELETE", f"/v1.0/tenants/{tenant_id}/userroleassignments/{stale['id']}")
            print(f"    role {CUSTOM_ROLE} taken back from viewer@{domain}")
    print(f"    role {CUSTOM_ROLE} ({role['id']}), given to publisher@{domain} on {CUSTOM_ROLE_CONTAINER}")

    ci_name = f"{tenant_name}-ci"
    ci, ci_secret, how = ensure_credential(admin, tenant_id, users["editor"]["id"], ci_name,
                                           previous_secret(previous, tenant_name, ci_name))
    ensure_credential_grant(admin, tenant_id, ci["id"], "Editor", "Resource", ids[CI_CONTAINER])
    credentials.append({"name": ci_name, "role": "ci", "owner": users["editor"]["email"],
                        "grant": f"Editor, container {CI_CONTAINER}", "accessKey": ci["accessKey"], "secretKey": ci_secret})
    print(f"    credential {ci_name} ({how})")

    mon_name = f"{tenant_name}-monitoring"
    mon, mon_secret, how = ensure_credential(admin, tenant_id, users["viewer"]["id"], mon_name,
                                             previous_secret(previous, tenant_name, mon_name))
    ensure_credential_grant(admin, tenant_id, mon["id"], "Viewer")
    credentials.append({"name": mon_name, "role": "monitoring", "owner": users["viewer"]["email"],
                        "grant": "Viewer, tenant", "accessKey": mon["accessKey"], "secretKey": mon_secret})
    print(f"    credential {mon_name} ({how})")

    return {
        "tenantId": tenant_id,
        "users": [{"email": u["email"], "id": u["id"], "password": password,
                   "role": r} for r, u in users.items()],
        "customRole": {"name": CUSTOM_ROLE, "id": role["id"]},
        "containers": {name: ids.get(name) for name in CONTAINERS},
        "credentials": credentials,
    }


def write_output(path, document):
    directory = os.path.dirname(path)
    if directory:
        os.makedirs(directory, exist_ok=True)
    temporary = path + ".tmp"
    # Owner-only: the file holds secrets.
    descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(descriptor, "w", encoding="utf-8") as handle:
        json.dump(document, handle, indent=2)
        handle.write("\n")
    os.replace(temporary, path)


def wait_ready(admin, attempts):
    for _ in range(attempts):
        try:
            status, _ = admin.raw("GET", "/v1.0/api/ready")
            if status == 200:
                return True
        except OSError:
            pass
        time.sleep(1)
    return False


def main():
    parser = argparse.ArgumentParser(description="Seed a PepperX.Warden stack.")
    parser.add_argument("management_url", nargs="?", default="http://127.0.0.1:9000")
    parser.add_argument("rest_url", nargs="?", default="http://127.0.0.1:8000")
    parser.add_argument("--admin-key", default=None,
                        help="administrator API key (default: WARDEN_ADMIN_API_KEY, then docker/.env)")
    parser.add_argument("--dashboard-url", default=None,
                        help="the Warden dashboard, for the sign-in it prints "
                             "(default: http://127.0.0.1:<WARDEN_DASHBOARD_PORT or 3000>)")
    parser.add_argument("--output", default=DEFAULT_OUTPUT, help="credentials file (default: %(default)s)")
    parser.add_argument("--no-traffic", action="store_true", help="skip the sample traffic")
    args = parser.parse_args()

    admin_key = args.admin_key or os.environ.get("WARDEN_ADMIN_API_KEY") \
        or env_file_value("WARDEN_ADMIN_API_KEY") or DEFAULT_ADMIN_KEY
    admin = Client(args.management_url, {"x-api-key": admin_key})

    if not wait_ready(admin, 30):
        print(f"Warden at {args.management_url} is not ready.", file=sys.stderr)
        return 1
    status, payload = admin.raw("GET", "/v1.0/whoami")
    if status != 200:
        print(f"The administrator API key was refused by {args.management_url} ({status}). "
              "Pass --admin-key or set WARDEN_ADMIN_API_KEY.", file=sys.stderr)
        return 1

    previous = load_previous(args.output)
    document = {
        "comment": "Written by docker/factory/seed_warden.py. Public development defaults; do not reuse.",
        "managementUrl": args.management_url,
        "restUrl": args.rest_url,
        "tenants": {},
    }
    try:
        for tenant_name in TENANTS:
            document["tenants"][tenant_name] = seed_tenant(admin, args.rest_url, tenant_name, previous)
            # Write after each tenant, so a failure later still leaves the secrets already issued.
            write_output(args.output, document)

        if not args.no_traffic:
            every = [c for t in document["tenants"].values() for c in t["credentials"]]
            sent = traffic(args.rest_url, every)
            print(f"  traffic: {sent} requests")
    except SeedError as error:
        print(f"Seeding failed: {error}", file=sys.stderr)
        return 1
    except (OSError, http.client.HTTPException) as error:
        print(f"Seeding failed: cannot reach Warden ({error})", file=sys.stderr)
        return 1

    print()
    print("Credentials (also in " + os.path.abspath(args.output) + "):")
    for tenant_name, tenant in document["tenants"].items():
        for user in tenant["users"]:
            print(f"  {tenant_name:<7} user        {user['email']:<25} password {user['password']}")
        for credential in tenant["credentials"]:
            print(f"  {tenant_name:<7} credential  {credential['name']:<25} {credential['accessKey']} "
                  f"{credential['secretKey']}  ({credential['grant']})")
    dashboard_url = args.dashboard_url or f"http://127.0.0.1:{setting('WARDEN_DASHBOARD_PORT', '') or '3000'}"
    print_dashboard_sign_in(args.management_url, dashboard_url)
    print("Seeded.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
