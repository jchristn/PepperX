"""Typed REST clients for PepperX.

Two clients are provided with the same surface: :class:`PepperXClient` (synchronous) and
:class:`AsyncPepperXClient`. PepperX is unauthenticated by design, so a bare node needs no
credentials; pass ``auth`` (see :class:`~pepperx.auth.PepperXAuth`) to reach PepperX through PepperX.Warden.
"""

from __future__ import annotations

import base64
import binascii
import email.utils
import json
import re
from collections.abc import AsyncIterator, Iterable, Iterator, Mapping, Sequence
from dataclasses import dataclass
from datetime import datetime, timezone
from typing import Any, Callable, TypeVar
from urllib.parse import quote, urlencode

import httpx

from .analytics import AnalyticsRestMethods, AsyncAnalyticsRestMethods
from .auth import (
    DETAILS_PATH,
    REFRESH_PATH,
    TOKEN_PATH,
    WHOAMI_PATH,
    AuthLike,
    PepperXAuth,
    TokenDetails,
    TokenResult,
    build_auth,
    parse_token_response,
    token_issue_request,
)
from .datatypes import DataTypeCommands
from .errors import (
    CommandError,
    ConditionalWriteConflictError,
    PepperXError,
    WriteBufferFullError,
    classify_error,
    create_error,
    error_type_for_status,
)
from .file_holds import AsyncFileHoldMethods, FileHoldMethods
from .files import (
    AsyncFileMethods,
    FileMethods,
    _FileRequest,
    _FileResponse,
    entries_body,
    rest_read_payload,
    zip_path,
)
from .key_renames import AsyncKeyRenameMethods, KeyRenameMethods
from .keys import KeyLike, key_query, key_text, key_to_bytes
from .models import (
    _SETTINGS_UPDATE_FIELDS,
    ApiError,
    Backup,
    BackupCreateRequest,
    BackupRestoreRequest,
    BackupRestoreResult,
    ClusterSettings,
    Container,
    ContainerRetention,
    EnumerationQuery,
    EnumerationResult,
    ExpiryCondition,
    FileAttributes,
    FileEntryReference,
    HealthInfo,
    MemoryStatistics,
    MemoryUpdateRequest,
    Node,
    ObjectDeleteResult,
    ObjectExpiryResult,
    ObjectMetadata,
    ObjectReadResult,
    ObjectVersion,
    ObjectVersionPage,
    ObjectVersionQuery,
    ObjectWriteResult,
    RestoreVersionResult,
    ServerMode,
    ServerSettings,
    SettingsUpdateRequest,
    Statistics,
    TopKeysResponse,
    UpdateExpiryRequest,
    ValueType,
    VersioningState,
    _parse_optional_datetime,
    format_expiry,
    update_metadata_to_wire,
)
from .nfs_exports import AsyncNfsExportMethods, NfsExportMethods
from .smb import AsyncSmbMethods, SmbMethods
from .snapshot_files import AsyncSnapshotFileMethods, SnapshotFileMethods
from .snapshots import AsyncSnapshotMethods, SnapshotMethods, snapshot_object_path
from .storage import AsyncStorageMethods, StorageMethods, _StorageRequest
from .values import (
    VALUE_CONTENT_TYPE,
    Argument,
    CommandReply,
    CommandRequest,
    SearchIndexInfo,
    TransactionRequest,
    TransactionResult,
    ValueEnvelope,
    ValueReadResult,
)

E = TypeVar("E", bound=ValueEnvelope)
R = TypeVar("R")

_DEFAULT_TIMEOUT = 100.0


def _version_query(version_id: str | None) -> str:
    """The ``&versionId=`` suffix that addresses one version, or nothing for the current version."""
    return "" if version_id is None else "&versionId=" + quote(version_id, safe="")


def _object_path(container: str, key: KeyLike, version_id: str | None = None) -> str:
    """Build the single-object path, addressing the key with ``?key=`` (text, percent-encoded) or
    ``?keyBase64=`` (a key that is not valid UTF-8), and a version with ``&versionId=``."""
    return f"/v1.0/containers/{quote(container, safe='')}/object?{key_query(key)}{_version_query(version_id)}"


def _object_metadata_path(container: str, key: KeyLike, version_id: str | None = None) -> str:
    """Build the object-metadata path."""
    return f"/v1.0/containers/{quote(container, safe='')}/object/metadata?{key_query(key)}{_version_query(version_id)}"


def _restore_path(container: str, key: KeyLike, version_id: str) -> str:
    """Build the version-restore path."""
    return f"/v1.0/containers/{quote(container, safe='')}/object/restore?{key_query(key)}{_version_query(version_id)}"


def _container_path(name: str, suffix: str = "") -> str:
    """Build a container path, optionally with a sub-resource such as ``/versioning``."""
    return f"/v1.0/containers/{quote(name, safe='')}{suffix}"


def _versioning_body(state: VersioningState | str) -> dict[str, Any]:
    """The body of ``PUT .../versioning``."""
    return {"State": state.value if isinstance(state, VersioningState) else str(state)}


def _version_matches(version: ObjectVersion, key: KeyLike) -> bool:
    """True when a listed version belongs to exactly this key."""
    return version.key_bytes == key_to_bytes(key)


def _key_versions_query(key: KeyLike) -> ObjectVersionQuery:
    """The listing query that finds one key's versions: the key as prefix (text keys), filtered exactly after."""
    return ObjectVersionQuery(prefix=key_text(key))


def _absent(response: httpx.Response) -> bool:
    """True for a 404 that means "no such object" (``NotFound``), not an unknown version (``NoSuchVersion``,
    which raises :class:`~pepperx.NoSuchVersionError`)."""
    if response.status_code != 404:
        return False
    try:
        payload = response.json()
    except ValueError:
        return True
    code = payload.get("Error") if isinstance(payload, dict) else None
    return code != ApiError.NO_SUCH_VERSION.value


def _object_expiry_path(container: str, key: KeyLike) -> str:
    """Build the object-expiry path."""
    return f"/v1.0/containers/{quote(container, safe='')}/object/expiry?{key_query(key)}"


def _index_path(container: str, name: str) -> str:
    """Build the path of one search index (the REST view of ``FT.INFO``)."""
    return f"/v1.0/containers/{quote(container, safe='')}/indexes/{quote(name, safe='')}"


def _cluster_setting_path(name: str) -> str:
    """Build the route that releases a setting of the cluster, from its server name or its field name."""
    if not name:
        raise ValueError("name is required")
    return f"/v1.0/admin/settings/cluster/{quote(_SETTINGS_UPDATE_FIELDS.get(name, name), safe='')}"


def _container_create_body(
    name: str,
    tags: dict[str, str] | None,
    default_ttl_seconds: int | None,
    protection_policy_id: str | None = None,
    volatile: bool = False,
) -> dict[str, Any]:
    """Build the container-create request body."""
    body: dict[str, Any] = {"Name": name}
    if tags:
        body["Tags"] = tags
    if default_ttl_seconds is not None:
        body["DefaultTtlSeconds"] = default_ttl_seconds
    if protection_policy_id is not None:
        body["ProtectionPolicyId"] = protection_policy_id
    if volatile:
        body["Volatile"] = True
    return body


def _write_headers(
    content_type: str | None,
    labels: list[str] | None,
    tags: dict[str, str] | None,
    metadata_object: Any | None,
    ttl_seconds: int | None = None,
    expires_utc: datetime | str | None = None,
    no_expiry: bool = False,
) -> dict[str, str]:
    """Build the x-pepperx-* headers that carry metadata and expiry alongside a raw payload."""
    headers: dict[str, str] = {}
    headers["Content-Type"] = content_type or "application/octet-stream"
    if labels:
        headers["x-pepperx-labels"] = ",".join(labels)
    if tags:
        headers["x-pepperx-tags"] = urlencode(tags)
    if metadata_object is not None:
        encoded = json.dumps(metadata_object).encode("utf-8")
        headers["x-pepperx-object"] = base64.b64encode(encoded).decode("ascii")
    if ttl_seconds is not None:
        headers["x-pepperx-ttl-seconds"] = str(ttl_seconds)
    if expires_utc is not None:
        headers["x-pepperx-expires-utc"] = format_expiry(expires_utc)
    if no_expiry:
        headers["x-pepperx-no-expiry"] = "true"
    return headers


_USER_METADATA_PREFIX = "x-pepperx-user-"

_ENCODED_WORD = re.compile(r"=\?([^?*]+)(?:\*[^?]*)?\?([BbQq])\?([^?]*)\?=")
_RFC2047_CHARSETS = {"utf-8": "utf-8", "us-ascii": "ascii", "iso-8859-1": "latin-1"}


def _decode_q(encoded: str) -> bytes | None:
    """The bytes of an RFC 2047 ``Q`` encoded word's text, or None when it is malformed."""
    raw = bytearray()
    i = 0
    while i < len(encoded):
        ch = encoded[i]
        if ch == "_":
            raw.append(0x20)
        elif ch == "=":
            pair = encoded[i + 1 : i + 3]
            if len(pair) != 2 or not all(c in "0123456789abcdefABCDEF" for c in pair):
                return None
            raw.append(int(pair, 16))
            i += 2
        elif " " < ch < "\x7f":
            raw.append(ord(ch))
        else:
            return None
        i += 1
    return bytes(raw)


def _decode_rfc2047(value: str) -> str:
    """The text of a header value that is wholly RFC 2047 encoded words (``=?UTF-8?B?...?=`` or ``=?UTF-8?Q?...?=``, in
    UTF-8, US-ASCII, or ISO-8859-1, separated by whitespace), as a REST read sends a user metadata value that is not
    printable US-ASCII. Any other value, including a malformed one, is returned unchanged."""
    text = value.strip()
    if not (text.startswith("=?") and text.endswith("?=")):
        return value
    out: list[str] = []
    position = 0
    while position < len(text):
        if position > 0:
            start = position
            while position < len(text) and text[position] in " \t":
                position += 1
            if position == start or position >= len(text):
                return value
        match = _ENCODED_WORD.match(text, position)
        if match is None:
            return value
        codec = _RFC2047_CHARSETS.get(match.group(1).lower())
        if codec is None:
            return value
        try:
            if match.group(2).upper() == "B":
                raw: bytes | None = base64.b64decode(match.group(3), validate=True)
            else:
                raw = _decode_q(match.group(3))
            if raw is None:
                return value
            out.append(raw.decode(codec))
        except (binascii.Error, ValueError):
            return value
        position = match.end()
    return "".join(out)


def _header_safe(text: str) -> bool:
    """True when ``text`` can travel as an HTTP header value: printable US-ASCII (0x20 to 0x7E) or tab."""
    return all(ch == "\t" or " " <= ch <= "~" for ch in text)


@dataclass
class _ObjectAttributes:
    """A string's user metadata and content headers, as one write carries them."""

    user_metadata: Mapping[str, str] | None = None
    content_disposition: str | None = None
    content_encoding: str | None = None
    content_language: str | None = None
    cache_control: str | None = None
    expires_header: str | None = None

    def _content(self) -> list[tuple[str, str, str | None]]:
        return [
            ("Content-Disposition", "ContentDisposition", self.content_disposition),
            ("Content-Encoding", "ContentEncoding", self.content_encoding),
            ("Content-Language", "ContentLanguage", self.content_language),
            ("Cache-Control", "CacheControl", self.cache_control),
            ("Expires", "ExpiresHeader", self.expires_header),
        ]

    def header_safe(self) -> bool:
        """True when every name and value can travel as a raw ``PUT`` header."""
        texts = [value for _, _, value in self._content() if value is not None]
        for name, value in (self.user_metadata or {}).items():
            texts += [name, value]
        return all(_header_safe(text) for text in texts)

    def headers(self) -> dict[str, str]:
        """The raw ``PUT`` headers: the content headers and one ``x-pepperx-user-<name>`` per entry."""
        headers = {header: value for header, _, value in self._content() if value is not None}
        for name, value in (self.user_metadata or {}).items():
            headers[_USER_METADATA_PREFIX + name] = value
        return headers

    def fields(self) -> dict[str, Any]:
        """The JSON ``POST /object`` fields."""
        body: dict[str, Any] = {name: value for _, name, value in self._content() if value is not None}
        if self.user_metadata:
            body["UserMetadata"] = dict(self.user_metadata)
        return body


def _condition_headers(no_overwrite: bool, if_match: str | None, if_none_match: str | None) -> dict[str, str]:
    """Validate a write's conditions and build their headers.

    ``if_none_match`` accepts only ``"*"`` (the server answers ``501`` for an ETag, so the SDK refuses it first), and
    ``no_overwrite`` cannot be combined with a condition (the server would ignore the condition).
    """
    if if_none_match is not None and if_none_match.strip() != "*":
        raise ValueError("if_none_match accepts only '*' on a write (create only); use if_match to compare an ETag.")
    if if_match is not None and not if_match.strip():
        raise ValueError("if_match must be an ETag or '*'.")
    if no_overwrite and (if_match is not None or if_none_match is not None):
        raise ValueError(
            "Pass no_overwrite or if_match/if_none_match, not both: with no_overwrite the server ignores conditions."
        )
    headers: dict[str, str] = {}
    if if_match is not None:
        headers["If-Match"] = if_match
    if if_none_match is not None:
        headers["If-None-Match"] = "*"
    return headers


def _build_write(
    path: str,
    data: bytes | Iterator[bytes],
    content_type: str | None,
    labels: list[str] | None,
    tags: dict[str, str] | None,
    metadata_object: Any | None,
    no_overwrite: bool,
    ttl_seconds: int | None,
    expires_utc: datetime | str | None,
    no_expiry: bool,
    attributes: _ObjectAttributes,
    if_match: str | None,
    if_none_match: str | None,
) -> tuple[str, str, dict[str, Any]]:
    """The method, path, and request arguments of an object write.

    The raw ``PUT`` carries the payload as the body and everything else in headers. When a user metadata entry or a
    content header is not printable US-ASCII, which a header cannot carry intact, the write becomes a JSON
    ``POST /object`` with the payload in base64 (an iterator is read into memory first) so the value survives.
    """
    conditions = _condition_headers(no_overwrite, if_match, if_none_match)
    if attributes.header_safe():
        if no_overwrite:
            path += "&nooverwrite=true"
        headers = _write_headers(content_type, labels, tags, metadata_object, ttl_seconds, expires_utc, no_expiry)
        headers.update(attributes.headers())
        headers.update(conditions)
        return "PUT", path, {"content": data, "headers": headers}
    payload = bytes(data) if isinstance(data, (bytes, bytearray, memoryview)) else b"".join(data)
    body: dict[str, Any] = {
        "ContentType": content_type or "application/octet-stream",
        "DataBase64": base64.b64encode(payload).decode("ascii"),
        "NoOverwrite": no_overwrite,
    }
    if labels:
        body["Labels"] = labels
    if tags:
        body["Tags"] = tags
    if metadata_object is not None:
        body["Object"] = metadata_object
    if ttl_seconds is not None:
        body["TtlSeconds"] = ttl_seconds
    if expires_utc is not None:
        body["ExpiresUtc"] = format_expiry(expires_utc)
    if no_expiry:
        body["NoExpiry"] = True
    body.update(attributes.fields())
    return "POST", path, {"json": body, "headers": conditions}


def _http_date(value: datetime) -> str:
    """Format an HTTP date (RFC 1123, GMT); a naive datetime is taken to be UTC."""
    if value.tzinfo is None:
        value = value.replace(tzinfo=timezone.utc)
    return email.utils.format_datetime(value.astimezone(timezone.utc), usegmt=True)


def _read_condition_headers(
    if_match: str | None,
    if_none_match: str | None,
    if_modified_since: datetime | None,
    if_unmodified_since: datetime | None,
) -> dict[str, str]:
    """The conditional read headers, sent as given (ETags with or without quotes, dates as HTTP dates)."""
    headers: dict[str, str] = {}
    if if_match is not None:
        headers["If-Match"] = if_match
    if if_none_match is not None:
        headers["If-None-Match"] = if_none_match
    if if_modified_since is not None:
        headers["If-Modified-Since"] = _http_date(if_modified_since)
    if if_unmodified_since is not None:
        headers["If-Unmodified-Since"] = _http_date(if_unmodified_since)
    return headers


def _raise_for_status(response: httpx.Response) -> None:
    """Translate an error response into a :class:`PepperXError`."""
    if response.is_success:
        return
    raise _error_for(response)


def _raise_for_write(response: httpx.Response, conditional: bool) -> None:
    """As :func:`_raise_for_status`, but a 409 on a conditional write is a lost race and raises
    :class:`~pepperx.ConditionalWriteConflictError`."""
    if response.is_success:
        return
    error = _error_for(response)
    if conditional and response.status_code == 409:
        raise ConditionalWriteConflictError(ApiError.CONFLICT, 409, error.message, error.body)
    raise error


def _error_for(response: httpx.Response) -> PepperXError:
    """The :class:`PepperXError` for an error response."""
    body = response.text
    error_type = error_type_for_status(response.status_code)
    message = f"Request failed with status {response.status_code}."

    if body:
        try:
            payload = json.loads(body)
            error_type = classify_error(payload.get("Error") or payload.get("error"), response.status_code)
            text = payload.get("Message") or payload.get("message")
            if text:
                message = text
        except (ValueError, AttributeError):
            pass

    error = create_error(error_type, response.status_code, message, body)
    if isinstance(error, WriteBufferFullError):
        error.retry_after = _retry_after(response.headers.get("Retry-After"))
    return error


def _file_arguments(request: _FileRequest) -> dict[str, Any]:
    """The httpx arguments of a filesystem request: a JSON body or raw bytes, and its headers."""
    arguments: dict[str, Any] = {}
    if request.content is not None:
        arguments["content"] = request.content
    elif request.body is not None:
        arguments["json"] = request.body
    if request.headers:
        arguments["headers"] = request.headers
    return arguments


def _file_response(request: _FileRequest, response: httpx.Response) -> _FileResponse:
    """A successful filesystem answer: JSON, or for a byte read the bytes with the fields from the headers."""
    if request.raw:
        data = response.content
        offset = _query_offset(request.path)
        return _FileResponse(response.status_code, rest_read_payload(response.headers, offset, data), data)
    return _FileResponse(response.status_code, response.json() if response.content else {})


def _query_offset(path: str) -> int:
    """The ``offset`` query parameter of a path, or 0."""
    match = re.search(r"[?&]offset=(\d+)", path)
    return int(match.group(1)) if match else 0


def _retry_after(value: str | None) -> float | None:
    """A ``Retry-After`` header in seconds (delta-seconds or an HTTP date), or None when absent or unreadable."""
    if not value:
        return None
    try:
        return max(0.0, float(value))
    except ValueError:
        pass
    try:
        when = email.utils.parsedate_to_datetime(value)
    except (TypeError, ValueError):
        return None
    if when.tzinfo is None:
        when = when.replace(tzinfo=timezone.utc)
    return max(0.0, (when - datetime.now(timezone.utc)).total_seconds())


def _read_result(response: httpx.Response, data: bytes) -> ObjectReadResult:
    """Build a read result from a response and its payload (a ``304`` gives the not-modified result)."""
    if response.status_code == 304:
        return ObjectReadResult(
            not_modified=True,
            version_id=response.headers.get("x-pepperx-version-id"),
            etag=response.headers.get("etag"),
            last_modified_utc=_parse_http_date(response.headers.get("last-modified")),
        )
    user_metadata = {
        name[len(_USER_METADATA_PREFIX) :].lower(): _decode_rfc2047(value)
        for name, value in response.headers.items()
        if name.lower().startswith(_USER_METADATA_PREFIX)
    }
    return ObjectReadResult(
        data=data,
        content_type=response.headers.get("content-type"),
        extent_id=response.headers.get("x-pepperx-extent-id"),
        sha256=response.headers.get("x-pepperx-sha256"),
        has_metadata_object=response.headers.get("x-pepperx-object-available") == "true",
        expires_utc=_parse_optional_datetime(response.headers.get("x-pepperx-expires-utc")),
        value_type=ValueType.parse(response.headers.get("x-pepperx-value-type")),
        version=int(response.headers.get("x-pepperx-version") or 0),
        member_count=int(response.headers.get("x-pepperx-member-count") or 0),
        version_id=response.headers.get("x-pepperx-version-id"),
        etag=response.headers.get("etag"),
        last_modified_utc=_parse_http_date(response.headers.get("last-modified")),
        user_metadata=user_metadata,
        content_disposition=response.headers.get("content-disposition"),
        content_encoding=response.headers.get("content-encoding"),
        content_language=response.headers.get("content-language"),
        cache_control=response.headers.get("cache-control"),
        expires_header=response.headers.get("expires"),
    )


def _parse_http_date(value: str | None) -> datetime | None:
    """Parse an HTTP date (``Last-Modified``) to an aware UTC datetime, or None when absent or malformed."""
    if not value:
        return None
    try:
        parsed = email.utils.parsedate_to_datetime(value)
    except (TypeError, ValueError):
        return None
    if parsed is None:
        return None
    return parsed.astimezone(timezone.utc) if parsed.tzinfo else parsed.replace(tzinfo=timezone.utc)


def _containers_page(payload: dict[str, Any]) -> EnumerationResult[Container]:
    """Build a container page from the server's JSON."""
    return EnumerationResult(
        success=payload.get("Success", True),
        max_results=payload.get("MaxResults", 100),
        continuation_token=payload.get("ContinuationToken"),
        end_of_results=payload.get("EndOfResults", True),
        total_records=payload.get("TotalRecords", 0),
        records_remaining=payload.get("RecordsRemaining", 0),
        objects=[Container.from_wire(c) for c in (payload.get("Objects") or [])],
    )


def _objects_page(payload: dict[str, Any]) -> EnumerationResult[ObjectMetadata]:
    """Build an object page from the server's JSON."""
    return EnumerationResult(
        success=payload.get("Success", True),
        max_results=payload.get("MaxResults", 100),
        continuation_token=payload.get("ContinuationToken"),
        end_of_results=payload.get("EndOfResults", True),
        total_records=payload.get("TotalRecords", 0),
        records_remaining=payload.get("RecordsRemaining", 0),
        objects=[ObjectMetadata.from_wire(o) for o in (payload.get("Objects") or [])],
    )


def _value_path(container: str, key: KeyLike, offset: int | None, count: int | None) -> str:
    """Build the object path with optional member paging."""
    path = _object_path(container, key)
    if offset is not None:
        path += f"&offset={offset}"
    if count is not None:
        path += f"&count={count}"
    return path


def _value_result(key: KeyLike, response: httpx.Response, data: bytes) -> ValueReadResult:
    """Build a value read result from an object GET response and its payload as sent."""
    headers = response.headers
    value_type = ValueType.parse(headers.get("x-pepperx-value-type"))
    content_type = (headers.get("content-type") or "").split(";")[0].strip().lower()
    result = ValueReadResult(
        key=key_text(key),
        key_bytes=key_to_bytes(key),
        value_type=value_type,
        version=int(headers.get("x-pepperx-version") or 0),
        member_count=int(headers.get("x-pepperx-member-count") or 0),
        expires_utc=_parse_optional_datetime(headers.get("x-pepperx-expires-utc")),
        extent_id=headers.get("x-pepperx-extent-id"),
    )
    if value_type == ValueType.STRING and content_type != VALUE_CONTENT_TYPE:
        result.data = data
        return result
    envelope = ValueEnvelope.parse(data)
    result.value = envelope
    result.value_type = envelope.type
    result.truncated = envelope.truncated
    if not result.member_count:
        result.member_count = envelope.count
    return result


def _typed(result: ValueReadResult | None, cls: type[E]) -> E | None:
    """Narrow a read result to an envelope class, raising TypeError when the key holds another type."""
    if result is None:
        return None
    if not isinstance(result.value, cls):
        raise TypeError(f"The key holds a {result.value_type.value}, not a {cls.TYPE.value}.")
    return result.value


def _command_path(container: str, key: KeyLike | None) -> str:
    """Build the command path. A non-empty key travels in the query string (``?key=`` or
    ``?keyBase64=``); the empty key travels in the body as ``"Key": ""`` (see :func:`_command_body`)."""
    path = f"/v1.0/containers/{quote(container, safe='')}/command"
    if key is not None and len(key) > 0:
        path += "?" + key_query(key)
    return path


def _command_request(
    key: KeyLike | None, command: str | CommandRequest, arguments: Sequence[Argument], encoding: str | None
) -> CommandRequest:
    """Normalize the arguments of ``execute_command`` into a request."""
    if isinstance(command, CommandRequest):
        if key is not None:
            command.key = key
        return command
    return CommandRequest(command=command, arguments=list(arguments), key=key, argument_encoding=encoding)


def _command_body(request: CommandRequest) -> dict[str, Any]:
    """The command body. A non-empty key travels in the query string, so it is removed here; the
    empty key stays in the body as ``"Key": ""``, which is how the command interface addresses it."""
    body = request.to_wire()
    if request.key is not None and len(request.key) > 0:
        body.pop("Key", None)
        body.pop("KeyBase64", None)
    return body


def _backups_page(payload: dict[str, Any]) -> EnumerationResult[Backup]:
    """Build a backup page from the server's JSON."""
    return EnumerationResult(
        success=payload.get("Success", True),
        max_results=payload.get("MaxResults", 100),
        continuation_token=payload.get("ContinuationToken"),
        end_of_results=payload.get("EndOfResults", True),
        total_records=payload.get("TotalRecords", 0),
        records_remaining=payload.get("RecordsRemaining", 0),
        objects=[Backup.from_wire(b) for b in (payload.get("Objects") or [])],
    )


def _backup_list_params(max_results: int, continuation_token: str | None, container: str | None) -> dict[str, Any]:
    """Query parameters for listing backups."""
    params: dict[str, Any] = {"maxResults": max_results}
    if continuation_token:
        params["continuationToken"] = continuation_token
    if container:
        params["container"] = container
    return params


def _top_keys_params(
    count: int | None, container: str | None, value_type: ValueType | str | None = None
) -> dict[str, Any]:
    """Query parameters for the top-keys route."""
    params: dict[str, Any] = {}
    if count is not None:
        params["count"] = count
    if container:
        params["container"] = container
    if value_type is not None:
        params["valueType"] = ValueType(value_type).value
    return params


class PepperXClient(
    DataTypeCommands,
    AnalyticsRestMethods,
    StorageMethods,
    SnapshotMethods,
    KeyRenameMethods,
    NfsExportMethods,
    FileMethods,
    SnapshotFileMethods,
    SmbMethods,
    FileHoldMethods,
):
    """Synchronous client for the PepperX native REST API.

    Use as a context manager, or call :meth:`close` when finished.
    """

    def __init__(
        self,
        base_url: str = "http://localhost:8000",
        timeout: float = _DEFAULT_TIMEOUT,
        auth: AuthLike | None = None,
    ) -> None:
        """Create a client.

        Args:
            base_url: Base URL of the node, or of Warden's REST data port.
            timeout: Request timeout in seconds.
            auth: Authentication for PepperX.Warden: a :class:`~pepperx.auth.PepperXAuth` (which may be shared with
                other clients) or the keyword arguments to build one. Omit it (the default) for a bare PepperX node.
        """
        if not base_url:
            raise ValueError("base_url is required.")
        self.base_url = base_url.rstrip("/")
        self.auth: PepperXAuth | None = build_auth(auth, self.base_url)
        self._http = httpx.Client(base_url=self.base_url, timeout=timeout, auth=self.auth)

    def __enter__(self) -> PepperXClient:
        return self

    def __exit__(self, *args: Any) -> None:
        self.close()

    def close(self) -> None:
        """Close the underlying HTTP connection pool."""
        self._http.close()

    # ------------------------------------------------------------------ tokens

    def issue_token(self, email: str, password: str, tenant_id: str | None = None) -> TokenResult:
        """Issue a session token with an email and password (``POST /v1.0/token`` on Warden).

        Pass the tenant for a user; omit it for an administrator.
        """
        request = token_issue_request(self.base_url, email=email, password=password, tenant_id=tenant_id)
        return parse_token_response(self._http.send(request, auth=None))

    def issue_credential_token(self, access_key: str, secret_key: str, tenant_id: str | None = None) -> TokenResult:
        """Exchange a ``SessionExchange`` or ``Hybrid`` credential's keys for a session token (``POST /v1.0/token``)."""
        request = token_issue_request(self.base_url, access_key=access_key, secret_key=secret_key, tenant_id=tenant_id)
        return parse_token_response(self._http.send(request, auth=None))

    def refresh_token(self, token: str) -> TokenResult:
        """Refresh a session token (``POST /v1.0/token/refresh``); the old token stops working."""
        response = self._http.post(REFRESH_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        return parse_token_response(response)

    def revoke_token(self, token: str) -> None:
        """Revoke a session token's session (``DELETE /v1.0/token``)."""
        response = self._http.delete(TOKEN_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        _raise_for_status(response)

    def validate_token(self, token: str) -> bool:
        """Check a session token (``GET /v1.0/token``): True when valid, False on 401."""
        response = self._http.get(TOKEN_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        if response.status_code == 401:
            return False
        _raise_for_status(response)
        return True

    def token_details(self, token: str) -> TokenDetails:
        """Describe a session token's principal, tenant, and expiry (``GET /v1.0/token/details``)."""
        response = self._http.get(DETAILS_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        _raise_for_status(response)
        return TokenDetails.from_wire(response.json())

    def who_am_i(self) -> TokenDetails:
        """Describe the caller as this client authenticates, with roles and effective grants (``GET /v1.0/whoami``)."""
        response = self._http.get(WHOAMI_PATH)
        _raise_for_status(response)
        return TokenDetails.from_wire(response.json())

    def logout(self) -> None:
        """Revoke this client's managed session, if any, and forget its token."""
        if self.auth is not None:
            self.auth.sign_out(self._http)

    # ------------------------------------------------------------------ health

    def health(self) -> bool:
        """Return True when the node responds successfully."""
        try:
            return self._http.get("/v1.0/api/health").is_success
        except httpx.HTTPError:
            return False

    # -------------------------------------------------------------- containers

    def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        response = self._http.request(request.method, request.path, json=request.body)
        if missing and response.status_code == 404:
            return None
        _raise_for_status(response)
        return response.json() if response.content else {}

    def _get_text(self, path: str, accept: str) -> str:
        response = self._http.get(path, headers={"Accept": accept})
        _raise_for_status(response)
        return response.text

    def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        response = self._http.request(request.method, request.path, **_file_arguments(request))
        if missing and response.status_code == 404:
            return None
        _raise_for_status(response)
        return _file_response(request, response)

    def create_container(
        self,
        name: str,
        tags: dict[str, str] | None = None,
        default_ttl_seconds: int | None = None,
        protection_policy_id: str | None = None,
        volatile: bool = False,
    ) -> Container:
        """Create a container. Raises :class:`PepperXError` when the name is taken.

        ``default_ttl_seconds`` gives objects written without an explicit expiry a TTL. ``protection_policy_id`` names a
        protection policy instead of the default one, and ``volatile`` accepts policies whose copies may all be in RAM;
        both need Durable mode.
        """
        response = self._http.put(
            "/v1.0/containers",
            json=_container_create_body(name, tags, default_ttl_seconds, protection_policy_id, volatile),
        )
        _raise_for_status(response)
        return Container.from_wire(response.json())

    def read_container(self, name: str) -> Container | None:
        """Read a container, or return None when it does not exist."""
        response = self._http.get(f"/v1.0/containers/{quote(name, safe='')}")
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return Container.from_wire(response.json())

    def container_exists(self, name: str) -> bool:
        """Return True when the container exists."""
        return self._http.head(f"/v1.0/containers/{quote(name, safe='')}").status_code != 404

    def enumerate_containers(self, query: EnumerationQuery | None = None) -> EnumerationResult[Container]:
        """Enumerate containers."""
        response = self._http.post("/v1.0/containers/enumerate", json=(query or EnumerationQuery()).to_wire())
        _raise_for_status(response)
        return _containers_page(response.json())

    def update_container_tags(self, name: str, tags: dict[str, str]) -> Container:
        """Replace a container's tags."""
        response = self._http.put(f"/v1.0/containers/{quote(name, safe='')}/tags", json=tags or {})
        _raise_for_status(response)
        return Container.from_wire(response.json())

    def set_container_default_ttl(self, name: str, seconds: int | None) -> Container:
        """Set the TTL applied to objects written without an explicit expiry.

        Pass None or 0 to clear it. Existing objects keep their current expiry.
        """
        response = self._http.put(
            f"/v1.0/containers/{quote(name, safe='')}/default-ttl", json={"Seconds": seconds or None}
        )
        _raise_for_status(response)
        return Container.from_wire(response.json())

    def delete_container(self, name: str, force: bool = False) -> None:
        """Delete a container, optionally deleting its objects first."""
        path = f"/v1.0/containers/{quote(name, safe='')}"
        if force:
            path += "?force=true"
        _raise_for_status(self._http.delete(path))

    def read_container_versioning(self, name: str) -> VersioningState:
        """Read a container's versioning state (``GET .../versioning``)."""
        response = self._http.get(_container_path(name, "/versioning"))
        _raise_for_status(response)
        return VersioningState.parse(response.json().get("State"))

    def set_container_versioning(self, name: str, state: VersioningState | str) -> VersioningState:
        """Enable or suspend versioning (``PUT .../versioning``) and return the state now in effect.

        A container that has been versioned cannot return to ``UNVERSIONED``: that raises
        :class:`~pepperx.InvalidVersioningTransitionError`.
        """
        response = self._http.put(_container_path(name, "/versioning"), json=_versioning_body(state))
        _raise_for_status(response)
        return VersioningState.parse(response.json().get("State"))

    def read_container_retention(self, name: str) -> ContainerRetention:
        """Read a container's version retention (``GET .../retention``)."""
        response = self._http.get(_container_path(name, "/retention"))
        _raise_for_status(response)
        return ContainerRetention.from_wire(response.json())

    def set_container_retention(self, name: str, retention: ContainerRetention) -> ContainerRetention:
        """Replace a container's version retention (``PUT .../retention``; all three values) and return
        the stored values. A value out of range raises :class:`~pepperx.PepperXError` (400)."""
        response = self._http.put(_container_path(name, "/retention"), json=retention.to_wire())
        _raise_for_status(response)
        return ContainerRetention.from_wire(response.json())

    # ----------------------------------------------------------------- objects

    def write_object(
        self,
        container: str,
        key: KeyLike,
        data: bytes,
        content_type: str | None = None,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        no_overwrite: bool = False,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        no_expiry: bool = False,
        *,
        user_metadata: Mapping[str, str] | None = None,
        content_disposition: str | None = None,
        content_encoding: str | None = None,
        content_language: str | None = None,
        cache_control: str | None = None,
        expires_header: str | None = None,
        if_match: str | None = None,
        if_none_match: str | None = None,
    ) -> ObjectWriteResult:
        """Write an object. A key is ``str`` or ``bytes`` and may hold any bytes, including slashes;
        a key that is not valid UTF-8 is sent as ``keyBase64``. Keys must be file paths, so the server refuses the
        empty key on every protocol (:data:`EMPTY_KEY_MESSAGE`).

        Pass at most one of ``ttl_seconds``, ``expires_utc`` (a :class:`~datetime.datetime`, naive
        meaning UTC, or an ISO-8601 string), and ``no_expiry``. With none, the container's default
        TTL applies, if it has one. Overwriting an object replaces its expiry.

        ``user_metadata`` (S3 ``x-amz-meta-*``; names are stored lowercase) and the content headers
        (``content_disposition``, ``content_encoding``, ``content_language``, ``cache_control``, and
        ``expires_header``, the ``Expires`` header text, which does not expire the object) are stored with
        a string and returned on reads; a write replaces them, and a structured value refuses them (400).
        ``content_encoding`` only labels the bytes: they are stored and read back as given. The write is a
        raw ``PUT`` with these as headers; when a name or value is not printable US-ASCII it is sent as a
        JSON ``POST`` instead (the payload in base64) so the value survives.

        ``if_none_match="*"`` writes only when the key has no current value (a lock); ``if_match`` writes
        only when the current value's ETag matches (quoted or not; ``"*"`` matches any value). A failed
        condition raises :class:`~pepperx.PreconditionFailedError` (412); ``if_match`` on a key with no
        current value raises :class:`~pepperx.PepperXError` ``NOT_FOUND`` (404); losing a race to another
        write raises :class:`~pepperx.ConditionalWriteConflictError` (409: read again and retry). Any
        ``if_none_match`` other than ``"*"``, or a condition together with ``no_overwrite``, raises
        ``ValueError`` before sending.
        """
        attributes = _ObjectAttributes(
            user_metadata, content_disposition, content_encoding, content_language, cache_control, expires_header
        )
        method, path, arguments = _build_write(
            _object_path(container, key), data, content_type, labels, tags, metadata_object, no_overwrite,
            ttl_seconds, expires_utc, no_expiry, attributes, if_match, if_none_match,
        )  # fmt: skip
        response = self._http.request(method, path, **arguments)
        _raise_for_write(response, if_match is not None or if_none_match is not None)
        return ObjectWriteResult.from_wire(response.json())

    def write_object_stream(
        self,
        container: str,
        key: KeyLike,
        stream: Iterator[bytes],
        content_type: str | None = None,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        no_overwrite: bool = False,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        no_expiry: bool = False,
        *,
        user_metadata: Mapping[str, str] | None = None,
        content_disposition: str | None = None,
        content_encoding: str | None = None,
        content_language: str | None = None,
        cache_control: str | None = None,
        expires_header: str | None = None,
        if_match: str | None = None,
        if_none_match: str | None = None,
    ) -> ObjectWriteResult:
        """Write an object from an iterator of byte chunks, without buffering it in memory.

        Expiry options, attributes, and conditions behave as in :meth:`write_object`. One exception to
        streaming: when a user metadata entry or content header is not printable US-ASCII the write is a
        JSON ``POST``, and the stream is read into memory first.
        """
        attributes = _ObjectAttributes(
            user_metadata, content_disposition, content_encoding, content_language, cache_control, expires_header
        )
        method, path, arguments = _build_write(
            _object_path(container, key), stream, content_type, labels, tags, metadata_object, no_overwrite,
            ttl_seconds, expires_utc, no_expiry, attributes, if_match, if_none_match,
        )  # fmt: skip
        response = self._http.request(method, path, **arguments)
        _raise_for_write(response, if_match is not None or if_none_match is not None)
        return ObjectWriteResult.from_wire(response.json())

    def _get_raw(self, path: str, headers: dict[str, str] | None = None) -> tuple[httpx.Response, bytes]:
        """``GET`` a path and return the response with its body exactly as sent.

        httpx decodes a ``Content-Encoding`` it knows (gzip, deflate, br) when the body is read normally; an
        object's ``Content-Encoding`` is only a stored label, so a successful body is read raw instead. An
        error body is read normally (it is the server's JSON).
        """
        with self._http.stream("GET", path, headers=headers) as response:
            if response.status_code == 304 or not response.is_success:
                response.read()
                return response, b""
            if response.is_stream_consumed:  # a transport that read the body already (httpx.MockTransport)
                return response, response.content
            return response, b"".join(response.iter_raw())

    def iterate_zip(self, container: str, entries: Iterable[KeyLike | FileEntryReference]) -> Iterator[bytes]:
        """Read files and folders, with everything in them, as one zip archive (``POST .../fs/zip``), in chunks that
        arrive while the server writes them. ``entries`` is 1 to 1000 paths or :class:`~pepperx.FileEntryReference`
        objects; an empty path is the whole container. Links that leave the archive, structured values, and files that
        cannot be read are listed in its ``NOT INCLUDED.txt``. The iterator raises when the server could not finish the
        archive; what came until then is not one."""
        with self._http.stream("POST", zip_path(container), json=entries_body(entries)) as response:
            if not response.is_success:
                response.read()
                _raise_for_status(response)
            yield from response.iter_raw()

    def read_object(
        self,
        container: str,
        key: KeyLike,
        version_id: str | None = None,
        *,
        if_match: str | None = None,
        if_none_match: str | None = None,
        if_modified_since: datetime | None = None,
        if_unmodified_since: datetime | None = None,
    ) -> ObjectReadResult | None:
        """Read an object into memory, or return None when it does not exist.

        With ``version_id`` (from a listing or a write, or ``"null"``) read that version, current or
        noncurrent. An unknown version raises :class:`~pepperx.NoSuchVersionError`; a delete marker's
        version ID raises :class:`~pepperx.MethodNotAllowedError`.

        The result carries the stored user metadata and content headers. ``data`` is the bytes as stored:
        a stored ``Content-Encoding`` (``gzip`` included) is not decoded.

        Conditional reads, evaluated by the server as S3 ``GetObject`` does: ``if_none_match`` (an ETag,
        quoted or not, or ``"*"``) and ``if_modified_since`` answer a result with ``not_modified`` True
        (no data; ``etag``, ``last_modified_utc``, and ``version_id`` filled) when the object is unchanged.
        ``if_match`` and ``if_unmodified_since`` raise :class:`~pepperx.PreconditionFailedError` (412) when
        they fail. Dates travel as HTTP dates (whole seconds; a naive datetime is UTC). A missing key is
        still None.
        """
        headers = _read_condition_headers(if_match, if_none_match, if_modified_since, if_unmodified_since)
        response, data = self._get_raw(_object_path(container, key, version_id), headers or None)
        if _absent(response):
            return None
        if response.status_code != 304:
            _raise_for_status(response)
        return _read_result(response, data)

    def read_object_metadata(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectMetadata | None:
        """Read an object's metadata, or return None when it does not exist.

        With ``version_id``, the metadata of that version; a delete marker's answers with
        ``is_delete_marker`` True. An unknown version raises :class:`~pepperx.NoSuchVersionError`.
        """
        response = self._http.get(_object_metadata_path(container, key, version_id))
        if _absent(response):
            return None
        _raise_for_status(response)
        return ObjectMetadata.from_wire(response.json())

    def update_object_metadata(
        self,
        container: str,
        key: KeyLike,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        clear_object: bool = False,
        version_id: str | None = None,
        file_attributes: FileAttributes | dict[str, Any] | None = None,
    ) -> ObjectWriteResult:
        """Update an object's metadata (labels, tags, and the metadata object), preserving its payload.

        Updates apply to the current version, or with ``version_id`` to that version. A noncurrent version
        takes labels and tags only, in place; changing its metadata object is a bad request (400).

        ``file_attributes`` (a :class:`FileAttributes` or a dict) changes any of mode, uid, gid,
        accessed and modified times, and Windows attributes, in place: the ETag and version ID stay the
        same. The other attributes are read-only (400), and it cannot be combined with ``version_id``.
        """
        body = update_metadata_to_wire(labels, tags, metadata_object, clear_object, file_attributes)
        response = self._http.put(_object_metadata_path(container, key, version_id), json=body)
        _raise_for_status(response)
        return ObjectWriteResult.from_wire(response.json())

    def update_expiry(
        self,
        container: str,
        key: KeyLike,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        condition: ExpiryCondition = ExpiryCondition.ALWAYS,
    ) -> ObjectExpiryResult | None:
        """Set, change, or clear an object's expiry, or return None when it does not exist.

        Pass ``ttl_seconds`` or ``expires_utc`` (not both); pass neither to clear the expiry so the
        object never expires. A non-positive TTL or a past timestamp expires it immediately. The
        result's ``applied`` is False when ``condition`` was not met. An expired object counts as
        missing and cannot be revived.
        """
        request = UpdateExpiryRequest(ttl_seconds=ttl_seconds, expires_utc=expires_utc, condition=condition)
        response = self._http.put(_object_expiry_path(container, key), json=request.to_wire())
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return ObjectExpiryResult.from_wire(response.json())

    def object_exists(self, container: str, key: KeyLike, version_id: str | None = None) -> bool:
        """Return True when the object (or, with ``version_id``, that version) exists and has content.
        A delete marker's version ID is False."""
        return self._http.head(_object_path(container, key, version_id)).status_code not in (404, 405)

    def delete_object(self, container: str, key: KeyLike, version_id: str | None = None) -> bool:
        """Delete an object. Returns False when it did not exist.

        In a versioned container a delete without ``version_id`` leaves a delete marker; with it, that
        version or marker is removed permanently. Use :meth:`delete_object_with_result` to learn which.
        """
        return self.delete_object_with_result(container, key, version_id).deleted

    def delete_object_with_result(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectDeleteResult:
        """Delete an object, or one version of it, and describe what the delete did.

        Without ``version_id`` in a versioned container the delete leaves a delete marker
        (``delete_marker_created`` True, ``version_id`` the marker's). With ``version_id`` that version or
        marker is removed permanently (``is_delete_marker`` True when it was a marker; removing the latest
        marker undeletes the key). ``deleted`` is False when the object did not exist; an unknown version
        raises :class:`~pepperx.NoSuchVersionError`.
        """
        response = self._http.delete(_object_path(container, key, version_id))
        if _absent(response):
            return ObjectDeleteResult(deleted=False)
        _raise_for_status(response)
        return ObjectDeleteResult.from_headers(response.headers, version_id)

    def restore_version(self, container: str, key: KeyLike, version_id: str) -> RestoreVersionResult:
        """Copy version ``version_id`` of the key to a new current version: the undo of an overwrite or a
        delete. The source version stays. A delete marker raises :class:`~pepperx.MethodNotAllowedError` and
        an unknown version :class:`~pepperx.NoSuchVersionError`."""
        response = self._http.post(_restore_path(container, key, version_id))
        _raise_for_status(response)
        return RestoreVersionResult.from_wire(response.json())

    def list_versions(self, container: str, query: ObjectVersionQuery | None = None) -> ObjectVersionPage:
        """One page of the container's versions and delete markers (``GET .../versions``, S3
        ``ListObjectVersions``), in key order and newest first within a key."""
        response = self._http.get(
            _container_path(container, "/versions"), params=(query or ObjectVersionQuery()).to_params()
        )
        _raise_for_status(response)
        return ObjectVersionPage.from_wire(response.json())

    def enumerate_versions(self, container: str, query: ObjectVersionQuery | None = None) -> ObjectVersionPage:
        """The same listing with the query in a JSON body (``POST .../versions/enumerate``), for prefixes
        and markers too long for a URL."""
        response = self._http.post(
            _container_path(container, "/versions/enumerate"), json=(query or ObjectVersionQuery()).to_wire()
        )
        _raise_for_status(response)
        return ObjectVersionPage.from_wire(response.json())

    def iterate_version_pages(
        self, container: str, query: ObjectVersionQuery | None = None
    ) -> Iterator[ObjectVersionPage]:
        """Yield every page of the version listing, following ``next_key_marker`` and
        ``next_version_id_marker`` until the listing is not truncated."""
        current: ObjectVersionQuery | None = query or ObjectVersionQuery()
        while current is not None:
            page = self.enumerate_versions(container, current)
            yield page
            current = page.next_query(current)

    def iterate_versions(self, container: str, query: ObjectVersionQuery | None = None) -> Iterator[ObjectVersion]:
        """Yield every version and delete marker of the listing, across pages."""
        for page in self.iterate_version_pages(container, query):
            yield from page.versions

    def list_object_versions(self, container: str, key: KeyLike) -> list[ObjectVersion]:
        """Every version and delete marker of one key, newest first."""
        return [v for v in self.iterate_versions(container, _key_versions_query(key)) if _version_matches(v, key)]

    def enumerate_objects(
        self, container: str, query: EnumerationQuery | None = None
    ) -> EnumerationResult[ObjectMetadata]:
        """Enumerate or search objects within a container."""
        response = self._http.post(
            f"/v1.0/containers/{quote(container, safe='')}/objects/enumerate",
            json=(query or EnumerationQuery()).to_wire(),
        )
        _raise_for_status(response)
        return _objects_page(response.json())

    def search(self, query: EnumerationQuery | None = None) -> EnumerationResult[ObjectMetadata]:
        """Search objects across containers."""
        response = self._http.post("/v1.0/objects/enumerate", json=(query or EnumerationQuery()).to_wire())
        _raise_for_status(response)
        return _objects_page(response.json())

    # ------------------------------------------------------------------- admin

    def statistics(self) -> Statistics:
        """Read aggregate statistics."""
        response = self._http.get("/v1.0/admin/stats")
        _raise_for_status(response)
        return Statistics.from_wire(response.json())

    def nodes(self) -> list[Node]:
        """List cluster nodes."""
        response = self._http.get("/v1.0/admin/nodes")
        _raise_for_status(response)
        return [Node.from_wire(n) for n in response.json()]

    # ------------------------------------------------------------- mode and health

    def health_info(self) -> HealthInfo:
        """Read the node's health report, including its :class:`ServerMode`."""
        response = self._http.get("/v1.0/api/health")
        _raise_for_status(response)
        return HealthInfo.from_wire(response.json())

    def server_mode(self) -> ServerMode:
        """Return the mode the node runs in."""
        return self.health_info().mode

    def memory_statistics(self) -> MemoryStatistics:
        """Read memory accounting from a Memory-mode node.

        ``GET /v1.0/admin/memory``. A Durable node answers with ``applicable`` False and zero
        counters; it does not raise.
        """
        response = self._http.get("/v1.0/admin/memory")
        _raise_for_status(response)
        return MemoryStatistics.from_wire(response.json())

    def top_keys(
        self,
        count: int | None = None,
        container: str | None = None,
        value_type: ValueType | str | None = None,
    ) -> TopKeysResponse:
        """List the largest keys on a Memory-mode node, optionally of one value type.

        ``GET /v1.0/admin/memory/top-keys``. A Durable node answers with ``applicable`` False and no keys.
        """
        response = self._http.get("/v1.0/admin/memory/top-keys", params=_top_keys_params(count, container, value_type))
        _raise_for_status(response)
        return TopKeysResponse.from_wire(response.json())

    def update_memory(self, update: MemoryUpdateRequest) -> MemoryStatistics:
        """Change a Memory-mode node's memory limit, eviction policy, or sampling at once.

        ``PUT /v1.0/admin/memory``, as Redis ``CONFIG SET`` does; the node also saves it to its
        settings file. Raises :class:`~pepperx.NotSupportedInModeError` on a Durable node.
        """
        response = self._http.put("/v1.0/admin/memory", json=update.to_wire())
        _raise_for_status(response)
        return MemoryStatistics.from_wire(response.json())

    def read_settings(self) -> ServerSettings:
        """Read the node's settings (``GET /v1.0/admin/settings``), including the ``Memory``,
        ``StructuredValues``, and ``RespDataTypes`` blocks."""
        response = self._http.get("/v1.0/admin/settings")
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    def update_settings(self, update: SettingsUpdateRequest) -> ServerSettings:
        """Apply a partial settings update (``PUT /v1.0/admin/settings``) and save it to the settings file.

        ``applied_live`` names what took effect at once and ``restart_required`` what waits for the
        next start; a mode switch adds a data-loss notice to ``warnings``. A setting that has another
        value for the whole cluster raises a 409 ``CONFLICT``: change it with
        :meth:`update_cluster_settings`, or release it first with :meth:`release_cluster_setting`.
        """
        response = self._http.put("/v1.0/admin/settings", json=update.to_wire())
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    def update_cluster_settings(self, update: SettingsUpdateRequest) -> ServerSettings:
        """Give settings one value for the whole cluster (``PUT /v1.0/admin/settings?scope=cluster``).

        Every running controller uses them within moments, and one that starts later uses them from its
        start. One controller alone cannot change them until they are released with
        :meth:`release_cluster_setting`. The controller waits up to 5 seconds for the others. Returns the
        settings of the controller that answers; ``cluster`` says what became of the change on each.
        ``mode`` cannot be set for the cluster. Raises :class:`~pepperx.NotSupportedInModeError` in Memory
        mode.
        """
        response = self._http.put("/v1.0/admin/settings?scope=cluster", json=update.to_wire())
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    def read_cluster_settings(self) -> ClusterSettings:
        """Read the settings that have one value for the whole cluster, and which controllers use them
        (``GET /v1.0/admin/settings/cluster``). Raises :class:`~pepperx.NotSupportedInModeError` in
        Memory mode."""
        response = self._http.get("/v1.0/admin/settings/cluster")
        _raise_for_status(response)
        return ClusterSettings.from_wire(response.json())

    def release_cluster_setting(self, name: str) -> ClusterSettings | None:
        """Let each controller have its own value of a setting again
        (``DELETE /v1.0/admin/settings/cluster/{name}``).

        Each keeps the value that it has until it is given another. ``name`` is the field of
        :class:`~pepperx.SettingsUpdateRequest` (``distributed_repair_concurrency``) or the name as
        ``ClusterSettings.settings`` has it (``DistributedRepairConcurrency``). Returns what the cluster
        still has, or None when the setting was not set for the cluster. Raises
        :class:`~pepperx.NotSupportedInModeError` in Memory mode.
        """
        response = self._http.delete(_cluster_setting_path(name))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return ClusterSettings.from_wire(response.json())

    def read_index_info(self, container: str, name: str) -> SearchIndexInfo | None:
        """Read a search index's definition and statistics through the REST index route
        (``GET /v1.0/containers/{container}/indexes/{name}``, the ``FT.INFO`` fields as JSON).
        Returns None when the container or the index does not exist."""
        response = self._http.get(_index_path(container, name))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return SearchIndexInfo.from_reply(response.json())

    def restart(self, confirm_data_loss: bool = False) -> None:
        """Ask the node to restart. A Memory-mode node loses its data and requires ``confirm_data_loss``;
        without it the call raises :class:`~pepperx.DataLossConfirmationRequiredError`."""
        path = "/v1.0/admin/restart" + ("?confirmDataLoss=true" if confirm_data_loss else "")
        _raise_for_status(self._http.post(path))

    # -------------------------------------------------------------- structured values

    def read_value(
        self, container: str, key: KeyLike, offset: int | None = None, count: int | None = None
    ) -> ValueReadResult | None:
        """Read a key as a value, or return None when it does not exist.

        A structured value arrives as its typed envelope in ``value``, paged by ``offset`` and
        ``count`` (members); a string arrives as bytes in ``data``.
        """
        response, data = self._get_raw(_value_path(container, key, offset, count))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return _value_result(key, response, data)

    def read_value_as(
        self, container: str, key: KeyLike, cls: type[E], offset: int | None = None, count: int | None = None
    ) -> E | None:
        """Read a key as a specific envelope class (for example :class:`HashValue`).

        Returns None when the key does not exist and raises TypeError when it holds another type.
        """
        return _typed(self.read_value(container, key, offset, count), cls)

    def read_value_pages(self, container: str, key: KeyLike, page_size: int = 100) -> Iterator[ValueReadResult]:
        """Yield successive pages of a structured value's members until every member was read."""
        offset = 0
        while True:
            page = self.read_value(container, key, offset, page_size)
            if page is None or page.value is None:
                return
            yield page
            offset += page_size
            if offset >= page.member_count:
                return

    def write_value(
        self,
        container: str,
        key: KeyLike,
        value: ValueEnvelope,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        no_overwrite: bool = False,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        no_expiry: bool = False,
    ) -> ObjectWriteResult:
        """Create or replace a key with a structured value, whatever the key held before.

        An envelope with no members deletes the key (the result's ``deleted`` is True). Metadata and
        expiry options behave as in :meth:`write_object`.
        """
        path = _object_path(container, key)
        if no_overwrite:
            path += "&nooverwrite=true"
        headers = _write_headers(VALUE_CONTENT_TYPE, labels, tags, metadata_object, ttl_seconds, expires_utc, no_expiry)
        response = self._http.put(path, content=value.to_json().encode("utf-8"), headers=headers)
        _raise_for_status(response)
        return ObjectWriteResult.from_wire(response.json())

    # ------------------------------------------------------------- command interface

    def execute_command(
        self,
        container: str,
        key: KeyLike | None,
        command: str | CommandRequest,
        *arguments: Argument,
        argument_encoding: str | None = None,
    ) -> CommandReply:
        """Run one data-type command against one key: ``str`` or ``bytes``, ``""`` for the empty key, and
        None for keyless commands.

        Raises :class:`~pepperx.CommandError` with the Redis text on a Redis error and
        :class:`~pepperx.CommandNotAllowedError` for commands that run only over RESP.
        """
        request = _command_request(key, command, arguments, argument_encoding)
        response = self._http.post(_command_path(container, request.key), json=_command_body(request))
        _raise_for_status(response)
        return CommandReply.from_wire(response.json())

    def execute_transaction(self, container: str, transaction: TransactionRequest) -> TransactionResult:
        """Run commands atomically. ``executed`` is False when a watched key changed."""
        response = self._http.post(
            f"/v1.0/containers/{quote(container, safe='')}/transaction", json=transaction.to_wire()
        )
        _raise_for_status(response)
        return TransactionResult.from_wire(response.json())

    def _run(self, container: str, request: CommandRequest, convert: Callable[[CommandReply], R]) -> R:
        return convert(self.execute_command(container, request.key, request))

    def _run_script(self, container: str, by_sha: CommandRequest, by_source: CommandRequest) -> CommandReply:
        try:
            return self.execute_command(container, None, by_sha)
        except CommandError as ex:
            if not ex.is_no_script:
                raise
        return self.execute_command(container, None, by_source)

    # ------------------------------------------------------------------------ backups

    def create_backup(self, request: BackupCreateRequest | None = None, run_async: bool = False) -> Backup:
        """Back up one container or the whole node. With ``run_async`` the call returns at once with
        the record in state ``CREATING``; read it to follow progress. Memory mode raises
        :class:`~pepperx.NotSupportedInModeError`."""
        path = "/v1.0/backups" + ("?async=true" if run_async else "")
        response = self._http.post(path, json=(request or BackupCreateRequest()).to_wire())
        _raise_for_status(response)
        return Backup.from_wire(response.json())

    def list_backups(
        self, max_results: int = 100, continuation_token: str | None = None, container: str | None = None
    ) -> EnumerationResult[Backup]:
        """List backups, newest first."""
        response = self._http.get(
            "/v1.0/backups", params=_backup_list_params(max_results, continuation_token, container)
        )
        _raise_for_status(response)
        return _backups_page(response.json())

    def read_backup(self, backup_id: str) -> Backup | None:
        """Read a backup, or return None when it does not exist."""
        response = self._http.get(f"/v1.0/backups/{quote(backup_id, safe='')}")
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return Backup.from_wire(response.json())

    def delete_backup(self, backup_id: str) -> bool:
        """Delete a backup. Returns False when it did not exist."""
        response = self._http.delete(f"/v1.0/backups/{quote(backup_id, safe='')}")
        if response.status_code == 404:
            return False
        _raise_for_status(response)
        return True

    def restore_backup(self, backup_id: str, request: BackupRestoreRequest | None = None) -> BackupRestoreResult:
        """Restore a backup into its containers or into ``request.target_container``."""
        response = self._http.post(
            f"/v1.0/backups/{quote(backup_id, safe='')}/restore", json=(request or BackupRestoreRequest()).to_wire()
        )
        _raise_for_status(response)
        return BackupRestoreResult.from_wire(response.json())

    # ---------------------------------------------------------------------- snapshots

    def read_snapshot_object(
        self, container: str, snapshot: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectReadResult | None:
        """Read an object as a snapshot holds it, or return None when the snapshot or the key is not there
        (``GET /v1.0/containers/{container}/snapshots/{snapshot}/object``). With ``version_id``, that version; a
        delete marker's raises :class:`~pepperx.MethodNotAllowedError`. A structured value comes as its JSON value
        envelope."""
        response, data = self._get_raw(snapshot_object_path(container, snapshot, key, version_id))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return _read_result(response, data)


class AsyncPepperXClient(
    DataTypeCommands,
    AsyncAnalyticsRestMethods,
    AsyncStorageMethods,
    AsyncSnapshotMethods,
    AsyncKeyRenameMethods,
    AsyncNfsExportMethods,
    AsyncFileMethods,
    AsyncSnapshotFileMethods,
    AsyncSmbMethods,
    AsyncFileHoldMethods,
):
    """Asynchronous client for the PepperX native REST API.

    Mirrors :class:`PepperXClient`. Use as an async context manager, or await :meth:`close`.
    """

    def __init__(
        self,
        base_url: str = "http://localhost:8000",
        timeout: float = _DEFAULT_TIMEOUT,
        auth: AuthLike | None = None,
    ) -> None:
        """Create a client; ``auth`` is as for :class:`PepperXClient`."""
        if not base_url:
            raise ValueError("base_url is required.")
        self.base_url = base_url.rstrip("/")
        self.auth: PepperXAuth | None = build_auth(auth, self.base_url)
        self._http = httpx.AsyncClient(base_url=self.base_url, timeout=timeout, auth=self.auth)

    async def __aenter__(self) -> AsyncPepperXClient:
        return self

    async def __aexit__(self, *args: Any) -> None:
        await self.close()

    async def close(self) -> None:
        """Close the underlying HTTP connection pool."""
        await self._http.aclose()

    async def issue_token(self, email: str, password: str, tenant_id: str | None = None) -> TokenResult:
        """Issue a session token with an email and password (``POST /v1.0/token`` on Warden)."""
        request = token_issue_request(self.base_url, email=email, password=password, tenant_id=tenant_id)
        response = await self._http.send(request, auth=None)
        return parse_token_response(response)

    async def issue_credential_token(
        self, access_key: str, secret_key: str, tenant_id: str | None = None
    ) -> TokenResult:
        """Exchange a ``SessionExchange`` or ``Hybrid`` credential's keys for a session token."""
        request = token_issue_request(self.base_url, access_key=access_key, secret_key=secret_key, tenant_id=tenant_id)
        response = await self._http.send(request, auth=None)
        return parse_token_response(response)

    async def refresh_token(self, token: str) -> TokenResult:
        """Refresh a session token (``POST /v1.0/token/refresh``); the old token stops working."""
        response = await self._http.post(REFRESH_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        return parse_token_response(response)

    async def revoke_token(self, token: str) -> None:
        """Revoke a session token's session (``DELETE /v1.0/token``)."""
        response = await self._http.delete(TOKEN_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        _raise_for_status(response)

    async def validate_token(self, token: str) -> bool:
        """Check a session token (``GET /v1.0/token``): True when valid, False on 401."""
        response = await self._http.get(TOKEN_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        if response.status_code == 401:
            return False
        _raise_for_status(response)
        return True

    async def token_details(self, token: str) -> TokenDetails:
        """Describe a session token's principal, tenant, and expiry (``GET /v1.0/token/details``)."""
        response = await self._http.get(DETAILS_PATH, headers={"Authorization": f"Bearer {token}"}, auth=None)
        _raise_for_status(response)
        return TokenDetails.from_wire(response.json())

    async def who_am_i(self) -> TokenDetails:
        """Describe the caller as this client authenticates (``GET /v1.0/whoami``)."""
        response = await self._http.get(WHOAMI_PATH)
        _raise_for_status(response)
        return TokenDetails.from_wire(response.json())

    async def logout(self) -> None:
        """Revoke this client's managed session, if any, and forget its token."""
        if self.auth is not None:
            await self.auth.sign_out_async(self._http)

    async def health(self) -> bool:
        """Return True when the node responds successfully."""
        try:
            response = await self._http.get("/v1.0/api/health")
            return response.is_success
        except httpx.HTTPError:
            return False

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        response = await self._http.request(request.method, request.path, json=request.body)
        if missing and response.status_code == 404:
            return None
        _raise_for_status(response)
        return response.json() if response.content else {}

    async def _get_text(self, path: str, accept: str) -> str:
        response = await self._http.get(path, headers={"Accept": accept})
        _raise_for_status(response)
        return response.text

    async def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        response = await self._http.request(request.method, request.path, **_file_arguments(request))
        if missing and response.status_code == 404:
            return None
        _raise_for_status(response)
        return _file_response(request, response)

    async def create_container(
        self,
        name: str,
        tags: dict[str, str] | None = None,
        default_ttl_seconds: int | None = None,
        protection_policy_id: str | None = None,
        volatile: bool = False,
    ) -> Container:
        """Create a container, optionally with a default TTL for objects written into it and a protection policy."""
        response = await self._http.put(
            "/v1.0/containers",
            json=_container_create_body(name, tags, default_ttl_seconds, protection_policy_id, volatile),
        )
        _raise_for_status(response)
        return Container.from_wire(response.json())

    async def read_container(self, name: str) -> Container | None:
        """Read a container, or return None when it does not exist."""
        response = await self._http.get(f"/v1.0/containers/{quote(name, safe='')}")
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return Container.from_wire(response.json())

    async def set_container_default_ttl(self, name: str, seconds: int | None) -> Container:
        """Set the TTL applied to objects written without an explicit expiry. None or 0 clears it."""
        response = await self._http.put(
            f"/v1.0/containers/{quote(name, safe='')}/default-ttl", json={"Seconds": seconds or None}
        )
        _raise_for_status(response)
        return Container.from_wire(response.json())

    async def delete_container(self, name: str, force: bool = False) -> None:
        """Delete a container, optionally deleting its objects first."""
        path = f"/v1.0/containers/{quote(name, safe='')}"
        if force:
            path += "?force=true"
        _raise_for_status(await self._http.delete(path))

    async def read_container_versioning(self, name: str) -> VersioningState:
        """Read a container's versioning state (``GET .../versioning``)."""
        response = await self._http.get(_container_path(name, "/versioning"))
        _raise_for_status(response)
        return VersioningState.parse(response.json().get("State"))

    async def set_container_versioning(self, name: str, state: VersioningState | str) -> VersioningState:
        """Enable or suspend versioning (``PUT .../versioning``) and return the state now in effect.

        A container that has been versioned cannot return to ``UNVERSIONED``: that raises
        :class:`~pepperx.InvalidVersioningTransitionError`.
        """
        response = await self._http.put(_container_path(name, "/versioning"), json=_versioning_body(state))
        _raise_for_status(response)
        return VersioningState.parse(response.json().get("State"))

    async def read_container_retention(self, name: str) -> ContainerRetention:
        """Read a container's version retention (``GET .../retention``)."""
        response = await self._http.get(_container_path(name, "/retention"))
        _raise_for_status(response)
        return ContainerRetention.from_wire(response.json())

    async def set_container_retention(self, name: str, retention: ContainerRetention) -> ContainerRetention:
        """Replace a container's version retention (``PUT .../retention``; all three values) and return
        the stored values. A value out of range raises :class:`~pepperx.PepperXError` (400)."""
        response = await self._http.put(_container_path(name, "/retention"), json=retention.to_wire())
        _raise_for_status(response)
        return ContainerRetention.from_wire(response.json())

    async def write_object(
        self,
        container: str,
        key: KeyLike,
        data: bytes,
        content_type: str | None = None,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        no_overwrite: bool = False,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        no_expiry: bool = False,
        *,
        user_metadata: Mapping[str, str] | None = None,
        content_disposition: str | None = None,
        content_encoding: str | None = None,
        content_language: str | None = None,
        cache_control: str | None = None,
        expires_header: str | None = None,
        if_match: str | None = None,
        if_none_match: str | None = None,
    ) -> ObjectWriteResult:
        """Write an object. Expiry options, user metadata and content headers (with the JSON fallback for a
        value that is not US-ASCII), and the ``if_match``/``if_none_match`` conditions behave as in
        :meth:`PepperXClient.write_object`."""
        attributes = _ObjectAttributes(
            user_metadata, content_disposition, content_encoding, content_language, cache_control, expires_header
        )
        method, path, arguments = _build_write(
            _object_path(container, key), data, content_type, labels, tags, metadata_object, no_overwrite,
            ttl_seconds, expires_utc, no_expiry, attributes, if_match, if_none_match,
        )  # fmt: skip
        response = await self._http.request(method, path, **arguments)
        _raise_for_write(response, if_match is not None or if_none_match is not None)
        return ObjectWriteResult.from_wire(response.json())

    async def _get_raw(self, path: str, headers: dict[str, str] | None = None) -> tuple[httpx.Response, bytes]:
        """``GET`` a path and return the response with its body exactly as sent (see
        :meth:`PepperXClient._get_raw`: a stored ``Content-Encoding`` is not decoded)."""
        async with self._http.stream("GET", path, headers=headers) as response:
            if response.status_code == 304 or not response.is_success:
                await response.aread()
                return response, b""
            if response.is_stream_consumed:  # a transport that read the body already (httpx.MockTransport)
                return response, response.content
            return response, b"".join([chunk async for chunk in response.aiter_raw()])

    async def iterate_zip(
        self, container: str, entries: Iterable[KeyLike | FileEntryReference]
    ) -> AsyncIterator[bytes]:
        """Read files and folders, with everything in them, as one zip archive (``POST .../fs/zip``), in chunks that
        arrive while the server writes them. ``entries`` is 1 to 1000 paths or :class:`~pepperx.FileEntryReference`
        objects; an empty path is the whole container. Links that leave the archive, structured values, and files that
        cannot be read are listed in its ``NOT INCLUDED.txt``. The iterator raises when the server could not finish the
        archive; what came until then is not one."""
        async with self._http.stream("POST", zip_path(container), json=entries_body(entries)) as response:
            if not response.is_success:
                await response.aread()
                _raise_for_status(response)
            async for chunk in response.aiter_raw():
                yield chunk

    async def read_object(
        self,
        container: str,
        key: KeyLike,
        version_id: str | None = None,
        *,
        if_match: str | None = None,
        if_none_match: str | None = None,
        if_modified_since: datetime | None = None,
        if_unmodified_since: datetime | None = None,
    ) -> ObjectReadResult | None:
        """Read an object (or, with ``version_id``, one version) into memory, or return None when it does
        not exist. Attributes, raw bytes, and the conditional read options behave as in
        :meth:`PepperXClient.read_object` (``not_modified`` on 304, :class:`~pepperx.PreconditionFailedError`
        on 412)."""
        headers = _read_condition_headers(if_match, if_none_match, if_modified_since, if_unmodified_since)
        response, data = await self._get_raw(_object_path(container, key, version_id), headers or None)
        if _absent(response):
            return None
        if response.status_code != 304:
            _raise_for_status(response)
        return _read_result(response, data)

    async def read_object_metadata(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectMetadata | None:
        """Read an object's metadata (or, with ``version_id``, one version's), or return None when it does
        not exist. Behaves as :meth:`PepperXClient.read_object_metadata`."""
        response = await self._http.get(_object_metadata_path(container, key, version_id))
        if _absent(response):
            return None
        _raise_for_status(response)
        return ObjectMetadata.from_wire(response.json())

    async def update_object_metadata(
        self,
        container: str,
        key: KeyLike,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        clear_object: bool = False,
        version_id: str | None = None,
        file_attributes: FileAttributes | dict[str, Any] | None = None,
    ) -> ObjectWriteResult:
        """Update an object's metadata, preserving its payload. Behaves as
        :meth:`PepperXClient.update_object_metadata`."""
        body = update_metadata_to_wire(labels, tags, metadata_object, clear_object, file_attributes)
        response = await self._http.put(_object_metadata_path(container, key, version_id), json=body)
        _raise_for_status(response)
        return ObjectWriteResult.from_wire(response.json())

    async def update_expiry(
        self,
        container: str,
        key: KeyLike,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        condition: ExpiryCondition = ExpiryCondition.ALWAYS,
    ) -> ObjectExpiryResult | None:
        """Set, change, or clear an object's expiry, or return None when it does not exist.

        Behaves as :meth:`PepperXClient.update_expiry`.
        """
        request = UpdateExpiryRequest(ttl_seconds=ttl_seconds, expires_utc=expires_utc, condition=condition)
        response = await self._http.put(_object_expiry_path(container, key), json=request.to_wire())
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return ObjectExpiryResult.from_wire(response.json())

    async def object_exists(self, container: str, key: KeyLike, version_id: str | None = None) -> bool:
        """Return True when the object (or, with ``version_id``, that version) exists and has content."""
        response = await self._http.head(_object_path(container, key, version_id))
        return response.status_code not in (404, 405)

    async def delete_object(self, container: str, key: KeyLike, version_id: str | None = None) -> bool:
        """Delete an object, or with ``version_id`` one version of it. Returns False when it did not exist."""
        return (await self.delete_object_with_result(container, key, version_id)).deleted

    async def delete_object_with_result(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectDeleteResult:
        """Delete an object, or one version of it, and describe what the delete did.

        Without ``version_id`` in a versioned container the delete leaves a delete marker
        (``delete_marker_created`` True, ``version_id`` the marker's). With ``version_id`` that version or
        marker is removed permanently (``is_delete_marker`` True when it was a marker; removing the latest
        marker undeletes the key). ``deleted`` is False when the object did not exist; an unknown version
        raises :class:`~pepperx.NoSuchVersionError`.
        """
        response = await self._http.delete(_object_path(container, key, version_id))
        if _absent(response):
            return ObjectDeleteResult(deleted=False)
        _raise_for_status(response)
        return ObjectDeleteResult.from_headers(response.headers, version_id)

    async def restore_version(self, container: str, key: KeyLike, version_id: str) -> RestoreVersionResult:
        """Copy version ``version_id`` of the key to a new current version: the undo of an overwrite or a
        delete. The source version stays. A delete marker raises :class:`~pepperx.MethodNotAllowedError` and
        an unknown version :class:`~pepperx.NoSuchVersionError`."""
        response = await self._http.post(_restore_path(container, key, version_id))
        _raise_for_status(response)
        return RestoreVersionResult.from_wire(response.json())

    async def list_versions(self, container: str, query: ObjectVersionQuery | None = None) -> ObjectVersionPage:
        """One page of the container's versions and delete markers (``GET .../versions``, S3
        ``ListObjectVersions``), in key order and newest first within a key."""
        response = await self._http.get(
            _container_path(container, "/versions"), params=(query or ObjectVersionQuery()).to_params()
        )
        _raise_for_status(response)
        return ObjectVersionPage.from_wire(response.json())

    async def enumerate_versions(self, container: str, query: ObjectVersionQuery | None = None) -> ObjectVersionPage:
        """The same listing with the query in a JSON body (``POST .../versions/enumerate``), for prefixes
        and markers too long for a URL."""
        response = await self._http.post(
            _container_path(container, "/versions/enumerate"), json=(query or ObjectVersionQuery()).to_wire()
        )
        _raise_for_status(response)
        return ObjectVersionPage.from_wire(response.json())

    async def iterate_version_pages(
        self, container: str, query: ObjectVersionQuery | None = None
    ) -> AsyncIterator[ObjectVersionPage]:
        """Yield every page of the version listing, following ``next_key_marker`` and
        ``next_version_id_marker`` until the listing is not truncated."""
        current: ObjectVersionQuery | None = query or ObjectVersionQuery()
        while current is not None:
            page = await self.enumerate_versions(container, current)
            yield page
            current = page.next_query(current)

    async def iterate_versions(
        self, container: str, query: ObjectVersionQuery | None = None
    ) -> AsyncIterator[ObjectVersion]:
        """Yield every version and delete marker of the listing, across pages."""
        async for page in self.iterate_version_pages(container, query):
            for version in page.versions:
                yield version

    async def list_object_versions(self, container: str, key: KeyLike) -> list[ObjectVersion]:
        """Every version and delete marker of one key, newest first."""
        versions = self.iterate_versions(container, _key_versions_query(key))
        return [v async for v in versions if _version_matches(v, key)]

    async def enumerate_objects(
        self, container: str, query: EnumerationQuery | None = None
    ) -> EnumerationResult[ObjectMetadata]:
        """Enumerate or search objects within a container."""
        response = await self._http.post(
            f"/v1.0/containers/{quote(container, safe='')}/objects/enumerate",
            json=(query or EnumerationQuery()).to_wire(),
        )
        _raise_for_status(response)
        return _objects_page(response.json())

    async def search(self, query: EnumerationQuery | None = None) -> EnumerationResult[ObjectMetadata]:
        """Search objects across containers."""
        response = await self._http.post("/v1.0/objects/enumerate", json=(query or EnumerationQuery()).to_wire())
        _raise_for_status(response)
        return _objects_page(response.json())

    async def statistics(self) -> Statistics:
        """Read aggregate statistics."""
        response = await self._http.get("/v1.0/admin/stats")
        _raise_for_status(response)
        return Statistics.from_wire(response.json())

    # ------------------------------------------------------------- mode and health

    async def health_info(self) -> HealthInfo:
        """Read the node's health report, including its :class:`ServerMode`."""
        response = await self._http.get("/v1.0/api/health")
        _raise_for_status(response)
        return HealthInfo.from_wire(response.json())

    async def server_mode(self) -> ServerMode:
        """Return the mode the node runs in."""
        return (await self.health_info()).mode

    async def memory_statistics(self) -> MemoryStatistics:
        """Read memory accounting from a Memory-mode node.

        ``GET /v1.0/admin/memory``. A Durable node answers with ``applicable`` False and zero
        counters; it does not raise.
        """
        response = await self._http.get("/v1.0/admin/memory")
        _raise_for_status(response)
        return MemoryStatistics.from_wire(response.json())

    async def top_keys(
        self,
        count: int | None = None,
        container: str | None = None,
        value_type: ValueType | str | None = None,
    ) -> TopKeysResponse:
        """List the largest keys on a Memory-mode node, optionally of one value type.

        ``GET /v1.0/admin/memory/top-keys``. A Durable node answers with ``applicable`` False and no keys.
        """
        response = await self._http.get(
            "/v1.0/admin/memory/top-keys", params=_top_keys_params(count, container, value_type)
        )
        _raise_for_status(response)
        return TopKeysResponse.from_wire(response.json())

    async def update_memory(self, update: MemoryUpdateRequest) -> MemoryStatistics:
        """Change a Memory-mode node's memory limit, eviction policy, or sampling at once.

        ``PUT /v1.0/admin/memory``, as Redis ``CONFIG SET`` does; the node also saves it to its
        settings file. Raises :class:`~pepperx.NotSupportedInModeError` on a Durable node.
        """
        response = await self._http.put("/v1.0/admin/memory", json=update.to_wire())
        _raise_for_status(response)
        return MemoryStatistics.from_wire(response.json())

    async def read_settings(self) -> ServerSettings:
        """Read the node's settings (``GET /v1.0/admin/settings``), including the ``Memory``,
        ``StructuredValues``, and ``RespDataTypes`` blocks."""
        response = await self._http.get("/v1.0/admin/settings")
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    async def update_settings(self, update: SettingsUpdateRequest) -> ServerSettings:
        """Apply a partial settings update (``PUT /v1.0/admin/settings``) and save it to the settings file.

        ``applied_live`` names what took effect at once and ``restart_required`` what waits for the
        next start; a mode switch adds a data-loss notice to ``warnings``. A setting that has another
        value for the whole cluster raises a 409 ``CONFLICT``: change it with
        :meth:`update_cluster_settings`, or release it first with :meth:`release_cluster_setting`.
        """
        response = await self._http.put("/v1.0/admin/settings", json=update.to_wire())
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    async def update_cluster_settings(self, update: SettingsUpdateRequest) -> ServerSettings:
        """Give settings one value for the whole cluster (``PUT /v1.0/admin/settings?scope=cluster``).

        Every running controller uses them within moments, and one that starts later uses them from its
        start. One controller alone cannot change them until they are released with
        :meth:`release_cluster_setting`. The controller waits up to 5 seconds for the others. Returns the
        settings of the controller that answers; ``cluster`` says what became of the change on each.
        ``mode`` cannot be set for the cluster. Raises :class:`~pepperx.NotSupportedInModeError` in Memory
        mode.
        """
        response = await self._http.put("/v1.0/admin/settings?scope=cluster", json=update.to_wire())
        _raise_for_status(response)
        return ServerSettings.from_wire(response.json())

    async def read_cluster_settings(self) -> ClusterSettings:
        """Read the settings that have one value for the whole cluster, and which controllers use them
        (``GET /v1.0/admin/settings/cluster``). Raises :class:`~pepperx.NotSupportedInModeError` in
        Memory mode."""
        response = await self._http.get("/v1.0/admin/settings/cluster")
        _raise_for_status(response)
        return ClusterSettings.from_wire(response.json())

    async def release_cluster_setting(self, name: str) -> ClusterSettings | None:
        """Let each controller have its own value of a setting again
        (``DELETE /v1.0/admin/settings/cluster/{name}``).

        Each keeps the value that it has until it is given another. ``name`` is the field of
        :class:`~pepperx.SettingsUpdateRequest` (``distributed_repair_concurrency``) or the name as
        ``ClusterSettings.settings`` has it (``DistributedRepairConcurrency``). Returns what the cluster
        still has, or None when the setting was not set for the cluster. Raises
        :class:`~pepperx.NotSupportedInModeError` in Memory mode.
        """
        response = await self._http.delete(_cluster_setting_path(name))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return ClusterSettings.from_wire(response.json())

    async def read_index_info(self, container: str, name: str) -> SearchIndexInfo | None:
        """Read a search index's definition and statistics through the REST index route
        (``GET /v1.0/containers/{container}/indexes/{name}``, the ``FT.INFO`` fields as JSON).
        Returns None when the container or the index does not exist."""
        response = await self._http.get(_index_path(container, name))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return SearchIndexInfo.from_reply(response.json())

    async def restart(self, confirm_data_loss: bool = False) -> None:
        """Ask the node to restart. A Memory-mode node loses its data and requires ``confirm_data_loss``;
        without it the call raises :class:`~pepperx.DataLossConfirmationRequiredError`."""
        path = "/v1.0/admin/restart" + ("?confirmDataLoss=true" if confirm_data_loss else "")
        _raise_for_status(await self._http.post(path))

    # -------------------------------------------------------------- structured values

    async def read_value(
        self, container: str, key: KeyLike, offset: int | None = None, count: int | None = None
    ) -> ValueReadResult | None:
        """Read a key as a value, or return None when it does not exist.

        A structured value arrives as its typed envelope in ``value``, paged by ``offset`` and
        ``count`` (members); a string arrives as bytes in ``data``.
        """
        response, data = await self._get_raw(_value_path(container, key, offset, count))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return _value_result(key, response, data)

    async def read_value_as(
        self, container: str, key: KeyLike, cls: type[E], offset: int | None = None, count: int | None = None
    ) -> E | None:
        """Read a key as a specific envelope class (for example :class:`HashValue`).

        Returns None when the key does not exist and raises TypeError when it holds another type.
        """
        return _typed(await self.read_value(container, key, offset, count), cls)

    async def read_value_pages(
        self, container: str, key: KeyLike, page_size: int = 100
    ) -> AsyncIterator[ValueReadResult]:
        """Yield successive pages of a structured value's members until every member was read."""
        offset = 0
        while True:
            page = await self.read_value(container, key, offset, page_size)
            if page is None or page.value is None:
                return
            yield page
            offset += page_size
            if offset >= page.member_count:
                return

    async def write_value(
        self,
        container: str,
        key: KeyLike,
        value: ValueEnvelope,
        labels: list[str] | None = None,
        tags: dict[str, str] | None = None,
        metadata_object: Any | None = None,
        no_overwrite: bool = False,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        no_expiry: bool = False,
    ) -> ObjectWriteResult:
        """Create or replace a key with a structured value, whatever the key held before.

        An envelope with no members deletes the key (the result's ``deleted`` is True). Metadata and
        expiry options behave as in :meth:`write_object`.
        """
        path = _object_path(container, key)
        if no_overwrite:
            path += "&nooverwrite=true"
        headers = _write_headers(VALUE_CONTENT_TYPE, labels, tags, metadata_object, ttl_seconds, expires_utc, no_expiry)
        response = await self._http.put(path, content=value.to_json().encode("utf-8"), headers=headers)
        _raise_for_status(response)
        return ObjectWriteResult.from_wire(response.json())

    # ------------------------------------------------------------- command interface

    async def execute_command(
        self,
        container: str,
        key: KeyLike | None,
        command: str | CommandRequest,
        *arguments: Argument,
        argument_encoding: str | None = None,
    ) -> CommandReply:
        """Run one data-type command against one key: ``str`` or ``bytes``, ``""`` for the empty key, and
        None for keyless commands.

        Raises :class:`~pepperx.CommandError` with the Redis text on a Redis error and
        :class:`~pepperx.CommandNotAllowedError` for commands that run only over RESP.
        """
        request = _command_request(key, command, arguments, argument_encoding)
        response = await self._http.post(_command_path(container, request.key), json=_command_body(request))
        _raise_for_status(response)
        return CommandReply.from_wire(response.json())

    async def execute_transaction(self, container: str, transaction: TransactionRequest) -> TransactionResult:
        """Run commands atomically. ``executed`` is False when a watched key changed."""
        response = await self._http.post(
            f"/v1.0/containers/{quote(container, safe='')}/transaction", json=transaction.to_wire()
        )
        _raise_for_status(response)
        return TransactionResult.from_wire(response.json())

    def _run(self, container: str, request: CommandRequest, convert: Callable[[CommandReply], R]) -> Any:
        return self._run_async(container, request, convert)

    async def _run_async(self, container: str, request: CommandRequest, convert: Callable[[CommandReply], R]) -> R:
        return convert(await self.execute_command(container, request.key, request))

    async def _run_script(self, container: str, by_sha: CommandRequest, by_source: CommandRequest) -> CommandReply:
        try:
            return await self.execute_command(container, None, by_sha)
        except CommandError as ex:
            if not ex.is_no_script:
                raise
        return await self.execute_command(container, None, by_source)

    # ------------------------------------------------------------------------ backups

    async def create_backup(self, request: BackupCreateRequest | None = None, run_async: bool = False) -> Backup:
        """Back up one container or the whole node. With ``run_async`` the call returns at once with
        the record in state ``CREATING``; read it to follow progress. Memory mode raises
        :class:`~pepperx.NotSupportedInModeError`."""
        path = "/v1.0/backups" + ("?async=true" if run_async else "")
        response = await self._http.post(path, json=(request or BackupCreateRequest()).to_wire())
        _raise_for_status(response)
        return Backup.from_wire(response.json())

    async def list_backups(
        self, max_results: int = 100, continuation_token: str | None = None, container: str | None = None
    ) -> EnumerationResult[Backup]:
        """List backups, newest first."""
        response = await self._http.get(
            "/v1.0/backups", params=_backup_list_params(max_results, continuation_token, container)
        )
        _raise_for_status(response)
        return _backups_page(response.json())

    async def read_backup(self, backup_id: str) -> Backup | None:
        """Read a backup, or return None when it does not exist."""
        response = await self._http.get(f"/v1.0/backups/{quote(backup_id, safe='')}")
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return Backup.from_wire(response.json())

    async def delete_backup(self, backup_id: str) -> bool:
        """Delete a backup. Returns False when it did not exist."""
        response = await self._http.delete(f"/v1.0/backups/{quote(backup_id, safe='')}")
        if response.status_code == 404:
            return False
        _raise_for_status(response)
        return True

    async def restore_backup(self, backup_id: str, request: BackupRestoreRequest | None = None) -> BackupRestoreResult:
        """Restore a backup into its containers or into ``request.target_container``."""
        response = await self._http.post(
            f"/v1.0/backups/{quote(backup_id, safe='')}/restore", json=(request or BackupRestoreRequest()).to_wire()
        )
        _raise_for_status(response)
        return BackupRestoreResult.from_wire(response.json())

    # ---------------------------------------------------------------------- snapshots

    async def read_snapshot_object(
        self, container: str, snapshot: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectReadResult | None:
        """Read an object as a snapshot holds it, or return None when the snapshot or the key is not there (see
        :meth:`PepperXClient.read_snapshot_object`)."""
        response, data = await self._get_raw(snapshot_object_path(container, snapshot, key, version_id))
        if response.status_code == 404:
            return None
        _raise_for_status(response)
        return _read_result(response, data)
