"""Exceptions raised by the PepperX client."""

from __future__ import annotations

import re
from typing import Dict, Optional, Type

from .models import ApiError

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
        body: Optional[str] = None,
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
    """Restarting a Memory-mode node discards its data and needs ``confirm_data_loss=True`` (409)."""


class InvalidValueEnvelopeError(PepperXError):
    """A value envelope was malformed (400). ``json_path`` locates the problem, for example
    ``$.Value[0].Score``, or is None when the server named no path."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: Optional[str] = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        match = _JSON_PATH.search(message or "")
        self.json_path: Optional[str] = match.group(1) if match else None


class CommandError(PepperXError):
    """A command failed with a Redis error (400). ``redis_message`` is the Redis text verbatim, for
    example ``WRONGTYPE Operation against a key holding the wrong kind of value``."""

    def __init__(
        self,
        error_type: ApiError,
        status_code: int,
        message: str,
        body: Optional[str] = None,
    ) -> None:
        super().__init__(error_type, status_code, message, body)
        self.redis_message = message


class CommandNotAllowedError(PepperXError):
    """The command cannot run on the command interface: blocking, pub/sub, connection, server, or
    transaction-control commands run only over RESP (400)."""


_ERROR_TYPES: Dict[ApiError, Type[PepperXError]] = {
    ApiError.INSUFFICIENT_STORAGE: InsufficientStorageError,
    ApiError.NOT_SUPPORTED_IN_MODE: NotSupportedInModeError,
    ApiError.DATA_LOSS_CONFIRMATION_REQUIRED: DataLossConfirmationRequiredError,
    ApiError.INVALID_VALUE_ENVELOPE: InvalidValueEnvelopeError,
    ApiError.COMMAND_ERROR: CommandError,
    ApiError.COMMAND_NOT_ALLOWED: CommandNotAllowedError,
}


def create_error(
    error_type: ApiError,
    status_code: int,
    message: str,
    body: Optional[str] = None,
) -> PepperXError:
    """Build the most specific :class:`PepperXError` subclass for a server classification."""
    cls = _ERROR_TYPES.get(error_type, PepperXError)
    return cls(error_type, status_code, message, body)
