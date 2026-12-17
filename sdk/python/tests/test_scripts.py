"""Lua script helpers: the requests they send, checked against ``sdk/fixtures/scripts`` without a node, and live
tests that turn ``Resp.Scripting.AllowOnCommandInterface`` on through the settings API and put it back."""

from __future__ import annotations

import asyncio
import json
import uuid
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import async_live_client, live_client, live_skip_reason, live_ws, node_admin_skip_reason

from pepperx import (
    AsyncPepperXClient,
    CommandError,
    CommandNotAllowedError,
    PepperXClient,
    SettingsUpdateRequest,
    script_sha1,
)

FIXTURE = Path(__file__).resolve().parents[2] / "fixtures" / "scripts" / "scripts.json"
CASES = json.loads(FIXTURE.read_text(encoding="utf-8"))["Cases"]


def _call(client: Any, case: dict[str, Any]) -> Any:
    rest = (case["Keys"], case["Arguments"], case["ReadOnly"])
    if case["Helper"] == "Eval":
        return client.eval("box", case["Script"], *rest)
    if case["Helper"] == "EvalSha":
        return client.evalsha("box", case["Sha1"], *rest)
    return client.fcall("box", case["Function"], *rest)


@pytest.mark.parametrize("asynchronous", [False, True])
@pytest.mark.parametrize("case", CASES, ids=[c["Name"] for c in CASES])
def test_helpers_send_the_fixture_requests(case: dict[str, Any], asynchronous: bool) -> None:
    left = list(case["Exchanges"])

    def handler(request: httpx.Request) -> httpx.Response:
        exchange = left.pop(0)
        assert request.url.path == "/v1.0/containers/box/command"
        assert request.url.query == b""
        assert json.loads(request.content) == exchange["Request"]
        return httpx.Response(exchange["StatusCode"], json=exchange["Body"])

    def run() -> Any:
        if not asynchronous:
            client = PepperXClient("http://test")
            client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
            return _call(client, case)

        async def go() -> Any:
            other = AsyncPepperXClient("http://test")
            other._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
            return await _call(other, case)

        return asyncio.run(go())

    if "Error" in case:
        with pytest.raises(CommandError) as caught:
            run()
        assert caught.value.error_code == case["Error"]
        assert caught.value.is_no_script == (case["Error"] == "NOSCRIPT")
    else:
        assert run().raw == case["Exchanges"][-1]["Body"]["Reply"]
    assert left == []


@pytest.mark.skipif(
    live_skip_reason() is not None or node_admin_skip_reason() is not None, reason="needs a node and its settings API"
)
def test_scripts_on_a_node() -> None:
    name = "pyscripts" + uuid.uuid4().hex[:8]
    with live_client() as client:
        before = client.read_settings().scripting.allow_on_command_interface
        client.create_container(name)
        try:
            client.update_settings(SettingsUpdateRequest(scripting_allow_on_command_interface=False))
            with pytest.raises(CommandNotAllowedError):
                client.eval(name, "return 1")
            updated = client.update_settings(SettingsUpdateRequest(scripting_allow_on_command_interface=True))
            assert updated.scripting.allow_on_command_interface is True
            assert "Resp.Scripting.AllowOnCommandInterface" in updated.applied_live

            script = f"redis.call('incrby', KEYS[1], ARGV[1]) return {{redis.call('get', KEYS[1]), 'é'}} -- {name}"
            with pytest.raises(CommandError) as caught:
                client.evalsha(name, script_sha1(script), ["n"], [2])
            assert caught.value.is_no_script
            assert client.eval(name, script, ["n"], [2]).raw == ["2", "é"]
            assert client.evalsha(name, script_sha1(script), ["n"], [2]).raw == ["4", "é"]
            assert client.eval(name, "return ARGV[1]", [], [b"\xff\x00A"]).as_bytes() == b"\xff\x00A"
            with pytest.raises(CommandError):
                client.eval(name, script, ["n"], [2], read_only=True)
            with pytest.raises(CommandError, match="Function not found"):
                client.fcall(name, "nosuchfunction")

            async def others() -> None:
                async with async_live_client() as rest, live_ws() as ws:
                    for index, one in enumerate([rest, ws]):
                        assert (await one.eval(name, f"{script} {index}", ["n"], [1])).raw == [str(5 + index), "é"]

            asyncio.run(others())
        finally:
            client.update_settings(SettingsUpdateRequest(scripting_allow_on_command_interface=before))
            client.delete_container(name, force=True)
