"""Unit tests for error classification: PepperX's own codes, PepperX.Warden's codes, and the status fallback.

No node is needed: REST responses come from an ``httpx.MockTransport`` and WebSocket envelopes are passed to the
client's error check directly.
"""

from __future__ import annotations

from typing import Any

import httpx
import pytest

from pepperx import (
    WARDEN_ERROR_TYPES,
    ApiError,
    AsyncPepperXWebsocketClient,
    CommandError,
    PepperXClient,
    PepperXError,
    classify_error,
    create_error,
    error_type_for_status,
)


def rest_error(status: int, body: Any) -> PepperXError:
    """The error the REST client raises for one response."""

    def handler(request: httpx.Request) -> httpx.Response:
        if isinstance(body, (dict, list)):
            return httpx.Response(status, json=body)
        return httpx.Response(status, content=body.encode())

    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    try:
        with pytest.raises(PepperXError) as caught:
            client.enumerate_containers()
        return caught.value
    finally:
        client.close()


def ws_error(envelope: dict[str, Any]) -> PepperXError:
    """The error the WebSocket client raises for one response envelope."""
    with pytest.raises(PepperXError) as caught:
        AsyncPepperXWebsocketClient._raise(envelope)
    return caught.value


def test_classify_keeps_pepperx_codes() -> None:
    assert classify_error("CommandError", 400) == ApiError.COMMAND_ERROR
    assert classify_error("NotSupportedInMode", 409) == ApiError.NOT_SUPPORTED_IN_MODE
    assert classify_error("InternalError", 500) == ApiError.INTERNAL_ERROR
    assert classify_error("NotAuthorized", 401) == ApiError.NOT_AUTHORIZED


@pytest.mark.parametrize(
    "code, status, expected",
    [
        ("AuthenticationFailed", 401, ApiError.NOT_AUTHORIZED),
        ("Unauthorized", 401, ApiError.NOT_AUTHORIZED),
        ("AuthorizationDenied", 403, ApiError.FORBIDDEN),
        ("AuthorizationDenied", 401, ApiError.NOT_AUTHORIZED),
        ("AuthorizationFailed", 403, ApiError.FORBIDDEN),
        ("TenantRequired", 400, ApiError.BAD_REQUEST),
        ("TenantConflict", 400, ApiError.BAD_REQUEST),
        ("ConfirmationRequired", 400, ApiError.BAD_REQUEST),
        ("TooManyContainers", 400, ApiError.BAD_REQUEST),
        ("LengthRequired", 411, ApiError.BAD_REQUEST),
        ("UpgradeRequired", 426, ApiError.BAD_REQUEST),
        ("BackendContainerNotFound", 404, ApiError.NOT_FOUND),
        ("Protected", 409, ApiError.CONFLICT),
        ("BuiltIn", 409, ApiError.CONFLICT),
        ("TenantHasContainers", 409, ApiError.CONFLICT),
        ("IndexInUse", 409, ApiError.CONFLICT),
        ("PayloadTooLarge", 413, ApiError.TOO_LARGE),
        ("TenantNukeIncomplete", 503, ApiError.INTERNAL_ERROR),
        ("BackendUnavailable", 503, ApiError.INTERNAL_ERROR),
        ("BadGateway", 502, ApiError.INTERNAL_ERROR),
    ],
)
def test_classify_maps_warden_codes(code: str, status: int, expected: ApiError) -> None:
    assert classify_error(code, status) == expected


def test_classify_falls_back_to_the_status() -> None:
    statuses = [400, 401, 403, 404, 409, 413, 429, 501, 500, 503, 418]
    assert [classify_error("SomethingNew", s) for s in statuses] == [
        ApiError.BAD_REQUEST,
        ApiError.NOT_AUTHORIZED,
        ApiError.FORBIDDEN,
        ApiError.NOT_FOUND,
        ApiError.CONFLICT,
        ApiError.TOO_LARGE,
        ApiError.TOO_MANY_REQUESTS,
        ApiError.NOT_IMPLEMENTED,
        ApiError.INTERNAL_ERROR,
        ApiError.INTERNAL_ERROR,
        ApiError.INTERNAL_ERROR,
    ]
    assert classify_error(None, 401) == ApiError.NOT_AUTHORIZED
    assert classify_error("", 404) == ApiError.NOT_FOUND
    assert classify_error(42, 403) == ApiError.FORBIDDEN
    assert [error_type_for_status(s) for s in statuses] == [classify_error(None, s) for s in statuses]
    assert "AuthenticationFailed" in WARDEN_ERROR_TYPES


def test_create_error_still_picks_subclasses() -> None:
    error = create_error(classify_error("CommandError", 400), 400, "WRONGTYPE x")
    assert isinstance(error, CommandError)


def test_rest_classifies_warden_errors() -> None:
    bad = rest_error(401, {"error": "AuthenticationFailed", "message": "Authentication failed.", "requestId": "r1"})
    assert (bad.error_type, bad.status_code, bad.message) == (ApiError.NOT_AUTHORIZED, 401, "Authentication failed.")
    denied = rest_error(403, {"error": "AuthorizationDenied", "message": "The request is not permitted."})
    assert denied.error_type == ApiError.FORBIDDEN
    anonymous = rest_error(401, {"error": "AuthorizationDenied", "message": "The request is not permitted."})
    assert anonymous.error_type == ApiError.NOT_AUTHORIZED
    assert rest_error(400, {"error": "TenantRequired", "message": "x"}).error_type == ApiError.BAD_REQUEST


def test_rest_keeps_pepperx_errors_and_falls_back_to_the_status() -> None:
    mode = rest_error(409, {"Error": "NotSupportedInMode", "Message": "No backups in Memory mode."})
    assert mode.error_type == ApiError.NOT_SUPPORTED_IN_MODE
    assert rest_error(403, {"error": "SomethingNew", "message": "x"}).error_type == ApiError.FORBIDDEN
    assert rest_error(401, "").error_type == ApiError.NOT_AUTHORIZED
    assert rest_error(429, "not json").error_type == ApiError.TOO_MANY_REQUESTS
    assert rest_error(500, "").error_type == ApiError.INTERNAL_ERROR


def test_websocket_classifies_warden_envelopes() -> None:
    def envelope(code: str, status: int) -> dict[str, Any]:
        return {
            "RequestId": "r1",
            "Type": "Response",
            "Success": False,
            "StatusCode": status,
            "Error": {"Error": code, "Message": "The request is not permitted.", "StatusCode": status},
        }

    denied = ws_error(envelope("AuthorizationDenied", 403))
    assert (denied.error_type, denied.status_code) == (ApiError.FORBIDDEN, 403)
    assert ws_error(envelope("AuthorizationDenied", 401)).error_type == ApiError.NOT_AUTHORIZED
    assert ws_error(envelope("SomethingNew", 404)).error_type == ApiError.NOT_FOUND
    assert ws_error(envelope("CommandError", 400)).error_type == ApiError.COMMAND_ERROR
    assert ws_error({"Success": False, "StatusCode": 429}).error_type == ApiError.TOO_MANY_REQUESTS
