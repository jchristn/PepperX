"""Tests for key renames and the file-path error codes in the Python SDK.

The unit tests need no node: they run ``sdk/fixtures/files/key-renames.json`` over an ``httpx.MockTransport``. The live
test runs against ``PEPPERX_URL`` and lists key renames (none in Memory mode).
"""

from __future__ import annotations

import asyncio
import builtins
import json
from collections.abc import Iterator
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import httpx
import pytest
from live import live_client as new_live_client
from live import live_skip_reason

from pepperx import (
    KEY_RENAMES_CSV_HEADER,
    AlreadyExistsError,
    ApiError,
    AsyncPepperXClient,
    EnumerationOrder,
    InvalidKeyError,
    InvalidKeyReason,
    IsADirectoryError,
    KeyRename,
    KeyRenameQuery,
    KeyRenameRule,
    NameCaseConflictError,
    NotADirectoryError,
    NotAFileError,
    PepperXClient,
    PepperXError,
    RenameCycleError,
    classify_error,
    create_error,
)

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "files" / "key-renames.json").read_text(encoding="utf-8")
)

ERROR_TYPES: dict[str, type[PepperXError]] = {
    "InvalidKey": InvalidKeyError,
    "AlreadyExists": AlreadyExistsError,
    "NotADirectory": NotADirectoryError,
    "IsADirectory": IsADirectoryError,
    "NotAFile": NotAFileError,
    "RenameCycle": RenameCycleError,
    "NameCaseConflict": NameCaseConflictError,
}


class Recorder:
    """An ``httpx`` handler that records requests and answers each with a status, body, and content type."""

    def __init__(self, status: int, body: Any, content_type: str = "application/json") -> None:
        self.status = status
        self.body = body
        self.content_type = content_type
        self.requests: list[httpx.Request] = []

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        body = self.body(len(self.requests) - 1) if callable(self.body) else self.body
        content = json.dumps(body) if isinstance(body, (dict, list)) else body
        return httpx.Response(self.status, content=content.encode(), headers={"Content-Type": self.content_type})

    def line(self, index: int = 0) -> str:
        request = self.requests[index]
        return f"{request.method} {request.url.raw_path.decode()}"

    def json(self, index: int = 0) -> Any:
        return json.loads(self.requests[index].content) if self.requests[index].content else None


def sync_client(handler: Recorder) -> PepperXClient:
    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def async_client(handler: Recorder) -> AsyncPepperXClient:
    client = AsyncPepperXClient("http://test")
    client._http = httpx.AsyncClient(base_url="http://test", transport=httpx.MockTransport(handler))
    return client


def fixture_query() -> KeyRenameQuery:
    return KeyRenameQuery(
        max_results=25, ordering=EnumerationOrder.CREATED_ASCENDING, container="shop", rule=KeyRenameRule.NUL_BYTE
    )


def check_page(objects: list[KeyRename]) -> None:
    expected = FIXTURE["Page"]["Objects"]
    assert len(objects) == len(expected)
    for actual, wire in zip(objects, expected):
        assert actual.id == wire["Id"]
        assert actual.container_id == wire["ContainerId"]
        assert actual.container_name == wire["ContainerName"]
        assert actual.object_id == wire["ObjectId"]
        assert actual.old_key == wire["OldKey"]
        assert actual.old_key_base64 == wire["OldKeyBase64"]
        assert actual.new_key == wire["NewKey"]
        assert actual.rule is KeyRenameRule(wire["Rule"])
        assert actual.renamed_utc == datetime(2026, 12, 21, 4, 0, 12, tzinfo=timezone.utc)


def test_enumerate_key_renames() -> None:
    """The query goes in the body of the enumerate route, and every field of both records is mapped."""
    call = FIXTURE["Enumerate"]
    handler = Recorder(200, FIXTURE["Page"])
    with sync_client(handler) as client:
        page = client.enumerate_key_renames(fixture_query())
    assert handler.line() == f"{call['Rest']['Method']} {call['Rest']['Path']}"
    body = handler.json()
    for name, value in call["Request"].items():
        assert body[name] == value, name
    assert page.total_records == 2 and page.end_of_results
    check_page(page.objects)


def test_enumerate_key_renames_async() -> None:
    handler = Recorder(200, FIXTURE["Page"])

    async def run() -> list[KeyRename]:
        async with async_client(handler) as client:
            return (await client.enumerate_key_renames(fixture_query())).objects

    check_page(asyncio.run(run()))
    assert handler.line() == "POST /v1.0/admin/key-renames/enumerate"


def test_enumerate_key_renames_defaults() -> None:
    """No query sends the default page and no filters; an unknown rule stays its string."""
    handler = Recorder(200, {"Objects": [{"Id": "kre_x", "Rule": "SomethingNew"}]})
    with sync_client(handler) as client:
        page = client.enumerate_key_renames()
    body = handler.json()
    assert body["MaxResults"] == 100 and "Container" not in body and "Rule" not in body
    assert page.objects[0].rule == "SomethingNew"
    assert page.objects[0].old_key is None and page.objects[0].object_id is None


def page_of(index: int) -> dict[str, Any]:
    return {
        "MaxResults": 1,
        "EndOfResults": index == 2,
        "ContinuationToken": f"t{index}" if index < 2 else None,
        "Objects": [{"Id": f"kre_{index}", "NewKey": f"k{index}", "Rule": "DotSegment"}],
    }


def test_iterate_key_renames() -> None:
    """Every page is read by its token, and the query is not modified."""
    handler = Recorder(200, page_of)
    query = KeyRenameQuery(max_results=1, container="shop")
    with sync_client(handler) as client:
        ids = [rename.id for rename in client.iterate_key_renames(query)]
    assert ids == ["kre_0", "kre_1", "kre_2"]
    bodies = [handler.json(i) for i in range(len(handler.requests))]
    assert [(b["Container"], b.get("ContinuationToken")) for b in bodies] == [
        ("shop", None),
        ("shop", "t0"),
        ("shop", "t1"),
    ]
    assert (query.skip, query.continuation_token) == (0, None)


def test_iterate_key_renames_async() -> None:
    handler = Recorder(200, page_of)

    async def run() -> list[str]:
        async with async_client(handler) as client:
            return [rename.id async for rename in client.iterate_key_renames(KeyRenameQuery(max_results=1))]

    assert asyncio.run(run()) == ["kre_0", "kre_1", "kre_2"]


def test_export_key_renames_csv() -> None:
    """The CSV route is a GET with ``Accept: text/csv`` and the filters in the query; the body comes back as sent."""
    csv = FIXTURE["Csv"]
    handler = Recorder(200, csv["Body"], "text/csv")
    with sync_client(handler) as client:
        text = client.export_key_renames_csv(fixture_query())
    assert handler.line() == f"{csv['Rest']['Method']} {csv['Rest']['Path']}"
    assert handler.requests[0].headers["Accept"] == csv["Rest"]["Accept"]
    assert not handler.requests[0].content
    assert text == csv["Body"]
    assert text.startswith(KEY_RENAMES_CSV_HEADER + "\n")


def test_export_key_renames_csv_filters() -> None:
    """No query sends no query string; dates and an escaped container go in the query."""
    handler = Recorder(200, KEY_RENAMES_CSV_HEADER + "\n", "text/csv")
    query = KeyRenameQuery(
        container="a b",
        created_after_utc=datetime(2026, 12, 20, tzinfo=timezone.utc),
        created_before_utc=datetime(2026, 12, 22, tzinfo=timezone.utc),
    )
    with sync_client(handler) as client:
        assert client.export_key_renames_csv() == KEY_RENAMES_CSV_HEADER + "\n"
        client.export_key_renames_csv(query)
    assert handler.line(0) == "GET /v1.0/admin/key-renames"
    assert handler.line(1) == (
        "GET /v1.0/admin/key-renames?container=a%20b"
        "&createdAfterUtc=2026-12-20T00%3A00%3A00%2B00%3A00&createdBeforeUtc=2026-12-22T00%3A00%3A00%2B00%3A00"
    )


def test_export_key_renames_csv_async_and_refused() -> None:
    handler = Recorder(200, FIXTURE["Csv"]["Body"], "text/csv")

    async def run() -> str:
        async with async_client(handler) as client:
            return await client.export_key_renames_csv(KeyRenameQuery(container="shop"))

    assert asyncio.run(run()) == FIXTURE["Csv"]["Body"]
    assert handler.line() == "GET /v1.0/admin/key-renames?container=shop"
    refusal = {"Error": "BadRequest", "Message": "rule must be one of EmptySegment.", "StatusCode": 400}
    with sync_client(Recorder(400, refusal)) as client, pytest.raises(PepperXError) as caught:
        client.export_key_renames_csv(KeyRenameQuery(container="shop"))
    assert caught.value.error_type is ApiError.BAD_REQUEST and caught.value.status_code == 400


@pytest.mark.parametrize("error", FIXTURE["Errors"], ids=lambda error: error["Exception"])
def test_file_path_errors(error: dict[str, Any]) -> None:
    """Each new code is classified as itself and raises its own exception, over REST and from ``create_error``."""
    code = error["Exception"]
    body = error["Body"]
    status = body["StatusCode"]
    assert classify_error(code, status) is ApiError(code)
    assert type(create_error(ApiError(code), status, "x")) is ERROR_TYPES[code]
    with sync_client(Recorder(status, body)) as client, pytest.raises(PepperXError) as caught:
        client.enumerate_key_renames()
    assert type(caught.value) is ERROR_TYPES[code]
    assert caught.value.error_type is ApiError(code)
    assert caught.value.status_code == status
    assert caught.value.message == body["Message"]


def test_api_error_order() -> None:
    """The seven codes follow ClusterUpgradeRequired, in the server's order."""
    names = [member.value for member in ApiError]
    start = names.index("ClusterUpgradeRequired") + 1
    assert names[start : start + 7] == list(ERROR_TYPES)


def test_directory_errors_are_builtins_too() -> None:
    """``except IsADirectoryError`` and ``except NotADirectoryError`` catch the SDK's errors either way."""
    with pytest.raises(builtins.IsADirectoryError):
        raise create_error(ApiError.IS_A_DIRECTORY, 409, "'a' is a folder.")
    with pytest.raises(builtins.NotADirectoryError):
        raise create_error(ApiError.NOT_A_DIRECTORY, 409, "'a/b.txt' is a file.")
    error = create_error(ApiError.IS_A_DIRECTORY, 409, "'a' is a folder.")
    assert isinstance(error, PepperXError) and str(error) == "IsADirectory (409): 'a' is a folder."


def test_invalid_key_context() -> None:
    """``key``, ``reason``, and ``part`` come from the Context, in any case; an unknown reason stays its string."""
    body = FIXTURE["Errors"][0]["Body"]
    typed = create_error(ApiError.INVALID_KEY, 400, "x", json.dumps(body))
    assert isinstance(typed, InvalidKeyError)
    assert (typed.key, typed.reason, typed.part) == ("logs//a.txt", InvalidKeyReason.EMPTY_PART, "")
    lower = InvalidKeyError(ApiError.INVALID_KEY, 400, "x", '{"context":{"key":"a/b","reason":"longpart","part":"b"}}')
    assert (lower.key, lower.reason, lower.part) == ("a/b", InvalidKeyReason.LONG_PART, "b")
    unknown = InvalidKeyError(ApiError.INVALID_KEY, 400, "x", '{"Context":{"Key":"a","Reason":"SomethingNew"}}')
    assert (unknown.reason, unknown.part) == ("SomethingNew", None)
    for raw in ('{"Error":"InvalidKey"}', "not json", None):
        bare = InvalidKeyError(ApiError.INVALID_KEY, 400, "x", raw)
        assert (bare.key, bare.reason, bare.part) == (None, None, None)


# -------------------------------------------------------------------------------------------- live

requires_node = pytest.mark.skipif(live_skip_reason() is not None, reason=str(live_skip_reason()))


@pytest.fixture
def client() -> Iterator[PepperXClient]:
    with new_live_client() as live:
        yield live


@requires_node
def test_live_key_renames(client: PepperXClient) -> None:
    """Enumerate, every page, and CSV agree."""
    page = client.enumerate_key_renames(KeyRenameQuery(max_results=10))
    assert page.success
    every = list(client.iterate_key_renames(KeyRenameQuery(max_results=100)))
    assert len(every) >= len(page.objects)
    assert client.export_key_renames_csv().startswith(KEY_RENAMES_CSV_HEADER)
    assert client.enumerate_key_renames(KeyRenameQuery(container="sdk-no-such-container")).objects == []
