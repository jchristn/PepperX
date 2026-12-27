/**
 * Typed WebSocket client for PepperX.
 *
 * Requests are correlated to responses by identifier, so many operations may be in flight on one
 * connection. The same connection also carries server-pushed change notifications for any
 * subscriptions it holds. Works with the browser `WebSocket` global, or with a Node implementation such as `ws`
 * passed via options.
 */

import {
  analyticsWebsocketBody,
  breakdownRequest,
  catalogRequest,
  gaugesRequest,
  histogramRequest,
  liveRequest,
  seriesRequest,
  slowRequestsRequest,
  toAnalyticsBreakdown,
  toAnalyticsCatalog,
  toAnalyticsGauges,
  toAnalyticsHistogram,
  toAnalyticsLive,
  toAnalyticsSeries,
  toAnalyticsSlowRequests,
  toAnalyticsTopKeys,
  topKeysRequest,
  type AnalyticsBreakdownResponse,
  type AnalyticsCatalog,
  type AnalyticsGauge,
  type AnalyticsGaugeResponse,
  type AnalyticsGroupBy,
  type AnalyticsHistogramMeasure,
  type AnalyticsHistogramResponse,
  type AnalyticsLiveResponse,
  type AnalyticsMetric,
  type AnalyticsOrderBy,
  type AnalyticsQuery,
  type AnalyticsRequest,
  type AnalyticsSeriesResponse,
  type AnalyticsSlowRequestPage,
  type AnalyticsTopKeysResponse,
} from './analytics.js';
import { PepperXAuthenticator, type PepperXAuthOptions } from './auth.js';
import { PepperXDataTypeClient } from './datatypes.js';
import { PepperXError, createPepperXError } from './errors.js';
import type { FileRequest, FileResponse } from './files.js';
import { keyToBytes, keyToWire, readKey, type ObjectKey } from './keys.js';
import {
  pageVersions,
  retentionToWire,
  toBackup,
  toContainer,
  snapshotCreateToWire,
  snapshotListToWire,
  snapshotObjectListToWire,
  toSnapshot,
  toSnapshotObjectRecord,
  toDeleteResult,
  toObjectVersionPage,
  toRetention,
  toVersionRestoreResult,
  toVersioningState,
  versionQueryToWire,
  toExpiryResult,
  toFileAttributes,
  attributesToWire,
  memoryUpdateToWire,
  toMemoryStatistics,
  toAttributeFields,
  toObjectEvent,
  toObjectMetadata,
  toOptionalDate,
  toPage,
  toRestoreResult,
  toStatistics,
  toTopKeys,
  toWireQuery,
  toWireTime,
  toWriteResult,
  updateMetadataToWire,
} from './mappers.js';
import { PepperXFileHoldClient } from './file-holds.js';
import type { StorageRequest } from './storage.js';
import type {
  Backup,
  BackupCreateRequest,
  BackupRestoreRequest,
  BackupRestoreResult,
  Snapshot,
  SnapshotCreateRequest,
  SnapshotListRequest,
  SnapshotObjectListRequest,
  SnapshotObjectRecord,
  Container,
  CreateContainerOptions,
  EnumerationQuery,
  EnumerationResult,
  HealthInfo,
  MemoryStatistics,
  MemoryUpdateRequest,
  ObjectAttributes,
  ObjectDeleteResult,
  ObjectEventFilter,
  ObjectExpiryResult,
  ObjectMetadata,
  ObjectNotification,
  ObjectReadResult,
  ObjectVersion,
  ObjectVersionOptions,
  ObjectVersionPage,
  ObjectVersionRestoreResult,
  ObjectWriteResult,
  OverflowNotification,
  RetentionSettings,
  ServerMode,
  Statistics,
  TopKeysResponse,
  UpdateExpiryOptions,
  UpdateMetadataOptions,
  VersionListQuery,
  VersioningState,
  WriteObjectOptions,
} from './types.js';
import {
  CommandReply,
  base64ToBytes,
  bytesToBase64,
  commandToWire,
  parseValueEnvelope,
  transactionFromWire,
  transactionToWire,
  type CommandRequest,
  type TransactionRequest,
  type TransactionResult,
  type ValueEnvelope,
  type ValuePaging,
  type ValueReadResult,
  type ValueType,
} from './values.js';

/** Receives events pushed to this connection's subscriptions. */
export type NotificationListener = (notification: ObjectNotification) => void;

/** Receives overflow notices for this connection's subscriptions. */
export type OverflowListener = (overflow: OverflowNotification) => void;

/** Minimal WebSocket surface the client depends on. */
export interface WebSocketLike {
  send(data: string): void;
  close(): void;
  addEventListener(type: string, listener: (event: any) => void): void;
}

/** Options accepted by the WebSocket client constructor. */
export interface PepperXWebsocketClientOptions {
  /** How long an operation waits for its correlated response, in milliseconds. Default 100000. */
  timeoutMs?: number;
  /**
   * WebSocket constructor, for environments without a global one (for example Node with `ws`). With `auth`, the
   * credentials are passed as `new WebSocketImpl(url, undefined, { headers })`, which `ws` accepts.
   */
  WebSocketImpl?: new (url: string, ...args: any[]) => WebSocketLike;
  /**
   * Authentication for PepperX.Warden: options, or an authenticator shared with a REST client (so both use one
   * session). Omit it (the default) for a bare PepperX node. A session needs `tokenBaseUrl` (Warden's REST data port)
   * unless the authenticator came from a REST client.
   */
  auth?: PepperXAuthOptions | PepperXAuthenticator;
  /**
   * Send a session or bearer token as the `access_token` query parameter instead of headers, for browsers, whose
   * WebSocket cannot set headers. Default false. Other modes always use headers.
   */
  tokenInQuery?: boolean;
}

interface ResponseEnvelope {
  RequestId?: string;
  Type?: string;
  Success?: boolean;
  StatusCode?: number;
  Error?: { Error?: string; Message?: string; Context?: Record<string, unknown> } | null;
  Result?: Record<string, any> | null;
  DataBase64?: string | null;
}

/**
 * Refuse write conditions, which the WebSocket `ObjectWrite` operation does not take: sending the write without them
 * would silently drop the caller's guard.
 */
function refuseConditions(options: Pick<WriteObjectOptions, 'ifMatch' | 'ifNoneMatch'>): void {
  if (options.ifMatch != null || options.ifNoneMatch != null) {
    throw new TypeError('WebSocket writes take no conditions (ifMatch, ifNoneMatch); use the REST client for a conditional write.');
  }
}

function writeBody(options: Omit<WriteObjectOptions, 'contentType'>): Record<string, unknown> {
  refuseConditions(options);
  const body: Record<string, unknown> = { NoOverwrite: options.noOverwrite ?? false, ...attributesToWire(options) };
  if (options.labels?.length) body.Labels = options.labels;
  if (options.tags && Object.keys(options.tags).length > 0) body.Tags = options.tags;
  if (options.metadataObject !== undefined) body.Object = options.metadataObject;
  if (options.ttlSeconds != null) body.TtlSeconds = options.ttlSeconds;
  if (options.expiresUtc != null) body.ExpiresUtc = toWireTime(options.expiresUtc);
  if (options.noExpiry) body.NoExpiry = true;
  return body;
}

function isEnvelopeLike(value: unknown): value is ValueEnvelope {
  return value !== null && typeof value === 'object' && typeof (value as ValueEnvelope).toWire === 'function';
}

/**
 * Typed client for the PepperX WebSocket surface. Call {@link connect} before issuing operations.
 */
export class PepperXWebsocketClient extends PepperXFileHoldClient {
  /** WebSocket URL of the target node. */
  readonly url: string;

  /** The authenticator applied to the upgrade request, or null when the client sends no credentials. */
  readonly authenticator: PepperXAuthenticator | null;

  private readonly timeoutMs: number;
  private readonly tokenInQuery: boolean;
  private readonly WebSocketImpl: new (url: string, ...args: any[]) => WebSocketLike;
  private readonly pending = new Map<
    string,
    { resolve: (value: ResponseEnvelope) => void; reject: (reason: unknown) => void; timer: ReturnType<typeof setTimeout> }
  >();

  private readonly notificationListeners = new Set<NotificationListener>();
  private readonly overflowListeners = new Set<OverflowListener>();

  private socket: WebSocketLike | null = null;

  /**
   * @param url WebSocket URL, for example `ws://localhost:8002/`.
   * @param options Optional timeout and WebSocket implementation.
   */
  constructor(url = 'ws://localhost:8002/', options: PepperXWebsocketClientOptions = {}) {
    super();
    if (!url) throw new Error('url is required.');
    this.url = url;
    this.timeoutMs = options.timeoutMs ?? 100000;

    const impl = options.WebSocketImpl ?? (globalThis as any).WebSocket;
    if (!impl) {
      throw new Error('No WebSocket implementation is available; pass one via options.WebSocketImpl.');
    }
    this.WebSocketImpl = impl;
    this.tokenInQuery = options.tokenInQuery ?? false;
    if (options.auth instanceof PepperXAuthenticator) {
      this.authenticator = options.auth;
    } else if (options.auth) {
      const authenticator = new PepperXAuthenticator(options.auth);
      this.authenticator = authenticator.mode === 'none' ? null : authenticator;
    } else {
      this.authenticator = null;
    }
  }

  /** Whether the client currently holds an open connection. */
  get isConnected(): boolean {
    return this.socket !== null;
  }

  /** Connect to the server and start receiving responses. */
  async connect(): Promise<void> {
    if (this.socket) return;

    let url = this.url;
    let headers: Record<string, string> | null = null;
    if (this.authenticator) {
      const mode = this.authenticator.mode;
      if (this.tokenInQuery && (mode === 'bearerToken' || mode === 'sessionToken')) {
        const token = await this.authenticator.getToken();
        if (token) url += (url.includes('?') ? '&' : '?') + 'access_token=' + encodeURIComponent(token);
      } else {
        // The upgrade is an HTTP GET without a body for the same path, query, and host; signing it covers those.
        headers = await this.authenticator.headersFor('GET', url.replace(/^ws/i, 'http'));
      }
    }

    await new Promise<void>((resolve, reject) => {
      const socket = headers ? new this.WebSocketImpl(url, undefined, { headers }) : new this.WebSocketImpl(url);

      socket.addEventListener('open', () => {
        this.socket = socket;
        resolve();
      });

      socket.addEventListener('error', (event: any) => {
        reject(new Error(`WebSocket connection failed: ${event?.message ?? 'unknown error'}`));
      });

      socket.addEventListener('message', (event: any) => {
        this.onMessage(typeof event.data === 'string' ? event.data : String(event.data));
      });

      socket.addEventListener('close', () => {
        this.socket = null;
        this.failAll(new PepperXError('InternalError', 499, 'The WebSocket connection closed.'));
      });
    });
  }

  /** Close the connection and fail any in-flight operations. */
  async close(): Promise<void> {
    const socket = this.socket;
    this.socket = null;
    if (socket) socket.close();
    this.failAll(new PepperXError('InternalError', 499, 'The client closed before a response arrived.'));
  }

  /** Resolve true when the node responds successfully. */
  async health(): Promise<boolean> {
    const response = await this.send('Health');
    return response.Success === true;
  }

  /**
   * Read health details. The WebSocket `Health` operation reports name and version only, so the mode
   * comes from `AdminStats`.
   */
  async healthInfo(): Promise<HealthInfo> {
    const health = this.require(await this.send('Health'));
    const mode = health.Mode ?? (await this.statistics()).mode;
    return {
      status: health.Status ?? 'Healthy',
      product: health.Product ?? health.Name ?? '',
      version: health.Version ?? '',
      mode: mode as ServerMode,
    };
  }

  /** The server mode, `Durable` or `Memory`. */
  async mode(): Promise<ServerMode> {
    return (await this.statistics()).mode;
  }

  /**
   * Create a container.
   * @param options Optional settings, such as a default time-to-live for objects.
   */
  async createContainer(
    name: string,
    tags?: Record<string, string>,
    options: CreateContainerOptions = {},
  ): Promise<Container> {
    const body: Record<string, unknown> = { Name: name };
    if (tags) body.Tags = tags;
    if (options.defaultTtlSeconds != null) body.DefaultTtlSeconds = options.defaultTtlSeconds;
    if (options.protectionPolicyId != null) body.ProtectionPolicyId = options.protectionPolicyId;
    if (options.volatile) body.Volatile = true;
    return toContainer(this.require(await this.send('ContainerCreate', { body })));
  }

  /** Delete an empty container. */
  async deleteContainer(name: string): Promise<void> {
    this.throwIfError(await this.send('ContainerDelete', { container: name }));
  }

  /**
   * Write an object, with its user metadata and content headers in the `ObjectWrite` body (any text, non-ASCII too).
   * @throws {TypeError} When `ifMatch` or `ifNoneMatch` is set: WebSocket writes take no conditions.
   */
  async writeObject(
    container: string,
    key: ObjectKey,
    payload: Uint8Array,
    options: WriteObjectOptions = {},
  ): Promise<ObjectWriteResult> {
    const body = writeBody(options);
    body.DataBase64 = bytesToBase64(payload);
    if (options.contentType) body.ContentType = options.contentType;
    return toWriteResult(this.require(await this.send('ObjectWrite', { container, key, body })));
  }

  /**
   * Read an object's payload, or resolve null when it does not exist. A structured value has no
   * payload here; use {@link readValue}. With `versionId`, read that version.
   * @throws {NoSuchVersionError} When the key has no version with `versionId`.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   */
  async readObject(container: string, key: ObjectKey, options: ObjectVersionOptions = {}): Promise<Uint8Array | null> {
    const response = await this.send('ObjectRead', { container, key, versionId: options.versionId });
    if (this.isMissing(response, options.versionId)) return null;
    this.throwIfError(response);
    return response.DataBase64 ? base64ToBytes(response.DataBase64) : new Uint8Array();
  }

  /**
   * Read an object's payload together with its identifying details, including its expiry. Resolves
   * null when the object does not exist.
   */
  async readObjectResult(
    container: string,
    key: ObjectKey,
    options: ObjectVersionOptions = {},
  ): Promise<ObjectReadResult | null> {
    const response = await this.send('ObjectRead', { container, key, versionId: options.versionId });
    if (this.isMissing(response, options.versionId)) return null;
    this.throwIfError(response);
    const data = response.Result ?? {};
    return {
      data: response.DataBase64 ? base64ToBytes(response.DataBase64) : new Uint8Array(),
      contentType: data.ContentType ?? null,
      extentId: data.ExtentId ?? null,
      sha256: data.Sha256 ?? null,
      hasMetadataObject: data.HasMetadataObject ?? false,
      expiresUtc: toOptionalDate(data.ExpiresUtc),
      valueType: (data.ValueType ?? 'String') as ValueType,
      version: data.Version ?? 0,
      memberCount: data.MemberCount ?? 0,
      versionId: data.VersionId ?? null,
      etag: data.Etag ? (String(data.Etag).startsWith('"') ? String(data.Etag) : `"${data.Etag}"`) : null,
      fileAttributes: toFileAttributes(data.FileAttributes),
      notModified: false,
      ...toAttributeFields(data),
    };
  }

  /**
   * Read an object's metadata, or resolve null when it does not exist. With `versionId`, that version's metadata;
   * a delete marker's too (`isDeleteMarker` true).
   * @throws {NoSuchVersionError} When the key has no version with `versionId`.
   */
  async readObjectMetadata(
    container: string,
    key: ObjectKey,
    options: ObjectVersionOptions = {},
  ): Promise<ObjectMetadata | null> {
    const response = await this.send('ObjectReadMetadata', { container, key, versionId: options.versionId });
    if (this.isMissing(response, options.versionId)) return null;
    return toObjectMetadata(this.require(response));
  }

  /**
   * Update an object's metadata, preserving its payload (`ObjectUpdateMetadata`). Omitted fields are left unchanged.
   * With `versionId`, that version: a noncurrent version takes `labels` and `tags` only, and `fileAttributes` are
   * refused with a version ID.
   * @throws {NoSuchVersionError} When the key has no version with `versionId`.
   * @throws {PepperXError} When the object does not exist (404) or the change is not allowed.
   */
  async updateObjectMetadata(
    container: string,
    key: ObjectKey,
    options: UpdateMetadataOptions = {},
  ): Promise<ObjectWriteResult> {
    const body = updateMetadataToWire(options);
    const response = await this.send('ObjectUpdateMetadata', { container, key, versionId: options.versionId, body });
    return toWriteResult(this.require(response));
  }

  /**
   * Set, change, or clear an object's expiry. Pass `ttlSeconds` or `expiresUtc` to set it, or
   * neither to clear it. Resolves null when the object does not exist or has already expired.
   *
   * When a `condition` is not met the call still succeeds, with `applied` false.
   */
  async updateExpiry(
    container: string,
    key: ObjectKey,
    options: UpdateExpiryOptions = {},
  ): Promise<ObjectExpiryResult | null> {
    const body: Record<string, unknown> = { Condition: options.condition ?? 'Always' };
    if (options.ttlSeconds != null) body.TtlSeconds = options.ttlSeconds;
    if (options.expiresUtc != null) body.ExpiresUtc = toWireTime(options.expiresUtc);

    const response = await this.send('ObjectUpdateExpiry', { container, key, body });
    if (response.StatusCode === 404) return null;
    return toExpiryResult(this.require(response));
  }

  /**
   * Delete an object. Resolves false when it (or the version) did not exist. In a versioned container a delete
   * without `versionId` leaves a delete marker; with `versionId` that version or marker is removed for good. Use
   * {@link deleteObjectResult} to see which.
   */
  async deleteObject(container: string, key: ObjectKey, options: ObjectVersionOptions = {}): Promise<boolean> {
    return (await this.deleteObjectResult(container, key, options)) !== null;
  }

  /**
   * Delete an object and return the delete result (`ObjectDelete`): the version created (a marker) or removed, and
   * the version promoted to current, if any. Resolves null when the object (or the version) did not exist.
   */
  async deleteObjectResult(
    container: string,
    key: ObjectKey,
    options: ObjectVersionOptions = {},
  ): Promise<ObjectDeleteResult | null> {
    const response = await this.send('ObjectDelete', { container, key, versionId: options.versionId });
    if (response.StatusCode === 404) return null;
    this.throwIfError(response);
    if (!response.Result) return { ...toDeleteResult({}), deleted: true };
    return toDeleteResult(response.Result);
  }

  // --------------------------------------------------------------- versioning

  /** Read a container's versioning state (`ContainerVersioningRead`). */
  async getVersioning(container: string): Promise<VersioningState> {
    return toVersioningState(this.require(await this.send('ContainerVersioningRead', { container })));
  }

  /**
   * Set a container's versioning state to `Enabled` or `Suspended` (`ContainerVersioningUpdate`) and resolve the
   * state now in effect.
   * @throws {InvalidVersioningTransitionError} For `Unversioned` after the container has been versioned.
   */
  async setVersioning(container: string, state: VersioningState): Promise<VersioningState> {
    return toVersioningState(
      this.require(await this.send('ContainerVersioningUpdate', { container, body: { State: state } })),
    );
  }

  /** Read a container's version retention (`ContainerRetentionRead`). */
  async getRetention(container: string): Promise<RetentionSettings> {
    return toRetention(this.require(await this.send('ContainerRetentionRead', { container })));
  }

  /**
   * Replace a container's version retention (`ContainerRetentionUpdate`): an omitted number is cleared and an
   * omitted `expiredObjectDeleteMarkerCleanup` is false. Resolves the stored values.
   */
  async setRetention(container: string, settings: Partial<RetentionSettings>): Promise<RetentionSettings> {
    return toRetention(
      this.require(await this.send('ContainerRetentionUpdate', { container, body: retentionToWire(settings) })),
    );
  }

  /**
   * One page of a container's versions and delete markers (`ObjectVersionList`). With `key`, only that key's
   * versions.
   */
  async listVersions(container: string, query: VersionListQuery = {}, key?: ObjectKey): Promise<ObjectVersionPage> {
    const options: { container: string; key?: ObjectKey; body: unknown } = { container, body: versionQueryToWire(query) };
    if (key != null) options.key = key;
    return toObjectVersionPage(this.require(await this.send('ObjectVersionList', options)));
  }

  /** Every page of a version listing, following `nextKeyMarker` and `nextVersionIdMarker`. */
  versionPages(
    container: string,
    query: VersionListQuery = {},
    key?: ObjectKey,
  ): AsyncGenerator<ObjectVersionPage, void, undefined> {
    return pageVersions((q) => this.listVersions(container, q, key), query);
  }

  /** Every version and delete marker matching the query (and `key`, when given), across pages. */
  async *allVersions(
    container: string,
    query: VersionListQuery = {},
    key?: ObjectKey,
  ): AsyncGenerator<ObjectVersion, void, undefined> {
    for await (const page of this.versionPages(container, query, key)) yield* page.versions;
  }

  /**
   * Copy version `versionId` of a key to a new current version (`ObjectVersionRestore`): the undo of an overwrite
   * or a delete. The source version stays.
   * @throws {NoSuchVersionError} When the key has no such version.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   */
  async restoreVersion(container: string, key: ObjectKey, versionId: string): Promise<ObjectVersionRestoreResult> {
    return toVersionRestoreResult(this.require(await this.send('ObjectVersionRestore', { container, key, versionId })));
  }

  /** Enumerate or search objects within a container. */
  async enumerateObjects(
    container: string,
    query: EnumerationQuery = {},
  ): Promise<EnumerationResult<ObjectMetadata>> {
    const data = this.require(await this.send('ObjectEnumerate', { container, body: toWireQuery(query) }));
    return toPage(data, toObjectMetadata);
  }

  /** Read aggregate statistics, including the server mode and, in Memory mode, memory use. */
  async statistics(): Promise<Statistics> {
    return toStatistics(this.require(await this.send('AdminStats')));
  }

  /**
   * Read memory accounting with the `Memory` operation. A Durable node answers with `applicable`
   * false and zero counters; it does not throw.
   */
  async memoryStatistics(): Promise<MemoryStatistics> {
    return toMemoryStatistics(this.require(await this.send('Memory')));
  }

  /**
   * Read the largest keys on a Memory-mode node (the `MemoryTopKeys` operation). A Durable node
   * answers with `applicable` false and no keys; it does not throw.
   */
  async topKeys(count?: number, container?: string, valueType?: ValueType): Promise<TopKeysResponse> {
    const body: Record<string, unknown> = {};
    if (count != null) body.Count = count;
    if (container) body.Container = container;
    if (valueType) body.ValueType = valueType;
    return toTopKeys(this.require(await this.send('MemoryTopKeys', { body })));
  }

  /**
   * Change a Memory-mode node's memory limit, eviction policy, or sampling at once (the
   * `MemoryUpdate` operation).
   * @throws {NotSupportedInModeError} On a Durable node.
   */
  async updateMemory(update: MemoryUpdateRequest): Promise<MemoryStatistics> {
    return toMemoryStatistics(this.require(await this.send('MemoryUpdate', { body: memoryUpdateToWire(update) })));
  }

  // --------------------------------------------------------------- data types

  /**
   * Read a key. A structured value returns its typed envelope, paged by `offset` and `count`; a
   * string returns its bytes in `data`. Resolves null when the key does not exist.
   */
  async readValue(container: string, key: ObjectKey, paging: ValuePaging = {}): Promise<ValueReadResult | null> {
    const body: Record<string, unknown> = {};
    if (paging.offset != null) body.Offset = paging.offset;
    if (paging.count != null) body.Count = paging.count;
    const response = await this.send('ObjectRead', { container, key, body });
    if (response.StatusCode === 404) return null;
    const data = this.require(response);
    const valueType = (data.ValueType ?? 'String') as ValueType;
    const base = {
      ...readResultKey(data, key),
      valueType,
      version: data.Version ?? 0,
      memberCount: data.MemberCount ?? 0,
      expiresUtc: toOptionalDate(data.ExpiresUtc),
      extentId: data.ExtentId ?? null,
    };
    if (valueType === 'String' || data.Value == null) {
      const bytes = response.DataBase64 ? base64ToBytes(response.DataBase64) : new Uint8Array();
      return { ...base, truncated: false, value: null, data: bytes };
    }
    const value = parseValueEnvelope(data.Value);
    return { ...base, truncated: data.Truncated === true || value.truncated, value, data: null };
  }

  /**
   * Create or replace a structured value from an envelope; a value of any type at the key is
   * replaced. An envelope with no members deletes the key, and the result has `deleted` true.
   * @throws {InvalidValueEnvelopeError} When the server rejects the envelope.
   */
  async writeValue(
    container: string,
    key: ObjectKey,
    value: ValueEnvelope | Record<string, unknown>,
    options: Omit<WriteObjectOptions, 'contentType' | keyof ObjectAttributes> = {},
  ): Promise<ObjectWriteResult> {
    const wire = isEnvelopeLike(value) ? value.toWire() : value;
    const body = writeBody(options);
    if (typeof wire.Type === 'string') body.ValueType = wire.Type;
    body.Value = wire;
    return toWriteResult(this.require(await this.send('ObjectWrite', { container, key, body })));
  }

  /** Run one command (the `Command` operation). */
  async executeCommandRequest(container: string, request: CommandRequest): Promise<CommandReply> {
    const options: { container: string; key?: ObjectKey; body: unknown } = { container, body: commandToWire(request) };
    if (request.key != null) options.key = request.key;
    return CommandReply.fromWire(this.require(await this.send('Command', options)));
  }

  /** Run commands atomically (the `Transaction` operation). */
  async executeTransaction(container: string, request: TransactionRequest): Promise<TransactionResult> {
    return transactionFromWire(this.require(await this.send('Transaction', { container, body: transactionToWire(request) })));
  }

  // ------------------------------------------------------------------ backups

  /**
   * Take a backup of one container, or of the whole node when `container` is omitted, and wait for
   * it to complete.
   * @throws {NotSupportedInModeError} In Memory mode.
   */
  async createBackup(request: BackupCreateRequest = {}): Promise<Backup> {
    const body: Record<string, unknown> = {};
    if (request.name != null) body.Name = request.name;
    if (request.container != null) body.Container = request.container;
    if (request.retentionDays != null) body.RetentionDays = request.retentionDays;
    if (request.includeVersions) body.IncludeVersions = true;
    return toBackup(this.require(await this.send('BackupCreate', { body })));
  }

  /** List backups, newest first. */
  async listBackups(maxResults = 100, continuationToken?: string | null, container?: string): Promise<EnumerationResult<Backup>> {
    const body: Record<string, unknown> = { MaxResults: maxResults };
    if (continuationToken) body.ContinuationToken = continuationToken;
    if (container) body.Container = container;
    return toPage(this.require(await this.send('BackupList', { body })), toBackup);
  }

  /** Read a backup, or resolve null when it does not exist. */
  async readBackup(id: string): Promise<Backup | null> {
    const response = await this.send('BackupRead', { key: id });
    if (response.StatusCode === 404) return null;
    return toBackup(this.require(response));
  }

  /** Delete a backup. Resolves false when it did not exist. */
  async deleteBackup(id: string): Promise<boolean> {
    const response = await this.send('BackupDelete', { key: id });
    if (response.StatusCode === 404) return false;
    this.throwIfError(response);
    return true;
  }

  /** Restore a backup into its original containers, or into `targetContainer`. */
  async restoreBackup(id: string, request: BackupRestoreRequest = {}): Promise<BackupRestoreResult> {
    const body: Record<string, unknown> = { ClearTarget: request.clearTarget ?? false };
    if (request.targetContainer != null) body.TargetContainer = request.targetContainer;
    if (request.sourceContainer != null) body.SourceContainer = request.sourceContainer;
    return toRestoreResult(this.require(await this.send('BackupRestore', { key: id, body })));
  }

  // ---------------------------------------------------------------- snapshots

  /**
   * Take a snapshot of a container (the `SnapshotCreate` operation) and resolve once it is ready. The other snapshot
   * and clone calls are on the REST client.
   */
  async createSnapshot(container: string, request: SnapshotCreateRequest = {}): Promise<Snapshot> {
    return toSnapshot(this.require(await this.send('SnapshotCreate', { container, body: snapshotCreateToWire(request) })));
  }

  /** List a container's snapshots, newest first (the `SnapshotList` operation). */
  async listSnapshots(container: string, request: SnapshotListRequest = {}): Promise<EnumerationResult<Snapshot>> {
    return toPage(this.require(await this.send('SnapshotList', { container, body: snapshotListToWire(request) })), toSnapshot);
  }

  /** Read a snapshot by name or identifier, or resolve null when it does not exist (the `SnapshotRead` operation). */
  async readSnapshot(container: string, snapshot: string): Promise<Snapshot | null> {
    const response = await this.send('SnapshotRead', { container, snapshot });
    if (response.StatusCode === 404) return null;
    return toSnapshot(this.require(response));
  }

  /** List the objects a snapshot holds, in key order (the `SnapshotObjectList` operation). */
  async listSnapshotObjects(
    container: string,
    snapshot: string,
    request: SnapshotObjectListRequest = {},
  ): Promise<EnumerationResult<SnapshotObjectRecord>> {
    const response = await this.send('SnapshotObjectList', { container, snapshot, body: snapshotObjectListToWire(request) });
    return toPage(this.require(response), toSnapshotObjectRecord);
  }

  /**
   * Read a string object as a snapshot holds it, or resolve null when the snapshot does not hold the key (the
   * `SnapshotObjectRead` operation). A structured value has no payload here.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   */
  async readSnapshotObject(
    container: string,
    snapshot: string,
    key: ObjectKey,
    versionId?: string | null,
  ): Promise<ObjectReadResult | null> {
    const response = await this.send('SnapshotObjectRead', { container, snapshot, key, versionId });
    if (response.StatusCode === 404) return null;
    const data = this.require(response);
    return {
      data: response.DataBase64 ? base64ToBytes(response.DataBase64) : new Uint8Array(),
      contentType: data.ContentType ?? null,
      extentId: data.ExtentId ?? null,
      sha256: data.Sha256 ?? null,
      hasMetadataObject: false,
      expiresUtc: toOptionalDate(data.ExpiresUtc),
      valueType: (data.ValueType ?? 'String') as ValueType,
      version: data.Version ?? 0,
      memberCount: data.MemberCount ?? 0,
      versionId: data.VersionId ?? null,
      notModified: false,
      ...toAttributeFields(data),
    };
  }

  // -------------------------------------------------------------- notifications

  /**
   * Subscribe this connection to object change events. Matching events are delivered to the
   * listeners registered with {@link onNotification}; the subscription ends when the connection
   * closes. Delivery is at-most-once with no replay.
   * @param filter Optional container, key prefix, and event type filter; omit to receive everything.
   * @returns The subscription identifier.
   * @throws {PepperXError} When notifications are disabled on the node, or the connection already
   * holds the maximum number of subscriptions.
   */
  async subscribe(filter: ObjectEventFilter = {}): Promise<string> {
    const body: Record<string, unknown> = {};
    if (filter.containers?.length) body.Containers = filter.containers;
    if (filter.keyPrefix != null) body.KeyPrefix = filter.keyPrefix;
    if (filter.eventTypes?.length) body.EventTypes = filter.eventTypes;
    if (filter.valueTypes?.length) body.ValueTypes = filter.valueTypes;
    const data = this.require(await this.send('Subscribe', { body }));
    return data.SubscriptionId ?? '';
  }

  /**
   * End a subscription, or every subscription on this connection when no identifier is given.
   * @returns The number of subscriptions ended; 0 when the identifier was not found.
   */
  async unsubscribe(subscriptionId?: string): Promise<number> {
    const body = subscriptionId ? { SubscriptionId: subscriptionId } : undefined;
    const response = await this.send('Unsubscribe', { body });
    if (response.StatusCode === 404) return 0;
    const data = this.require(response);
    return data.Unsubscribed ?? 0;
  }

  /**
   * Register a listener for events pushed to this connection's subscriptions. Errors thrown by a
   * listener are swallowed so they cannot disrupt the connection.
   * @returns A function that removes the listener.
   */
  onNotification(listener: NotificationListener): () => void {
    this.notificationListeners.add(listener);
    return () => {
      this.notificationListeners.delete(listener);
    };
  }

  /**
   * Register a listener for overflow notices, sent when a subscriber fell behind and events were
   * dropped. Resynchronize (for example by re-listing) when one arrives. Errors thrown by a listener
   * are swallowed so they cannot disrupt the connection.
   * @returns A function that removes the listener.
   */
  onOverflow(listener: OverflowListener): () => void {
    this.overflowListeners.add(listener);
    return () => {
      this.overflowListeners.delete(listener);
    };
  }

  // ------------------------------------------------------------------ analytics (M25)
  // The Analytics operation answers with the REST body of each view. Reset is REST only.

  /** Read a time series (view `Series`). */
  async analyticsSeries(metric: AnalyticsMetric, query?: AnalyticsQuery): Promise<AnalyticsSeriesResponse> {
    return toAnalyticsSeries(await this.analytics(seriesRequest(metric, query)));
  }

  /** Read totals per group (view `Breakdown`). */
  async analyticsBreakdown(
    groupBy: AnalyticsGroupBy,
    query?: AnalyticsQuery,
    orderBy?: AnalyticsOrderBy,
    limit?: number,
  ): Promise<AnalyticsBreakdownResponse> {
    return toAnalyticsBreakdown(await this.analytics(breakdownRequest(groupBy, query, orderBy, limit)));
  }

  /** Read a distribution (view `Histogram`). */
  async analyticsHistogram(measure: AnalyticsHistogramMeasure, query?: AnalyticsQuery): Promise<AnalyticsHistogramResponse> {
    return toAnalyticsHistogram(await this.analytics(histogramRequest(measure, query)));
  }

  /** Read sampled gauges (view `Gauges`). */
  async analyticsGauges(metrics: AnalyticsGauge | AnalyticsGauge[], query?: AnalyticsQuery): Promise<AnalyticsGaugeResponse> {
    return toAnalyticsGauges(await this.analytics(gaugesRequest(metrics, query)));
  }

  /** Read the current state (view `Live`). */
  async analyticsLive(maxUploads?: number): Promise<AnalyticsLiveResponse> {
    return toAnalyticsLive(await this.analytics(liveRequest(maxUploads)));
  }

  /** Read recent slow requests (view `SlowRequests`). */
  async analyticsSlowRequests(limit?: number, query?: AnalyticsQuery): Promise<AnalyticsSlowRequestPage> {
    return toAnalyticsSlowRequests(await this.analytics(slowRequestsRequest(limit, query)));
  }

  /** Read the most requested keys (view `TopKeys`). */
  async analyticsTopKeys(container?: string, limit?: number, query?: AnalyticsQuery): Promise<AnalyticsTopKeysResponse> {
    return toAnalyticsTopKeys(await this.analytics(topKeysRequest(container, limit, query)));
  }

  /** Read the catalog (view `Catalog`). */
  async analyticsCatalog(query?: AnalyticsQuery): Promise<AnalyticsCatalog> {
    return toAnalyticsCatalog(await this.analytics(catalogRequest(query)));
  }

  private async analytics(request: AnalyticsRequest): Promise<Record<string, any>> {
    return this.require(await this.send('Analytics', { body: analyticsWebsocketBody(request) }));
  }

  // -------------------------------------------------------------------- private

  private send(
    operation: string,
    options: {
      container?: string;
      snapshot?: string;
      key?: ObjectKey;
      versionId?: string | null;
      body?: unknown;
      dataBase64?: string;
    } = {},
  ): Promise<ResponseEnvelope> {
    if (!this.socket) throw new Error('The client is not connected; call connect() first.');

    const requestId = `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
    const envelope: Record<string, unknown> = { RequestId: requestId, Operation: operation };
    if (options.container !== undefined) envelope.Container = options.container;
    if (options.snapshot !== undefined) envelope.Snapshot = options.snapshot;
    // A text key goes in `Key` (`""` included), bytes in `KeyBase64`.
    if (options.key !== undefined) Object.assign(envelope, keyToWire(options.key));
    if (options.versionId != null) envelope.VersionId = options.versionId;
    if (options.body !== undefined) envelope.Body = options.body;
    if (options.dataBase64 !== undefined) envelope.DataBase64 = options.dataBase64;

    return new Promise<ResponseEnvelope>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(requestId);
        reject(new PepperXError('InternalError', 504, 'Timed out waiting for a WebSocket response.'));
      }, this.timeoutMs);

      this.pending.set(requestId, { resolve, reject, timer });
      this.socket!.send(JSON.stringify(envelope));
    });
  }

  protected async sendStorage(request: StorageRequest, nullWhenMissing = false): Promise<Record<string, any> | null> {
    const { operation, container, key } = request;
    const response = await this.send(operation, { container, key, body: request.websocketBody ?? request.body });
    if (nullWhenMissing && response.StatusCode === 404) return null;
    return this.require(response);
  }

  protected async sendFile(request: FileRequest, nullWhenMissing = false): Promise<FileResponse | null> {
    const response = await this.send(request.operation, {
      container: request.container,
      body: request.websocketBody,
      dataBase64: request.data !== undefined ? bytesToBase64(request.data) : undefined,
    });
    if (nullWhenMissing && response.StatusCode === 404) return null;
    this.throwIfError(response);
    return {
      status: response.StatusCode ?? 200,
      result: response.Result ?? {},
      data: response.DataBase64 != null ? base64ToBytes(response.DataBase64) : null,
    };
  }

  private onMessage(raw: string): void {
    let envelope: ResponseEnvelope & Record<string, any>;
    try {
      envelope = JSON.parse(raw);
    } catch {
      return;
    }
    if (!envelope || typeof envelope !== 'object') return;

    // Server-pushed messages carry no request identifier and are never replies.
    if (envelope.Type === 'Notification') {
      if (!envelope.Event) return;
      const notification: ObjectNotification = {
        subscriptionId: envelope.SubscriptionId ?? '',
        event: toObjectEvent(envelope.Event),
      };
      this.dispatch(this.notificationListeners, notification);
      return;
    }
    if (envelope.Type === 'Overflow') {
      const overflow: OverflowNotification = {
        subscriptionId: envelope.SubscriptionId ?? '',
        droppedEvents: envelope.DroppedEvents ?? 0,
      };
      this.dispatch(this.overflowListeners, overflow);
      return;
    }

    const id = envelope.RequestId;
    if (!id) return;

    const entry = this.pending.get(id);
    if (!entry) return;

    clearTimeout(entry.timer);
    this.pending.delete(id);
    entry.resolve(envelope);
  }

  private dispatch<T>(listeners: Set<(value: T) => void>, value: T): void {
    for (const listener of [...listeners]) {
      try {
        listener(value);
      } catch {
        // A failing listener must not disrupt response correlation or other listeners.
      }
    }
  }

  private failAll(error: unknown): void {
    for (const entry of this.pending.values()) {
      clearTimeout(entry.timer);
      entry.reject(error);
    }
    this.pending.clear();
  }

  private throwIfError(response: ResponseEnvelope): void {
    if (response.Success) return;
    const errorType = response.Error?.Error ?? null;
    const status = response.StatusCode ?? 500;
    const message = response.Error?.Message ?? `The operation failed with status ${status}.`;
    const body = response.Error ? JSON.stringify({ ...response.Error, StatusCode: status }) : null;
    throw createPepperXError(errorType, status, message, body);
  }

  /**
   * Whether a response means the object is absent (resolve null). With a version ID, a 404 `NoSuchVersion` is thrown
   * instead, so a missing version is not mistaken for a missing object.
   */
  private isMissing(response: ResponseEnvelope, versionId?: string | null): boolean {
    if (response.StatusCode !== 404) return false;
    if (versionId != null && response.Error?.Error === 'NoSuchVersion') this.throwIfError(response);
    return true;
  }

  private require(response: ResponseEnvelope): Record<string, any> {
    this.throwIfError(response);
    if (!response.Result) {
      throw new PepperXError('InternalError', response.StatusCode ?? 500, 'The server returned no result payload.');
    }
    return response.Result;
  }
}

/** The key of a read result: the server's `Key`/`KeyBase64` when it sent one, otherwise the key asked for. */
function readResultKey(data: Record<string, any>, asked: ObjectKey): { key: string | null; keyBytes: Uint8Array | null } {
  const fromServer = readKey(data);
  if (fromServer.keyBytes != null) return fromServer;
  return { key: typeof asked === 'string' ? asked : null, keyBytes: keyToBytes(asked) };
}
