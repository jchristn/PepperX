"""Shared fixtures: a PepperX node and a PepperX.Warden in front of it, started once per test run.

The ``warden_stack`` fixture builds (unless told not to) and starts a Memory-mode PepperX node and a Warden on free
ports on 127.0.0.1, with SQLite in a temporary directory, and stops both when the run ends. Both serve S3: Warden's S3
data plane forwards to the node's S3 port and takes ``s3.localhost`` as a base domain, so virtual-hosted requests to
``http://{bucket}.s3.localhost:{port}`` work (``*.localhost`` resolves to 127.0.0.1). Tests that use it skip
when ``dotnet`` is not on PATH or ``PEPPERX_WARDEN_TESTS=0``.

Environment:
    PEPPERX_WARDEN_TESTS: ``0`` skips the Warden tests.
    PEPPERX_WARDEN_SKIP_BUILD: ``1`` runs the already-built binaries without ``dotnet build``.
    PEPPERX_WARDEN_DLL: path of ``PepperX.Warden.dll`` to run (no build).
    PEPPERX_NODE_DLL: path of ``PepperX.Server.dll`` to run (no build).
"""

from __future__ import annotations

import base64
import json
import os
import shutil
import signal
import socket
import subprocess
import tempfile
import time
from collections.abc import Iterator
from dataclasses import dataclass, field
from pathlib import Path
from typing import IO, Any

import httpx
import pytest

ADMIN_EMAIL = "admin@warden.test"
ADMIN_PASSWORD = "Harness-Password-1!"
READY_TIMEOUT = 90.0
STOP_TIMEOUT = 15.0


@dataclass
class WardenStack:
    """A running node and Warden."""

    management_url: str
    rest_url: str
    websocket_url: str
    node_url: str
    api_key: str
    admin_email: str
    admin_password: str
    work_dir: Path
    s3_url: str = ""
    """Warden's S3 data plane, path-style (``http://127.0.0.1:{port}``)."""
    s3_virtual_url: str = ""
    """The same port under the base domain, for virtual-hosted addressing (``http://s3.localhost:{port}``)."""
    node_s3_url: str = ""
    processes: list[subprocess.Popen[bytes]] = field(default_factory=list)
    outputs: list[IO[bytes]] = field(default_factory=list)


def _repo_root() -> Path | None:
    for parent in Path(__file__).resolve().parents:
        if (parent / "src" / "PepperX.Warden.Server").is_dir():
            return parent
    return None


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def _tail(path: Path, size: int = 4000) -> str:
    try:
        return path.read_text(encoding="utf-8", errors="replace")[-size:]
    except OSError:
        return "(no output)"


def _binaries(root: Path) -> tuple[Path, Path]:
    warden_env = os.environ.get("PEPPERX_WARDEN_DLL")
    node_env = os.environ.get("PEPPERX_NODE_DLL")
    warden = Path(warden_env) if warden_env else root / "src/PepperX.Warden.Server/bin/Debug/net10.0/PepperX.Warden.dll"
    node = Path(node_env) if node_env else root / "src/PepperX.Server/bin/Debug/net10.0/PepperX.Server.dll"
    skip_build = os.environ.get("PEPPERX_WARDEN_SKIP_BUILD") == "1"
    for project, given in (("PepperX.Server", node_env), ("PepperX.Warden.Server", warden_env)):
        if given or skip_build:
            continue
        built = subprocess.run(
            ["dotnet", "build", str(root / "src" / project), "-c", "Debug", "-v", "q", "-nologo"],
            capture_output=True,
            text=True,
        )
        if built.returncode != 0:
            pytest.fail(f"dotnet build {project} failed:\n{(built.stdout + built.stderr)[-4000:]}")
    for path in (warden, node):
        if not path.is_file():
            pytest.fail(f"{path} does not exist; build it or set PEPPERX_WARDEN_DLL and PEPPERX_NODE_DLL.")
    return warden, node


def _write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2), encoding="utf-8")


def _stop(processes: list[subprocess.Popen[bytes]]) -> None:
    for process, sig in zip(processes, (signal.SIGTERM, signal.SIGINT)):
        if process.poll() is None:
            try:
                process.send_signal(sig)
            except OSError:
                pass
    for process in processes:
        try:
            process.wait(timeout=STOP_TIMEOUT)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=STOP_TIMEOUT)


def _wait_ready(stack: WardenStack) -> None:
    """Wait until Warden's readiness probe says its data plane routes to the node.

    ``/v1.0/api/ready`` answers 200 only when every check passes, and its ``dataplane`` check passes only once the
    embedded Switchboard listens and its own health checks see the node. Requiring that check by name (not only the
    status) keeps the wait honest: the first data-plane request after it finds a healthy node.
    """
    deadline = time.monotonic() + READY_TIMEOUT
    url = stack.management_url + "/v1.0/api/ready"
    last = "(no answer)"
    while True:
        for process, name in zip(stack.processes, ("warden", "node")):
            if process.poll() is not None:
                raise RuntimeError(f"{name} exited with code {process.returncode} during startup.")
        try:
            response = httpx.get(url, timeout=2.0)
            last = f"{response.status_code} {response.text[:500]}"
            if response.status_code == 200 and _data_plane_ready(response.json()):
                return
        except (httpx.HTTPError, ValueError):
            pass
        if time.monotonic() >= deadline:
            raise RuntimeError(f"Warden was not ready within {READY_TIMEOUT:.0f} seconds; last answer: {last}")
        time.sleep(0.1)


def _data_plane_ready(report: Any) -> bool:
    if not isinstance(report, dict) or report.get("ready") is not True:
        return False
    checks = report.get("checks") or []
    return any(isinstance(c, dict) and c.get("name") == "dataplane" and c.get("ready") is True for c in checks)


def _start(root: Path) -> WardenStack:
    warden_dll, node_dll = _binaries(root)
    work = Path(tempfile.mkdtemp(prefix="pepperx-py-warden-"))
    node_dir, warden_dir = work / "node", work / "warden"
    node_dir.mkdir()
    warden_dir.mkdir()

    node_rest, node_ws, node_s3 = _free_port(), _free_port(), _free_port()
    _write_json(
        node_dir / "pepperx.json",
        {
            "Logging": {"ConsoleLogging": True, "FileLogging": False},
            "Rest": {"Enabled": True, "Hostname": "127.0.0.1", "Port": node_rest},
            "S3": {"Enabled": True, "Hostname": "127.0.0.1", "Port": node_s3},
            "Resp": {"Enabled": False},
            "Websocket": {"Enabled": True, "Hostname": "127.0.0.1", "Port": node_ws},
            "Mcp": {"Enabled": False},
            "Telemetry": {"Enabled": False},
        },
    )

    management, rest, ws, s3 = _free_port(), _free_port(), _free_port(), _free_port()
    api_key = "py-harness-key-" + base64.b16encode(os.urandom(12)).decode().lower()
    _write_json(
        warden_dir / "warden.json",
        {
            "management": {"hostname": "127.0.0.1", "port": management},
            "dataPlane": {
                "rest": {"enabled": True, "hostname": "127.0.0.1", "port": rest},
                "websockets": {"enabled": True, "hostname": "127.0.0.1", "port": ws},
                "s3": {"enabled": True, "hostname": "127.0.0.1", "port": s3},
                "mcpHttp": {"enabled": False},
                "mcpTcp": {"enabled": False},
                "resp": {"enabled": False},
                "s3Protocol": {"baseDomains": ["s3.localhost"]},
            },
            "backend": {
                "nodeHostname": "127.0.0.1",
                "restPort": node_rest,
                "websocketsPort": node_ws,
                "s3Port": node_s3,
                "proxyProtocol": False,
                "healthCheckIntervalMs": 1000,
            },
            "database": {"type": "sqlite", "filename": str(warden_dir / "warden.db")},
            "auth": {
                "tokenEncryptionKey": base64.b64encode(os.urandom(32)).decode(),
                "secretEncryptionKey": base64.b64encode(os.urandom(32)).decode(),
                "adminApiKeys": [api_key],
            },
            "security": {"allowSecretsWithoutTls": True},
            "sharedState": {"enabled": False},
            "shutdown": {"readinessGraceMs": 0},
            "logging": {"consoleLogging": True, "fileLogging": False},
        },
    )

    logs = {"node": work / "node.log", "warden": work / "warden.log"}
    node_env = dict(os.environ, PEPPERX_MODE="Memory")
    warden_env = dict(
        os.environ,
        PEPPERX_WARDEN_BOOTSTRAP_EMAIL=ADMIN_EMAIL,
        PEPPERX_WARDEN_BOOTSTRAP_PASSWORD=ADMIN_PASSWORD,
    )
    outputs: list[IO[bytes]] = []
    stack = WardenStack(
        management_url=f"http://127.0.0.1:{management}",
        rest_url=f"http://127.0.0.1:{rest}",
        websocket_url=f"ws://127.0.0.1:{ws}/",
        node_url=f"http://127.0.0.1:{node_rest}",
        s3_url=f"http://127.0.0.1:{s3}",
        s3_virtual_url=f"http://s3.localhost:{s3}",
        node_s3_url=f"http://127.0.0.1:{node_s3}",
        api_key=api_key,
        admin_email=ADMIN_EMAIL,
        admin_password=ADMIN_PASSWORD,
        work_dir=work,
    )
    try:
        node_out = open(logs["node"], "wb")
        outputs.append(node_out)
        node = subprocess.Popen(
            ["dotnet", str(node_dll)], cwd=node_dir, env=node_env, stdout=node_out, stderr=subprocess.STDOUT
        )
        warden_out = open(logs["warden"], "wb")
        outputs.append(warden_out)
        warden = subprocess.Popen(
            ["dotnet", str(warden_dll)], cwd=warden_dir, env=warden_env, stdout=warden_out, stderr=subprocess.STDOUT
        )
        stack.processes = [warden, node]
        _wait_ready(stack)
    except Exception as exc:
        _stop(stack.processes)
        for out in outputs:
            out.close()
        message = f"{exc}\n--- warden output ---\n{_tail(logs['warden'])}\n--- node output ---\n{_tail(logs['node'])}"
        shutil.rmtree(work, ignore_errors=True)
        pytest.fail(message, pytrace=False)
    stack.outputs = outputs
    return stack


@pytest.fixture(scope="session")
def warden_stack() -> Iterator[WardenStack]:
    """A Memory-mode PepperX node and a Warden in front of it, for the whole test run."""
    if os.environ.get("PEPPERX_WARDEN_TESTS") == "0":
        pytest.skip("PEPPERX_WARDEN_TESTS=0")
    if shutil.which("dotnet") is None:
        pytest.skip("dotnet is not on PATH")
    root = _repo_root()
    if root is None:
        pytest.skip("The PepperX repository (src/PepperX.Warden.Server) is not above the tests.")
    stack = _start(root)
    try:
        yield stack
    finally:
        _stop(stack.processes)
        for out in stack.outputs:
            out.close()
        shutil.rmtree(stack.work_dir, ignore_errors=True)
