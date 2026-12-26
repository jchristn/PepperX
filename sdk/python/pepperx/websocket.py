"""Typed WebSocket client for PepperX.

Operations are correlated to responses by identifier, so many may be in flight on one connection.
The same connection also carries server-pushed change notifications for any subscriptions it holds.
"""

from __future__ import annotations

import asyncio
import base64
import inspect
import json
import logging
import uuid
from collections.abc import AsyncIterator, Mapping
from datetime import datetime
from typing import Any, Callable, TypeVar, Union
from urllib.parse import quote

import websockets

from .analytics import AnalyticsWebsocketMethods
from .auth import AuthLike, AuthMode, PepperXAuth, build_auth
from .datatypes import DataTypeCommands
from .errors import CommandError, PepperXError, classify_error, create_error
from .file_holds import AsyncFileHoldMethods
from .files import AsyncFileMethods, _FileRequest, _FileResponse, websocket_data
from .keys import KeyLike, key_fields, key_text, key_to_bytes
from .models import (
    ApiError,
    Backup,
    BackupCreateRequest,
    BackupRestoreRequest,
    BackupRestoreResult,
    Container,
    ContainerRetention,
    EnumerationQuery,
    EnumerationResult,
    ExpiryCondition,
    FileAttributes,
    HealthInfo,
    MemoryStatistics,
    MemoryUpdateRequest,
    ObjectDeleteResult,
    ObjectEventFilter,
    ObjectEventType,
    ObjectExpiryResult,
    ObjectMetadata,
    ObjectNotification,
    ObjectReadResult,
    ObjectVersion,
    ObjectVersionPage,
    ObjectVersionQuery,
    ObjectWriteResult,
    OverflowNotification,
    RestoreVersionResult,
    ServerMode,
    Snapshot,
    SnapshotCreateRequest,
    SnapshotListRequest,
    SnapshotObjectListRequest,
    SnapshotObjectRecord,
    Statistics,
    Subscription,
    TopKeysResponse,
    UpdateExpiryRequest,
    ValueType,
    VersioningState,
    _parse_optional_datetime,
    format_expiry,
    update_metadata_to_wire,
)
from .smb import AsyncSmbMethods
from .storage import AsyncStorageMethods, _page, _StorageRequest
from .values import (
    Argument,
    CommandReply,
    CommandRequest,
    TransactionRequest,
    TransactionResult,
    ValueEnvelope,
    ValueReadResult,
)

E = TypeVar("E", bound=ValueEnvelope)
R = TypeVar("R")

_DEFAULT_TIMEOUT = 100.0
_DEFAULT_NOTIFICATION_QUEUE_SIZE = 1000
_LOGGER = logging.getLogger("pepperx")
_CLOSED = object()

PushMessage = Union[ObjectNotification, OverflowNotification]
NotificationCallback = Callable[[ObjectNotification], Any]
OverflowCallback = Callable[[OverflowNotification], Any]


def _absent(response: dict[str, Any]) -> bool:
    """True for a 404 that means "no such object", not an unknown version (``NoSuchVersion``, which raises)."""
    if response.get("StatusCode") != 404:
        return False
    error = response.get("Error") or {}
    return error.get("Error") != ApiError.NO_SUCH_VERSION.value


def _ws_read_result(response: dict[str, Any]) -> ObjectReadResult:
    """Build a read result from an ``ObjectRead`` response: the payload plus the fields of ``Result``."""
    payload = response.get("DataBase64")
    result = response.get("Result") or {}
    return ObjectReadResult(
        data=base64.b64decode(payload) if payload else b"",
        content_type=result.get("ContentType"),
        extent_id=result.get("ExtentId"),
        sha256=result.get("Sha256"),
        has_metadata_object=result.get("HasMetadataObject", False),
        expires_utc=_parse_optional_datetime(result.get("ExpiresUtc")),
        version_id=result.get("VersionId"),
        user_metadata=dict(result.get("UserMetadata") or {}),
        content_disposition=result.get("ContentDisposition"),
        content_encoding=result.get("ContentEncoding"),
        content_language=result.get("ContentLanguage"),
        cache_control=result.get("CacheControl"),
        expires_header=result.get("ExpiresHeader"),
        etag=_quoted(result.get("Etag")),
        file_attributes=FileAttributes.from_wire(result.get("FileAttributes")),
    )


def _quoted(etag: str | None) -> str | None:
    """The ETag quoted as REST sends it; the WebSocket result carries it bare."""
    if not etag:
        return None
    return etag if etag.startswith('"') else '"' + etag + '"'


async def _connect_with_headers(url: str, headers: dict[str, str]) -> Any:
    """Open a connection with extra upgrade headers.

    websockets 14 and later take ``additional_headers``; earlier versions take ``extra_headers``.
    """
    major = int(str(getattr(websockets, "__version__", "14")).split(".")[0])
    if major >= 14:
        return await websockets.connect(url, max_size=None, additional_headers=headers)
    return await websockets.connect(url, max_size=None, extra_headers=headers)


class AsyncPepperXWebsocketClient(
    DataTypeCommands,
    AnalyticsWebsocketMethods,
    AsyncStorageMethods,
    AsyncFileMethods,
    AsyncSmbMethods,
    AsyncFileHoldMethods,
):
    """Asynchronous client for the PepperX WebSocket surface.

    Call :meth:`connect` before issuing operations, then :meth:`close` when finished, or use the
    client as an async context manager.

    Change notifications for :meth:`subscribe` arrive on the receive loop. Consume them with
    callbacks registered through :meth:`on_notification` and :meth:`on_overflow`, or by iterating
    :meth:`notifications`. Pushed messages are buffered for the iterator in a queue of at most
    ``notification_queue_size`` entries (the oldest is discarded when it is full); pass 0 to disable
    the queue when only callbacks are used.
    """

    def __init__(
        self,
        url: str = "ws://localhost:8002/",
        timeout: float = _DEFAULT_TIMEOUT,
        notification_queue_size: int = _DEFAULT_NOTIFICATION_QUEUE_SIZE,
        auth: AuthLike | None = None,
        token_in_query: bool = False,
    ) -> None:
        """Create a client.

        Args:
            url: WebSocket URL.
            timeout: Seconds an operation waits for its response.
            notification_queue_size: Size of the notification queue; 0 disables it.
            auth: Authentication for PepperX.Warden: a :class:`~pepperx.auth.PepperXAuth` (share a REST client's
                ``auth`` to use one session) or the keyword arguments to build one. The credentials travel as headers
                on the upgrade request. A session of its own needs ``token_base_url`` (Warden's REST data port).
                Omit it (the default) for a bare PepperX node.
            token_in_query: Send a session or bearer token as the ``access_token`` query parameter instead of a
                header. Default False.
        """
        if not url:
            raise ValueError("url is required.")
        self.url = url
        self.auth: PepperXAuth | None = build_auth(auth)
        self._token_in_query = token_in_query
        self.timeout = timeout
        self._socket: Any | None = None
        self._pending: dict[str, asyncio.Future] = {}
        self._reader: asyncio.Task | None = None
        self._notification_callbacks: list[NotificationCallback] = []
        self._overflow_callbacks: list[OverflowCallback] = []
        self._callback_tasks: set[asyncio.Future[Any]] = set()
        self._queue_size = max(0, notification_queue_size)
        self._queue: asyncio.Queue | None = None

    async def __aenter__(self) -> AsyncPepperXWebsocketClient:
        await self.connect()
        return self

    async def __aexit__(self, *args: Any) -> None:
        await self.close()

    @property
    def is_connected(self) -> bool:
        """Whether the client currently holds an open connection."""
        return self._socket is not None

    async def connect(self) -> None:
        """Connect to the server and start the receive loop."""
        if self._socket is not None:
            return
        url = self.url
        headers: dict[str, str] = {}
        if self.auth is not None:
            token = await self.auth.ensure_token_async()
            if self._token_in_query and self.auth.mode in (AuthMode.BEARER_TOKEN, AuthMode.SESSION_TOKEN):
                if token:
                    url += ("&" if "?" in url else "?") + "access_token=" + quote(token, safe="")
            else:
                # The upgrade is an HTTP GET without a body for the same path, query, and host; signing it covers those.
                http_url = "http" + url[2:] if url.lower().startswith("ws") else url
                headers = self.auth.headers_for("GET", http_url, None, token)
        if headers:
            self._socket = await _connect_with_headers(url, headers)
        else:
            self._socket = await websockets.connect(url, max_size=None)
        if self._queue_size > 0:
            self._queue = asyncio.Queue(maxsize=self._queue_size + 1)
        self._reader = asyncio.create_task(self._receive_loop())

    async def close(self) -> None:
        """Close the connection and fail any in-flight operations."""
        socket, self._socket = self._socket, None

        if self._reader is not None:
            self._reader.cancel()
            try:
                await self._reader
            except (asyncio.CancelledError, Exception):
                pass
            self._reader = None

        if socket is not None:
            await socket.close()

        for future in self._pending.values():
            if not future.done():
                future.set_exception(
                    PepperXError(ApiError.INTERNAL_ERROR, 499, "The client closed before a response arrived.")
                )
        self._pending.clear()
        self._end_notifications()

    # ------------------------------------------------------------- operations

    async def health(self) -> bool:
        """Return True when the node responds successfully."""
        response = await self._send("Health")
        return bool(response.get("Success"))

    async def _storage(self, request: _StorageRequest, missing: bool = False) -> Any:
        body = request.body if request.websocket_body is None else request.websocket_body
        response = await self._send(request.operation, container=request.container, key=request.key, body=body)
        if missing and response.get("StatusCode") == 404:
            return None
        return self._require(response)

    async def _file(self, request: _FileRequest, missing: bool = False) -> _FileResponse | None:
        if request.content is not None:
            response = await self._send(
                request.operation,
                container=request.container,
                body=request.websocket_body,
                data_base64=base64.b64encode(request.content).decode("ascii"),
            )
        else:
            response = await self._send(request.operation, container=request.container, body=request.websocket_body)
        status = response.get("StatusCode", 200)
        if missing and status == 404:
            return None
        self._raise(response)
        if request.raw:
            return _FileResponse(status, response.get("Result") or {}, websocket_data(response))
        return _FileResponse(status, response.get("Result") or {})

    async def create_container(
        self,
        name: str,
        tags: dict[str, str] | None = None,
        default_ttl_seconds: int | None = None,
        protection_policy_id: str | None = None,
        volatile: bool = False,
    ) -> Container:
        """Create a container, optionally with a default TTL for objects written into it and a protection policy."""
        body: dict[str, Any] = {"Name": name}
        if tags:
            body["Tags"] = tags
        if default_ttl_seconds is not None:
            body["DefaultTtlSeconds"] = default_ttl_seconds
        if protection_policy_id is not None:
            body["ProtectionPolicyId"] = protection_policy_id
        if volatile:
            body["Volatile"] = True
        response = await self._send("ContainerCreate", body=body)
        return Container.from_wire(self._require(response))

    async def read_container(self, name: str) -> Container | None:
        """Read a container, or return None when it does not exist."""
        response = await self._send("ContainerRead", container=name)
        if response.get("StatusCode") == 404:
            return None
        return Container.from_wire(self._require(response))

    async def delete_container(self, name: str) -> None:
        """Delete an empty container."""
        self._raise(await self._send("ContainerDelete", container=name))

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
        """Write an object. A key is ``str`` or ``bytes``; a key that is not valid UTF-8 travels as the
        envelope's ``KeyBase64``. The server refuses the empty key on every protocol.

        Pass at most one of ``ttl_seconds``, ``expires_utc``, and ``no_expiry``; with none, the
        container's default TTL applies, if it has one.

        ``user_metadata`` and the content headers are stored as with
        :meth:`PepperXClient.write_object <pepperx.PepperXClient.write_object>`; they travel as JSON, so any
        value survives. WebSockets take no write conditions: ``if_match`` or ``if_none_match`` raises
        ``ValueError`` before anything is sent (use the REST client for a conditional write).
        """
        if if_match is not None or if_none_match is not None:
            raise ValueError(
                "WebSocket writes take no conditions (if_match, if_none_match); use the REST client for a "
                "conditional write."
            )
        body: dict[str, Any] = {
            "DataBase64": base64.b64encode(data).decode("ascii"),
            "NoOverwrite": no_overwrite,
        }
        if content_type is not None:
            body["ContentType"] = content_type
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
        if user_metadata:
            body["UserMetadata"] = dict(user_metadata)
        for name, value in (
            ("ContentDisposition", content_disposition),
            ("ContentEncoding", content_encoding),
            ("ContentLanguage", content_language),
            ("CacheControl", cache_control),
            ("ExpiresHeader", expires_header),
        ):
            if value is not None:
                body[name] = value

        response = await self._send("ObjectWrite", container=container, key=key, body=body)
        return ObjectWriteResult.from_wire(self._require(response))

    async def read_object(self, container: str, key: KeyLike, version_id: str | None = None) -> bytes | None:
        """Read an object's payload (or, with ``version_id``, one version's), or return None when it does not
        exist. An unknown version raises :class:`~pepperx.NoSuchVersionError` and a delete marker's version
        ID :class:`~pepperx.MethodNotAllowedError`."""
        response = await self._send("ObjectRead", container=container, key=key, version_id=version_id)
        if _absent(response):
            return None
        self._raise(response)
        payload = response.get("DataBase64")
        return base64.b64decode(payload) if payload else b""

    async def read_object_result(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectReadResult | None:
        """Read an object's payload with its identifiers, expiry, version ID, user metadata, and content
        headers, or return None when it does not exist. ``version_id`` reads one version, as in
        :meth:`read_object`. WebSocket reads take no conditions."""
        response = await self._send("ObjectRead", container=container, key=key, version_id=version_id)
        if _absent(response):
            return None
        self._raise(response)
        return _ws_read_result(response)

    async def read_object_metadata(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectMetadata | None:
        """Read an object's metadata (or, with ``version_id``, one version's; a delete marker's has
        ``is_delete_marker`` True), or return None when it does not exist."""
        response = await self._send("ObjectReadMetadata", container=container, key=key, version_id=version_id)
        if _absent(response):
            return None
        return ObjectMetadata.from_wire(self._require(response))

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
        """Update an object's metadata, preserving its payload (``ObjectUpdateMetadata``). Behaves as
        :meth:`PepperXClient.update_object_metadata`: None leaves a field unchanged, ``version_id`` addresses
        one version (a noncurrent version takes labels and tags only), and ``file_attributes`` cannot be
        combined with ``version_id``. A missing object raises :class:`~pepperx.PepperXError` (404), an
        unknown version :class:`~pepperx.NoSuchVersionError`."""
        body = update_metadata_to_wire(labels, tags, metadata_object, clear_object, file_attributes)
        response = await self._send(
            "ObjectUpdateMetadata", container=container, key=key, body=body, version_id=version_id
        )
        return ObjectWriteResult.from_wire(self._require(response))

    async def update_expiry(
        self,
        container: str,
        key: KeyLike,
        ttl_seconds: int | None = None,
        expires_utc: datetime | str | None = None,
        condition: ExpiryCondition = ExpiryCondition.ALWAYS,
    ) -> ObjectExpiryResult | None:
        """Set, change, or clear an object's expiry, or return None when it does not exist.

        Pass ``ttl_seconds`` or ``expires_utc`` (not both); pass neither to clear the expiry. The
        result's ``applied`` is False when ``condition`` was not met.
        """
        request = UpdateExpiryRequest(ttl_seconds=ttl_seconds, expires_utc=expires_utc, condition=condition)
        response = await self._send("ObjectUpdateExpiry", container=container, key=key, body=request.to_wire())
        if response.get("StatusCode") == 404:
            return None
        return ObjectExpiryResult.from_wire(self._require(response))

    async def delete_object(self, container: str, key: KeyLike, version_id: str | None = None) -> bool:
        """Delete an object, or with ``version_id`` one version or delete marker permanently. Returns False
        when it did not exist."""
        return (await self.delete_object_with_result(container, key, version_id)).deleted

    async def delete_object_with_result(
        self, container: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectDeleteResult:
        """Delete an object, or one version of it, and describe what the delete did (``Deleted``,
        ``VersionId``, ``IsDeleteMarker``, ``DeleteMarkerCreated``, ``DeleteMarkerVersionId``,
        ``PromotedVersionId``). ``deleted`` is False when the object did not exist; an unknown version raises
        :class:`~pepperx.NoSuchVersionError`."""
        response = await self._send("ObjectDelete", container=container, key=key, version_id=version_id)
        if _absent(response):
            return ObjectDeleteResult(deleted=False)
        self._raise(response)
        result = response.get("Result")
        if isinstance(result, dict):
            return ObjectDeleteResult.from_wire(result)
        return ObjectDeleteResult(deleted=True, version_id=version_id)

    # -------------------------------------------------------------- versioning

    async def read_container_versioning(self, name: str) -> VersioningState:
        """Read a container's versioning state (``ContainerVersioningRead``)."""
        response = await self._send("ContainerVersioningRead", container=name)
        return VersioningState.parse(self._require(response).get("State"))

    async def set_container_versioning(self, name: str, state: VersioningState | str) -> VersioningState:
        """Enable or suspend versioning (``ContainerVersioningUpdate``) and return the state now in effect.
        ``UNVERSIONED`` after versioning raises :class:`~pepperx.InvalidVersioningTransitionError`."""
        value = state.value if isinstance(state, VersioningState) else str(state)
        response = await self._send("ContainerVersioningUpdate", container=name, body={"State": value})
        return VersioningState.parse(self._require(response).get("State"))

    async def read_container_retention(self, name: str) -> ContainerRetention:
        """Read a container's version retention (``ContainerRetentionRead``)."""
        response = await self._send("ContainerRetentionRead", container=name)
        return ContainerRetention.from_wire(self._require(response))

    async def set_container_retention(self, name: str, retention: ContainerRetention) -> ContainerRetention:
        """Replace a container's version retention (``ContainerRetentionUpdate``; all three values) and
        return the stored values."""
        response = await self._send("ContainerRetentionUpdate", container=name, body=retention.to_wire())
        return ContainerRetention.from_wire(self._require(response))

    async def list_versions(
        self, container: str, query: ObjectVersionQuery | None = None, key: KeyLike | None = None
    ) -> ObjectVersionPage:
        """One page of the container's versions and delete markers (``ObjectVersionList``); with ``key``,
        only that key's."""
        response = await self._send(
            "ObjectVersionList", container=container, key=key, body=(query or ObjectVersionQuery()).to_wire()
        )
        return ObjectVersionPage.from_wire(self._require(response))

    async def iterate_version_pages(
        self, container: str, query: ObjectVersionQuery | None = None, key: KeyLike | None = None
    ) -> AsyncIterator[ObjectVersionPage]:
        """Yield every page of the version listing, following ``next_key_marker`` and
        ``next_version_id_marker`` until the listing is not truncated."""
        current: ObjectVersionQuery | None = query or ObjectVersionQuery()
        while current is not None:
            page = await self.list_versions(container, current, key)
            yield page
            current = page.next_query(current)

    async def iterate_versions(
        self, container: str, query: ObjectVersionQuery | None = None, key: KeyLike | None = None
    ) -> AsyncIterator[ObjectVersion]:
        """Yield every version and delete marker of the listing, across pages."""
        async for page in self.iterate_version_pages(container, query, key):
            for version in page.versions:
                yield version

    async def list_object_versions(self, container: str, key: KeyLike) -> list[ObjectVersion]:
        """Every version and delete marker of one key, newest first."""
        return [v async for v in self.iterate_versions(container, None, key)]

    async def restore_version(self, container: str, key: KeyLike, version_id: str) -> RestoreVersionResult:
        """Copy version ``version_id`` of the key to a new current version (``ObjectVersionRestore``)."""
        response = await self._send("ObjectVersionRestore", container=container, key=key, version_id=version_id)
        return RestoreVersionResult.from_wire(self._require(response))

    async def enumerate_objects(
        self, container: str, query: EnumerationQuery | None = None
    ) -> EnumerationResult[ObjectMetadata]:
        """Enumerate or search objects within a container."""
        response = await self._send(
            "ObjectEnumerate", container=container, body=(query or EnumerationQuery()).to_wire()
        )
        payload = self._require(response)
        return EnumerationResult(
            success=payload.get("Success", True),
            max_results=payload.get("MaxResults", 100),
            continuation_token=payload.get("ContinuationToken"),
            end_of_results=payload.get("EndOfResults", True),
            total_records=payload.get("TotalRecords", 0),
            records_remaining=payload.get("RecordsRemaining", 0),
            objects=[ObjectMetadata.from_wire(o) for o in (payload.get("Objects") or [])],
        )

    async def statistics(self) -> Statistics:
        """Read aggregate statistics."""
        response = await self._send("AdminStats")
        return Statistics.from_wire(self._require(response))

    # ---------------------------------------------------------------- mode and memory

    async def health_info(self) -> HealthInfo:
        """Read the node's name, version, and mode (the mode comes from the statistics operation)."""
        info = HealthInfo.from_wire(self._require(await self._send("Health")))
        info.status = "Healthy"
        info.mode = (await self.statistics()).mode
        return info

    async def server_mode(self) -> ServerMode:
        """Return the mode the node runs in."""
        return (await self.statistics()).mode

    async def memory_statistics(self) -> MemoryStatistics:
        """Read memory accounting from a Memory-mode node with the ``Memory`` operation.

        A Durable node answers with ``applicable`` False and zero counters; it does not raise.
        """
        return MemoryStatistics.from_wire(self._require(await self._send("Memory")))

    async def top_keys(
        self,
        count: int | None = None,
        container: str | None = None,
        value_type: ValueType | str | None = None,
    ) -> TopKeysResponse:
        """List the largest keys on a Memory-mode node with the ``MemoryTopKeys`` operation.

        A Durable node answers with ``applicable`` False and no keys; it does not raise.
        """
        body: dict[str, Any] = {}
        if count is not None:
            body["Count"] = count
        if container:
            body["Container"] = container
        if value_type is not None:
            body["ValueType"] = ValueType(value_type).value
        return TopKeysResponse.from_wire(self._require(await self._send("MemoryTopKeys", body=body)))

    async def update_memory(self, update: MemoryUpdateRequest) -> MemoryStatistics:
        """Change a Memory-mode node's memory limit, eviction policy, or sampling with the
        ``MemoryUpdate`` operation. Raises :class:`~pepperx.NotSupportedInModeError` on a Durable node."""
        return MemoryStatistics.from_wire(self._require(await self._send("MemoryUpdate", body=update.to_wire())))

    # ------------------------------------------------------------- structured values

    async def read_value(
        self, container: str, key: KeyLike, offset: int | None = None, count: int | None = None
    ) -> ValueReadResult | None:
        """Read a key as a value, or return None when it does not exist.

        A structured value arrives as its typed envelope in ``value``, paged by ``offset`` and
        ``count``; a string arrives as bytes in ``data``.
        """
        body: dict[str, Any] = {}
        if offset is not None:
            body["Offset"] = offset
        if count is not None:
            body["Count"] = count
        response = await self._send("ObjectRead", container=container, key=key, body=body or None)
        if response.get("StatusCode") == 404:
            return None
        self._raise(response)
        result = response.get("Result") or {}
        read = ValueReadResult(
            key=key_text(key),
            key_bytes=key_to_bytes(key),
            value_type=ValueType.parse(result.get("ValueType")),
            version=result.get("Version", 0),
            member_count=result.get("MemberCount", 0),
            truncated=result.get("Truncated", False),
            expires_utc=_parse_optional_datetime(result.get("ExpiresUtc")),
            extent_id=result.get("ExtentId"),
        )
        envelope = result.get("Value")
        if read.value_type == ValueType.STRING or not isinstance(envelope, dict):
            payload = response.get("DataBase64")
            read.data = base64.b64decode(payload) if payload else b""
            return read
        read.value = ValueEnvelope.parse(envelope)
        read.truncated = read.truncated or read.value.truncated
        return read

    async def read_value_as(
        self, container: str, key: KeyLike, cls: type[E], offset: int | None = None, count: int | None = None
    ) -> E | None:
        """Read a key as a specific envelope class; None when missing, TypeError for another type."""
        result = await self.read_value(container, key, offset, count)
        if result is None:
            return None
        if not isinstance(result.value, cls):
            raise TypeError(f"The key holds a {result.value_type.value}, not a {cls.TYPE.value}.")
        return result.value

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
        """Create or replace a key with a structured value; an empty envelope deletes the key."""
        body: dict[str, Any] = {"ValueType": value.type.value, "Value": value.to_wire(), "NoOverwrite": no_overwrite}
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
        response = await self._send("ObjectWrite", container=container, key=key, body=body)
        return ObjectWriteResult.from_wire(self._require(response))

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
        None for keyless commands."""
        if isinstance(command, CommandRequest):
            request = command
            if key is not None:
                request.key = key
        else:
            request = CommandRequest(
                command=command, arguments=list(arguments), key=key, argument_encoding=argument_encoding
            )
        response = await self._send("Command", container=container, key=request.key, body=request.to_wire())
        return CommandReply.from_wire(self._require(response))

    async def execute_transaction(self, container: str, transaction: TransactionRequest) -> TransactionResult:
        """Run commands atomically. ``executed`` is False when a watched key changed."""
        response = await self._send("Transaction", container=container, body=transaction.to_wire())
        return TransactionResult.from_wire(self._require(response))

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

    # ---------------------------------------------------------------------- snapshots

    async def create_snapshot(self, container: str, request: SnapshotCreateRequest | None = None) -> Snapshot:
        """Take a snapshot of a container (``SnapshotCreate``). Returns once it is ready."""
        body = (request or SnapshotCreateRequest()).to_wire()
        return Snapshot.from_wire(self._require(await self._send("SnapshotCreate", container=container, body=body)))

    async def list_snapshots(
        self, container: str | None, request: SnapshotListRequest | None = None
    ) -> EnumerationResult[Snapshot]:
        """List a container's snapshots, newest first (``SnapshotList``); with ``container`` None, every
        container's."""
        body = (request or SnapshotListRequest()).to_wire()
        return _page(
            self._require(await self._send("SnapshotList", container=container, body=body)), Snapshot.from_wire
        )

    async def read_snapshot(self, container: str, snapshot: str) -> Snapshot | None:
        """Read a snapshot by name or identifier (``SnapshotRead``), or None when there is none."""
        response = await self._send("SnapshotRead", container=container, snapshot=snapshot)
        if response.get("StatusCode") == 404:
            return None
        return Snapshot.from_wire(self._require(response))

    async def list_snapshot_objects(
        self, container: str, snapshot: str, request: SnapshotObjectListRequest | None = None
    ) -> EnumerationResult[SnapshotObjectRecord]:
        """List a snapshot's objects in key order (``SnapshotObjectList``)."""
        body = (request or SnapshotObjectListRequest()).to_wire()
        response = await self._send("SnapshotObjectList", container=container, snapshot=snapshot, body=body)
        return _page(self._require(response), SnapshotObjectRecord.from_wire)

    async def read_snapshot_object(
        self, container: str, snapshot: str, key: KeyLike, version_id: str | None = None
    ) -> ObjectReadResult | None:
        """Read an object as a snapshot holds it (``SnapshotObjectRead``), or None when the snapshot or the key is
        not there. A structured value's ``data`` is its JSON value envelope, as over REST."""
        response = await self._send(
            "SnapshotObjectRead", container=container, key=key, version_id=version_id, snapshot=snapshot
        )
        if response.get("StatusCode") == 404:
            return None
        self._raise(response)
        result = _ws_read_result(response)
        fields = response.get("Result") or {}
        result.value_type = ValueType.parse(fields.get("ValueType"))
        result.version = int(fields.get("Version") or 0)
        if not response.get("DataBase64") and "Value" in fields:
            result.data = json.dumps(fields["Value"]).encode("utf-8")
            result.member_count = int(fields.get("MemberCount") or 0)
        return result

    # ------------------------------------------------------------------------ backups

    async def create_backup(self, request: BackupCreateRequest | None = None) -> Backup:
        """Back up one container or the whole node and wait for completion."""
        response = await self._send("BackupCreate", body=(request or BackupCreateRequest()).to_wire())
        return Backup.from_wire(self._require(response))

    async def list_backups(
        self, max_results: int = 100, continuation_token: str | None = None, container: str | None = None
    ) -> EnumerationResult[Backup]:
        """List backups, newest first."""
        body: dict[str, Any] = {"MaxResults": max_results}
        if continuation_token:
            body["ContinuationToken"] = continuation_token
        if container:
            body["Container"] = container
        payload = self._require(await self._send("BackupList", body=body))
        return EnumerationResult(
            success=payload.get("Success", True),
            max_results=payload.get("MaxResults", 100),
            continuation_token=payload.get("ContinuationToken"),
            end_of_results=payload.get("EndOfResults", True),
            total_records=payload.get("TotalRecords", 0),
            records_remaining=payload.get("RecordsRemaining", 0),
            objects=[Backup.from_wire(b) for b in (payload.get("Objects") or [])],
        )

    async def read_backup(self, backup_id: str) -> Backup | None:
        """Read a backup, or return None when it does not exist."""
        response = await self._send("BackupRead", key=backup_id)
        if response.get("StatusCode") == 404:
            return None
        return Backup.from_wire(self._require(response))

    async def delete_backup(self, backup_id: str) -> bool:
        """Delete a backup. Returns False when it did not exist."""
        response = await self._send("BackupDelete", key=backup_id)
        if response.get("StatusCode") == 404:
            return False
        self._raise(response)
        return True

    async def restore_backup(self, backup_id: str, request: BackupRestoreRequest | None = None) -> BackupRestoreResult:
        """Restore a backup into its containers or into ``request.target_container``."""
        response = await self._send("BackupRestore", key=backup_id, body=(request or BackupRestoreRequest()).to_wire())
        return BackupRestoreResult.from_wire(self._require(response))

    # ----------------------------------------------------------- notifications

    async def subscribe(
        self,
        containers: list[str] | None = None,
        key_prefix: str | None = None,
        event_types: list[ObjectEventType | str] | None = None,
        value_types: list[ValueType | str] | None = None,
    ) -> str:
        """Subscribe to object change events on this connection and return the subscription id.

        Every filter is optional; with none, every event in the cluster is delivered. Delivery is
        at-most-once with no replay, and the subscription ends when the connection closes.
        """
        event_filter = ObjectEventFilter(
            containers=containers,
            key_prefix=key_prefix,
            event_types=[ObjectEventType(t) for t in event_types] if event_types else None,
            value_types=[ValueType(t) for t in value_types] if value_types else None,
        )
        response = await self._send("Subscribe", body=event_filter.to_wire())
        return Subscription.from_wire(self._require(response)).subscription_id

    async def unsubscribe(self, subscription_id: str | None = None) -> int:
        """End one subscription, or every subscription on the connection when no id is given.

        Returns how many subscriptions ended, which is 0 when the id is unknown.
        """
        body = {"SubscriptionId": subscription_id} if subscription_id else None
        response = await self._send("Unsubscribe", body=body)
        if response.get("StatusCode") == 404:
            return 0
        return int(self._require(response).get("Unsubscribed", 0))

    def on_notification(self, callback: NotificationCallback) -> NotificationCallback:
        """Register a callback for each :class:`ObjectNotification`; usable as a decorator.

        Callbacks run on the receive loop, so keep them short. A coroutine function is scheduled as a
        task instead. Exceptions are logged and never stop delivery.
        """
        self._notification_callbacks.append(callback)
        return callback

    def on_overflow(self, callback: OverflowCallback) -> OverflowCallback:
        """Register a callback for each :class:`OverflowNotification`; usable as a decorator."""
        self._overflow_callbacks.append(callback)
        return callback

    def remove_callback(self, callback: Callable[..., Any]) -> None:
        """Unregister a callback added with :meth:`on_notification` or :meth:`on_overflow`."""
        if callback in self._notification_callbacks:
            self._notification_callbacks.remove(callback)
        if callback in self._overflow_callbacks:
            self._overflow_callbacks.remove(callback)

    async def notifications(self) -> AsyncIterator[PushMessage]:
        """Iterate pushed notifications and overflow notices until the connection closes."""
        if self._queue is None:
            raise RuntimeError("The notification queue is disabled or the client is not connected.")
        queue = self._queue
        while True:
            item = await queue.get()
            if item is _CLOSED:
                return
            yield item

    async def next_notification(self, timeout: float | None = None) -> PushMessage | None:
        """Wait for the next pushed message, or return None on timeout or when the connection closes."""
        if self._queue is None:
            raise RuntimeError("The notification queue is disabled or the client is not connected.")
        try:
            item = await asyncio.wait_for(self._queue.get(), timeout=timeout)
        except asyncio.TimeoutError:
            return None
        if item is _CLOSED:
            self._queue.put_nowait(_CLOSED)
            return None
        return item

    # ---------------------------------------------------------------- internal

    async def _send(
        self,
        operation: str,
        container: str | None = None,
        key: KeyLike | None = None,
        body: Any | None = None,
        version_id: str | None = None,
        snapshot: str | None = None,
        data_base64: str | None = None,
    ) -> dict[str, Any]:
        """Send one envelope and await its correlated response. ``data_base64`` is the envelope's top-level
        ``DataBase64`` (the bytes of a ``FileDataWrite``)."""
        if self._socket is None:
            raise RuntimeError("The client is not connected; call connect() first.")

        request_id = uuid.uuid4().hex
        envelope: dict[str, Any] = {"RequestId": request_id, "Operation": operation}
        if container is not None:
            envelope["Container"] = container
        envelope.update(key_fields(key))
        if version_id is not None:
            envelope["VersionId"] = version_id
        if snapshot is not None:
            envelope["Snapshot"] = snapshot
        if body is not None:
            envelope["Body"] = body
        if data_base64 is not None:
            envelope["DataBase64"] = data_base64

        loop = asyncio.get_running_loop()
        future: asyncio.Future = loop.create_future()
        self._pending[request_id] = future

        try:
            await self._socket.send(json.dumps(envelope))
            return await asyncio.wait_for(future, timeout=self.timeout)
        except asyncio.TimeoutError as exc:
            raise PepperXError(ApiError.INTERNAL_ERROR, 504, "Timed out waiting for a WebSocket response.") from exc
        finally:
            self._pending.pop(request_id, None)

    async def _receive_loop(self) -> None:
        """Read responses and complete their pending futures."""
        try:
            while self._socket is not None:
                message = await self._socket.recv()
                envelope = json.loads(message)
                request_id = envelope.get("RequestId")
                if not request_id and envelope.get("Type") in ("Notification", "Overflow"):
                    self._dispatch_push(envelope)
                    continue
                if request_id and request_id in self._pending:
                    future = self._pending[request_id]
                    if not future.done():
                        future.set_result(envelope)
        except asyncio.CancelledError:
            raise
        except Exception as exc:
            for future in self._pending.values():
                if not future.done():
                    future.set_exception(
                        PepperXError(ApiError.INTERNAL_ERROR, 500, f"The WebSocket connection failed: {exc}")
                    )
            self._pending.clear()
            self._end_notifications()

    def _dispatch_push(self, envelope: dict[str, Any]) -> None:
        """Route a server-pushed message to callbacks and the queue without disturbing the loop."""
        message: PushMessage
        callbacks: list[Callable[[Any], Any]]
        try:
            if envelope.get("Type") == "Notification":
                message = ObjectNotification.from_wire(envelope)
                callbacks = list(self._notification_callbacks)
            else:
                message = OverflowNotification.from_wire(envelope)
                callbacks = list(self._overflow_callbacks)
        except Exception:
            _LOGGER.exception("Discarding a PepperX notification that could not be parsed.")
            return

        if self._queue is not None:
            if self._queue.qsize() >= self._queue_size:
                try:
                    self._queue.get_nowait()
                except asyncio.QueueEmpty:
                    pass
            self._queue.put_nowait(message)

        for callback in callbacks:
            try:
                result = callback(message)
                if inspect.isawaitable(result):
                    task = asyncio.ensure_future(result)
                    self._callback_tasks.add(task)
                    task.add_done_callback(self._callback_done)
            except Exception:
                _LOGGER.exception("A PepperX notification callback raised.")

    def _callback_done(self, task: asyncio.Future[Any]) -> None:
        """Log a failed asynchronous callback and release its task."""
        self._callback_tasks.discard(task)
        if not task.cancelled() and task.exception() is not None:
            _LOGGER.error("A PepperX notification callback raised.", exc_info=task.exception())

    def _end_notifications(self) -> None:
        """Wake notification iterators so they finish when the connection ends."""
        if self._queue is not None:
            try:
                self._queue.put_nowait(_CLOSED)
            except asyncio.QueueFull:
                pass

    @staticmethod
    def _raise(response: dict[str, Any]) -> None:
        """Raise when the server reported a failure."""
        if response.get("Success"):
            return

        error = response.get("Error") or {}
        status = response.get("StatusCode", 500)
        error_type = classify_error(error.get("Error"), status)
        message = error.get("Message") or f"The operation failed with status {status}."
        raise create_error(error_type, status, message, json.dumps({**error, "StatusCode": status}) if error else None)

    @classmethod
    def _require(cls, response: dict[str, Any]) -> dict[str, Any]:
        """Raise on failure, then return the result payload."""
        cls._raise(response)
        result = response.get("Result")
        if result is None:
            raise PepperXError(
                ApiError.INTERNAL_ERROR, response.get("StatusCode", 500), "The server returned no result payload."
            )
        return result
