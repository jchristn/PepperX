/**
 * Typed REST client for PepperX, built on the platform `fetch` API.
 *
 * PepperX is unauthenticated by design, so a bare node needs no credentials. To reach PepperX through PepperX.Warden,
 * pass `auth` (see {@link PepperXAuthOptions}).
 */

import {
  PepperXAuthenticator,
  TokenRoutes,
  throwForResponse,
  toTokenDetails,
  type PepperXAuthOptions,
  type TokenDetails,
  type TokenResult,
} from './auth.js';

import {
  breakdownRequest,
  catalogRequest,
  gaugesRequest,
  histogramRequest,
  liveRequest,
  analyticsPath,
  seriesRequest,
  slowRequestsRequest,
  toAnalyticsBreakdown,
  toAnalyticsCatalog,
  toAnalyticsGauges,
  toAnalyticsHistogram,
  toAnalyticsLive,
  toAnalyticsReset,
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
  type AnalyticsResetResult,
  type AnalyticsSeriesResponse,
  type AnalyticsSlowRequestPage,
  type AnalyticsTopKeysResponse,
} from './analytics.js';
import { bytesToBase64 } from './base64.js';
import { PepperXDataTypeClient } from './datatypes.js';
import {
  CloneFailedError,
  CloneWaitTimeoutError,
  ConditionalWriteConflictError,
  PepperXError,
  createPepperXError,
} from './errors.js';
import { keyToBytes, keyToQuery, type ObjectKey } from './keys.js';
import {
  attributesAreHeaderSafe,
  attributesFromHeaders,
  attributesToHeaders,
  attributesToWire,
  deleteResultFromHeaders,
  toHttpDate,
  pageVersions,
  retentionToWire,
  toBackup,
  toContainer,
  cloneCreateToWire,
  snapshotCreateToWire,
  snapshotQueryToString,
  snapshotRestoreToWire,
  snapshotRollbackToWire,
  snapshotScheduleToWire,
  toCloneRecord,
  toContainerLineage,
  toContainerSnapshotSpace,
  toSnapshot,
  toSnapshotObjectRecord,
  toSnapshotRestoreResult,
  toSnapshotRollbackResult,
  toSnapshotSchedule,
  toSnapshotSchedulePreview,
  keyRenameQueryToString,
  keyRenameQueryToWire,
  toKeyRename,
  nfsExportQueryToWire,
  nfsExportRequestToWire,
  toNfsExport,
  toObjectVersionPage,
  toRetention,
  toVersionRestoreResult,
  toVersioningState,
  versionQueryToString,
  versionQueryToWire,
  toExpiryResult,
  memoryUpdateToWire,
  settingWireName,
  settingsUpdateToWire,
  toClusterSettings,
  toMemoryStatistics,
  toNode,
  toObjectMetadata,
  toOptionalDate,
  toPage,
  toRestoreResult,
  toServerSettings,
  toStatistics,
  toTopKeys,
  toWireQuery,
  toWireTime,
  toWriteResult,
  updateMetadataToWire,
} from './mappers.js';
import {
  fileEntriesToWire,
  fsObjectPath,
  fsPath,
  restDataReadResult,
  snapshotFsPath,
  toFileReadResult,
  toFolderSnapshot,
  toSnapshotFile,
  toSnapshotFileList,
  type FileEntryReference,
  type FileName,
  type FileObjectId,
  type FileReadResult,
  type FileRequest,
  type FileResponse,
  type FolderSnapshot,
  type SnapshotFile,
  type SnapshotFileList,
  type SnapshotFileRef,
} from './files.js';
import { PepperXFileHoldClient } from './file-holds.js';
import type { StorageRequest } from './storage.js';
import type {
  Backup,
  BackupCreateRequest,
  BackupRestoreRequest,
  BackupRestoreResult,
  CloneCreateRequest,
  CloneRecord,
  ContainerLineage,
  ContainerSnapshotSpace,
  Snapshot,
  SnapshotCreateRequest,
  SnapshotListRequest,
  SnapshotObjectListRequest,
  SnapshotObjectRecord,
  SnapshotRestoreRequest,
  SnapshotRestoreResult,
  SnapshotRollbackRequest,
  SnapshotRollbackResult,
  SnapshotSchedule,
  SnapshotScheduleListRequest,
  SnapshotSchedulePreview,
  SnapshotScheduleRequest,
  WaitForCloneOptions,
  ClusterSettings,
  Container,
  CreateContainerOptions,
  EnumerationQuery,
  EnumerationResult,
  KeyRename,
  KeyRenameQuery,
  NfsExport,
  NfsExportQuery,
  NfsExportRequest,
  HealthInfo,
  MemoryStatistics,
  MemoryUpdateRequest,
  Node,
  ObjectDeleteResult,
  ObjectExpiryResult,
  ObjectAttributes,
  ObjectMetadata,
  ObjectReadOptions,
  ObjectReadResult,
  ObjectVersion,
  ObjectVersionOptions,
  ObjectVersionPage,
  ObjectVersionRestoreResult,
  ObjectWriteResult,
  RetentionSettings,
  ServerMode,
  ServerSettings,
  SettingsUpdateRequest,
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
  SearchIndexInfo,
  VALUE_ENVELOPE_CONTENT_TYPE,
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

/** Payload types accepted when writing an object. */
export type ObjectPayload = Uint8Array | ArrayBuffer | string | Blob | ReadableStream<Uint8Array>;

/** Options accepted by the client constructor. */
export interface PepperXClientOptions {
  /** Request timeout in milliseconds. Default 100000. */
  timeoutMs?: number;
  /** Custom fetch implementation, for environments without a global one. */
  fetch?: typeof globalThis.fetch;
  /**
   * Authentication for PepperX.Warden: options, or an authenticator shared with another client. Omit it (the default)
   * for a bare PepperX node.
   */
  auth?: PepperXAuthOptions | PepperXAuthenticator;
}

/**
 * Write options for a structured value: the content type is always the envelope type, and a structured value takes no
 * user metadata or content headers (the server refuses them with `400`).
 */
export type WriteValueOptions = Omit<WriteObjectOptions, 'contentType' | keyof ObjectAttributes>;

function encodeTags(tags: Record<string, string>): string {
  return Object.entries(tags)
    .map(([key, value]) => `${encodeURIComponent(key)}=${encodeURIComponent(value)}`)
    .join('&');
}

function toBase64(text: string): string {
  if (typeof btoa === 'function') {
    return btoa(unescape(encodeURIComponent(text)));
  }
  return Buffer.from(text, 'utf-8').toString('base64');
}

function writeHeaders(contentType: string, options: WriteValueOptions): Record<string, string> {
  const headers: Record<string, string> = { 'Content-Type': contentType };
  if (options.labels?.length) headers['x-pepperx-labels'] = options.labels.join(',');
  if (options.tags && Object.keys(options.tags).length > 0) {
    headers['x-pepperx-tags'] = encodeTags(options.tags);
  }
  if (options.metadataObject !== undefined) {
    headers['x-pepperx-object'] = toBase64(JSON.stringify(options.metadataObject));
  }
  if (options.ttlSeconds != null) headers['x-pepperx-ttl-seconds'] = String(options.ttlSeconds);
  if (options.expiresUtc != null) headers['x-pepperx-expires-utc'] = toWireTime(options.expiresUtc);
  if (options.noExpiry) headers['x-pepperx-no-expiry'] = 'true';
  return headers;
}

/**
 * The `If-Match` and `If-None-Match` headers of a write, after the local checks: `ifNoneMatch` must be `*` (the server
 * answers 501 for an ETag), and neither goes with `noOverwrite` (the server would ignore them).
 * @throws {TypeError} When a check fails.
 */
export function writeConditionHeaders(options: Pick<WriteObjectOptions, 'ifMatch' | 'ifNoneMatch' | 'noOverwrite'>): Record<string, string> {
  const headers: Record<string, string> = {};
  if (options.ifNoneMatch != null) {
    if (options.ifNoneMatch !== '*') {
      throw new TypeError(`ifNoneMatch on a write accepts only '*' (create only), not '${options.ifNoneMatch}'.`);
    }
    headers['If-None-Match'] = '*';
  }
  if (options.ifMatch != null) {
    if (options.ifMatch === '') throw new TypeError('ifMatch must name an ETag, or * for any current value.');
    headers['If-Match'] = options.ifMatch;
  }
  if (options.noOverwrite && Object.keys(headers).length > 0) {
    throw new TypeError('Set noOverwrite or ifMatch/ifNoneMatch, not both: with noOverwrite the server ignores the conditions.');
  }
  return headers;
}

/** The conditional request headers of a REST read (dates as RFC 1123 HTTP dates, UTC). */
export function readConditionHeaders(options: ObjectReadOptions): Record<string, string> {
  const headers: Record<string, string> = {};
  if (options.ifMatch != null) headers['If-Match'] = options.ifMatch;
  if (options.ifNoneMatch != null) headers['If-None-Match'] = options.ifNoneMatch;
  if (options.ifModifiedSince != null) headers['If-Modified-Since'] = toHttpDate(options.ifModifiedSince);
  if (options.ifUnmodifiedSince != null) headers['If-Unmodified-Since'] = toHttpDate(options.ifUnmodifiedSince);
  return headers;
}

/** The JSON `POST /object` body of a string write (everything but the conditions, which travel as headers). */
export function writeObjectToWire(contentType: string, data: Uint8Array, options: WriteObjectOptions): Record<string, unknown> {
  const body: Record<string, unknown> = { ContentType: contentType, DataBase64: bytesToBase64(data) };
  if (options.labels?.length) body.Labels = options.labels;
  if (options.tags && Object.keys(options.tags).length > 0) body.Tags = options.tags;
  if (options.metadataObject !== undefined) body.Object = options.metadataObject;
  if (options.noOverwrite) body.NoOverwrite = true;
  if (options.ttlSeconds != null) body.TtlSeconds = options.ttlSeconds;
  if (options.expiresUtc != null) body.ExpiresUtc = toWireTime(options.expiresUtc);
  if (options.noExpiry) body.NoExpiry = true;
  return { ...body, ...attributesToWire(options) };
}

async function payloadBytes(payload: ObjectPayload): Promise<Uint8Array> {
  if (typeof payload === 'string') return new TextEncoder().encode(payload);
  if (payload instanceof Uint8Array) return payload;
  if (payload instanceof ArrayBuffer) return new Uint8Array(payload);
  return new Uint8Array(await new Response(payload as BodyInit).arrayBuffer());
}

const NFS_EXPORTS_PATH = '/v1.0/admin/nfs/exports';

function nfsExportId(id: string): string {
  if (!id) throw new TypeError('An NFS export ID is required.');
  return encodeURIComponent(id);
}

function containerPath(container: string): string {
  return `/v1.0/containers/${encodeURIComponent(container)}`;
}

function snapshotsPath(container: string): string {
  return `${containerPath(container)}/snapshots`;
}

function snapshotPath(container: string, snapshot: string): string {
  return `${snapshotsPath(container)}/${encodeURIComponent(snapshot)}`;
}

function schedulePath(container: string, schedule: string): string {
  return `${containerPath(container)}/snapshot-schedules/${encodeURIComponent(schedule)}`;
}

function versionQuery(versionId?: string | null): string {
  return versionId == null ? '' : `&versionId=${encodeURIComponent(versionId)}`;
}

/** Whether a value is a typed envelope rather than plain envelope JSON. */
export function isEnvelope(value: unknown): value is ValueEnvelope {
  return value !== null && typeof value === 'object' && typeof (value as ValueEnvelope).toWire === 'function';
}

/** Wire form of a backup request. */
export function backupCreateToWire(request: BackupCreateRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (request.name != null) body.Name = request.name;
  if (request.container != null) body.Container = request.container;
  if (request.retentionDays != null) body.RetentionDays = request.retentionDays;
  if (request.includeVersions) body.IncludeVersions = true;
  return body;
}

/** Wire form of a restore request. */
export function backupRestoreToWire(request: BackupRestoreRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { ClearTarget: request.clearTarget ?? false };
  if (request.targetContainer != null) body.TargetContainer = request.targetContainer;
  if (request.sourceContainer != null) body.SourceContainer = request.sourceContainer;
  return body;
}

/**
 * Typed client for the PepperX native REST API.
 *
 * Every method returns a typed object. Failures raise {@link PepperXError} (or one of its
 * subclasses); reads of missing resources resolve to `null` instead.
 */
export class PepperXClient extends PepperXFileHoldClient {
  /** Base URL of the target node. */
  readonly baseUrl: string;

  /** The authenticator applied to every request, or null when the client sends no credentials. */
  readonly authenticator: PepperXAuthenticator | null;

  private readonly timeoutMs: number;
  private readonly fetchImpl: typeof globalThis.fetch;

  /**
   * @param baseUrl Base URL, for example `http://localhost:8000`.
   * @param options Optional timeout and fetch overrides.
   */
  constructor(baseUrl = 'http://localhost:8000', options: PepperXClientOptions = {}) {
    super();
    if (!baseUrl) throw new Error('baseUrl is required.');
    this.baseUrl = baseUrl.replace(/\/+$/, '');
    this.timeoutMs = options.timeoutMs ?? 100000;
    const impl = options.fetch ?? globalThis.fetch;
    if (!impl) throw new Error('No fetch implementation is available; pass one via options.fetch.');
    this.fetchImpl = impl.bind(globalThis);
    if (options.auth instanceof PepperXAuthenticator) {
      this.authenticator = options.auth;
    } else if (options.auth) {
      const authenticator = new PepperXAuthenticator(options.auth, { fetch: this.fetchImpl, tokenBaseUrl: this.baseUrl });
      this.authenticator = authenticator.mode === 'none' ? null : authenticator;
    } else {
      this.authenticator = null;
    }
  }

  // --------------------------------------------------------------------- tokens

  /**
   * Issue a session token with an email and password (`POST /v1.0/token` on Warden). Pass the tenant for a user;
   * omit it for an administrator.
   */
  issueToken(email: string, password: string, tenantId?: string): Promise<TokenResult> {
    return this.tokenRoutes().issueWithPassword(email, password, tenantId);
  }

  /** Exchange a `SessionExchange` or `Hybrid` credential's keys for a session token (`POST /v1.0/token`). */
  issueCredentialToken(accessKey: string, secretKey: string, tenantId?: string): Promise<TokenResult> {
    return this.tokenRoutes().issueWithKeys(accessKey, secretKey, tenantId);
  }

  /** Refresh a session token (`POST /v1.0/token/refresh`); the old token stops working. */
  refreshToken(token: string): Promise<TokenResult> {
    return this.tokenRoutes().refresh(token);
  }

  /** Revoke a session token's session (`DELETE /v1.0/token`). */
  revokeToken(token: string): Promise<void> {
    return this.tokenRoutes().revoke(token);
  }

  /** Check a session token (`GET /v1.0/token`): true when valid, false on 401. */
  validateToken(token: string): Promise<boolean> {
    return this.tokenRoutes().validate(token);
  }

  /** Describe a session token's principal, tenant, and expiry (`GET /v1.0/token/details`). */
  tokenDetails(token: string): Promise<TokenDetails> {
    return this.tokenRoutes().details(token);
  }

  /** Describe the caller as this client authenticates, with roles and effective grants (`GET /v1.0/whoami`). */
  async whoAmI(): Promise<TokenDetails> {
    const response = await this.send('GET', '/v1.0/whoami');
    await this.throwIfError(response);
    return toTokenDetails(await response.json());
  }

  /** Revoke this client's managed session, if any, and forget its token. */
  async logout(): Promise<void> {
    if (this.authenticator) await this.authenticator.signOut();
  }

  // --------------------------------------------------------------------- health

  /** Resolve true when the node responds successfully. */
  async health(): Promise<boolean> {
    try {
      const response = await this.send('GET', '/v1.0/api/health');
      return response.ok;
    } catch {
      return false;
    }
  }

  /** Read health details, including the server mode. */
  async healthInfo(): Promise<HealthInfo> {
    const response = await this.send('GET', '/v1.0/api/health');
    await this.throwIfError(response);
    const data = await response.json();
    return {
      status: data.Status ?? '',
      product: data.Product ?? '',
      version: data.Version ?? '',
      mode: (data.Mode ?? 'Durable') as ServerMode,
    };
  }

  /** The server mode, `Durable` or `Memory`. */
  async mode(): Promise<ServerMode> {
    return (await this.healthInfo()).mode;
  }

  // ----------------------------------------------------------------- containers

  /**
   * Create a container.
   * @param options Optional settings, such as a default time-to-live for objects.
   * @throws {PepperXError} When the name is already taken.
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
    const response = await this.send('PUT', '/v1.0/containers', { json: body });
    await this.throwIfError(response);
    return toContainer(await response.json());
  }

  /** Read a container, or resolve null when it does not exist. */
  async readContainer(name: string): Promise<Container | null> {
    const response = await this.send('GET', `/v1.0/containers/${encodeURIComponent(name)}`);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return toContainer(await response.json());
  }

  /** Resolve true when the container exists. */
  async containerExists(name: string): Promise<boolean> {
    const response = await this.send('HEAD', `/v1.0/containers/${encodeURIComponent(name)}`);
    return response.status !== 404;
  }

  /** Enumerate containers. */
  async enumerateContainers(query: EnumerationQuery = {}): Promise<EnumerationResult<Container>> {
    const response = await this.send('POST', '/v1.0/containers/enumerate', { json: toWireQuery(query) });
    await this.throwIfError(response);
    return toPage(await response.json(), toContainer);
  }

  /** Replace a container's tags. */
  async updateContainerTags(name: string, tags: Record<string, string>): Promise<Container> {
    const response = await this.send('PUT', `/v1.0/containers/${encodeURIComponent(name)}/tags`, {
      json: tags ?? {},
    });
    await this.throwIfError(response);
    return toContainer(await response.json());
  }

  /**
   * Set or clear a container's default time-to-live. Writes that specify no expiry then expire this
   * many seconds after they land. Existing objects are not changed.
   * @param seconds Default time-to-live in seconds, or null (or 0) to clear it. The server clamps
   * this to 315360000.
   */
  async setContainerDefaultTtl(name: string, seconds: number | null): Promise<Container> {
    const response = await this.send('PUT', `/v1.0/containers/${encodeURIComponent(name)}/default-ttl`, {
      json: { Seconds: seconds },
    });
    await this.throwIfError(response);
    return toContainer(await response.json());
  }

  /**
   * Delete a container.
   * @param force Delete the container's objects first.
   */
  async deleteContainer(name: string, force = false): Promise<void> {
    let path = `/v1.0/containers/${encodeURIComponent(name)}`;
    if (force) path += '?force=true';
    const response = await this.send('DELETE', path);
    await this.throwIfError(response);
  }

  // -------------------------------------------------------------------- objects

  /**
   * Write an object. Keys may contain any characters, including slashes.
   *
   * A `ReadableStream` payload is sent with chunked transfer-encoding, which the server materializes
   * before storing; the other payload types declare a length and stream straight through.
   *
   * User metadata and content headers travel as headers on the raw `PUT`. A header value must be US-ASCII, so when any
   * of them holds anything else the write is sent as JSON `POST /object` instead, with the payload in base64: the
   * payload (a stream too) is then buffered in memory, and the value survives exactly.
   *
   * @throws {PreconditionFailedError} When `ifMatch` or `ifNoneMatch` does not hold (412).
   * @throws {ConditionalWriteConflictError} When a conditional write lost a race (409); read again and retry.
   * @throws {PepperXError} `NotFound` (404) for `ifMatch` when the key has no current value (nothing was written);
   * `Conflict` (409) with `noOverwrite` when the key exists.
   * @throws {TypeError} For `ifNoneMatch` other than `*`, or a condition together with `noOverwrite`.
   */
  async writeObject(
    container: string,
    key: ObjectKey,
    payload: ObjectPayload,
    options: WriteObjectOptions = {},
  ): Promise<ObjectWriteResult> {
    const conditions = writeConditionHeaders(options);
    let path = this.objectPath(container, key);
    if (options.noOverwrite) path += '&nooverwrite=true';
    const contentType = options.contentType ?? 'application/octet-stream';

    let response: Response;
    if (attributesAreHeaderSafe(options)) {
      const headers = { ...writeHeaders(contentType, options), ...attributesToHeaders(options), ...conditions };
      response = await this.send('PUT', path, { body: payload as BodyInit, headers });
    } else {
      const json = writeObjectToWire(contentType, await payloadBytes(payload), options);
      response = await this.send('POST', path, { json, headers: conditions });
    }
    await this.throwForWrite(response, conditions);
    return toWriteResult(await response.json());
  }

  /**
   * Read an object into memory, or resolve null when it does not exist. A structured value reads as
   * its JSON envelope bytes; use {@link readValue} to get it typed. With `versionId`, read that version (a
   * noncurrent one too).
   *
   * The conditional options are sent as `If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since`.
   * A `304 Not Modified` resolves a result with `notModified` true, empty `data`, and `etag`, `lastModifiedUtc`, and
   * `versionId` filled; it never resolves null or throws. A missing key still resolves null whatever the conditions.
   *
   * `fetch` decodes a body whose stored `Content-Encoding` is `gzip`, `deflate`, or `br`, so such an object reads back
   * decoded (and one whose bytes do not match the label fails); the WebSocket client returns the bytes as stored.
   * @throws {NoSuchVersionError} When the key has no version with `versionId`.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   * @throws {PreconditionFailedError} When `ifMatch` or `ifUnmodifiedSince` does not hold (412).
   */
  async readObject(container: string, key: ObjectKey, options: ObjectReadOptions = {}): Promise<ObjectReadResult | null> {
    const response = await this.send('GET', this.objectPath(container, key, options.versionId), {
      headers: readConditionHeaders(options),
    });
    if (await this.isMissing(response, options.versionId)) return null;
    if (response.status === 304) {
      await response.arrayBuffer().catch(() => undefined);
      return {
        data: new Uint8Array(),
        contentType: null,
        extentId: null,
        sha256: null,
        hasMetadataObject: false,
        expiresUtc: null,
        valueType: (response.headers.get('x-pepperx-value-type') ?? 'String') as ValueType,
        version: Number(response.headers.get('x-pepperx-version') ?? 0),
        memberCount: 0,
        versionId: response.headers.get('x-pepperx-version-id'),
        etag: response.headers.get('etag'),
        lastModifiedUtc: toOptionalDate(response.headers.get('last-modified')),
        notModified: true,
        userMetadata: {},
        contentDisposition: null,
        contentEncoding: null,
        contentLanguage: null,
        cacheControl: null,
        expiresHeader: null,
      };
    }
    await this.throwIfError(response);
    return this.readResultOf(response);
  }

  /** The result of a successful object read, from its payload and headers. */
  private async readResultOf(response: Response): Promise<ObjectReadResult> {
    return {
      data: new Uint8Array(await response.arrayBuffer()),
      contentType: response.headers.get('content-type'),
      extentId: response.headers.get('x-pepperx-extent-id'),
      sha256: response.headers.get('x-pepperx-sha256'),
      hasMetadataObject: response.headers.get('x-pepperx-object-available') === 'true',
      expiresUtc: toOptionalDate(response.headers.get('x-pepperx-expires-utc')),
      valueType: (response.headers.get('x-pepperx-value-type') ?? 'String') as ValueType,
      version: Number(response.headers.get('x-pepperx-version') ?? 0),
      memberCount: Number(response.headers.get('x-pepperx-member-count') ?? 0),
      versionId: response.headers.get('x-pepperx-version-id'),
      etag: response.headers.get('etag'),
      lastModifiedUtc: toOptionalDate(response.headers.get('last-modified')),
      notModified: false,
      ...attributesFromHeaders(response.headers),
    };
  }

  /**
   * Open an object as a stream, without buffering it in memory. Resolves null when the object does
   * not exist.
   */
  async openObject(
    container: string,
    key: ObjectKey,
    options: ObjectVersionOptions = {},
  ): Promise<ReadableStream<Uint8Array> | null> {
    const response = await this.send('GET', this.objectPath(container, key, options.versionId));
    if (await this.isMissing(response, options.versionId)) return null;
    await this.throwIfError(response);
    return response.body;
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
    const response = await this.send('GET', this.objectMetadataPath(container, key, options.versionId));
    if (await this.isMissing(response, options.versionId)) return null;
    await this.throwIfError(response);
    return toObjectMetadata(await response.json());
  }

  /** Update an object's metadata, preserving its payload. */
  async updateObjectMetadata(
    container: string,
    key: ObjectKey,
    options: UpdateMetadataOptions = {},
  ): Promise<ObjectWriteResult> {
    const body = updateMetadataToWire(options);
    const response = await this.send('PUT', this.objectMetadataPath(container, key, options.versionId), { json: body });
    await this.throwIfError(response);
    return toWriteResult(await response.json());
  }

  /**
   * Set, change, or clear an object's expiry. Pass `ttlSeconds` or `expiresUtc` to set it, or
   * neither to clear it. Resolves null when the object does not exist or has already expired; an
   * expired object cannot be revived.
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

    const path = `/v1.0/containers/${encodeURIComponent(container)}/object/expiry?${keyToQuery(key)}`;
    const response = await this.send('PUT', path, { json: body });
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return toExpiryResult(await response.json());
  }

  /**
   * Resolve true when the object exists. With `versionId`, true when that version exists and has content (a delete
   * marker's version ID resolves false).
   */
  async objectExists(container: string, key: ObjectKey, options: ObjectVersionOptions = {}): Promise<boolean> {
    const response = await this.send('HEAD', this.objectPath(container, key, options.versionId));
    return response.status !== 404 && response.status !== 405;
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
   * Delete an object and report the version the delete created or removed, from `x-pepperx-version-id` and
   * `x-pepperx-delete-marker`. Resolves null when the object (or the version) did not exist. `promotedVersionId` is
   * always null over REST.
   */
  async deleteObjectResult(
    container: string,
    key: ObjectKey,
    options: ObjectVersionOptions = {},
  ): Promise<ObjectDeleteResult | null> {
    const response = await this.send('DELETE', this.objectPath(container, key, options.versionId));
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return deleteResultFromHeaders(response.headers, options.versionId);
  }

  // ----------------------------------------------------------------- versioning

  /** Read a container's versioning state (`GET /v1.0/containers/{container}/versioning`). */
  async getVersioning(container: string): Promise<VersioningState> {
    const response = await this.send('GET', `/v1.0/containers/${encodeURIComponent(container)}/versioning`);
    await this.throwIfError(response);
    return toVersioningState(await response.json());
  }

  /**
   * Set a container's versioning state to `Enabled` or `Suspended` and resolve the state now in effect.
   * @throws {InvalidVersioningTransitionError} For `Unversioned` after the container has been versioned.
   */
  async setVersioning(container: string, state: VersioningState): Promise<VersioningState> {
    const response = await this.send('PUT', `/v1.0/containers/${encodeURIComponent(container)}/versioning`, {
      json: { State: state },
    });
    await this.throwIfError(response);
    return toVersioningState(await response.json());
  }

  /** Read a container's version retention (`GET /v1.0/containers/{container}/retention`). */
  async getRetention(container: string): Promise<RetentionSettings> {
    const response = await this.send('GET', `/v1.0/containers/${encodeURIComponent(container)}/retention`);
    await this.throwIfError(response);
    return toRetention(await response.json());
  }

  /**
   * Replace a container's version retention: all three values are sent, so an omitted number is cleared and an
   * omitted `expiredObjectDeleteMarkerCleanup` is false. Resolves the stored values.
   */
  async setRetention(container: string, settings: Partial<RetentionSettings>): Promise<RetentionSettings> {
    const response = await this.send('PUT', `/v1.0/containers/${encodeURIComponent(container)}/retention`, {
      json: retentionToWire(settings),
    });
    await this.throwIfError(response);
    return toRetention(await response.json());
  }

  /** One page of a container's versions and delete markers (`GET /v1.0/containers/{container}/versions`). */
  async listVersions(container: string, query: VersionListQuery = {}): Promise<ObjectVersionPage> {
    const qs = versionQueryToString(query);
    const path = `/v1.0/containers/${encodeURIComponent(container)}/versions` + (qs ? `?${qs}` : '');
    const response = await this.send('GET', path);
    await this.throwIfError(response);
    return toObjectVersionPage(await response.json());
  }

  /** One page of versions with the query in a JSON body (`POST /v1.0/containers/{container}/versions/enumerate`). */
  async enumerateVersions(container: string, query: VersionListQuery = {}): Promise<ObjectVersionPage> {
    const response = await this.send('POST', `/v1.0/containers/${encodeURIComponent(container)}/versions/enumerate`, {
      json: versionQueryToWire(query),
    });
    await this.throwIfError(response);
    return toObjectVersionPage(await response.json());
  }

  /** Every page of a version listing, following `nextKeyMarker` and `nextVersionIdMarker`. */
  versionPages(container: string, query: VersionListQuery = {}): AsyncGenerator<ObjectVersionPage, void, undefined> {
    return pageVersions((q) => this.enumerateVersions(container, q), query);
  }

  /** Every version and delete marker matching the query, across pages. */
  async *allVersions(container: string, query: VersionListQuery = {}): AsyncGenerator<ObjectVersion, void, undefined> {
    for await (const page of this.versionPages(container, query)) yield* page.versions;
  }

  /**
   * Copy version `versionId` of a key to a new current version (`POST .../object/restore`): the undo of an
   * overwrite or a delete. The source version stays.
   * @throws {NoSuchVersionError} When the key has no such version.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   */
  async restoreVersion(container: string, key: ObjectKey, versionId: string): Promise<ObjectVersionRestoreResult> {
    const path =
      `/v1.0/containers/${encodeURIComponent(container)}/object/restore?${keyToQuery(key)}` +
      `&versionId=${encodeURIComponent(versionId)}`;
    const response = await this.send('POST', path);
    await this.throwIfError(response);
    return toVersionRestoreResult(await response.json());
  }

  /** Enumerate or search objects within a container. */
  async enumerateObjects(
    container: string,
    query: EnumerationQuery = {},
  ): Promise<EnumerationResult<ObjectMetadata>> {
    const response = await this.send(
      'POST',
      `/v1.0/containers/${encodeURIComponent(container)}/objects/enumerate`,
      { json: toWireQuery(query) },
    );
    await this.throwIfError(response);
    return toPage(await response.json(), toObjectMetadata);
  }

  /** Search objects across containers. */
  async search(query: EnumerationQuery = {}): Promise<EnumerationResult<ObjectMetadata>> {
    const response = await this.send('POST', '/v1.0/objects/enumerate', { json: toWireQuery(query) });
    await this.throwIfError(response);
    return toPage(await response.json(), toObjectMetadata);
  }

  // ---------------------------------------------------------------- data types

  /**
   * Read a key. A structured value returns its typed envelope, paged by `offset` and `count`; a
   * string returns its bytes in `data`. Resolves null when the key does not exist.
   */
  async readValue(container: string, key: ObjectKey, paging: ValuePaging = {}): Promise<ValueReadResult | null> {
    let path = this.objectPath(container, key);
    if (paging.offset != null) path += `&offset=${paging.offset}`;
    if (paging.count != null) path += `&count=${paging.count}`;
    const response = await this.send('GET', path);
    if (response.status === 404) return null;
    await this.throwIfError(response);

    const valueType = (response.headers.get('x-pepperx-value-type') ?? 'String') as ValueType;
    const contentType = response.headers.get('content-type') ?? '';
    const base = {
      key: typeof key === 'string' ? key : null,
      keyBytes: keyToBytes(key),
      valueType,
      version: Number(response.headers.get('x-pepperx-version') ?? 0),
      memberCount: Number(response.headers.get('x-pepperx-member-count') ?? 0),
      expiresUtc: toOptionalDate(response.headers.get('x-pepperx-expires-utc')),
      extentId: response.headers.get('x-pepperx-extent-id'),
    };
    if (valueType === 'String' || !contentType.startsWith(VALUE_ENVELOPE_CONTENT_TYPE)) {
      return { ...base, truncated: false, value: null, data: new Uint8Array(await response.arrayBuffer()) };
    }
    const value = parseValueEnvelope(await response.json());
    return { ...base, truncated: value.truncated, value, data: null };
  }

  /**
   * Create or replace a structured value from an envelope; a value of any type at the key is
   * replaced. An envelope with no members deletes the key, and the result has `deleted` true.
   * `ifMatch` and `ifNoneMatch` work as on {@link writeObject}; a structured value's ETag is that of its JSON envelope.
   * @throws {InvalidValueEnvelopeError} When the server rejects the envelope.
   * @throws {PreconditionFailedError} When `ifMatch` or `ifNoneMatch` does not hold (412).
   * @throws {ConditionalWriteConflictError} When a conditional write lost a race (409).
   */
  async writeValue(
    container: string,
    key: ObjectKey,
    value: ValueEnvelope | Record<string, unknown>,
    options: WriteValueOptions = {},
  ): Promise<ObjectWriteResult> {
    const conditions = writeConditionHeaders(options);
    let path = this.objectPath(container, key);
    if (options.noOverwrite) path += '&nooverwrite=true';
    const body = JSON.stringify(isEnvelope(value) ? value.toWire() : value);
    const headers = { ...writeHeaders(VALUE_ENVELOPE_CONTENT_TYPE, options), ...conditions };
    const response = await this.send('PUT', path, { body, headers });
    await this.throwForWrite(response, conditions);
    return toWriteResult(await response.json());
  }

  /** Run one command (`POST /command`). The container is created when it does not exist. */
  async executeCommandRequest(container: string, request: CommandRequest): Promise<CommandReply> {
    let path = `/v1.0/containers/${encodeURIComponent(container)}/command`;
    const body = commandToWire(request);
    // A non-empty key goes in the query string (`?key=` or `?keyBase64=`). The empty key stays in the
    // body as `"Key": ""`, the one form the contract defines for it.
    if (request.key != null && request.key.length > 0) {
      path += `?${keyToQuery(request.key)}`;
      delete body.Key;
      delete body.KeyBase64;
    }
    const response = await this.send('POST', path, { json: body });
    await this.throwIfError(response);
    return CommandReply.fromWire(await response.json());
  }

  /** Run commands atomically (`POST /transaction`). */
  async executeTransaction(container: string, request: TransactionRequest): Promise<TransactionResult> {
    const response = await this.send('POST', `/v1.0/containers/${encodeURIComponent(container)}/transaction`, {
      json: transactionToWire(request),
    });
    await this.throwIfError(response);
    return transactionFromWire(await response.json());
  }

  // ------------------------------------------------------------------- backups

  /**
   * Take a backup of one container, or of the whole node when `container` is omitted. With
   * `async`, resolves at once with the record in state `Creating`.
   * @throws {NotSupportedInModeError} In Memory mode.
   */
  async createBackup(request: BackupCreateRequest = {}, async = false): Promise<Backup> {
    const response = await this.send('POST', '/v1.0/backups' + (async ? '?async=true' : ''), {
      json: backupCreateToWire(request),
    });
    await this.throwIfError(response);
    return toBackup(await response.json());
  }

  /** List backups, newest first. */
  async listBackups(
    maxResults = 100,
    continuationToken?: string | null,
    container?: string,
  ): Promise<EnumerationResult<Backup>> {
    const query = [`maxResults=${maxResults}`];
    if (continuationToken) query.push(`continuationToken=${encodeURIComponent(continuationToken)}`);
    if (container) query.push(`container=${encodeURIComponent(container)}`);
    const response = await this.send('GET', '/v1.0/backups?' + query.join('&'));
    await this.throwIfError(response);
    return toPage(await response.json(), toBackup);
  }

  /**
   * Read a search index's definition and statistics through the REST index route
   * (`GET /v1.0/containers/{container}/indexes/{name}`, the `FT.INFO` fields as JSON). Resolves null
   * when the container or the index does not exist.
   */
  async readIndexInfo(container: string, name: string): Promise<SearchIndexInfo | null> {
    const response = await this.send('GET', `/v1.0/containers/${encodeURIComponent(container)}/indexes/${encodeURIComponent(name)}`);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return SearchIndexInfo.fromReply(await response.json());
  }

  /** Read a backup, or resolve null when it does not exist. */
  async readBackup(id: string): Promise<Backup | null> {
    const response = await this.send('GET', `/v1.0/backups/${encodeURIComponent(id)}`);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return toBackup(await response.json());
  }

  /** Delete a backup. Resolves false when it did not exist. */
  async deleteBackup(id: string): Promise<boolean> {
    const response = await this.send('DELETE', `/v1.0/backups/${encodeURIComponent(id)}`);
    if (response.status === 404) return false;
    await this.throwIfError(response);
    return true;
  }

  /** Restore a backup into its original containers, or into `targetContainer`. */
  async restoreBackup(id: string, request: BackupRestoreRequest = {}): Promise<BackupRestoreResult> {
    const response = await this.send('POST', `/v1.0/backups/${encodeURIComponent(id)}/restore`, {
      json: backupRestoreToWire(request),
    });
    await this.throwIfError(response);
    return toRestoreResult(await response.json());
  }

  // ----------------------------------------------------------------- snapshots

  /**
   * Take a snapshot of a container (`POST /v1.0/containers/{container}/snapshots`): a read-only view of it at one
   * instant. Snapshots work in Durable and Memory modes. Resolves once the snapshot is ready.
   * @throws {PepperXError} `SnapshotLimitReached`, `SnapshotsDisabled`, or `Conflict` (name taken) with 409;
   * `CaptureTimeout` (503, retry) when writers did not pause within `Snapshots.MaxCaptureStallMs`;
   * `ClusterUpgradeRequired` (409) when an older node refuses; `NotSupportedInMode` without a metadata database.
   */
  async createSnapshot(container: string, request: SnapshotCreateRequest = {}): Promise<Snapshot> {
    return toSnapshot((await this.snapshotSend('POST', snapshotsPath(container), snapshotCreateToWire(request)))!);
  }

  /** List a container's snapshots, newest first, including those of a deleted container that had the name. */
  async listSnapshots(container: string, request: SnapshotListRequest = {}): Promise<EnumerationResult<Snapshot>> {
    return toPage((await this.snapshotSend('GET', `${snapshotsPath(container)}?${snapshotQueryToString(request)}`))!, toSnapshot);
  }

  /** List every container's snapshots, newest first (`GET /v1.0/snapshots`), or only those of `containers`. */
  async listAllSnapshots(request: SnapshotListRequest = {}, containers?: string[]): Promise<EnumerationResult<Snapshot>> {
    return toPage((await this.snapshotSend('GET', `/v1.0/snapshots?${snapshotQueryToString(request, containers)}`))!, toSnapshot);
  }

  /** Read a snapshot by name or identifier, or resolve null when it does not exist. */
  async readSnapshot(container: string, snapshot: string): Promise<Snapshot | null> {
    const result = await this.snapshotSend('GET', snapshotPath(container, snapshot), undefined, true);
    return result && toSnapshot(result);
  }

  /** Read a snapshot by identifier (`GET /v1.0/snapshots/{id}`), or resolve null when it does not exist. */
  async readSnapshotById(id: string): Promise<Snapshot | null> {
    const result = await this.snapshotSend('GET', `/v1.0/snapshots/${encodeURIComponent(id)}`, undefined, true);
    return result && toSnapshot(result);
  }

  /**
   * Delete a snapshot by name or identifier; payloads only it held are reclaimed. Resolves false when it did not exist.
   * @throws {PepperXError} `CloneInProgress` (409) while a clone copies from it.
   */
  async deleteSnapshot(container: string, snapshot: string): Promise<boolean> {
    return (await this.snapshotSend('DELETE', snapshotPath(container, snapshot), undefined, true)) !== null;
  }

  /** Delete a snapshot by identifier (`DELETE /v1.0/snapshots/{id}`). Resolves false when it did not exist. */
  async deleteSnapshotById(id: string): Promise<boolean> {
    return (await this.snapshotSend('DELETE', `/v1.0/snapshots/${encodeURIComponent(id)}`, undefined, true)) !== null;
  }

  /**
   * List the objects a snapshot holds, in key order, as records without payload. Objects whose absolute expiry has
   * passed are left out.
   */
  async listSnapshotObjects(
    container: string,
    snapshot: string,
    request: SnapshotObjectListRequest = {},
  ): Promise<EnumerationResult<SnapshotObjectRecord>> {
    const path = `${snapshotPath(container, snapshot)}/objects?${snapshotQueryToString(request)}`;
    return toPage((await this.snapshotSend('GET', path))!, toSnapshotObjectRecord);
  }

  /**
   * Read an object as a snapshot holds it, or resolve null when the snapshot does not hold the key. A string returns
   * its bytes; a structured value its JSON envelope. With `versionId`, that version.
   * @throws {MethodNotAllowedError} When `versionId` names a delete marker.
   */
  async readSnapshotObject(
    container: string,
    snapshot: string,
    key: ObjectKey,
    versionId?: string | null,
  ): Promise<ObjectReadResult | null> {
    const response = await this.send('GET', `${snapshotPath(container, snapshot)}/object?${keyToQuery(key)}` + versionQuery(versionId));
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return this.readResultOf(response);
  }

  /** Read the record of an object in a snapshot (no payload), or resolve null when it does not hold the key. */
  async readSnapshotObjectMetadata(
    container: string,
    snapshot: string,
    key: ObjectKey,
    versionId?: string | null,
  ): Promise<SnapshotObjectRecord | null> {
    const path = `${snapshotPath(container, snapshot)}/object/metadata?${keyToQuery(key)}` + versionQuery(versionId);
    const result = await this.snapshotSend('GET', path, undefined, true);
    return result && toSnapshotObjectRecord(result);
  }

  /**
   * List the snapshots that hold a live folder, newest first, with the path it had in each
   * (`GET .../fs/objects/{id}/snapshots`): what NFS shows in `.snapshot` and SMB as previous versions.
   * @throws {StaleObjectError} When the ID names nothing.
   * @throws {NotADirectoryError} When it is not a folder.
   */
  async listFolderSnapshots(container: string, objectId: FileObjectId): Promise<FolderSnapshot[]> {
    const result = await this.snapshotSend('GET', `${fsObjectPath(container, objectId)}/snapshots`);
    return (result as unknown as Record<string, any>[]).map(toFolderSnapshot);
  }

  /**
   * Read what a snapshot holds at a path or `nodeId`: kind, size, attributes as they were, and a link's target
   * (`GET .../snapshots/{snapshot}/fs/entry`). Resolves null when there is no such snapshot or it does not hold it.
   */
  async readSnapshotFile(container: string, snapshot: string, at: SnapshotFileRef = ''): Promise<SnapshotFile | null> {
    const result = await this.snapshotSend('GET', snapshotFsPath(container, snapshot, 'entry', at), undefined, true);
    return result && toSnapshotFile(result);
  }

  /**
   * List a folder of a snapshot by page, in byte order (`GET .../snapshots/{snapshot}/fs/entries`).
   * @throws {NotADirectoryError} When it is not a folder.
   */
  async listSnapshotFiles(
    container: string,
    snapshot: string,
    at: SnapshotFileRef = '',
    options: { maxResults?: number; continuationToken?: string | null } = {},
  ): Promise<SnapshotFileList> {
    let path = snapshotFsPath(container, snapshot, 'entries', at);
    if (options.maxResults != null) path += `&maxResults=${options.maxResults}`;
    if (options.continuationToken) path += `&continuationToken=${encodeURIComponent(options.continuationToken)}`;
    return toSnapshotFileList((await this.snapshotSend('GET', path))!);
  }

  /**
   * Read up to `count` bytes of a file as a snapshot holds it (`GET .../snapshots/{snapshot}/fs/data`). A read past the
   * end resolves zero bytes with `eof` true. Resolves null when there is no such snapshot or it does not hold the file.
   * The answer has no ETag, object ID, or change counter.
   * @throws {IsADirectoryError} For a folder.
   */
  async readSnapshotFileData(
    container: string,
    snapshot: string,
    at: SnapshotFileRef,
    offset = 0,
    count?: number,
  ): Promise<FileReadResult | null> {
    const path = `${snapshotFsPath(container, snapshot, 'data', at)}&offset=${offset}` + (count != null ? `&count=${count}` : '');
    const response = await this.send('GET', path);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    const data = new Uint8Array(await response.arrayBuffer());
    return toFileReadResult(restDataReadResult(response.headers, data.length), data, offset);
  }

  /**
   * Show what a rollback to a snapshot would do now, changing nothing: the counts, and up to 1000 of the keys it would
   * restore or delete. Writers go on, so a rollback made later can differ.
   */
  async previewSnapshotRollback(container: string, snapshot: string): Promise<SnapshotRollbackResult> {
    return toSnapshotRollbackResult((await this.snapshotSend('POST', `${snapshotPath(container, snapshot)}/rollback/preview`))!);
  }

  /**
   * Make a container match a snapshot: keys it holds get its value, keys it does not hold are deleted. With
   * `preserveCurrent` (the default) a safety snapshot is taken first, so the rollback can be undone. A 200 does not
   * mean every key was rolled back: check `succeeded` or `failed` on the result.
   */
  async rollbackSnapshot(
    container: string,
    snapshot: string,
    request: SnapshotRollbackRequest = {},
  ): Promise<SnapshotRollbackResult> {
    const result = await this.snapshotSend('POST', `${snapshotPath(container, snapshot)}/rollback`, snapshotRollbackToWire(request));
    return toSnapshotRollbackResult(result!);
  }

  /**
   * Restore some or all of a snapshot's current objects: `keys` (at most 1000), `keysBase64`, or `prefix`, or
   * `all: true` for everything; into the container or into `targetContainer` (created when missing). The server refuses
   * (400) a request that names none of them, including the default empty request; to make the container match the
   * snapshot, use {@link rollbackSnapshot}. A 200 does not mean every key was restored: check `succeeded` or `failed`.
   */
  async restoreSnapshot(
    container: string,
    snapshot: string,
    request: SnapshotRestoreRequest = {},
  ): Promise<SnapshotRestoreResult> {
    const result = await this.snapshotSend('POST', `${snapshotPath(container, snapshot)}/restore`, snapshotRestoreToWire(request));
    return toSnapshotRestoreResult(result!);
  }

  /**
   * Create a new container as an independent full copy of a snapshot. Resolves at once with the clone `Copying`, or
   * with `wait` once the copy finishes; read its progress with {@link readClone}, or wait with {@link waitForClone}
   * (preferred: a long copy outlasts the HTTP timeout).
   * @throws {CloneFailedError} With `wait`, when the copy failed (409 `CloneFailed`); delete the partial container.
   */
  async cloneSnapshot(container: string, snapshot: string, request: CloneCreateRequest): Promise<CloneRecord> {
    return toCloneRecord((await this.snapshotSend('POST', `${snapshotPath(container, snapshot)}/clone`, cloneCreateToWire(request)))!);
  }

  /**
   * Create a new container as an independent full copy of a container now. An implicit snapshot fixes the instant and
   * is deleted when the copy finishes, unless `keepSnapshot`. Wait for the copy with {@link waitForClone}.
   * @throws {CloneFailedError} With `wait`, when the copy failed (409 `CloneFailed`); delete the partial container.
   * @throws {PepperXError} `CaptureTimeout` (503, retry) when writers did not pause for the implicit snapshot.
   */
  async cloneContainer(container: string, request: CloneCreateRequest): Promise<CloneRecord> {
    return toCloneRecord((await this.snapshotSend('POST', `${containerPath(container)}/clone`, cloneCreateToWire(request)))!);
  }

  /** Read the clone record of a container made by a clone, or resolve null when it is missing or not a clone. */
  async readClone(container: string): Promise<CloneRecord | null> {
    const result = await this.snapshotSend('GET', `${containerPath(container)}/clone`, undefined, true);
    return result && toCloneRecord(result);
  }

  /**
   * Wait for a clone's copy to finish, reading {@link readClone} (`GET .../clone`) every `pollMs` (default 1000) for
   * up to `timeoutMs` (default 30 minutes; `Infinity` for no limit). This is the recommended way to wait: create the
   * clone without `wait`, then call this. Resolves with the record once it is `Ready`.
   * @throws {CloneFailedError} When the copy failed; `clone` holds the record and its `error`. Delete the partial
   * container.
   * @throws {CloneWaitTimeoutError} When the clone is still copying after `timeoutMs`. The copy keeps running.
   * @throws {PepperXError} `NotFound` (404) when the container does not exist or is not a clone.
   */
  async waitForClone(container: string, options: WaitForCloneOptions = {}): Promise<CloneRecord> {
    const pollMs = options.pollMs ?? 1000;
    const timeoutMs = options.timeoutMs ?? 30 * 60 * 1000;
    if (!(pollMs > 0)) throw new RangeError('pollMs must be positive.');
    if (!(timeoutMs >= 0)) throw new RangeError('timeoutMs must not be negative.');
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const clone = await this.readClone(container);
      if (!clone) throw createPepperXError('NotFound', 404, `Container '${container}' does not exist or is not a clone.`);
      if (clone.state === 'Ready') return clone;
      if (clone.state === 'Failed') throw CloneFailedError.fromRecord(clone);
      const left = deadline - Date.now();
      if (left <= 0) throw new CloneWaitTimeoutError(container, clone, timeoutMs);
      await new Promise<void>((resolve) => setTimeout(resolve, Math.min(pollMs, left)));
    }
  }

  /** Read how a container's space divides between live data and its snapshots, or null when it does not exist. */
  async readSnapshotSpace(container: string): Promise<ContainerSnapshotSpace | null> {
    const result = await this.snapshotSend('GET', `${containerPath(container)}/snapshot-space`, undefined, true);
    return result && toContainerSnapshotSpace(result);
  }

  /** Read what a container was cloned from and the clones made from it, or null when it does not exist. */
  async readLineage(container: string): Promise<ContainerLineage | null> {
    const result = await this.snapshotSend('GET', `${containerPath(container)}/lineage`, undefined, true);
    return result && toContainerLineage(result);
  }

  /** List a container's snapshot schedules by name. */
  async listSnapshotSchedules(
    container: string,
    request: SnapshotScheduleListRequest = {},
  ): Promise<EnumerationResult<SnapshotSchedule>> {
    const path = `${containerPath(container)}/snapshot-schedules?${snapshotQueryToString(request)}`;
    return toPage((await this.snapshotSend('GET', path))!, toSnapshotSchedule);
  }

  /** Create or replace a snapshot schedule. */
  async putSnapshotSchedule(container: string, schedule: string, request: SnapshotScheduleRequest): Promise<SnapshotSchedule> {
    return toSnapshotSchedule((await this.snapshotSend('PUT', schedulePath(container, schedule), snapshotScheduleToWire(request)))!);
  }

  /**
   * Show which of a schedule's snapshots its next run would keep and delete if it were saved as given. Saves nothing; the
   * schedule need not exist yet.
   */
  async previewSnapshotSchedule(
    container: string,
    schedule: string,
    request: SnapshotScheduleRequest,
  ): Promise<SnapshotSchedulePreview> {
    const path = `${schedulePath(container, schedule)}/preview`;
    return toSnapshotSchedulePreview((await this.snapshotSend('POST', path, snapshotScheduleToWire(request)))!);
  }

  /** Read a snapshot schedule by name or identifier, with its next and last run, or null when it does not exist. */
  async readSnapshotSchedule(container: string, schedule: string): Promise<SnapshotSchedule | null> {
    const result = await this.snapshotSend('GET', schedulePath(container, schedule), undefined, true);
    return result && toSnapshotSchedule(result);
  }

  /** Delete a snapshot schedule; the snapshots it took stay. Resolves false when it did not exist. */
  async deleteSnapshotSchedule(container: string, schedule: string): Promise<boolean> {
    return (await this.snapshotSend('DELETE', schedulePath(container, schedule), undefined, true)) !== null;
  }

  private async snapshotSend(
    method: string,
    path: string,
    json?: unknown,
    nullWhenMissing = false,
  ): Promise<Record<string, any> | null> {
    const response = await this.send(method, path, json === undefined ? {} : { json });
    if (nullWhenMissing && response.status === 404) return null;
    await this.throwIfError(response);
    return response.status === 204 ? {} : await response.json();
  }

  // ---------------------------------------------------------------- key renames

  /**
   * List the keys the 0.7.0 migration renamed because they could not be file paths, ordered by container then old key
   * (`POST /v1.0/admin/key-renames/enumerate`). A record whose old key was not text has `oldKey` null and
   * `oldKeyBase64` set. A Memory-mode node lists none.
   */
  async enumerateKeyRenames(query: KeyRenameQuery = {}): Promise<EnumerationResult<KeyRename>> {
    const response = await this.send('POST', '/v1.0/admin/key-renames/enumerate', { json: keyRenameQueryToWire(query) });
    await this.throwIfError(response);
    return toPage(await response.json(), toKeyRename);
  }

  /** Every key rename that matches the query, across pages. The query is not modified. */
  async *allKeyRenames(query: KeyRenameQuery = {}): AsyncGenerator<KeyRename, void, undefined> {
    let page: KeyRenameQuery = { ...query };
    for (;;) {
      const result = await this.enumerateKeyRenames(page);
      yield* result.objects;
      if (result.endOfResults || result.objects.length === 0) return;
      page = result.continuationToken
        ? { ...page, skip: 0, continuationToken: result.continuationToken }
        : { ...page, skip: (page.skip ?? 0) + result.objects.length, continuationToken: null };
    }
  }

  /**
   * Every key rename that matches the filters as CSV (`GET /v1.0/admin/key-renames` with `Accept: text/csv`), unpaged,
   * header row first: `container,old_key,old_key_base64,new_key,rule,renamed_utc`. Only `container`, `rule`,
   * `createdAfterUtc`, and `createdBeforeUtc` apply; paging is ignored.
   */
  async exportKeyRenamesCsv(query: KeyRenameQuery = {}): Promise<string> {
    const response = await this.send('GET', '/v1.0/admin/key-renames' + keyRenameQueryToString(query), {
      headers: { Accept: 'text/csv' },
    });
    await this.throwIfError(response);
    return await response.text();
  }

  // ---------------------------------------------------------------- NFS exports

  /**
   * Create an NFS export (`POST /v1.0/admin/nfs/exports`). The export is saved even while NFS is off; `warnings` on the
   * answer says so, and warns about `0.0.0.0/0` or `::/0` networks and `squash: 'None'`. Throws `NotADirectoryError`
   * when `path` names a file, and a `PepperXError` for an invalid field (400, `Context.Field` in the body), a missing
   * container or folder (404), or a taken name or TLS without a certificate (409).
   */
  async createNfsExport(request: NfsExportRequest): Promise<NfsExport> {
    const response = await this.send('POST', NFS_EXPORTS_PATH, { json: nfsExportRequestToWire(request) });
    await this.throwIfError(response);
    return toNfsExport(await response.json());
  }

  /**
   * List NFS exports, ordered by name (`POST /v1.0/admin/nfs/exports/enumerate`, the body form of
   * `GET /v1.0/admin/nfs/exports?container=&prefix=`).
   */
  async enumerateNfsExports(query: NfsExportQuery = {}): Promise<EnumerationResult<NfsExport>> {
    const response = await this.send('POST', `${NFS_EXPORTS_PATH}/enumerate`, { json: nfsExportQueryToWire(query) });
    await this.throwIfError(response);
    return toPage(await response.json(), toNfsExport);
  }

  /** Every NFS export that matches the query, across pages. The query is not modified. */
  async *allNfsExports(query: NfsExportQuery = {}): AsyncGenerator<NfsExport, void, undefined> {
    let page: NfsExportQuery = { ...query };
    for (;;) {
      const result = await this.enumerateNfsExports(page);
      yield* result.objects;
      if (result.endOfResults || result.objects.length === 0) return;
      page = result.continuationToken
        ? { ...page, skip: 0, continuationToken: result.continuationToken }
        : { ...page, skip: (page.skip ?? 0) + result.objects.length, continuationToken: null };
    }
  }

  /** Read an NFS export (`GET /v1.0/admin/nfs/exports/{id}`), or resolve null when it does not exist. */
  async readNfsExport(id: string): Promise<NfsExport | null> {
    const response = await this.send('GET', `${NFS_EXPORTS_PATH}/${nfsExportId(id)}`);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return toNfsExport(await response.json());
  }

  /**
   * Replace an NFS export (`PUT /v1.0/admin/nfs/exports/{id}`). Every field is saved, a field left out as its default,
   * so start from `nfsExportToRequest(export)` to change only some. Throws as {@link createNfsExport}, and 404 when
   * the export does not exist.
   */
  async updateNfsExport(id: string, request: NfsExportRequest): Promise<NfsExport> {
    const response = await this.send('PUT', `${NFS_EXPORTS_PATH}/${nfsExportId(id)}`, { json: nfsExportRequestToWire(request) });
    await this.throwIfError(response);
    return toNfsExport(await response.json());
  }

  /**
   * Delete an NFS export (`DELETE /v1.0/admin/nfs/exports/{id}`). Resolves false when it did not exist. The container
   * and its data are not touched.
   */
  async deleteNfsExport(id: string): Promise<boolean> {
    const response = await this.send('DELETE', `${NFS_EXPORTS_PATH}/${nfsExportId(id)}`);
    if (response.status === 404) return false;
    await this.throwIfError(response);
    return true;
  }

  // ---------------------------------------------------------------------- admin

  /** Read aggregate statistics, including the server mode and, in Memory mode, memory use. */
  async statistics(): Promise<Statistics> {
    const response = await this.send('GET', '/v1.0/admin/stats');
    await this.throwIfError(response);
    return toStatistics(await response.json());
  }

  /** List cluster nodes. */
  async nodes(): Promise<Node[]> {
    const response = await this.send('GET', '/v1.0/admin/nodes');
    await this.throwIfError(response);
    const data = await response.json();
    return (data ?? []).map((n: Record<string, any>): Node => toNode(n));
  }

  /**
   * Read memory accounting (`GET /v1.0/admin/memory`). A Durable node answers with `applicable`
   * false and zero counters; it does not throw.
   */
  async memoryStatistics(): Promise<MemoryStatistics> {
    const response = await this.send('GET', '/v1.0/admin/memory');
    await this.throwIfError(response);
    return toMemoryStatistics(await response.json());
  }

  /**
   * Read the largest keys on a Memory-mode node (`GET /v1.0/admin/memory/top-keys`). A Durable
   * node answers with `applicable` false and no keys; it does not throw.
   */
  async topKeys(count?: number, container?: string, valueType?: ValueType): Promise<TopKeysResponse> {
    const query: string[] = [];
    if (count != null) query.push(`count=${count}`);
    if (container) query.push(`container=${encodeURIComponent(container)}`);
    if (valueType) query.push(`valueType=${encodeURIComponent(valueType)}`);
    const path = '/v1.0/admin/memory/top-keys' + (query.length > 0 ? '?' + query.join('&') : '');
    const response = await this.send('GET', path);
    await this.throwIfError(response);
    return toTopKeys(await response.json());
  }

  /**
   * Change a Memory-mode node's memory limit, eviction policy, or sampling at once
   * (`PUT /v1.0/admin/memory`), as Redis `CONFIG SET` does; the node also saves it to its settings file.
   * @throws {NotSupportedInModeError} On a Durable node.
   */
  async updateMemory(update: MemoryUpdateRequest): Promise<MemoryStatistics> {
    const response = await this.send('PUT', '/v1.0/admin/memory', { json: memoryUpdateToWire(update) });
    await this.throwIfError(response);
    return toMemoryStatistics(await response.json());
  }

  /**
   * Read the node's settings (`GET /v1.0/admin/settings`), including the `memory`,
   * `structuredValues`, and `respDataTypes` blocks.
   */
  async readSettings(): Promise<ServerSettings> {
    const response = await this.send('GET', '/v1.0/admin/settings');
    await this.throwIfError(response);
    return toServerSettings(await response.json());
  }

  /**
   * Apply a partial settings update (`PUT /v1.0/admin/settings`) and save it to the settings file.
   * `appliedLive` names what took effect at once and `restartRequired` what waits for the next start;
   * a mode switch adds a data-loss notice to `warnings`.
   * @throws {PepperXError} 409 `Conflict` when a setting has another value for the whole cluster: change it with
   * {@link updateClusterSettings}, or release it first with {@link releaseClusterSetting}.
   */
  async updateSettings(update: SettingsUpdateRequest): Promise<ServerSettings> {
    const response = await this.send('PUT', '/v1.0/admin/settings', { json: settingsUpdateToWire(update) });
    await this.throwIfError(response);
    return toServerSettings(await response.json());
  }

  /**
   * Give settings one value for the whole cluster (`PUT /v1.0/admin/settings?scope=cluster`). Every running controller
   * uses them within moments, and one that starts later uses them from its start. One controller alone cannot change
   * them until they are released with {@link releaseClusterSetting}. The controller waits up to 5 seconds for the
   * others. The answer has the settings of the controller that answers, and `cluster` says what became of the change on
   * each. `mode` cannot be set for the cluster.
   * @throws {NotSupportedInModeError} In Memory mode.
   */
  async updateClusterSettings(update: SettingsUpdateRequest): Promise<ServerSettings> {
    const response = await this.send('PUT', '/v1.0/admin/settings?scope=cluster', { json: settingsUpdateToWire(update) });
    await this.throwIfError(response);
    return toServerSettings(await response.json());
  }

  /**
   * Read the settings that have one value for the whole cluster, and which controllers use them
   * (`GET /v1.0/admin/settings/cluster`).
   * @throws {NotSupportedInModeError} In Memory mode.
   */
  async readClusterSettings(): Promise<ClusterSettings> {
    const response = await this.send('GET', '/v1.0/admin/settings/cluster');
    await this.throwIfError(response);
    return toClusterSettings(await response.json());
  }

  /**
   * Let each controller have its own value of a setting again (`DELETE /v1.0/admin/settings/cluster/{name}`). Each keeps
   * the value that it has until it is given another. Resolves what the cluster still has, or null when the setting was
   * not set for the cluster.
   * @param name The field of {@link SettingsUpdateRequest} (`distributedRepairConcurrency`), or the name as
   * `ClusterSettings.settings` has it (`DistributedRepairConcurrency`).
   * @throws {NotSupportedInModeError} In Memory mode.
   */
  async releaseClusterSetting(name: string): Promise<ClusterSettings | null> {
    if (!name) throw new Error('name is required');
    const response = await this.send('DELETE', `/v1.0/admin/settings/cluster/${encodeURIComponent(settingWireName(name))}`);
    if (response.status === 404) return null;
    await this.throwIfError(response);
    return toClusterSettings(await response.json());
  }

  /**
   * Ask the node to exit so its restart policy brings it back up. A Memory-mode node loses every
   * key, so it requires `confirmDataLoss`.
   * @throws {DataLossConfirmationRequiredError} In Memory mode without `confirmDataLoss`.
   */
  async restart(confirmDataLoss = false): Promise<void> {
    const response = await this.send('POST', '/v1.0/admin/restart' + (confirmDataLoss ? '?confirmDataLoss=true' : ''));
    await this.throwIfError(response);
  }

  // ------------------------------------------------------------------ analytics (M25)

  /** Read a time series of requests, errors, latency, or throughput (`GET /v1.0/admin/analytics/series`). */
  async analyticsSeries(metric: AnalyticsMetric, query?: AnalyticsQuery): Promise<AnalyticsSeriesResponse> {
    return toAnalyticsSeries(await this.analyticsGet(seriesRequest(metric, query)));
  }

  /** Read totals per group (`GET /v1.0/admin/analytics/breakdown`); `groupBy` overrides `query.groupBy`. */
  async analyticsBreakdown(
    groupBy: AnalyticsGroupBy,
    query?: AnalyticsQuery,
    orderBy?: AnalyticsOrderBy,
    limit?: number,
  ): Promise<AnalyticsBreakdownResponse> {
    return toAnalyticsBreakdown(await this.analyticsGet(breakdownRequest(groupBy, query, orderBy, limit)));
  }

  /** Read a latency or size distribution, at most 120 bins (`GET /v1.0/admin/analytics/histogram`). */
  async analyticsHistogram(measure: AnalyticsHistogramMeasure, query?: AnalyticsQuery): Promise<AnalyticsHistogramResponse> {
    return toAnalyticsHistogram(await this.analyticsGet(histogramRequest(measure, query)));
  }

  /** Read sampled gauges over time (`GET /v1.0/admin/analytics/gauges`). */
  async analyticsGauges(metrics: AnalyticsGauge | AnalyticsGauge[], query?: AnalyticsQuery): Promise<AnalyticsGaugeResponse> {
    return toAnalyticsGauges(await this.analyticsGet(gaugesRequest(metrics, query)));
  }

  /** Read connections, RESP clients, subscriptions, uploads, and capacity now (`GET /v1.0/admin/analytics/live`). */
  async analyticsLive(maxUploads?: number): Promise<AnalyticsLiveResponse> {
    return toAnalyticsLive(await this.analyticsGet(liveRequest(maxUploads)));
  }

  /** Read recent slow requests, newest first (`GET /v1.0/admin/analytics/slow-requests`). */
  async analyticsSlowRequests(limit?: number, query?: AnalyticsQuery): Promise<AnalyticsSlowRequestPage> {
    return toAnalyticsSlowRequests(await this.analyticsGet(slowRequestsRequest(limit, query)));
  }

  /**
   * Read the most requested keys (`GET /v1.0/admin/analytics/top-keys`). While `Analytics.CaptureKeys`
   * is off the response has `applicable` false and no keys.
   */
  async analyticsTopKeys(container?: string, limit?: number, query?: AnalyticsQuery): Promise<AnalyticsTopKeysResponse> {
    return toAnalyticsTopKeys(await this.analyticsGet(topKeysRequest(container, limit, query)));
  }

  /** Read protocols, operations, containers, nodes, tiers, stored bytes, and settings (`GET /v1.0/admin/analytics/catalog`). */
  async analyticsCatalog(query?: AnalyticsQuery): Promise<AnalyticsCatalog> {
    return toAnalyticsCatalog(await this.analyticsGet(catalogRequest(query)));
  }

  /**
   * Clear stored analytics (`DELETE /v1.0/admin/analytics?confirm=true`): every node in Durable mode,
   * this node in Memory mode. Without `confirm` the server refuses with 400.
   */
  async resetAnalytics(confirm: boolean): Promise<AnalyticsResetResult> {
    const response = await this.send('DELETE', '/v1.0/admin/analytics' + (confirm ? '?confirm=true' : ''));
    await this.throwIfError(response);
    return toAnalyticsReset(await response.json());
  }

  private async analyticsGet(request: AnalyticsRequest): Promise<Record<string, any>> {
    const response = await this.send('GET', analyticsPath(request));
    await this.throwIfError(response);
    return (await response.json()) ?? {};
  }

  // -------------------------------------------------------------------- private

  /**
   * The object route for a key: `?key=` for text, `?keyBase64=` for bytes. The empty key is sent as
   * `?key=`, which the server refuses with a 400 naming the command interface.
   */
  private objectPath(container: string, key: ObjectKey, versionId?: string | null): string {
    return `/v1.0/containers/${encodeURIComponent(container)}/object?${keyToQuery(key)}` + versionQuery(versionId);
  }

  private objectMetadataPath(container: string, key: ObjectKey, versionId?: string | null): string {
    return `/v1.0/containers/${encodeURIComponent(container)}/object/metadata?${keyToQuery(key)}` + versionQuery(versionId);
  }

  /**
   * Whether a response means the object is absent (resolve null). With a version ID, a 404 `NoSuchVersion` is thrown
   * instead, so a missing version is not mistaken for a missing object.
   */
  private async isMissing(response: Response, versionId?: string | null): Promise<boolean> {
    if (response.status !== 404) return false;
    if (versionId == null) return true;
    const body = await response.text().catch(() => '');
    let code: string | null = null;
    let message = `Version '${versionId}' not found.`;
    try {
      const parsed = JSON.parse(body);
      code = parsed?.Error ?? parsed?.error ?? null;
      message = parsed?.Message ?? parsed?.message ?? message;
    } catch {
      // No typed body (HEAD); treat as absent.
    }
    if (code === 'NoSuchVersion') throw createPepperXError(code, 404, String(message), body || null);
    return true;
  }

  private async send(
    method: string,
    path: string,
    options: { json?: unknown; body?: BodyInit; headers?: Record<string, string> } = {},
  ): Promise<Response> {
    const headers: Record<string, string> = { ...(options.headers ?? {}) };
    let body: BodyInit | undefined = options.body;

    if (options.json !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(options.json);
    }

    const url = this.baseUrl + path;
    let sentToken: string | null = null;
    if (this.authenticator) {
      const auth = await this.authenticator.headersFor(method, url, body);
      Object.assign(headers, auth);
      sentToken = auth['x-token'] ?? (auth['Authorization']?.startsWith('Bearer ') ? auth['Authorization'].slice(7) : null);
    }

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), this.timeoutMs);

    try {
      const init: RequestInit = { method, headers, body, signal: controller.signal };
      if (body instanceof ReadableStream) {
        // Streaming request bodies require half-duplex mode in undici-based runtimes.
        (init as RequestInit & { duplex?: string }).duplex = 'half';
      }
      const response = await this.fetchImpl(url, init);
      if (response.status === 401 && this.authenticator) this.authenticator.invalidate(sentToken);
      return response;
    } finally {
      clearTimeout(timer);
    }
  }

  protected async sendStorage(request: StorageRequest, nullWhenMissing = false): Promise<Record<string, any> | null> {
    const response = await this.send(request.method, request.path, { json: request.body });
    if (nullWhenMissing && response.status === 404) return null;
    await this.throwIfError(response);
    return response.status === 204 ? {} : await response.json();
  }

  protected async sendFile(request: FileRequest, nullWhenMissing = false): Promise<FileResponse | null> {
    const headers: Record<string, string> = { ...(request.headers ?? {}) };
    let response: Response;
    if (request.data !== undefined) {
      headers['Content-Type'] = 'application/octet-stream';
      response = await this.send(request.method, request.path, { body: request.data as BodyInit, headers });
    } else {
      response = await this.send(request.method, request.path, { json: request.body, headers });
    }
    if (nullWhenMissing && response.status === 404) {
      await response.body?.cancel().catch(() => undefined);
      return null;
    }
    await this.throwIfError(response);
    if (request.binaryResponse) {
      const data = new Uint8Array(await response.arrayBuffer());
      return { status: response.status, result: restDataReadResult(response.headers, data.length), data };
    }
    const result = response.status === 204 ? {} : ((await response.json()) ?? {});
    return { status: response.status, result, data: null };
  }

  /**
   * Read files and folders, with everything in them, as one zip archive (`POST .../fs/zip`), as a stream that the server
   * writes while it is read. Links that leave the archive, structured values, and files that cannot be read are listed in
   * its `NOT INCLUDED.txt`. Reading fails when the server could not finish the archive; what was read is then not one.
   * @param entries 1 to 1000 paths, or references by folder and name. An empty path is the whole container.
   */
  async openZip(container: string, entries: readonly (FileName | FileEntryReference)[]): Promise<ReadableStream<Uint8Array>> {
    const response = await this.send('POST', `${fsPath(container)}/zip`, { json: fileEntriesToWire(entries) });
    await this.throwIfError(response);
    return response.body!;
  }

  private tokenRoutes(): TokenRoutes {
    return new TokenRoutes(this.baseUrl, this.fetchImpl);
  }

  private async throwIfError(response: Response): Promise<void> {
    await throwForResponse(response);
  }

  /** Throw for a failed write; a 409 on a write that carried a condition is a {@link ConditionalWriteConflictError}. */
  private async throwForWrite(response: Response, conditions: Record<string, string>): Promise<void> {
    if (response.ok) return;
    try {
      await throwForResponse(response);
    } catch (error) {
      if (error instanceof PepperXError && error.statusCode === 409 && Object.keys(conditions).length > 0) {
        throw new ConditionalWriteConflictError(error.statusCode, error.message, error.body);
      }
      throw error;
    }
  }
}
