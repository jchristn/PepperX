"""Shared setup for the live tests: the node under test, optional authentication, and the probe that decides whether
the live tests run.

- ``PEPPERX_URL`` (default ``http://127.0.0.1:8000``) and ``PEPPERX_WS_URL`` (default ``ws://127.0.0.1:8002/``) name
  the node.
- Without credentials the live tests expect a bare node, which serves the data plane unauthenticated. When the server
  answers 401 or 403 (PepperX.Warden, or any authenticated deployment) they skip and say why.
- To run them through Warden, set ``PEPPERX_TOKEN`` (a bearer token), or ``PEPPERX_EMAIL`` and ``PEPPERX_PASSWORD`` (a
  session), or ``PEPPERX_ACCESS_KEY`` and ``PEPPERX_SECRET_KEY`` (a credential), with ``PEPPERX_TENANT`` (the tenant
  GUID). Every live client built here applies them.
"""

from __future__ import annotations

import functools
import os
from typing import Any

from pepperx import AsyncPepperXClient, AsyncPepperXWebsocketClient, EnumerationQuery, PepperXClient, PepperXError

REST_URL = os.environ.get("PEPPERX_URL", "http://127.0.0.1:8000")
WS_URL = os.environ.get("PEPPERX_WS_URL", "ws://127.0.0.1:8002/")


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
