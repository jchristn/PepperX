#!/usr/bin/env python3
"""S3 client conformance matrix (S3_IMPROVEMENTS_PLAN.md S26).

One entry point for every real S3 client PepperX is tested with, against a node and through PepperX.Warden. For each
target (a "stack") it runs, in order:

1. the reference-probe gate (node stacks only): tests/s3-reference/s3_reference_probe.py in its offline mode, which
   sends the S01.4 probes to the node and compares the answers with the recorded Amazon S3 answers in
   aws-observed.json, allowing only the differences in accepted-differences.json. It never contacts AWS: the matrix
   clears every AWS_* variable from the probe's environment and never passes --aws;
2. the shared fixtures (tests/s3-conformance/s3_fixtures.py): a large object (3 GiB by default) and 1,005 buckets
   under one prefix;
3. every client: the AWS CLI (tests/AwsCliTest), the MinIO client (MinioClientTest), rclone (RcloneClientTest),
   s3cmd (S3cmdClientTest), boto3 (tests/boto3: s3_conformance, s3_multipart_checksums, s3_post_upload,
   s3_trailers), and the AWS SDK for JavaScript v3 (tests/aws-sdk-js: the same four). The conformance scripts of
   each client download the large object in one GetObject and list the fixture buckets;
4. cleanup of the fixtures,

and prints one summary table at the end (also written as JSON with --results, and as Markdown to
$GITHUB_STEP_SUMMARY when that is set).

Stacks:

    memory    a Memory-mode node started here from the build
    durable   a Durable-mode node started here from the build, on PostgreSQL (PEPPERX_TEST_DB_HOST, _PORT, _USER,
              _PASSWORD, _NAME; default 127.0.0.1:5433 pepperx_test/pepperx_test, database pepperx_test)
    warden    a node (Durable when PostgreSQL is reachable, Memory otherwise; --warden-node to choose) and a
              PepperX.Warden in front of it, with two tenants provisioned through the management API; the clients
              sign with tenant A's credential, and the scripts that have a Warden mode get tenant B's as the "other"
              credential
    node      an already running node: --node-endpoint, keys in PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY
              (the probe gate needs S3.AllowAnonymous false and S3.BaseDomains ["s3.localhost"] on it)
    external-warden
              an already running Warden S3 endpoint: --warden-endpoint, keys in PEPPERX_WARDEN_ACCESS_KEY and
              PEPPERX_WARDEN_SECRET_KEY, optional PEPPERX_WARDEN_OTHER_ACCESS_KEY and PEPPERX_WARDEN_OTHER_SECRET_KEY

Nodes started here listen on free ports on 127.0.0.1, verify signatures (S3.AllowAnonymous false), and have
S3.BaseDomains ["s3.localhost"]. Every process, log, and settings file lives in a private temporary directory;
only processes this run started are stopped, by their own handles.

Usage:

    tests/S3ConformanceMatrix.sh                              # memory and warden, and durable when PostgreSQL answers
    tests/S3ConformanceMatrix.sh --stacks memory --large-gib 0 --clients aws-cli,boto3
    tests/S3ConformanceMatrix.sh --stacks node --node-endpoint http://127.0.0.1:8001
    python3 tests/s3-conformance/s3_conformance_matrix.py --help

Tools: dotnet (to start stacks), Python 3.10 or later, Node.js 18 or later with npm, and Docker or the AWS CLI, mc,
rclone, and s3cmd on the PATH (tests/clients-lib.sh picks each, see tests/clients.env). boto3 is installed at
BOTO3_VERSION into a cache directory, and the JavaScript SDK with npm ci from tests/aws-sdk-js/package-lock.json
(PEPPERX_CLIENT_CACHE, default ~/.cache/pepperx-clients). A client whose tool is unavailable is reported SKIP, which
fails the run unless --allow-skip is given.

Exits 0 when every gate and client passed, 1 when anything failed (or was skipped without --allow-skip), 2 on bad
arguments.
"""

import argparse
import base64
import datetime
import hashlib
import json
import os
import platform
import re
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
TESTS = os.path.dirname(HERE)
ROOT = os.path.dirname(TESTS)
WINDOWS = platform.system() == "Windows"
REGION = "us-west-1"
BASE_DOMAIN = "s3.localhost"
GIB = 1024 * 1024 * 1024

# Every client row: (name, kind, script, takes the shared fixtures, takes the Warden "other" credential).
CLIENTS = [
    ("aws-cli", "shell", "AwsCliTest", True, True),
    ("mc", "shell", "MinioClientTest", True, True),
    ("rclone", "shell", "RcloneClientTest", True, True),
    ("s3cmd", "shell", "S3cmdClientTest", True, True),
    ("boto3", "python", "boto3/s3_conformance.py", True, False),
    ("boto3-multipart-checksums", "python", "boto3/s3_multipart_checksums.py", False, False),
    ("boto3-post", "python", "boto3/s3_post_upload.py", False, False),
    ("boto3-trailers", "python", "boto3/s3_trailers.py", False, False),
    ("js", "node", "s3_conformance.mjs", True, False),
    ("js-multipart-checksums", "node", "s3_multipart_checksums.mjs", False, False),
    ("js-post", "node", "s3_post_upload.mjs", False, False),
    ("js-trailers", "node", "s3_trailers.mjs", False, False),
    # The Postman Warden collection (S29) through tests/newman.sh --warden, on a Warden stack started here only (it
    # signs in with the bootstrap administrator and changes live settings, then restores them). Not in "all": ask for
    # it by name (--clients newman-warden, or all,newman-warden); it runs last, so its settings changes overlap no
    # other client.
    ("newman-warden", "newman", "newman.sh", False, False),
]
CLIENT_NAMES = [c[0] for c in CLIENTS]
DEFAULT_CLIENTS = [c for c in CLIENT_NAMES if c != "newman-warden"]
CLIENT_GROUPS = {"boto3-all": [c for c in CLIENT_NAMES if c.startswith("boto3")],
                 "js-all": [c for c in CLIENT_NAMES if c.startswith("js")]}
STACKS = ["memory", "durable", "warden", "node", "external-warden"]


def log(message):
    print(message, flush=True)


def free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def tcp_open(host, port, timeout=2.0):
    try:
        with socket.create_connection((host, int(port)), timeout=timeout):
            return True
    except OSError:
        return False


def read_pins():
    pins = {}
    with open(os.path.join(TESTS, "clients.env"), encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line and not line.startswith("#") and "=" in line:
                key, value = line.split("=", 1)
                pins[key] = value
    return pins


def http_json(method, url, body=None, headers=None, timeout=30):
    data = None if body is None else json.dumps(body).encode("utf-8")
    request = urllib.request.Request(url, data=data, method=method, headers=dict(headers or {}))
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            payload = response.read()
            return response.status, (json.loads(payload) if payload else None)
    except urllib.error.HTTPError as e:
        payload = e.read()
        try:
            return e.code, json.loads(payload) if payload else None
        except ValueError:
            return e.code, payload.decode("utf-8", "replace")


def run_logged(command, log_path, env=None, cwd=None, timeout=None):
    """Run a command, streaming its output to log_path. Returns (exit code, seconds)."""
    started = time.time()
    with open(log_path, "wb") as out:
        try:
            completed = subprocess.run(command, stdout=out, stderr=subprocess.STDOUT, env=env, cwd=cwd,
                                       timeout=timeout, stdin=subprocess.DEVNULL)
            code = completed.returncode
        except subprocess.TimeoutExpired:
            out.write(("\nTIMEOUT after %d seconds\n" % timeout).encode())
            code = 124
        except OSError as e:
            out.write(("\ncould not run %s: %s\n" % (command[0], e)).encode())
            code = 127
    return code, time.time() - started


def tail(path, lines=40):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return "".join(f.readlines()[-lines:])
    except OSError:
        return ""


def counts_of(path):
    """Passed and failed counts from a client script's own summary line."""
    text = tail(path, 400)
    m = re.findall(r"Passed: (\d+)\s+Failed: (\d+)", text)
    if m:
        return int(m[-1][0]), int(m[-1][1])
    m = re.findall(r"^(\d+) passed, (\d+) failed", text, re.MULTILINE)
    if m:
        return int(m[-1][0]), int(m[-1][1])
    m = re.findall(r"^(\d+) probes, (\d+) failing", text, re.MULTILINE)
    if m:
        total, failing = (int(x) for x in m[-1])
        return total - failing, failing
    return None


def skip_reason(path):
    for line in tail(path, 400).splitlines():
        if line.startswith("SKIP: "):
            return line[6:].strip()
    return "the tool is unavailable"


# --- tools --------------------------------------------------------------------------------------------------------

class Tools:
    """boto3 in a cached virtual environment and the JavaScript SDK in a cached npm install."""

    def __init__(self, pins, cache):
        self.pins = pins
        self.cache = cache
        self.python = None
        self.python_reason = None
        self.js_dir = None
        self.js_reason = None

    def boto3(self):
        if self.python or self.python_reason:
            return self.python
        version = self.pins.get("BOTO3_VERSION")
        directory = os.path.join(self.cache, "boto3-" + version)
        python = os.path.join(directory, "Scripts", "python.exe") if WINDOWS else os.path.join(directory, "bin", "python")
        try:
            if os.path.isfile(python):
                probe = subprocess.run([python, "-c", "import boto3; print(boto3.__version__)"], capture_output=True, text=True)
                if probe.returncode == 0 and probe.stdout.strip() == version:
                    self.python = python
                    return python
                shutil.rmtree(directory, ignore_errors=True)
            os.makedirs(self.cache, exist_ok=True)
            log("Installing boto3 %s into %s" % (version, directory))
            subprocess.run([sys.executable, "-m", "venv", directory], check=True, capture_output=True)
            subprocess.run([python, "-m", "pip", "install", "--quiet", "--disable-pip-version-check", "boto3==" + version],
                           check=True, capture_output=True)
            self.python = python
        except (subprocess.CalledProcessError, OSError) as e:
            self.python_reason = "boto3 %s could not be installed: %s" % (version, e)
        return self.python

    def aws_sdk_js(self):
        if self.js_dir or self.js_reason:
            return self.js_dir
        source = os.path.join(TESTS, "aws-sdk-js")
        with open(os.path.join(source, "package-lock.json"), "rb") as f:
            digest = hashlib.sha256(f.read()).hexdigest()[:12]
        directory = os.path.join(self.cache, "aws-sdk-js-" + digest)
        npm = shutil.which("npm")
        node = shutil.which("node")
        if not npm or not node:
            self.js_reason = "node and npm are not on the PATH"
            return None
        try:
            os.makedirs(directory, exist_ok=True)
            for name in os.listdir(source):
                if name.endswith(".mjs") or name in ("package.json", "package-lock.json"):
                    shutil.copyfile(os.path.join(source, name), os.path.join(directory, name))
            if not os.path.isdir(os.path.join(directory, "node_modules", "@aws-sdk", "client-s3")):
                log("Installing the AWS SDK for JavaScript v3 into %s" % directory)
                subprocess.run([npm, "ci", "--no-audit", "--no-fund", "--loglevel=error"], cwd=directory, check=True,
                               capture_output=True)
            self.js_dir = directory
        except (subprocess.CalledProcessError, OSError) as e:
            self.js_reason = "npm ci in %s failed: %s" % (directory, e)
        return self.js_dir


# --- stacks -------------------------------------------------------------------------------------------------------

class Process:
    def __init__(self, name, command, cwd, env, log_path):
        self.name = name
        self.log_path = log_path
        self.out = open(log_path, "wb")
        kwargs = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if WINDOWS else {"start_new_session": True}
        self.popen = subprocess.Popen(command, cwd=cwd, env=env, stdout=self.out, stderr=subprocess.STDOUT,
                                      stdin=subprocess.DEVNULL, **kwargs)
        with open(os.path.join(cwd, name + ".pid"), "w", encoding="utf-8") as f:
            f.write(str(self.popen.pid))

    def alive(self):
        return self.popen.poll() is None

    def stop(self):
        if self.alive():
            try:
                if WINDOWS:
                    self.popen.terminate()
                else:
                    os.killpg(self.popen.pid, signal.SIGTERM)
                self.popen.wait(timeout=20)
            except (subprocess.TimeoutExpired, OSError):
                try:
                    if WINDOWS:
                        self.popen.kill()
                    else:
                        os.killpg(self.popen.pid, signal.SIGKILL)
                    self.popen.wait(timeout=10)
                except (subprocess.TimeoutExpired, OSError):
                    pass
        self.out.close()


class Target:
    """Where the clients point, and with which keys."""

    def __init__(self, name, kind, endpoint, access_key, secret_key, other_key=None, other_secret=None, probe=False):
        self.name = name
        self.memory = False
        self.kind = kind  # "node" or "warden"
        self.endpoint = endpoint
        self.access_key = access_key
        self.secret_key = secret_key
        self.other_key = other_key
        self.other_secret = other_secret
        self.probe = probe
        self.processes = []
        # A Warden started here: its management URL, bootstrap administrator, and admin API key (for newman-warden).
        self.management = None
        self.admin_email = None
        self.admin_password = None
        self.api_key = None


def postgres_settings():
    return {
        "host": os.environ.get("PEPPERX_TEST_DB_HOST", "127.0.0.1"),
        "port": int(os.environ.get("PEPPERX_TEST_DB_PORT", "5433")),
        "user": os.environ.get("PEPPERX_TEST_DB_USER", "pepperx_test"),
        "password": os.environ.get("PEPPERX_TEST_DB_PASSWORD", "pepperx_test"),
        "database": os.environ.get("PEPPERX_TEST_DB_NAME", "pepperx_test"),
    }


def write_json(path, value):
    with open(path, "w", encoding="utf-8") as f:
        json.dump(value, f, indent=2)


def wait_http(url, process, seconds, accept=(200,)):
    deadline = time.time() + seconds
    last = None
    while time.time() < deadline:
        if not process.alive():
            raise RuntimeError("%s exited with code %s during startup:\n%s" % (process.name, process.popen.returncode, tail(process.log_path)))
        try:
            with urllib.request.urlopen(url, timeout=2) as response:
                if response.status in accept:
                    return
                last = response.status
        except urllib.error.HTTPError as e:
            last = e.code
        except (urllib.error.URLError, OSError) as e:
            last = str(e)
        time.sleep(0.25)
    raise RuntimeError("%s was not ready within %d seconds (last: %s):\n%s" % (process.name, seconds, last, tail(process.log_path)))


def start_node(args, work, mode, behind_warden=False, surfaces=None):
    """Start a node from the build. Returns (process, rest port, s3 port, access key, secret key). surfaces, when
    given, maps websockets, mcpHttp, mcpTcp, and resp to the ports to enable them on (otherwise they are off)."""
    directory = os.path.join(work, ("warden-" if behind_warden else "") + "node-" + mode)
    os.makedirs(directory, exist_ok=True)
    rest, s3 = free_port(), free_port()
    access_key = "s26" + secrets.token_hex(6)
    secret_key = secrets.token_urlsafe(24)
    large = max(args.large_gib, 0)
    settings = {
        "Logging": {"ConsoleLogging": True, "FileLogging": False, "MinimumSeverity": "Warn"},
        "Rest": {"Enabled": True, "Hostname": "127.0.0.1", "Port": rest},
        "S3": {
            "Enabled": True, "Hostname": "127.0.0.1", "Port": s3, "Region": REGION,
            # Behind Warden the node is reached only by Warden, which verifies the client's signature (as
            # docker/warden/node.json); a node on its own verifies every signature itself.
            "AllowAnonymous": behind_warden,
            "StaticAccessKey": access_key, "StaticSecretKey": secret_key,
            "BaseDomains": [BASE_DOMAIN],
            # Behind Warden, Warden's forwarded address and its "policy verified" header for POST uploads (S20) are
            # trusted from the loopback address only.
            "TrustedProxies": ["127.0.0.1"] if behind_warden else [],
        },
        "Resp": {"Enabled": False},
        "Websocket": {"Enabled": False},
        "Mcp": {"Enabled": False},
        "Telemetry": {"Enabled": False},
        "Storage": {"MaxObjectBytes": max(5 * GIB, int((large + 1) * GIB))},
    }
    if surfaces:
        settings["Resp"] = {"Enabled": True, "Port": surfaces["resp"]}
        settings["Websocket"] = {"Enabled": True, "Hostname": "127.0.0.1", "Port": surfaces["websockets"]}
        settings["Mcp"] = {"Enabled": True, "Hostname": "127.0.0.1", "HttpPort": surfaces["mcpHttp"],
                           "TcpPort": surfaces["mcpTcp"]}
    env = dict(os.environ)
    env.pop("PEPPERX_MODE", None)
    if mode == "memory":
        env["PEPPERX_MODE"] = "Memory"
        # Room for the large object twice (a multipart Complete holds the parts and the assembled object at once)
        # plus the clients' own objects.
        object_bytes = max(int((large + 0.25) * GIB), 512 * 1024 * 1024)
        settings["Storage"]["Memory"] = {"MaxObjectBytes": object_bytes,
                                         "MaxMemoryBytes": max(2 * object_bytes + 2 * GIB, 4 * GIB)}
    else:
        pg = postgres_settings()
        settings["Database"] = {"Type": "Postgresql", "Hostname": pg["host"], "Port": pg["port"],
                                "DatabaseName": pg["database"], "Username": pg["user"], "Password": pg["password"],
                                "MaxPoolSize": 50}
        settings["Storage"]["Driver"] = "Disk"
        settings["Storage"]["Disk"] = {"RootDirectory": os.path.join(directory, "extents")}
    write_json(os.path.join(directory, "pepperx.json"), settings)
    process = Process("node", ["dotnet", args.node_dll], directory, env, os.path.join(directory, "node.log"))
    wait_http("http://127.0.0.1:%d/v1.0/api/health" % rest, process, 120)
    return process, rest, s3, access_key, secret_key


def start_warden(args, work, node_rest, node_s3, node_surfaces=None):
    directory = os.path.join(work, "warden")
    os.makedirs(directory, exist_ok=True)
    management, rest, s3 = free_port(), free_port(), free_port()
    other = {name: {"enabled": False} for name in ("websockets", "mcpHttp", "mcpTcp", "resp")}
    backend_ports = {}
    if node_surfaces:
        # Every surface (the Postman Warden collection expects all six on a node).
        other = {name: {"enabled": True, "hostname": "127.0.0.1", "port": free_port()} for name in node_surfaces}
        backend_ports = {name + "Port": port for name, port in node_surfaces.items()}
    api_key = "s26-" + secrets.token_hex(16)
    settings = {
        "management": {"hostname": "127.0.0.1", "port": management},
        "dataPlane": {
            "rest": {"enabled": True, "hostname": "127.0.0.1", "port": rest},
            "s3": {"enabled": True, "hostname": "127.0.0.1", "port": s3},
            "websockets": other["websockets"],
            "mcpHttp": other["mcpHttp"],
            "mcpTcp": other["mcpTcp"],
            "resp": other["resp"],
            # The MinIO client has no region setting: it signs GetBucketLocation, ListBuckets, and CreateBucket
            # for us-east-1 and every other request for the region GetBucketLocation returns, so a Warden that mc
            # talks to accepts us-east-1 as well as the region the other clients use.
            "s3Protocol": {"regions": ["us-west-1", "us-east-1"]},
        },
        "backend": dict({"nodeHostname": "127.0.0.1", "restPort": node_rest, "s3Port": node_s3, "proxyProtocol": False,
                         "healthCheckIntervalMs": 1000}, **backend_ports),
        "database": {"type": "sqlite", "filename": os.path.join(directory, "warden.db")},
        "auth": {
            "tokenEncryptionKey": base64.b64encode(os.urandom(32)).decode(),
            "secretEncryptionKey": base64.b64encode(os.urandom(32)).decode(),
            "adminApiKeys": [api_key],
        },
        "security": {"allowSecretsWithoutTls": True},
        "sharedState": {"enabled": False},
        "shutdown": {"readinessGraceMs": 0},
        "logging": {"consoleLogging": True, "fileLogging": False},
        "telemetry": {"enabled": False},
    }
    write_json(os.path.join(directory, "warden.json"), settings)
    env = dict(os.environ)
    env["PEPPERX_WARDEN_BOOTSTRAP_EMAIL"] = "admin@s26.test"
    env["PEPPERX_WARDEN_BOOTSTRAP_PASSWORD"] = "S26-" + secrets.token_urlsafe(12)
    args.warden_admin = (env["PEPPERX_WARDEN_BOOTSTRAP_EMAIL"], env["PEPPERX_WARDEN_BOOTSTRAP_PASSWORD"], rest)
    process = Process("warden", ["dotnet", args.warden_dll], directory, env, os.path.join(directory, "warden.log"))
    url = "http://127.0.0.1:%d" % management
    deadline = time.time() + 120
    while True:
        if not process.alive():
            raise RuntimeError("Warden exited during startup:\n" + tail(process.log_path))
        status, body = http_json("GET", url + "/v1.0/api/ready") if tcp_open("127.0.0.1", management, 1) else (None, None)
        # 200 with the "dataplane" check ready: the embedded Switchboard listens and its health checks see the node.
        if status == 200 and isinstance(body, dict) and body.get("ready") is True and any(
                isinstance(c, dict) and c.get("name") == "dataplane" and c.get("ready") is True for c in body.get("checks") or []):
            break
        if time.time() > deadline:
            raise RuntimeError("Warden was not ready within 120 seconds (last %s %s):\n%s" % (status, body, tail(process.log_path)))
        time.sleep(0.25)
    return process, url, api_key, s3


def provision_tenant(management, api_key, name):
    """A tenant, a tenant administrator, and a credential with a TenantAdmin grant. Returns (access, secret)."""
    headers = {"x-api-key": api_key}

    def call(method, path, body=None):
        status, payload = http_json(method, management + path, body, headers)
        if status not in (200, 201, 204):
            raise RuntimeError("%s %s: %s %s" % (method, path, status, payload))
        return payload

    tenant = call("PUT", "/v1.0/tenants", {"name": name, "region": REGION})
    base = "/v1.0/tenants/%s" % tenant["id"]
    user = call("PUT", base + "/users", {"firstName": "S26", "lastName": name, "email": "admin@%s.s26.test" % name,
                                         "password": "S26-" + secrets.token_urlsafe(16), "isTenantAdmin": True})
    call("PUT", base + "/userroleassignments", {"userId": user["id"], "roleName": "TenantAdmin", "resourceScope": "Tenant"})
    created = call("PUT", base + "/credentials", {"userId": user["id"], "name": name + "-s26", "authMode": "Hybrid"})
    credential = created["credential"]
    call("PUT", base + "/credentialscopeassignments", {"credentialId": credential["id"], "roleName": "TenantAdmin",
                                                        "resourceScope": "Tenant"})
    return credential["accessKey"], created["secretKey"]


def start_stack(args, work, name):
    if name in ("memory", "durable"):
        process, _, s3, key, secret = start_node(args, work, name)
        target = Target(name, "node", "http://127.0.0.1:%d" % s3, key, secret, probe=True)
        target.memory = name == "memory"
        target.processes.append(process)
        return target
    if name == "warden":
        mode = args.warden_node
        if mode == "auto":
            pg = postgres_settings()
            mode = "durable" if tcp_open(pg["host"], pg["port"]) else "memory"
        # newman-warden (the Postman Warden collection) expects every surface on the node; the clients need only S3.
        surfaces = None
        if any(c[0] == "newman-warden" for c in args.clients):
            surfaces = {name: free_port() for name in ("websockets", "mcpHttp", "mcpTcp", "resp")}
        node, node_rest, node_s3, _, _ = start_node(args, work, mode, behind_warden=True, surfaces=surfaces)
        processes = [node]
        try:
            warden, management, api_key, s3 = start_warden(args, work, node_rest, node_s3, surfaces)
            processes.insert(0, warden)
            key, secret = provision_tenant(management, api_key, "s26a" + secrets.token_hex(3))
            other_key, other_secret = provision_tenant(management, api_key, "s26b" + secrets.token_hex(3))
        except Exception:
            for p in processes:
                p.stop()
            raise
        target = Target("warden (%s node)" % mode, "warden", "http://127.0.0.1:%d" % s3, key, secret, other_key, other_secret)
        target.memory = mode == "memory"
        target.processes = processes
        target.management = management
        target.admin_email, target.admin_password, rest = args.warden_admin
        target.rest_endpoint = "http://127.0.0.1:%d" % rest
        target.api_key = api_key
        return target
    if name == "node":
        return Target("node", "node", args.node_endpoint.rstrip("/"), os.environ.get("PEPPERX_S3_ACCESS_KEY", "pepperx"),
                      os.environ.get("PEPPERX_S3_SECRET_KEY", "pepperx"), probe=not args.no_probe)
    if name == "external-warden":
        return Target("external-warden", "warden", args.warden_endpoint.rstrip("/"),
                      os.environ.get("PEPPERX_WARDEN_ACCESS_KEY", ""), os.environ.get("PEPPERX_WARDEN_SECRET_KEY", ""),
                      os.environ.get("PEPPERX_WARDEN_OTHER_ACCESS_KEY") or None,
                      os.environ.get("PEPPERX_WARDEN_OTHER_SECRET_KEY") or None)
    raise ValueError(name)


# --- the run ------------------------------------------------------------------------------------------------------

class Row:
    def __init__(self, stack, client, status, detail, seconds, log_path):
        self.stack = stack
        self.client = client
        self.status = status
        self.detail = detail
        self.seconds = seconds
        self.log_path = log_path


def client_env(target):
    env = dict(os.environ)
    env["PEPPERX_S3_ACCESS_KEY"] = target.access_key
    env["PEPPERX_S3_SECRET_KEY"] = target.secret_key
    # The clients must never pick up a real AWS profile or credential from the environment.
    for name in list(env):
        if name.startswith("AWS_") and name not in ("AWS_CA_BUNDLE",):
            env.pop(name)
    env["AWS_CONFIG_FILE"] = os.devnull
    env["AWS_SHARED_CREDENTIALS_FILE"] = os.devnull
    env["AWS_EC2_METADATA_DISABLED"] = "true"
    return env


def run_probe(args, target, logs):
    path = os.path.join(logs, "%s-probe.log" % slug(target.name))
    env = client_env(target)
    env["PEPPERX_S3_REGION"] = REGION
    env["PEPPERX_S3_BASE_DOMAIN"] = BASE_DOMAIN
    log("  reference-probe gate ...")
    code, seconds = run_logged([sys.executable, "-I", os.path.join(TESTS, "s3-reference", "s3_reference_probe.py"),
                                "--pepperx-endpoint", target.endpoint], path, env=env, timeout=900)
    counts = counts_of(path)
    detail = ("%d passed, %d failed" % counts) if counts else "exit code %d" % code
    status = "PASS" if code == 0 else "FAIL"
    return Row(target.name, "reference-probe (gate)", status, detail, seconds, path)


def slug(text):
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-")


def build_fixtures(args, tools, target, logs):
    """Returns (fixtures built, cleanup callable, error). A fixture that fails is left out; the others are kept."""
    python = tools.boto3()
    if not python:
        return None, None, tools.python_reason
    env = client_env(target)
    script = os.path.join(HERE, "s3_fixtures.py")
    tag = secrets.token_hex(4)
    fixture = {}
    made = []

    def cleanup():
        for extra in made:
            run_logged([python, "-I", script, "cleanup", "--endpoint", target.endpoint] + extra,
                       os.path.join(logs, "%s-fixtures-cleanup.log" % slug(target.name)), env=env, timeout=1800)

    if args.bucket_fixture > 0:
        prefix = "s26fx" + tag + "-"
        path = os.path.join(logs, "%s-fixture-buckets.log" % slug(target.name))
        log("  fixture: %d buckets under %s ..." % (args.bucket_fixture, prefix))
        made.append(["--prefix", prefix])
        code, seconds = run_logged([python, "-I", script, "buckets", "--endpoint", target.endpoint, "--prefix", prefix,
                                    "--count", str(args.bucket_fixture)], path, env=env, timeout=1800)
        if code != 0:
            log("    FAILED: %s" % tail(path, 3).strip())
            return fixture, cleanup, "bucket fixture failed (%s)" % tail(path, 3).strip()
        fixture["buckets"] = (prefix, args.bucket_fixture)
        log("    done in %.0f s" % seconds)
    if args.large_gib > 0:
        bucket = "s26large" + tag
        size = int(args.large_gib * GIB)
        path = os.path.join(logs, "%s-fixture-large.log" % slug(target.name))
        log("  fixture: a %s GiB object in %s ..." % (args.large_gib, bucket))
        made.append(["--bucket", bucket])
        command = [python, "-I", script, "large", "--endpoint", target.endpoint, "--bucket", bucket, "--key", "large.bin",
                   "--size", str(size)]
        code, seconds = run_logged(command, path, env=env, timeout=3600)
        if code != 0:
            log("    FAILED: %s" % tail(path, 3).strip())
            return fixture, cleanup, "large object fixture failed (%s)" % tail(path, 3).strip()
        with open(path, encoding="utf-8") as f:
            info = json.loads([line for line in f.read().splitlines() if line.startswith("{")][-1])
        fixture["large"] = (info["bucket"] + "/" + info["key"], info["size"], info["sha256"])
        log("    done in %.0f s" % seconds)
    return fixture, cleanup, None


def fixture_args(fixture):
    out = []
    if "large" in fixture:
        obj, size, sha = fixture["large"]
        out += ["--large-object", obj, "--large-size", str(size), "--large-sha256", sha]
    if "buckets" in fixture:
        prefix, count = fixture["buckets"]
        out += ["--bucket-fixture", prefix, "--bucket-fixture-count", str(count)]
    return out


def run_client(args, tools, target, client, fixture, logs):
    name, kind, script, takes_fixtures, takes_other = client
    path = os.path.join(logs, "%s-%s.log" % (slug(target.name), name))
    env = client_env(target)
    extra = fixture_args(fixture) if (takes_fixtures and fixture) else []
    if kind == "newman":
        if not target.management:
            return None  # only a Warden stack started here has the management endpoint and administrator
        if not (shutil.which("newman") or shutil.which("npx")):
            return Row(target.name, name, "SKIP", "neither newman nor npx is on the PATH", 0, path)
        command = ["bash", os.path.join(TESTS, script), "--warden", target.management,
                   "--warden-rest-endpoint", target.rest_endpoint, "--warden-s3-endpoint", target.endpoint,
                   "--warden-password", target.admin_password, "--warden-api-key", target.api_key,
                   "--", "--env-var", "adminEmail=" + target.admin_email, "--env-var", "s3Region=" + REGION]
    elif kind == "shell":
        if WINDOWS:
            command = ["cmd", "/c", os.path.join(TESTS, script + ".bat")]
        else:
            command = ["bash", os.path.join(TESTS, script + ".sh")]
        command += ["--endpoint", target.endpoint]
        if name == "aws-cli":
            command.append("--strict")
        if takes_other and target.other_key:
            command += ["--other-access-key", target.other_key, "--other-secret-key", target.other_secret]
        command += extra
    elif kind == "python":
        python = tools.boto3()
        if not python:
            return Row(target.name, name, "SKIP", tools.python_reason, 0, path)
        command = [python, "-I", os.path.join(TESTS, script), "--endpoint", target.endpoint] + extra
        if target.kind == "warden" and name in ("boto3", "boto3-post"):
            command.append("--warden")
    else:
        directory = tools.aws_sdk_js()
        if not directory:
            return Row(target.name, name, "SKIP", tools.js_reason, 0, path)
        command = [shutil.which("node"), os.path.join(directory, script), "--endpoint", target.endpoint] + extra
    log("  %s ..." % name)
    code, seconds = run_logged(command, path, env=env, cwd=ROOT, timeout=args.client_timeout)
    counts = counts_of(path)
    if code == 0:
        status, detail = "PASS", ("%d passed, %d failed" % counts) if counts else "exit code 0"
    elif code == 3:
        status, detail = "SKIP", skip_reason(path)
    else:
        status, detail = "FAIL", ("%d passed, %d failed" % counts) if counts else "exit code %d" % code
    log("    %s %s (%.0f s)" % (status, detail, seconds))
    return Row(target.name, name, status, detail, seconds, path)


def summarize(rows, started, results_path, allow_skip):
    failed = [r for r in rows if r.status == "FAIL" or (r.status == "SKIP" and not allow_skip)]
    width = max([len(r.stack) for r in rows] + [5])
    cwidth = max([len(r.client) for r in rows] + [6])
    log("")
    log("=" * 100)
    log("  S3 client conformance matrix (%s)" % datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%d %H:%M UTC"))
    log("-" * 100)
    for r in rows:
        log("  %-*s  %-*s  %-4s  %6.0fs  %s" % (width, r.stack, cwidth, r.client, r.status, r.seconds, r.detail))
    log("-" * 100)
    totals = {s: sum(1 for r in rows if r.status == s) for s in ("PASS", "FAIL", "SKIP")}
    log("  %d rows: %d passed, %d failed, %d skipped%s; %.0f s" % (
        len(rows), totals["PASS"], totals["FAIL"], totals["SKIP"],
        "" if allow_skip or not totals["SKIP"] else " (a skip fails the run; --allow-skip to permit)", time.time() - started))
    for r in failed:
        log("  - %s / %s: %s (log %s)" % (r.stack, r.client, r.detail, r.log_path))
    log("=" * 100)
    document = {"started": datetime.datetime.fromtimestamp(started, datetime.timezone.utc).isoformat(),
                "seconds": round(time.time() - started, 1), "passed": not failed, "totals": totals,
                "rows": [{"stack": r.stack, "client": r.client, "status": r.status, "detail": r.detail,
                          "seconds": round(r.seconds, 1), "log": r.log_path} for r in rows]}
    if results_path:
        write_json(results_path, document)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write("### S3 client conformance matrix\n\n| Stack | Client | Result | Detail | Seconds |\n|---|---|---|---|---|\n")
            for r in rows:
                f.write("| %s | %s | %s | %s | %.0f |\n" % (r.stack, r.client, r.status, r.detail.replace("|", "/"), r.seconds))
            f.write("\n%d passed, %d failed, %d skipped\n\n" % (totals["PASS"], totals["FAIL"], totals["SKIP"]))
    return 0 if not failed else 1


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--stacks", default=None,
                        help="comma-separated: %s (default: memory, warden, and durable when PostgreSQL answers)" % ", ".join(STACKS))
    parser.add_argument("--clients", default="all",
                        help="comma-separated client rows, or all (default; every row but newman-warden), boto3-all, js-all: %s" % ", ".join(CLIENT_NAMES))
    parser.add_argument("--large-gib", type=float, default=3.0, help="size of the large-object fixture in GiB; 0 skips it (default 3)")
    parser.add_argument("--bucket-fixture", type=int, default=1005, help="buckets in the ListBuckets fixture; 0 skips it (default 1005)")
    parser.add_argument("--no-probe", action="store_true", help="skip the reference-probe gate")
    parser.add_argument("--probe-only", action="store_true", help="run only the reference-probe gate on each node stack")
    parser.add_argument("--node-endpoint", help="S3 endpoint of a running node (stack node)")
    parser.add_argument("--warden-endpoint", help="S3 endpoint of a running Warden (stack external-warden)")
    parser.add_argument("--warden-node", choices=["auto", "durable", "memory"], default="auto",
                        help="the node behind the started Warden (default auto: durable when PostgreSQL answers)")
    parser.add_argument("--configuration", default="Release", help="build configuration of the binaries (default Release)")
    parser.add_argument("--no-build", action="store_true", help="use the existing build; do not run dotnet build")
    parser.add_argument("--node-dll", default=os.environ.get("PEPPERX_NODE_DLL"), help="PepperX.Server.dll to run")
    parser.add_argument("--warden-dll", default=os.environ.get("PEPPERX_WARDEN_DLL"), help="PepperX.Warden.dll to run")
    parser.add_argument("--client-timeout", type=int, default=3600, help="seconds one client script may take (default 3600)")
    parser.add_argument("--results", help="write the summary as JSON to this file")
    parser.add_argument("--logs", help="keep the logs in this directory (default: a temporary directory, kept on failure)")
    parser.add_argument("--allow-skip", action="store_true", help="a client whose tool is unavailable does not fail the run")
    args = parser.parse_args()

    if args.stacks is None:
        pg = postgres_settings()
        args.stacks = ["memory"] + (["durable"] if tcp_open(pg["host"], pg["port"]) else []) + ["warden"]
    else:
        args.stacks = [s.strip() for s in args.stacks.split(",") if s.strip()]
    for s in args.stacks:
        if s not in STACKS:
            parser.error("unknown stack %s" % s)
    if "node" in args.stacks and not args.node_endpoint:
        parser.error("stack node needs --node-endpoint")
    if "external-warden" in args.stacks and not (args.warden_endpoint and os.environ.get("PEPPERX_WARDEN_ACCESS_KEY")):
        parser.error("stack external-warden needs --warden-endpoint and PEPPERX_WARDEN_ACCESS_KEY / _SECRET_KEY")
    selected = []
    for c in [c.strip() for c in args.clients.split(",") if c.strip()]:
        if c == "all":
            selected += DEFAULT_CLIENTS
        elif c in CLIENT_GROUPS:
            selected += CLIENT_GROUPS[c]
        elif c in CLIENT_NAMES:
            selected.append(c)
        else:
            parser.error("unknown client %s" % c)
    args.clients = [c for c in CLIENTS if c[0] in selected]
    if args.probe_only:
        args.clients = []
    return args


def main():
    args = parse_args()
    started = time.time()
    needs_build = any(s in ("memory", "durable", "warden") for s in args.stacks)
    binaries = os.path.join("bin", args.configuration, "net10.0")
    args.node_dll = args.node_dll or os.path.join(ROOT, "src", "PepperX.Server", binaries, "PepperX.Server.dll")
    args.warden_dll = args.warden_dll or os.path.join(ROOT, "src", "PepperX.Warden.Server", binaries, "PepperX.Warden.dll")
    if needs_build and not args.no_build:
        log("Building PepperX and PepperX.Warden (%s) ..." % args.configuration)
        for project in ("src/PepperX.Server/PepperX.Server.csproj", "src/PepperX.Warden.Server/PepperX.Warden.Server.csproj"):
            built = subprocess.run(["dotnet", "build", os.path.join(ROOT, project), "-c", args.configuration, "--nologo",
                                    "-v", "quiet"], capture_output=True, text=True)
            if built.returncode != 0:
                log(built.stdout[-4000:] + built.stderr[-2000:])
                return 1

    work = tempfile.mkdtemp(prefix="pepperx-s26-")
    logs = args.logs or os.path.join(work, "logs")
    os.makedirs(logs, exist_ok=True)
    tools = Tools(read_pins(), os.environ.get("PEPPERX_CLIENT_CACHE") or os.path.join(os.path.expanduser("~"), ".cache", "pepperx-clients"))
    log("S3 client conformance matrix: stacks %s; clients %s; large object %s GiB; %d fixture buckets; logs in %s" % (
        ", ".join(args.stacks), ", ".join(c[0] for c in args.clients) or "(none)", args.large_gib, args.bucket_fixture, logs))

    rows = []
    for stack in args.stacks:
        log("")
        log("### %s" % stack)
        try:
            target = start_stack(args, work, stack)
        except Exception as e:  # noqa: BLE001 - the stack's row records it
            rows.append(Row(stack, "(stack start)", "FAIL", str(e).splitlines()[0][:300], 0, logs))
            log(str(e))
            continue
        log("  S3 endpoint %s (%s)" % (target.endpoint, target.kind))
        cleanup = None
        try:
            if target.probe and not args.no_probe:
                rows.append(run_probe(args, target, logs))
                log("    %s %s" % (rows[-1].status, rows[-1].detail))
            if args.clients:
                fixture = {}
                if any(c[3] for c in args.clients):
                    fixture, cleanup, error = build_fixtures(args, tools, target, logs)
                    if error:
                        rows.append(Row(target.name, "(fixtures)", "FAIL", error[:300], 0, logs))
                    fixture = fixture or {}
                for client in args.clients:
                    row = run_client(args, tools, target, client, fixture, logs)
                    if row is not None:
                        rows.append(row)
        finally:
            if cleanup:
                cleanup()
            for p in target.processes:
                p.stop()
                # Keep the server's own log beside the clients' (the private work directory is removed).
                try:
                    shutil.copyfile(p.log_path, os.path.join(logs, "%s-%s.log" % (slug(target.name), p.name)))
                except OSError:
                    pass
    code = summarize(rows, started, args.results, args.allow_skip)
    if code == 0 and not args.logs:
        shutil.rmtree(work, ignore_errors=True)
    else:
        log("Logs kept in %s" % logs)
    return code


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
