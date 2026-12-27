"""Exceptions raised by the PepperX client."""

from __future__ import annotations

import builtins
import json
import re
from collections.abc import Mapping
from enum import Enum
from typing import TYPE_CHECKING, Any

from .models import ApiError, CloneRecord, FailureDomainLevel, FileLockHolder, InvalidKeyReason, _parse_lenient

if TYPE_CHECKING:
    from .warden_models import WardenTenantNukeResult

_JSON_PATH = re.compile(r"\(at (\$[^)]*)\)\s*$")


class PepperXError(Exception):
    """Raised when a PepperX server returns an error response.

    Carries the server's typed classification and status code so callers can branch on values
    rather than parsing message text. The new classifications raise the subclasses below, which all
    derive from this class, so existing ``except PepperXError`` handlers still catch them.
    """

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(message)
        self.error_type = error_type
        self.status_code = status_code
        self.message = message
        self.body = body

    def __str__(self) -> str:
        return f"{self.error_type.value} ({self.status_code}): {self.message}"


class InsufficientStorageError(PepperXError):
    """A Memory-mode node reached its memory limit and nothing could be evicted (507)."""


class NotSupportedInModeError(PepperXError):
    """The operation is not available in the node's mode (409): backups or rehydrate in Memory mode,
    or changing memory settings (``PUT /v1.0/admin/memory``) on a Durable node. Reading memory
    statistics or top keys on a Durable node does not raise; the reply has ``applicable`` False."""


class DataLossConfirmationRequiredError(PepperXError):
    """The call would lose data and was not confirmed (409): restarting a Memory-mode node or retiring a storage node or
    volume needs ``confirm_data_loss=True``, and purging files needs ``confirm=True``. Nothing was done."""


class InvalidValueEnvelopeError(PepperXError):
    """A value envelope was malformed (400). ``json_path`` locates the problem, for example
    ``$.Value[0].Score``, or is None when the server named no path."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        match = _JSON_PATH.search(message or "")
        self.json_path: str | None = match.group(1) if match else None


class CommandError(PepperXError):
    """A command failed with a Redis error (400). ``redis_message`` is the Redis text verbatim, for
    example ``WRONGTYPE Operation against a key holding the wrong kind of value``."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        self.redis_message = message

    @property
    def error_code(self) -> str:
        """The Redis error code: the first word of the message, for example ``WRONGTYPE`` or ``ERR``."""
        return (self.message or "").split(" ", 1)[0]

    @property
    def is_no_script(self) -> bool:
        """Whether the node does not know the script of an ``EVALSHA``, so nothing ran and the source must be sent."""
        return (self.message or "").startswith("NOSCRIPT No matching script")


class CommandNotAllowedError(PepperXError):
    """The command cannot run on the command interface (400): blocking, pub/sub, connection, server, and
    transaction-control commands, ``SCRIPT``, and ``FUNCTION`` run only over RESP. Scripts and functions are refused
    unless the node's setting ``Resp.Scripting.AllowOnCommandInterface`` is on."""


class InvalidVersioningTransitionError(PepperXError):
    """A versioned container cannot return to ``Unversioned`` (400): it can only be ``Enabled`` or
    ``Suspended``."""


class NoSuchVersionError(PepperXError):
    """The key has no version with the given version ID (404)."""


class MethodNotAllowedError(PepperXError):
    """The version ID names a delete marker, which has no content to read or restore (405). The REST
    answer carries ``x-pepperx-delete-marker: true``."""


class PreconditionFailedError(PepperXError):
    """A condition did not hold (412 ``PreconditionFailed``): a write's ``if_none_match="*"`` found a current value
    or its ``if_match`` ETag did not match, or a read's ``if_match`` or ``if_unmodified_since`` failed. Nothing was
    written."""


class StorageUnavailableError(PepperXError):
    """Too few storage nodes answer to write, or to read, an object now (503). Retrying may work;
    :meth:`~pepperx.PepperXClient.storage_health` says what is wrong."""


class PolicyUnsatisfiableError(PepperXError):
    """The storage nodes that exist cannot hold a protection policy (409). Retrying does not help: add storage nodes, or
    change the policy. ``policy_name``, ``failure_domain_level``, ``required_domains``, and ``available_domains`` come
    from the ``Context`` of the error, and are None when the server sent none."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        try:
            payload = json.loads(body) if body else None
        except ValueError:
            payload = None
        found = payload.get("Context") if isinstance(payload, dict) else None
        context: dict[str, Any] = found if isinstance(found, dict) else {}
        level = context.get("FailureDomainLevel")
        self.policy_name: str | None = context.get("PolicyName")
        self.failure_domain_level: FailureDomainLevel | None = (
            FailureDomainLevel(level) if level in {member.value for member in FailureDomainLevel} else None
        )
        self.required_domains: int | None = context.get("RequiredDomains")
        self.available_domains: int | None = context.get("AvailableDomains")


class ConditionalWriteConflictError(PepperXError):
    """A conditional write lost a race (409 ``Conflict``): its ``if_match`` or ``if_none_match`` held when the server
    checked it, but another write or delete of the key committed before this one did. Nothing was written; read the
    key again and retry. A 409 on an unconditional or ``no_overwrite`` write stays a plain :class:`PepperXError`."""


class CloneFailedError(PepperXError):
    """A clone's copy ended ``FAILED`` (``CLONE_FAILED``): raised by ``wait_for_clone``, or when the server answers a
    clone with ``wait=True`` with 409 ``CloneFailed``. The clone container holds a partial copy; delete it and clone
    again. ``clone`` is the :class:`~pepperx.CloneRecord` (from the error's ``Context.Clone`` for a server error), or
    None when the server sent none."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
        clone: CloneRecord | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        if clone is None:
            try:
                payload = json.loads(body) if body else None
            except ValueError:
                payload = None
            context = payload.get("Context") if isinstance(payload, dict) else None
            wire = context.get("Clone") if isinstance(context, dict) else None
            clone = CloneRecord.from_wire(wire) if isinstance(wire, dict) else None
        self.clone: CloneRecord | None = clone

    @property
    def clone_error(self) -> str | None:
        """Why the copy failed, from the record, or None."""
        return self.clone.error if self.clone is not None else None

    @staticmethod
    def from_record(clone: CloneRecord) -> CloneFailedError:
        """The error for a clone record read in state ``FAILED``."""
        message = (
            f"The copy into clone '{clone.container_name}' failed"
            + (f": {clone.error.rstrip('.')}" if clone.error else "")
            + ". The container holds a partial copy; delete it and clone again."
        )
        return CloneFailedError(ApiError.CLONE_FAILED, 409, message, None, clone)


class InvalidKeyError(PepperXError):
    """The key cannot be a file path (400 ``InvalidKey``): an empty part, a leading ``/``, a ``.`` or ``..`` part, a NUL
    byte, a part over 255 bytes, a folder that is a file, or content under a key ending in ``/``. Every protocol refuses
    such a key at write. ``key``, ``reason``, and ``part`` come from the ``Context`` of the error and are None when the
    server sent none; a reason this SDK does not know stays its string."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        try:
            payload = json.loads(body) if body else None
        except ValueError:
            payload = None
        found = _get_ignoring_case(payload, "Context") if isinstance(payload, dict) else None
        context: dict[str, Any] = found if isinstance(found, dict) else {}
        key = _get_ignoring_case(context, "Key")
        part = _get_ignoring_case(context, "Part")
        self.key: str | None = key if isinstance(key, str) else None
        self.reason: InvalidKeyReason | str | None = _parse_lenient(
            InvalidKeyReason, _get_ignoring_case(context, "Reason")
        )
        self.part: str | None = part if isinstance(part, str) else None


class AlreadyExistsError(PepperXError):
    """The name already exists in its folder (409 ``AlreadyExists``). Choose another name, or rename with ``replace``
    to rename over it."""


class NotADirectoryError(PepperXError, builtins.NotADirectoryError):
    """A path goes through a file as if it were a folder (409 ``NotADirectory``). It is also the built-in
    :class:`NotADirectoryError`, so ``except NotADirectoryError`` catches it either way."""


class IsADirectoryError(PepperXError, builtins.IsADirectoryError):
    """The path is a folder where a file was expected (409 ``IsADirectory``). It is also the built-in
    :class:`IsADirectoryError`, so ``except IsADirectoryError`` catches it either way."""


class NotAFileError(PepperXError):
    """The path is a structured value or a link where a file was expected (409 ``NotAFile``). Change a structured value
    over RESP or the value routes; resolve a link first."""


class RenameCycleError(PepperXError):
    """A folder cannot move into itself or one of its descendants (409 ``RenameCycle``)."""


class NameCaseConflictError(PepperXError):
    """A case-insensitive container already holds a name that differs only in case (409 ``NameCaseConflict``). The
    container treats both as the same name; choose another."""


class StaleObjectError(PepperXError):
    """The object ID no longer names anything in the container (404 ``StaleObject``): it was removed, or removed and
    the name created again. Resolve the path again. ``object_id`` comes from the error's ``Context``, or is None."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        found = _context(body).get("ObjectId")
        self.object_id: int | None = found if isinstance(found, int) else None


class LockConflictError(PepperXError):
    """A file client holds an overlapping byte-range lock (409 ``LockConflict``). Retry after the lock is released.
    ``holder`` is the lock's holder from the error's ``Context.Holder``, or None when the server sent none."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        found = _get_ignoring_case(_context(body), "Holder")
        self.holder: FileLockHolder | None = FileLockHolder.from_wire(found) if isinstance(found, dict) else None


class ShareModeConflictError(PepperXError):
    """A file client holds the name open with a share mode that refuses the operation (409 ``ShareModeConflict``).
    Retry after it is closed."""


class TooManyLinksError(PepperXError):
    """The file already has the most names it can have (409 ``TooManyLinks``, ``Files.MaxLinkCount``)."""


class WriteBufferFullError(PepperXError):
    """The controller's write-back buffer is full (503 ``WriteBufferFull``); writes are draining to storage, so retry.
    ``retry_after`` is the ``Retry-After`` header in seconds, or None when the answer had none."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: str | None = None,
        retry_after: float | None = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        self.retry_after: float | None = retry_after


def _context(body: str | None) -> dict[str, Any]:
    """The ``Context`` object of an error body, or an empty dict."""
    try:
        payload = json.loads(body) if body else None
    except ValueError:
        return {}
    found = _get_ignoring_case(payload, "Context") if isinstance(payload, dict) else None
    return found if isinstance(found, dict) else {}


def _get_ignoring_case(data: dict[str, Any], name: str) -> Any:
    """The value of ``name`` in ``data``, matching the name in any case; None when absent."""
    if name in data:
        return data[name]
    lowered = name.lower()
    for found, value in data.items():
        if isinstance(found, str) and found.lower() == lowered:
            return value
    return None


class CloneWaitTimeoutError(TimeoutError):
    """``wait_for_clone`` gave up: the clone was still copying when the timeout passed. Only the wait ended; the copy
    keeps running on the server. Wait again, or read progress with ``read_clone``. ``container`` is the clone,
    ``clone`` the last record read, and ``timeout_seconds`` how long the wait lasted."""

    def __init__(self, container: str, clone: CloneRecord, timeout_seconds: float) -> None:
        state = clone.state.value if isinstance(clone.state, Enum) else clone.state
        super().__init__(
            f"Clone '{container}' is still {state} ({clone.percent_complete:g}% complete) after {timeout_seconds:g} s; "
            "the copy keeps running on the server."
        )
        self.container = container
        self.clone = clone
        self.timeout_seconds = timeout_seconds


_ERROR_TYPES: dict[ApiError, type[PepperXError]] = {
    ApiError.INSUFFICIENT_STORAGE: InsufficientStorageError,
    ApiError.NOT_SUPPORTED_IN_MODE: NotSupportedInModeError,
    ApiError.DATA_LOSS_CONFIRMATION_REQUIRED: DataLossConfirmationRequiredError,
    ApiError.INVALID_VALUE_ENVELOPE: InvalidValueEnvelopeError,
    ApiError.COMMAND_ERROR: CommandError,
    ApiError.COMMAND_NOT_ALLOWED: CommandNotAllowedError,
    ApiError.INVALID_VERSIONING_TRANSITION: InvalidVersioningTransitionError,
    ApiError.NO_SUCH_VERSION: NoSuchVersionError,
    ApiError.METHOD_NOT_ALLOWED: MethodNotAllowedError,
    ApiError.PRECONDITION_FAILED: PreconditionFailedError,
    ApiError.STORAGE_UNAVAILABLE: StorageUnavailableError,
    ApiError.POLICY_UNSATISFIABLE: PolicyUnsatisfiableError,
    ApiError.CLONE_FAILED: CloneFailedError,
    ApiError.INVALID_KEY: InvalidKeyError,
    ApiError.ALREADY_EXISTS: AlreadyExistsError,
    ApiError.NOT_A_DIRECTORY: NotADirectoryError,
    ApiError.IS_A_DIRECTORY: IsADirectoryError,
    ApiError.NOT_A_FILE: NotAFileError,
    ApiError.RENAME_CYCLE: RenameCycleError,
    ApiError.NAME_CASE_CONFLICT: NameCaseConflictError,
    ApiError.STALE_OBJECT: StaleObjectError,
    ApiError.LOCK_CONFLICT: LockConflictError,
    ApiError.SHARE_MODE_CONFLICT: ShareModeConflictError,
    ApiError.TOO_MANY_LINKS: TooManyLinksError,
    ApiError.WRITE_BUFFER_FULL: WriteBufferFullError,
}


def create_error(
    error_type: ApiError,
    status_code: int,
    message: str,
    body: str | None = None,
) -> PepperXError:
    """Build the most specific :class:`PepperXError` subclass for a server classification."""
    cls = _ERROR_TYPES.get(error_type, PepperXError)
    return cls(error_type, status_code, message, body)


_STATUS_TYPES: dict[int, ApiError] = {
    400: ApiError.BAD_REQUEST,
    401: ApiError.NOT_AUTHORIZED,
    403: ApiError.FORBIDDEN,
    404: ApiError.NOT_FOUND,
    405: ApiError.METHOD_NOT_ALLOWED,
    409: ApiError.CONFLICT,
    412: ApiError.PRECONDITION_FAILED,
    413: ApiError.TOO_LARGE,
    429: ApiError.TOO_MANY_REQUESTS,
    501: ApiError.NOT_IMPLEMENTED,
}


def error_type_for_status(status_code: int) -> ApiError:
    """The :class:`ApiError` classification for an HTTP status (``INTERNAL_ERROR`` when none fits)."""
    return _STATUS_TYPES.get(status_code, ApiError.INTERNAL_ERROR)


WARDEN_ERROR_TYPES: Mapping[str, ApiError] = {
    "AuthenticationFailed": ApiError.NOT_AUTHORIZED,
    "Unauthorized": ApiError.NOT_AUTHORIZED,
    "AuthorizationDenied": ApiError.FORBIDDEN,
    "AuthorizationFailed": ApiError.FORBIDDEN,
    "ConfirmationRequired": ApiError.BAD_REQUEST,
    "InvalidSettings": ApiError.BAD_REQUEST,
    "InvalidName": ApiError.BAD_REQUEST,
    "ReservedName": ApiError.BAD_REQUEST,
    "IndexOutOfRange": ApiError.BAD_REQUEST,
    "TenantRequired": ApiError.BAD_REQUEST,
    "TenantConflict": ApiError.BAD_REQUEST,
    "TooManyContainers": ApiError.BAD_REQUEST,
    "LengthRequired": ApiError.BAD_REQUEST,
    "UpgradeRequired": ApiError.BAD_REQUEST,
    "BackendContainerNotFound": ApiError.NOT_FOUND,
    "Protected": ApiError.CONFLICT,
    "BuiltIn": ApiError.CONFLICT,
    "TenantHasContainers": ApiError.CONFLICT,
    "IndexInUse": ApiError.CONFLICT,
    "PayloadTooLarge": ApiError.TOO_LARGE,
    "TenantNukeIncomplete": ApiError.INTERNAL_ERROR,
    "BackendUnavailable": ApiError.INTERNAL_ERROR,
    "Unavailable": ApiError.INTERNAL_ERROR,
    "BadGateway": ApiError.INTERNAL_ERROR,
    "Cancelled": ApiError.INTERNAL_ERROR,
}
"""PepperX.Warden's error codes and the classification each one gets.

Warden answers with these in ``error`` (REST data port and management port) or ``Error.Error`` (WebSocket data
port) when it refuses a request before it reaches a node. Codes PepperX shares (``BadRequest``, ``NotFound``,
``Conflict``, ``Forbidden``, ``NotAuthorized``, ``TooManyRequests``, ``InternalError``) are classified as themselves.
``AuthorizationDenied`` and ``AuthorizationFailed`` are ``NOT_AUTHORIZED`` when the status is 401 (a request with no
credentials) and ``FORBIDDEN`` otherwise.
"""

_KNOWN_CODES = frozenset(member.value for member in ApiError)


def classify_error(code: Any, status_code: int) -> ApiError:
    """Classify an error from its code and HTTP status.

    A PepperX classification is kept, a Warden code is mapped with :data:`WARDEN_ERROR_TYPES`, and a missing or
    unknown code falls back to :func:`error_type_for_status`.
    """
    if isinstance(code, str) and code:
        if code in _KNOWN_CODES:
            return ApiError(code)
        mapped = WARDEN_ERROR_TYPES.get(code)
        if mapped is not None:
            if mapped is ApiError.FORBIDDEN and status_code == 401:
                return ApiError.NOT_AUTHORIZED
            return mapped
    return error_type_for_status(status_code)


class WardenError(PepperXError):
    """Raised when PepperX.Warden's management API returns an error.

    ``code`` is Warden's stable error string (for example ``AuthorizationDenied``, ``Protected``, or
    ``ConfirmationRequired``); ``error_type`` is derived from the status code (403 is ``FORBIDDEN``). ``details`` is
    the raw ``details`` JSON, when the server sent one.
    """

    def __init__(
        self,
        status_code: int,
        code: str,
        message: str,
        request_id: str | None = None,
        trace_id: str | None = None,
        details: Any = None,
        body: str | None = None,
    ) -> None:
        super().__init__(error_type_for_status(status_code), status_code, message, body)
        self.code = code
        self.request_id = request_id
        self.trace_id = trace_id
        self.details = details

    def __str__(self) -> str:
        return f"{self.code} ({self.status_code}): {self.message}"

    @property
    def field_errors(self) -> dict[str, str]:
        """For ``InvalidSettings`` (and any error whose ``details`` lists ``{field, message}`` entries), each refused
        field's full name (for example ``DataPlane.S3Protocol.BaseDomains``) and why; empty otherwise."""
        if not isinstance(self.details, list):
            return {}
        errors: dict[str, str] = {}
        for entry in self.details:
            if isinstance(entry, Mapping):
                name = entry.get("field") or entry.get("Field")
                if isinstance(name, str) and name:
                    errors[name] = str(entry.get("message") or entry.get("Message") or "")
        return errors

    @property
    def nuke_result(self) -> WardenTenantNukeResult | None:
        """For ``TenantNukeIncomplete``, the partial :class:`~pepperx.WardenTenantNukeResult`; otherwise None."""
        if self.code != "TenantNukeIncomplete" or not isinstance(self.details, Mapping):
            return None
        from .warden_models import WardenTenantNukeResult

        return WardenTenantNukeResult.from_wire(self.details)
