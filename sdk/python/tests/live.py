"""Shared setup for the live tests: the node under test, optional authentication, and the probe that decides whether
the live tests run.

- ``PEPPERX_URL`` (default ``http://127.0.0.1:8000``) and ``PEPPERX_WS_URL`` (default ``ws://127.0.0.1:8002/``) name
  the node.
- Without credentials the live tests expect a bare node, which serves the data plane unauthenticated. When the server
  answers 401 or 403 (PepperX.Warden, or any authenticated deployment) they skip and say why.
- To run them through Warden, set ``PEPPERX_TOKEN`` (a bearer token), or ``PEPPERX_EMAIL`` and ``PEPPERX_PASSWORD`` (a
  session), or ``PEPPERX_ACCESS_KEY`` and ``PEPPERX_SECRET_KEY`` (a credential), with ``PEPPERX_TENANT`` (the tenant
  GUID). Every live client built here applies them.
- The S3 tests use ``PEPPERX_S3_URL`` (default ``http://127.0.0.1:8001``), ``PEPPERX_S3_ACCESS_KEY`` and
  ``PEPPERX_S3_SECRET_KEY`` (default ``PEPPERX_ACCESS_KEY`` and ``PEPPERX_SECRET_KEY``, else a placeholder an anonymous
  node accepts), ``PEPPERX_S3_REGION`` (default ``us-west-1``), and ``PEPPERX_S3_ADDRESSING`` (``path`` or
  ``virtual``), and skip when the S3 endpoint does not answer.
"""

from __future__ import annotations

import functools
import importlib.util
import os
from pathlib import Path
from types import ModuleType
from typing import Any

import httpx

from pepperx import (
    AsyncPepperXClient,
    AsyncPepperXWebsocketClient,
    ChecksumAlgorithm,
    EnumerationQuery,
    PepperXClient,
    PepperXError,
)

REST_URL = os.environ.get("PEPPERX_URL", "http://127.0.0.1:8000")
WS_URL = os.environ.get("PEPPERX_WS_URL", "ws://127.0.0.1:8002/")
S3_URL = os.environ.get("PEPPERX_S3_URL", "http://127.0.0.1:8001")
S3_REGION = os.environ.get("PEPPERX_S3_REGION", "us-west-1")
S3_ADDRESSING = os.environ.get("PEPPERX_S3_ADDRESSING", "path")
S3_ACCESS_KEY = os.environ.get("PEPPERX_S3_ACCESS_KEY") or os.environ.get("PEPPERX_ACCESS_KEY") or "pepperx"
S3_SECRET_KEY = os.environ.get("PEPPERX_S3_SECRET_KEY") or os.environ.get("PEPPERX_SECRET_KEY") or "pepperx"


def live_auth() -> dict[str, Any] | None:
    """Authentication keyword arguments from the environment, or None when none is set (a bare node)."""
    names = ("TOKEN", "EMAIL", "PASSWORD", "ACCESS_KEY", "SECRET_KEY")
    env = {name: os.environ.get("PEPPERX_" + name) or None for name in names}
    tenant = os.environ.get("PEPPERX_TENANT") or None
    auth: dict[str, Any]
    if env["TOKEN"]:
        auth = {"token": env["TOKEN"]}
    elif env["EMAIL"] and env["PASSWORD"]:
        auth = {"email": env["EMAIL"], "password": env["PASSWORD"]}
    elif env["ACCESS_KEY"] and env["SECRET_KEY"]:
        auth = {"access_key": env["ACCESS_KEY"], "secret_key": env["SECRET_KEY"]}
    else:
        return None
    # The WebSocket client issues session tokens through the REST port.
    auth["token_base_url"] = REST_URL
    if tenant:
        auth["tenant_id"] = tenant
    return auth


def live_client(**kwargs: Any) -> PepperXClient:
    """A synchronous REST client for the node under test, with :func:`live_auth` applied."""
    return PepperXClient(REST_URL, auth=live_auth(), **kwargs)


def async_live_client(**kwargs: Any) -> AsyncPepperXClient:
    """An asynchronous REST client for the node under test, with :func:`live_auth` applied."""
    return AsyncPepperXClient(REST_URL, auth=live_auth(), **kwargs)


def live_ws(**kwargs: Any) -> AsyncPepperXWebsocketClient:
    """A WebSocket client for the node under test, with :func:`live_auth` applied."""
    return AsyncPepperXWebsocketClient(WS_URL, auth=live_auth(), **kwargs)


@functools.cache
def live_skip_reason() -> str | None:
    """None when the live tests can run, otherwise why they skip.

    The node must answer and serve data-plane requests with the configured authentication (on a bare node, an
    unauthenticated container list). A 401 or 403 means the server requires authentication.
    """
    try:
        with live_client(timeout=5.0) as client:
            if not client.health():
                return f"No PepperX node at {REST_URL}"
            client.enumerate_containers(EnumerationQuery(max_results=1))
            return None
    except PepperXError as error:
        if error.status_code in (401, 403):
            if live_auth() is not None:
                return (
                    f"The server at {REST_URL} refused the configured PEPPERX_* credentials (HTTP {error.status_code})"
                )
            return (
                f"The server at {REST_URL} requires authentication (HTTP {error.status_code}); set PEPPERX_URL to an "
                "unauthenticated node, or PEPPERX_TOKEN, or PEPPERX_EMAIL and PEPPERX_PASSWORD (with PEPPERX_TENANT), "
                "to run against it"
            )
        return f"No PepperX node at {REST_URL} ({error})"
    except Exception as error:
        return f"No PepperX node at {REST_URL} ({type(error).__name__}: {error})"


@functools.cache
def node_admin_skip_reason() -> str | None:
    """None when the server is a bare node serving node administration to this client, otherwise why the node-admin
    tests (statistics, nodes, memory, settings, restart, and the node's own health fields) skip.

    Detected from the server: health must report the node's ``Status`` and ``GET /v1.0/admin/statistics`` must answer.
    PepperX.Warden answers health itself and keeps those routes off its data plane (404 or 403).
    """
    if live_skip_reason() is not None:
        return live_skip_reason()
    try:
        with live_client(timeout=5.0) as client:
            if client.health_info().status != "Healthy":
                return (
                    f"The server at {REST_URL} is not a bare PepperX node (its health response has no node Status; "
                    "PepperX.Warden answers health itself)"
                )
            client.statistics()
            return None
    except Exception as error:
        detail = f"HTTP {error.status_code}" if isinstance(error, PepperXError) else f"{type(error).__name__}: {error}"
        return (
            f"The server at {REST_URL} does not serve node administration to this client ({detail} on GET "
            "/v1.0/admin/statistics); PepperX.Warden keeps statistics, nodes, memory, and settings off its data plane, "
            "so run these against a bare node"
        )


@functools.cache
def s3_skip_reason() -> str | None:
    """None when the S3 example can run against ``PEPPERX_S3_URL``, otherwise why the S3 tests skip.

    The endpoint must answer and accept the configured credentials for ``ListBuckets``; a 401 or 403 (PepperX.Warden
    without a credential) skips with that reason, as the REST live tests do.
    """
    if importlib.util.find_spec("boto3") is None:
        return "boto3 is not installed (pip install -e '.[dev]')"
    try:
        httpx.get(S3_URL, timeout=5.0)
    except httpx.HTTPError as error:
        return f"No S3 endpoint at {S3_URL} ({type(error).__name__}: {error})"
    from botocore.exceptions import BotoCoreError, ClientError

    try:
        load_s3_example().s3_client(S3_URL, S3_ACCESS_KEY, S3_SECRET_KEY, S3_REGION, S3_ADDRESSING).list_buckets()
        return None
    except ClientError as error:
        status = error.response.get("ResponseMetadata", {}).get("HTTPStatusCode")
        return (
            f"The S3 endpoint at {S3_URL} refused the configured credentials (HTTP {status}); set PEPPERX_S3_URL to a "
            "bare node's S3 port, or PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY to a Warden credential"
        )
    except BotoCoreError as error:
        return f"No S3 endpoint at {S3_URL} ({type(error).__name__}: {error})"


def load_s3_example() -> ModuleType:
    """Import ``examples/s3.py``, the S3 walkthrough the tests run."""
    path = Path(__file__).resolve().parents[1] / "examples" / "s3.py"
    spec = importlib.util.spec_from_file_location("pepperx_s3_example", path)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def check_s3_example_result(seen: dict[str, Any], with_rest: bool) -> None:
    """The checks every run of the S3 example shares (against a node or through Warden)."""
    metadata = seen["metadata"]
    assert metadata["owner"] == "ada" and metadata["mtime"] == "1765530000", metadata
    assert seen["content_disposition"] == 'attachment; filename="report.txt"'
    assert seen["cache_control"] == "max-age=3600"
    assert seen["body"] == b"quarterly numbers" and seen["checksum_sha256"]
    assert seen["default_checksum"] == ["ChecksumCRC32"], "boto3's default checksum is stored and returned"
    assert seen["lock_status"] == 412, "a second create-only write is refused"
    assert seen["swap_status"] == 412, "a stale ETag is refused"
    assert seen["revalidate_status"] == 304, "an unchanged object is not modified"
    assert seen["presigned_status"] == 200 and seen["presigned_body"] == b"quarterly numbers"
    if with_rest:
        rest = seen["rest_metadata"]
        assert rest.user_metadata == {"owner": "ada", "mtime": "1765530000"}
        assert rest.content_disposition == 'attachment; filename="report.txt"'
        assert rest.checksum_algorithm == ChecksumAlgorithm.SHA256
        assert rest.checksum_value == seen["checksum_sha256"]
