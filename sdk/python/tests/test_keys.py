"""Unit tests for binary keys and the empty key (M24). These need no node.

They check what the SDK puts on the wire for ``str``, ``bytes``, and ``""`` keys, and how models read
``Key`` and ``KeyBase64`` back, against the M24.6 contract.
"""

from __future__ import annotations

import asyncio
import base64
import json
from typing import Any, Dict, List
from urllib.parse import parse_qs, urlsplit

import httpx
import pytest

from pepperx import (
    EMPTY_KEY_MESSAGE,
    AsyncPepperXWebsocketClient,
    CommandRequest,
    ObjectEvent,
    ObjectExpiryResult,
    ObjectMetadata,
    ObjectWriteResult,
    PepperXClient,
    SearchIndexInfo,
    TimeSeriesRule,
    TimeSeriesValue,
    TopKeyEntry,
    TransactionRequest,
    TransactionWatch,
    format_key,
    is_text_key,
    key_from_base64,
    key_to_base64,
    key_to_bytes,
)
from pepperx.keys import key_fields, key_from_wire, key_query

BINARY = b"\xff\x00abc"
NASTY: List[bytes] = [
    b"\x00start",
    b"mid\x00dle",
    b"end\x00",
    b"\x80",
    b"\xff",
    b"\xef\xbf\xbd",
    b"\xc0\x80",
    b"\xed\xa0\x80",
    b"\xe2\x82",
    b"\xc3\xa9",
    b"\xe2\x82\xac",
    b"\xf0\x9f\x98\x80",
    b"\r\n\t ",
    b"\xff" * 8,
]


def _b64(data: bytes) -> str:
    return base64.b64encode(data).decode("ascii")


# ------------------------------------------------------------------------------------- the codec


def test_text_and_binary_classification() -> None:
    assert is_text_key("plain")
    assert is_text_key("")
    assert is_text_key(b"")
    assert is_text_key("café".encode())
    assert not is_text_key(b"\xff")
    assert not is_text_key(b"\xc0\x80")  # overlong
    assert not is_text_key(b"\xed\xa0\x80")  # encoded surrogate
    assert not is_text_key(b"\xe2\x82")  # truncated
    assert is_text_key(b"\xef\xbf\xbd")  # U+FFFD itself is valid text


@pytest.mark.parametrize("raw", NASTY)
def test_key_bytes_round_trip(raw: bytes) -> None:
    fields = key_fields(raw)
    text, back = key_from_wire(fields)
    assert back == raw
    if is_text_key(raw):
        assert fields == {"Key": raw.decode("utf-8")}
        assert text == raw.decode("utf-8")
    else:
        assert fields == {"KeyBase64": _b64(raw)}
        assert text is None


def test_surrogateescape_strings_are_bytes() -> None:
    escaped = b"a\xffb".decode("utf-8", "surrogateescape")
    assert key_to_bytes(escaped) == b"a\xffb"
    assert not is_text_key(escaped)
    assert key_fields(escaped) == {"KeyBase64": _b64(b"a\xffb")}
    with pytest.raises(ValueError):
        key_to_bytes("\ud800")
    with pytest.raises(TypeError):
        key_to_bytes(42)  # type: ignore[arg-type]


def test_key_fields_none_empty_and_names() -> None:
    assert key_fields(None) == {}
    assert key_fields("") == {"Key": ""}
    assert key_fields(b"") == {"Key": ""}
    assert key_fields(b"\x80", "SourceKey") == {"SourceKeyBase64": "gA=="}


def test_base64_helpers() -> None:
    assert key_to_base64(BINARY) == "/wBhYmM="
    assert key_from_base64("/wBhYmM=") == BINARY
    assert key_from_base64("_wBhYmM") == BINARY  # URL-safe, no padding
    with pytest.raises(ValueError):
        key_from_base64("not base64!")


def test_key_query() -> None:
    assert key_query("a b/c") == "key=a%20b%2Fc"
    assert key_query("café".encode()) == "key=caf%C3%A9"
    assert key_query("") == "key="
    assert key_query(b"\xfb\xff") == "keyBase64=%2B%2F8%3D"


def test_key_from_wire_cases() -> None:
    assert key_from_wire({"Key": "k"}) == ("k", b"k")
    assert key_from_wire({"Key": ""}) == ("", b"")
    assert key_from_wire({"Key": None, "KeyBase64": "gA=="}) == (None, b"\x80")
    # Both fields may be present when they name the same bytes (M24.6 clarification 3).
    assert key_from_wire({"KeyBase64": "aw==", "Key": "k"}) == ("k", b"k")
    assert key_from_wire({}) == ("", None)
    assert key_from_wire({"Key": None}) == (None, None)


def test_format_key() -> None:
    assert format_key("plain") == "plain"
    assert format_key("café") == "café"
    assert format_key("") == '""'
    assert format_key(None) == "(nil)"
    assert format_key(BINARY) == '"\\xff\\x00abc"'
    assert format_key(b'q"\\\n') == '"q\\"\\\\\\n"'


def test_empty_key_message() -> None:
    assert EMPTY_KEY_MESSAGE == "The empty key is reachable only over RESP and the command interface."


# --------------------------------------------------------------------------------- request bodies


def test_command_request_keys() -> None:
    assert CommandRequest(command="GET", key="k").to_wire()["Key"] == "k"
    empty = CommandRequest(command="GET", key="").to_wire()
    assert empty["Key"] == "" and "KeyBase64" not in empty
    keyless = CommandRequest(command="FT._LIST").to_wire()
    assert "Key" not in keyless and "KeyBase64" not in keyless
    binary = CommandRequest(command="GET", key=BINARY).to_wire()
    assert binary["KeyBase64"] == _b64(BINARY) and "Key" not in binary
    assert CommandRequest(command="GET", key="é".encode()).to_wire()["Key"] == "é"


def test_command_arguments_switch_to_base64_for_binary_bytes() -> None:
    body = CommandRequest(command="SET", key="k", arguments=[b"\xff", "v", 5]).to_wire()
    assert body["ArgumentEncoding"] == "Base64"
    assert body["Arguments"] == [_b64(b"\xff"), _b64(b"v"), 5]
    text_bytes = CommandRequest(command="SET", key="k", arguments=[b"plain", "v"]).to_wire()
    assert "ArgumentEncoding" not in text_bytes
    assert text_bytes["Arguments"] == ["plain", "v"]
    # Caller-chosen Base64: strings are already base64 and pass through; bytes are encoded.
    chosen = CommandRequest(command="SET", key="k", arguments=["dg==", b"\x80"], argument_encoding="Base64").to_wire()
    assert chosen["Arguments"] == ["dg==", "gA=="]


def test_transaction_watch_keys() -> None:
    body = TransactionRequest(
        commands=[CommandRequest(command="INCR", key=BINARY), CommandRequest(command="INCR", key="")],
        watch=[
            TransactionWatch(key=BINARY, version=3),
            TransactionWatch(key="", version=0),
            TransactionWatch(key="t", version=1),
        ],
    ).to_wire()
    assert body["Watch"] == [
        {"KeyBase64": _b64(BINARY), "Version": 3},
        {"Key": "", "Version": 0},
        {"Key": "t", "Version": 1},
    ]
    assert body["Commands"][0]["KeyBase64"] == _b64(BINARY)
    assert body["Commands"][1]["Key"] == ""


def test_time_series_keys_on_the_wire() -> None:
    rules = [TimeSeriesRule(destination_key=b"\x80"), TimeSeriesRule(destination_key="d")]
    series = TimeSeriesValue(source_key=b"\xff", rules=rules)
    body = series.to_wire() if hasattr(series, "to_wire") else json.loads(series.to_json())
    assert body["SourceKeyBase64"] == "/w==" and "SourceKey" not in body
    assert body["Rules"][0]["DestinationKeyBase64"] == "gA=="
    assert body["Rules"][1]["DestinationKey"] == "d"

    parsed = TimeSeriesValue.parse(json.dumps(body).encode())
    assert isinstance(parsed, TimeSeriesValue)
    assert parsed.source_key is None and parsed.source_key_bytes == b"\xff"
    assert parsed.rules[0].destination_key is None and parsed.rules[0].destination_key_bytes == b"\x80"
    assert parsed.rules[1].destination_key == "d" and parsed.rules[1].destination_key_bytes == b"d"


# ----------------------------------------------------------------------------------------- models


@pytest.mark.parametrize("cls", [ObjectMetadata, ObjectWriteResult, ObjectExpiryResult, ObjectEvent, TopKeyEntry])
def test_models_read_key_and_key_base64(cls: Any) -> None:
    text = cls.from_wire({"Key": "k"})
    assert text.key == "k" and text.key_bytes == b"k"
    empty = cls.from_wire({"Key": ""})
    assert empty.key == "" and empty.key_bytes == b""
    binary = cls.from_wire({"Key": None, "KeyBase64": _b64(BINARY)})
    assert binary.key is None and binary.key_bytes == BINARY


def test_search_index_prefixes() -> None:
    reply = {
        "index_name": "idx",
        "index_definition": {"key_type": "HASH", "prefixes": ["doc:", None]},
        "PrefixesBase64": [None, "/w=="],
    }
    info = SearchIndexInfo.from_reply(reply)
    assert info.prefixes == ["doc:", None]
    assert info.prefixes_bytes == [b"doc:", b"\xff"]

    plain = SearchIndexInfo.from_reply({"index_definition": {"prefixes": ["a:", ""]}})
    assert plain.prefixes == ["a:", ""] and plain.prefixes_bytes == [b"a:", b""]


# ------------------------------------------------------------------------------- REST addressing


def _recording_client(responses: Dict[str, Any]) -> "tuple[PepperXClient, List[httpx.Request]]":
    seen: List[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        path = request.url.path
        query = parse_qs(urlsplit(str(request.url)).query, keep_blank_values=True)
        if not path.endswith("/command") and (query.get("key") == [""] or query.get("keyBase64") == [""]):
            return httpx.Response(400, json={"Error": "BadRequest", "Message": EMPTY_KEY_MESSAGE})
        if path.endswith("/command"):
            return httpx.Response(200, json={"Reply": 1})
        if request.method == "PUT" and path.endswith("/object"):
            return httpx.Response(200, json={"Key": None, "KeyBase64": _b64(BINARY), "ExtentId": "e"})
        if request.method == "GET" and path.endswith("/metadata"):
            return httpx.Response(200, json={"Key": None, "KeyBase64": _b64(BINARY)})
        if request.method == "HEAD":
            return httpx.Response(200)
        if request.method == "DELETE":
            return httpx.Response(204)
        if path.endswith("/expiry"):
            return httpx.Response(200, json={"Key": None, "KeyBase64": _b64(BINARY), "Applied": True})
        if path.endswith("/transaction"):
            return httpx.Response(200, json={"Executed": True, "Replies": []})
        return httpx.Response(
            400, json={"Error": "BadRequest", "Message": responses.get("message", EMPTY_KEY_MESSAGE)}
        )

    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client, seen


def _query(request: httpx.Request) -> Dict[str, List[str]]:
    return parse_qs(urlsplit(str(request.url)).query, keep_blank_values=True)


def test_rest_object_routes_send_key_base64_for_binary_keys() -> None:
    client, seen = _recording_client({})
    written = client.write_object("c", BINARY, b"payload")
    assert written.key is None and written.key_bytes == BINARY
    metadata = client.read_object_metadata("c", BINARY)
    assert metadata is not None and metadata.key_bytes == BINARY
    assert client.object_exists("c", BINARY)
    client.update_expiry("c", BINARY, ttl_seconds=10)
    client.delete_object("c", BINARY)
    assert len(seen) == 5
    for request in seen:
        query = _query(request)
        assert query.get("keyBase64") == [_b64(BINARY)], request.url
        assert "key" not in query


def test_rest_object_routes_send_text_keys_as_key() -> None:
    client, seen = _recording_client({})
    client.object_exists("c", "café/1")
    client.object_exists("c", "é".encode())
    assert _query(seen[0]) == {"key": ["café/1"]}
    assert _query(seen[1]) == {"key": ["é"]}
    assert "nooverwrite" not in str(seen[0].url)


def test_rest_write_no_overwrite_with_binary_key() -> None:
    client, seen = _recording_client({})
    client.write_object("c", BINARY, b"x", no_overwrite=True)
    query = _query(seen[0])
    assert query["keyBase64"] == [_b64(BINARY)] and query["nooverwrite"] == ["true"]


def test_rest_empty_key_object_route_reports_the_server_refusal() -> None:
    client, seen = _recording_client({})
    with pytest.raises(Exception) as info:
        client.read_object_metadata("c", "")
    assert EMPTY_KEY_MESSAGE in str(info.value)
    assert _query(seen[0]) == {"key": [""]}


def test_rest_command_key_placement() -> None:
    client, seen = _recording_client({})
    client.execute_command("c", "k", "GET")
    client.execute_command("c", BINARY, "GET")
    client.execute_command("c", "", "GET")
    client.execute_command("c", None, "FT._LIST")
    bodies = [json.loads(r.content) for r in seen]

    assert _query(seen[0]) == {"key": ["k"]} and "Key" not in bodies[0]
    assert _query(seen[1]) == {"keyBase64": [_b64(BINARY)]} and "KeyBase64" not in bodies[1]
    assert _query(seen[2]) == {} and bodies[2]["Key"] == ""
    assert _query(seen[3]) == {} and "Key" not in bodies[3] and "KeyBase64" not in bodies[3]


def test_rest_data_type_helpers_accept_bytes() -> None:
    client, seen = _recording_client({})
    client.hash_set("c", BINARY, {"f": "v"})
    client.key_type("c", "")
    assert _query(seen[0]) == {"keyBase64": [_b64(BINARY)]}
    assert json.loads(seen[1].content)["Key"] == ""


def test_rest_transaction_body() -> None:
    client, seen = _recording_client({})
    client.execute_transaction(
        "c",
        TransactionRequest(
            commands=[CommandRequest(command="GET", key=BINARY)], watch=[TransactionWatch(key="", version=0)]
        ),
    )
    body = json.loads(seen[0].content)
    assert body["Commands"][0]["KeyBase64"] == _b64(BINARY)
    assert body["Watch"] == [{"Key": "", "Version": 0}]


# -------------------------------------------------------------------------- WebSocket envelopes


class _FakeSocket:
    """Records envelopes and answers each with a canned success result."""

    def __init__(self, client: AsyncPepperXWebsocketClient) -> None:
        self.client = client
        self.sent: List[Dict[str, Any]] = []

    async def send(self, text: str) -> None:
        envelope = json.loads(text)
        self.sent.append(envelope)
        future = self.client._pending[envelope["RequestId"]]
        result: Dict[str, Any] = (
            {"Reply": "OK"} if envelope["Operation"] == "Command" else {"Key": None, "KeyBase64": _b64(BINARY)}
        )
        future.set_result({"RequestId": envelope["RequestId"], "Success": True, "StatusCode": 200, "Result": result})


def test_websocket_envelopes_carry_key_or_key_base64() -> None:
    async def run() -> List[Dict[str, Any]]:
        ws = AsyncPepperXWebsocketClient("ws://test/")
        socket = _FakeSocket(ws)
        ws._socket = socket
        metadata = await ws.read_object_metadata("c", BINARY)
        assert metadata is not None and metadata.key_bytes == BINARY
        await ws.execute_command("c", BINARY, "GET")
        await ws.execute_command("c", "", "GET")
        await ws.execute_command("c", None, "FT._LIST")
        await ws.read_object_metadata("c", "text")
        return socket.sent

    sent = asyncio.run(run())
    assert sent[0]["KeyBase64"] == _b64(BINARY) and "Key" not in sent[0]
    assert sent[1]["KeyBase64"] == _b64(BINARY) and sent[1]["Body"]["KeyBase64"] == _b64(BINARY)
    assert sent[2]["Key"] == "" and sent[2]["Body"]["Key"] == ""
    assert "Key" not in sent[3] and "KeyBase64" not in sent[3] and "Key" not in sent[3]["Body"]
    assert sent[4]["Key"] == "text"
