/**
 * Wire-to-model mapping shared by the REST and WebSocket clients.
 */

import { analyticsSettingsUpdateNames, toAnalyticsSettings } from './analytics.js';
import { filesSettingsUpdateNames, toFilesSettings } from './files-settings.js';
import { nfsSettingsUpdateNames, toNfsSettings } from './nfs-settings.js';
import { smbSettingsUpdateNames, toSmbSettings } from './smb-settings.js';
import { readKey } from './keys.js';
import type {
  Backup,
  BackupRestoreResult,
  BackupStatistics,
  CloneCreateRequest,
  CloneRecord,
  ContainerLineage,
  ContainerSnapshotSpace,
  ContainerSnapshotStatistics,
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
  ClusterSettings,
  Container,
  EnumerationQuery,
  EnumerationResult,
  FileAttributes,
  FileAttributesUpdate,
  KeyRename,
  KeyRenameQuery,
  NfsExport,
  NfsExportQuery,
  NfsExportRequest,
  MemoryContainerUsage,
  MemoryStatistics,
  MemoryUpdateRequest,
  Node,
  ObjectAttributes,
  ObjectEvent,
  ObjectExpiryResult,
  ObjectDeleteResult,
  ObjectMetadata,
  ObjectVersion,
  ObjectVersionPage,
  ObjectVersionRestoreResult,
  ObjectWriteResult,
  RetentionSettings,
  ServerMode,
  ServerSettings,
  SettingsState,
  SettingsUpdateRequest,
  SnapshotStatistics,
  Statistics,
  TopKeyEntry,
  TopKeysResponse,
  VersionListQuery,
  VersioningState,
  UpdateMetadataOptions,
} from './types.js';
import type { ValueType } from './values.js';

/** Parse a timestamp, or the epoch when absent. */
export function toDate(value: unknown): Date {
  return typeof value === 'string' ? new Date(value) : new Date(0);
}

/** Parse an optional timestamp. */
export function toOptionalDate(value: unknown): Date | null {
  return typeof value === 'string' && value ? new Date(value) : null;
}

/** Format a time for the wire. */
export function toWireTime(value: Date | string): string {
  return value instanceof Date ? value.toISOString() : value;
}

function optionalString(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

/** The user metadata and content header fields of an object, from PascalCase wire JSON (metadata or a WebSocket read). */
export function toAttributeFields(data: Record<string, any>): {
  userMetadata: Record<string, string>;
  contentDisposition: string | null;
  contentEncoding: string | null;
  contentLanguage: string | null;
  cacheControl: string | null;
  expiresHeader: string | null;
} {
  const userMetadata: Record<string, string> = {};
  if (data.UserMetadata && typeof data.UserMetadata === 'object') {
    for (const [name, value] of Object.entries(data.UserMetadata)) userMetadata[name] = String(value);
  }
  return {
    userMetadata,
    contentDisposition: optionalString(data.ContentDisposition),
    contentEncoding: optionalString(data.ContentEncoding),
    contentLanguage: optionalString(data.ContentLanguage),
    cacheControl: optionalString(data.CacheControl),
    expiresHeader: optionalString(data.ExpiresHeader),
  };
}

/**
 * The text of a header value that is wholly RFC 2047 encoded words (`=?UTF-8?B?...?=` or `=?UTF-8?Q?...?=`, in UTF-8,
 * US-ASCII, or ISO-8859-1, separated by whitespace), as a REST read sends a user metadata value that is not printable
 * US-ASCII. Any other value, including a malformed one, is returned unchanged.
 */
export function decodeRfc2047(value: string): string {
  const trimmed = value.trim();
  if (!trimmed.startsWith('=?') || !trimmed.endsWith('?=')) return value;
  const word = /^=\?([^?*]+)(?:\*[^?]*)?\?([BbQq])\?([^?]*)\?=/;
  let rest = trimmed;
  let out = '';
  let first = true;
  while (rest.length > 0) {
    if (!first) {
      const gap = /^[ \t]+/.exec(rest);
      if (!gap || gap[0].length === rest.length) return value;
      rest = rest.slice(gap[0].length);
    }
    first = false;
    const match = word.exec(rest);
    if (!match) return value;
    const charset = match[1].toLowerCase();
    if (charset !== 'utf-8' && charset !== 'us-ascii' && charset !== 'iso-8859-1') return value;
    let bytes: Uint8Array;
    if (match[2].toUpperCase() === 'B') {
      if (!/^[A-Za-z0-9+/]*={0,2}$/.test(match[3]) || match[3].length % 4 !== 0) return value;
      const binary = atob(match[3]);
      bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0));
    } else {
      const decoded: number[] = [];
      const text = match[3];
      for (let i = 0; i < text.length; i++) {
        const c = text[i];
        if (c === '_') decoded.push(0x20);
        else if (c === '=') {
          const hex = text.slice(i + 1, i + 3);
          if (!/^[0-9A-Fa-f]{2}$/.test(hex)) return value;
          decoded.push(parseInt(hex, 16));
          i += 2;
        } else if (c > ' ' && c < '\x7f') decoded.push(c.charCodeAt(0));
        else return value;
      }
      bytes = Uint8Array.from(decoded);
    }
    try {
      out += new TextDecoder(charset === 'iso-8859-1' ? 'latin1' : 'utf-8', { fatal: true }).decode(bytes);
    } catch {
      return value;
    }
    rest = rest.slice(match[0].length);
  }
  return out;
}

/** The prefix of a user metadata header on REST (`x-pepperx-user-<name>`). */
export const USER_METADATA_HEADER_PREFIX = 'x-pepperx-user-';

/** The user metadata and content header fields of a REST read, from its response headers. */
export function attributesFromHeaders(headers: Headers): ReturnType<typeof toAttributeFields> {
  const userMetadata: Record<string, string> = {};
  headers.forEach((value, name) => {
    const lower = name.toLowerCase();
    if (lower.startsWith(USER_METADATA_HEADER_PREFIX) && lower.length > USER_METADATA_HEADER_PREFIX.length) {
      userMetadata[lower.slice(USER_METADATA_HEADER_PREFIX.length)] = decodeRfc2047(value);
    }
  });
  return {
    userMetadata,
    contentDisposition: optionalString(headers.get('content-disposition')),
    contentEncoding: optionalString(headers.get('content-encoding')),
    contentLanguage: optionalString(headers.get('content-language')),
    cacheControl: optionalString(headers.get('cache-control')),
    expiresHeader: optionalString(headers.get('expires')),
  };
}

/** Whether a value can travel as an HTTP header value: printable US-ASCII (0x20 to 0x7E) and tab. */
export function isHeaderSafe(value: string): boolean {
  return /^[\t\x20-\x7e]*$/.test(value);
}

/** Whether every user metadata value and content header in the attributes can travel as a header. */
export function attributesAreHeaderSafe(attributes: ObjectAttributes): boolean {
  const values: (string | undefined)[] = [
    attributes.contentDisposition,
    attributes.contentEncoding,
    attributes.contentLanguage,
    attributes.cacheControl,
    attributes.expiresHeader,
  ];
  for (const [name, value] of Object.entries(attributes.userMetadata ?? {})) values.push(name, value);
  return values.every((v) => v == null || isHeaderSafe(v));
}

/** The raw `PUT` headers for the attributes: the content headers and one `x-pepperx-user-<name>` per entry. */
export function attributesToHeaders(attributes: ObjectAttributes): Record<string, string> {
  const headers: Record<string, string> = {};
  if (attributes.contentDisposition) headers['Content-Disposition'] = attributes.contentDisposition;
  if (attributes.contentEncoding) headers['Content-Encoding'] = attributes.contentEncoding;
  if (attributes.contentLanguage) headers['Content-Language'] = attributes.contentLanguage;
  if (attributes.cacheControl) headers['Cache-Control'] = attributes.cacheControl;
  if (attributes.expiresHeader) headers['Expires'] = attributes.expiresHeader;
  for (const [name, value] of Object.entries(attributes.userMetadata ?? {})) {
    headers[USER_METADATA_HEADER_PREFIX + name.toLowerCase()] = value;
  }
  return headers;
}

/** The JSON body fields for the attributes (JSON `POST /object` and the WebSocket `ObjectWrite` body). */
export function attributesToWire(attributes: ObjectAttributes): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (attributes.userMetadata && Object.keys(attributes.userMetadata).length > 0) body.UserMetadata = attributes.userMetadata;
  if (attributes.contentDisposition) body.ContentDisposition = attributes.contentDisposition;
  if (attributes.contentEncoding) body.ContentEncoding = attributes.contentEncoding;
  if (attributes.contentLanguage) body.ContentLanguage = attributes.contentLanguage;
  if (attributes.cacheControl) body.CacheControl = attributes.cacheControl;
  if (attributes.expiresHeader) body.ExpiresHeader = attributes.expiresHeader;
  return body;
}

/** Format a time as an RFC 1123 HTTP date (UTC), for `If-Modified-Since` and `If-Unmodified-Since`. */
export function toHttpDate(value: Date | string): string {
  return (value instanceof Date ? value : new Date(value)).toUTCString();
}

/** Map a container. */
export function toContainer(data: Record<string, any>): Container {
  return {
    id: data.Id ?? '',
    name: data.Name ?? '',
    tags: data.Tags ?? {},
    objectCount: data.ObjectCount ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
    defaultTtlSeconds: data.DefaultTtlSeconds ?? null,
    versioningState: (data.VersioningState ?? 'Unversioned') as VersioningState,
    noncurrentVersionExpirationDays: data.NoncurrentVersionExpirationDays ?? null,
    newerNoncurrentVersions: data.NewerNoncurrentVersions ?? null,
    expiredObjectDeleteMarkerCleanup: data.ExpiredObjectDeleteMarkerCleanup ?? false,
    noncurrentVersionCount: data.NoncurrentVersionCount ?? 0,
    noncurrentBytes: data.NoncurrentBytes ?? 0,
    deleteMarkerCount: data.DeleteMarkerCount ?? 0,
    protectionPolicyId: data.ProtectionPolicyId ?? null,
    volatile: data.Volatile ?? false,
  };
}

/** The literal version ID of a null version. */
export const NULL_VERSION_ID = 'null';

/** Map a versioning state answer (`{ State }`). */
export function toVersioningState(data: Record<string, any>): VersioningState {
  return (data?.State ?? 'Unversioned') as VersioningState;
}

/** Map retention settings. */
export function toRetention(data: Record<string, any>): RetentionSettings {
  return {
    noncurrentVersionExpirationDays: data?.NoncurrentVersionExpirationDays ?? null,
    newerNoncurrentVersions: data?.NewerNoncurrentVersions ?? null,
    expiredObjectDeleteMarkerCleanup: data?.ExpiredObjectDeleteMarkerCleanup ?? false,
  };
}

/** Wire form of retention settings: every value is sent, so an absent number clears it. */
export function retentionToWire(settings: Partial<RetentionSettings>): Record<string, unknown> {
  return {
    NoncurrentVersionExpirationDays: settings.noncurrentVersionExpirationDays ?? null,
    NewerNoncurrentVersions: settings.newerNoncurrentVersions ?? null,
    ExpiredObjectDeleteMarkerCleanup: settings.expiredObjectDeleteMarkerCleanup ?? false,
  };
}

/** Wire form (JSON body) of a version listing query; only the fields set are sent. */
export function versionQueryToWire(query: VersionListQuery = {}): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (query.prefix != null) body.Prefix = query.prefix;
  if (query.delimiter != null) body.Delimiter = query.delimiter;
  if (query.keyMarker != null) body.KeyMarker = query.keyMarker;
  if (query.versionIdMarker != null) body.VersionIdMarker = query.versionIdMarker;
  if (query.maxResults != null) body.MaxResults = query.maxResults;
  return body;
}

/** Query string (without `?`) of a version listing query for `GET .../versions`. */
export function versionQueryToString(query: VersionListQuery = {}): string {
  const parts: string[] = [];
  if (query.prefix != null) parts.push(`prefix=${encodeURIComponent(query.prefix)}`);
  if (query.delimiter != null) parts.push(`delimiter=${encodeURIComponent(query.delimiter)}`);
  if (query.keyMarker != null) parts.push(`keyMarker=${encodeURIComponent(query.keyMarker)}`);
  if (query.versionIdMarker != null) parts.push(`versionIdMarker=${encodeURIComponent(query.versionIdMarker)}`);
  if (query.maxResults != null) parts.push(`maxResults=${query.maxResults}`);
  return parts.join('&');
}

/** Map one version listing entry. */
export function toObjectVersion(data: Record<string, any>): ObjectVersion {
  return {
    ...readKey(data),
    versionId: data.VersionId ?? NULL_VERSION_ID,
    isLatest: data.IsLatest ?? false,
    isDeleteMarker: data.IsDeleteMarker ?? false,
    sizeBytes: data.SizeBytes ?? 0,
    etag: data.Etag ?? null,
    sha256: data.Sha256 ?? null,
    contentType: data.ContentType ?? null,
    valueType: (data.ValueType ?? 'String') as ValueType,
    versionSequence: data.VersionSequence ?? 0,
    createdUtc: toDate(data.CreatedUtc),
    noncurrentSinceUtc: toOptionalDate(data.NoncurrentSinceUtc),
    expiresUtc: toOptionalDate(data.ExpiresUtc),
  };
}

/** Map a version listing page. */
export function toObjectVersionPage(data: Record<string, any>): ObjectVersionPage {
  return {
    prefix: data.Prefix ?? null,
    delimiter: data.Delimiter ?? null,
    keyMarker: data.KeyMarker ?? null,
    versionIdMarker: data.VersionIdMarker ?? null,
    nextKeyMarker: data.NextKeyMarker ?? null,
    nextVersionIdMarker: data.NextVersionIdMarker ?? null,
    maxResults: data.MaxResults ?? 1000,
    isTruncated: data.IsTruncated ?? false,
    commonPrefixes: data.CommonPrefixes ?? [],
    versions: (data.Versions ?? []).map(toObjectVersion),
  };
}

/** Map a delete result (the WebSocket `ObjectDelete` result). */
export function toDeleteResult(data: Record<string, any>): ObjectDeleteResult {
  return {
    deleted: data.Deleted ?? false,
    versionId: data.VersionId ?? null,
    isDeleteMarker: data.IsDeleteMarker ?? false,
    deleteMarkerCreated: data.DeleteMarkerCreated ?? false,
    deleteMarkerVersionId: data.DeleteMarkerVersionId ?? null,
    promotedVersionId: data.PromotedVersionId ?? null,
  };
}

/**
 * Build a delete result from a REST delete's headers: `x-pepperx-version-id` names the version created or removed,
 * and `x-pepperx-delete-marker: true` says it is a marker. Without a requested version ID a marker was created.
 */
export function deleteResultFromHeaders(headers: Headers, requestedVersionId?: string | null): ObjectDeleteResult {
  const versionId = headers.get('x-pepperx-version-id') ?? requestedVersionId ?? null;
  const marker = (headers.get('x-pepperx-delete-marker') ?? '').toLowerCase() === 'true';
  const created = marker && requestedVersionId == null;
  return {
    deleted: true,
    versionId,
    isDeleteMarker: marker,
    deleteMarkerCreated: created,
    deleteMarkerVersionId: created ? versionId : null,
    promotedVersionId: null,
  };
}

/** Map a version restore result. */
export function toVersionRestoreResult(data: Record<string, any>): ObjectVersionRestoreResult {
  return {
    ...readKey(data),
    sourceVersionId: data.SourceVersionId ?? NULL_VERSION_ID,
    versionId: data.VersionId ?? NULL_VERSION_ID,
  };
}

/**
 * Follow a version listing page by page, from `query` until a page is not truncated, passing each page's
 * `nextKeyMarker` and `nextVersionIdMarker` to the next request.
 */
export async function* pageVersions(
  list: (query: VersionListQuery) => Promise<ObjectVersionPage>,
  query: VersionListQuery = {},
): AsyncGenerator<ObjectVersionPage, void, undefined> {
  let next: VersionListQuery = { ...query };
  for (;;) {
    const page = await list(next);
    yield page;
    if (!page.isTruncated || page.nextKeyMarker == null) return;
    if (page.nextKeyMarker === next.keyMarker && (page.nextVersionIdMarker ?? null) === (next.versionIdMarker ?? null)) return;
    next = { ...next, keyMarker: page.nextKeyMarker, versionIdMarker: page.nextVersionIdMarker };
  }
}

/** Map object metadata. */
export function toObjectMetadata(data: Record<string, any>): ObjectMetadata {
  return {
    ...readKey(data),
    extentId: data.ExtentId ?? '',
    containerId: data.ContainerId ?? '',
    containerName: data.ContainerName ?? null,
    sizeBytes: data.SizeBytes ?? 0,
    sha256: data.Sha256 ?? '',
    contentType: data.ContentType ?? null,
    labels: data.Labels ?? [],
    tags: data.Tags ?? {},
    metadataObject: data.Object ?? null,
    hasMetadataObject: data.HasMetadataObject ?? false,
    createdUtc: toDate(data.CreatedUtc),
    expiresUtc: toOptionalDate(data.ExpiresUtc),
    valueType: (data.ValueType ?? 'String') as ValueType,
    version: data.Version ?? 0,
    memberCount: data.MemberCount ?? 0,
    memberBytes: data.MemberBytes ?? 0,
    encodingHint: data.EncodingHint ?? null,
    md5: data.Md5 ?? null,
    etag: data.Etag ?? null,
    versionId: data.VersionId ?? NULL_VERSION_ID,
    isDeleteMarker: data.IsDeleteMarker ?? false,
    isLatest: data.IsLatest ?? false,
    versionSequence: data.VersionSequence ?? 0,
    noncurrentSinceUtc: toOptionalDate(data.NoncurrentSinceUtc),
    ...toAttributeFields(data),
    checksumAlgorithm: optionalString(data.ChecksumAlgorithm),
    checksumValue: optionalString(data.ChecksumValue),
    checksumType: optionalString(data.ChecksumType),
    partCount: typeof data.PartCount === 'number' ? data.PartCount : null,
    fileAttributes: toFileAttributes(data.FileAttributes),
  };
}

/** Map a `FileAttributes` block, or null when it is absent. */
export function toFileAttributes(data: Record<string, any> | null | undefined): FileAttributes | null {
  if (data == null || typeof data !== 'object') return null;
  return {
    objectId: data.ObjectId ?? 0,
    kind: data.Kind ?? 'File',
    mode: data.Mode ?? '',
    uid: data.Uid ?? 0,
    gid: data.Gid ?? 0,
    linkCount: data.LinkCount ?? 0,
    accessedUtc: toOptionalDate(data.AccessedUtc),
    modifiedUtc: toOptionalDate(data.ModifiedUtc),
    changedUtc: toOptionalDate(data.ChangedUtc),
    birthUtc: toOptionalDate(data.BirthUtc),
    changeCounter: data.ChangeCounter ?? 0,
    dosAttributes: Array.isArray(data.DosAttributes) ? data.DosAttributes : [],
  };
}

/** The wire (PascalCase) body of a file attributes change, with only the fields set. */
export function fileAttributesToWire(update: FileAttributesUpdate): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (update.mode !== undefined) body.Mode = update.mode;
  if (update.uid !== undefined) body.Uid = update.uid;
  if (update.gid !== undefined) body.Gid = update.gid;
  if (update.accessedUtc !== undefined) body.AccessedUtc = toWireTime(update.accessedUtc);
  if (update.modifiedUtc !== undefined) body.ModifiedUtc = toWireTime(update.modifiedUtc);
  if (update.dosAttributes !== undefined) body.DosAttributes = update.dosAttributes;
  return body;
}

/**
 * The wire (PascalCase) body of a metadata update, shared by the REST `PUT .../object/metadata` and the WebSocket
 * `ObjectUpdateMetadata` operation. Omitted fields are left unchanged; `versionId` is addressed outside the body.
 */
export function updateMetadataToWire(options: UpdateMetadataOptions): Record<string, unknown> {
  const body: Record<string, unknown> = { ClearObject: options.clearObject ?? false };
  if (options.labels !== undefined) body.Labels = options.labels;
  if (options.tags !== undefined) body.Tags = options.tags;
  if (options.metadataObject !== undefined) body.Object = options.metadataObject;
  if (options.fileAttributes !== undefined) body.FileAttributes = fileAttributesToWire(options.fileAttributes);
  return body;
}

/** Map a write result. */
export function toWriteResult(data: Record<string, any>): ObjectWriteResult {
  return {
    extentId: data.ExtentId ?? '',
    ...readKey(data),
    containerId: data.ContainerId ?? '',
    sizeBytes: data.SizeBytes ?? 0,
    sha256: data.Sha256 ?? '',
    contentType: data.ContentType ?? null,
    replaced: data.Replaced ?? false,
    expiresUtc: toOptionalDate(data.ExpiresUtc),
    valueType: (data.ValueType ?? 'String') as ValueType,
    version: data.Version ?? 0,
    memberCount: data.MemberCount ?? 0,
    deleted: data.Deleted ?? false,
    md5: data.Md5 ?? null,
    versionId: data.VersionId ?? NULL_VERSION_ID,
    fileAttributes: toFileAttributes(data.FileAttributes),
  };
}

/** Map an expiry result. */
export function toExpiryResult(data: Record<string, any>): ObjectExpiryResult {
  return {
    containerName: data.ContainerName ?? '',
    ...readKey(data),
    extentId: data.ExtentId ?? '',
    applied: data.Applied ?? false,
    previousExpiresUtc: toOptionalDate(data.PreviousExpiresUtc),
    expiresUtc: toOptionalDate(data.ExpiresUtc),
  };
}

/** Map an object event. */
export function toObjectEvent(data: Record<string, any>): ObjectEvent {
  return {
    eventId: data.EventId ?? '',
    eventType: data.EventType,
    containerId: data.ContainerId ?? '',
    containerName: data.ContainerName ?? '',
    ...readKey(data),
    extentId: data.ExtentId ?? null,
    objectId: data.ObjectId ?? null,
    sizeBytes: data.SizeBytes ?? null,
    expiresUtc: toOptionalDate(data.ExpiresUtc),
    nodeId: data.NodeId ?? '',
    timestampUtc: new Date(data.TimestampUtc ?? 0),
    valueType: data.ValueType ?? null,
    command: data.Command ?? null,
    version: data.Version ?? null,
    reason: data.Reason ?? null,
    snapshotId: data.SnapshotId ?? null,
    ...previousKey(data),
  };
}

function previousKey(data: Record<string, any>): { previousKey: string | null; previousKeyBytes: Uint8Array | null } {
  const fields = readKey(data, 'PreviousKey');
  return { previousKey: fields.key, previousKeyBytes: fields.keyBytes };
}

/** Map a node. */
export function toNode(n: Record<string, any>): Node {
  return {
    id: n.Id ?? '',
    hostname: n.Hostname ?? null,
    heartbeatAgeSeconds: n.HeartbeatAgeSeconds ?? 0,
    isAlive: n.IsAlive ?? true,
  };
}

/** Map memory statistics. */
export function toMemoryStatistics(m: Record<string, any>): MemoryStatistics {
  return {
    applicable: m.Applicable ?? true,
    mode: m.Mode ?? null,
    maxMemoryBytes: m.MaxMemoryBytes ?? 0,
    usedBytes: m.UsedBytes ?? 0,
    entryBytes: m.EntryBytes ?? 0,
    stagedBytes: m.StagedBytes ?? 0,
    usedMemoryRssBytes: m.UsedMemoryRssBytes ?? 0,
    bytesByType: m.BytesByType ?? {},
    evictionPolicy: m.EvictionPolicy ?? '',
    evictionSampleSize: m.EvictionSampleSize ?? 0,
    maxObjectBytes: m.MaxObjectBytes ?? 0,
    activeExpiryIntervalMs: m.ActiveExpiryIntervalMs ?? 0,
    activeExpirySampleSize: m.ActiveExpirySampleSize ?? 0,
    lockStripes: m.LockStripes ?? 0,
    keysByType: m.KeysByType ?? {},
    containers: (m.Containers ?? []).map(
      (c: Record<string, any>): MemoryContainerUsage => ({
        name: c.Name ?? '',
        respDatabaseIndex: c.RespDatabaseIndex ?? null,
        keys: c.Keys ?? 0,
        accountedBytes: c.AccountedBytes ?? 0,
        keysByType: c.KeysByType ?? {},
      }),
    ),
    requestHistoryEntries: m.RequestHistoryEntries ?? 0,
    requestHistoryCapacity: m.RequestHistoryCapacity ?? 0,
    evictionPasses: m.EvictionPasses ?? 0,
    activeExpiryPasses: m.ActiveExpiryPasses ?? 0,
    keys: m.Keys ?? 0,
    expiringKeys: m.ExpiringKeys ?? 0,
    evictedKeys: m.EvictedKeys ?? 0,
    evictedBytes: m.EvictedBytes ?? 0,
    expiredKeys: m.ExpiredKeys ?? 0,
    expiredFields: m.ExpiredFields ?? 0,
    oomRejections: m.OomRejections ?? 0,
    keyspaceHits: m.KeyspaceHits ?? 0,
    keyspaceMisses: m.KeyspaceMisses ?? 0,
  };
}

/** Map backup statistics. */
export function toBackupStatistics(b: Record<string, any>): BackupStatistics {
  return {
    applicable: b.Applicable ?? true,
    backupCount: b.BackupCount ?? 0,
    completedBackups: b.CompletedBackups ?? 0,
    lastBackupUtc: toOptionalDate(b.LastBackupUtc),
    referencedExtents: b.ReferencedExtents ?? 0,
    retainedExtents: b.RetainedExtents ?? 0,
    retainedBytes: b.RetainedBytes ?? 0,
    pendingExtents: b.PendingExtents ?? 0,
    snapshotExtents: b.SnapshotExtents ?? 0,
    unreferencedFiles: b.UnreferencedFiles ?? 0,
    unreferencedBytes: b.UnreferencedBytes ?? 0,
  };
}

/** Map statistics. */
export function toStatistics(data: Record<string, any>): Statistics {
  return {
    containerCount: data.ContainerCount ?? 0,
    objectCount: data.ObjectCount ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    containers: (data.Containers ?? []).map((c: Record<string, any>) => ({
      id: c.Id ?? '',
      name: c.Name ?? '',
      objectCount: c.ObjectCount ?? 0,
      totalBytes: c.TotalBytes ?? 0,
      noncurrentVersionCount: c.NoncurrentVersionCount ?? 0,
      noncurrentBytes: c.NoncurrentBytes ?? 0,
      deleteMarkerCount: c.DeleteMarkerCount ?? 0,
    })),
    storageTotalBytes: data.StorageTotalBytes ?? 0,
    storageFreeBytes: data.StorageFreeBytes ?? 0,
    storageRawTotalBytes: data.StorageRawTotalBytes ?? 0,
    storageRawFreeBytes: data.StorageRawFreeBytes ?? 0,
    databaseSizeBytes: data.DatabaseSizeBytes ?? 0,
    nodes: (data.Nodes ?? []).map(toNode),
    mode: (data.Mode ?? 'Durable') as ServerMode,
    memory: data.Memory ? toMemoryStatistics(data.Memory) : null,
    backups: data.Backups ? toBackupStatistics(data.Backups) : null,
    keysByType: data.KeysByType ?? {},
    snapshots: data.Snapshots ? toSnapshotStatistics(data.Snapshots) : null,
    containerSnapshots: data.ContainerSnapshots ? toContainerSnapshotStatistics(data.ContainerSnapshots) : null,
  };
}

/** Map container snapshot statistics. */
export function toContainerSnapshotStatistics(s: Record<string, any>): ContainerSnapshotStatistics {
  return {
    applicable: s.Applicable ?? true,
    snapshotCount: s.SnapshotCount ?? 0,
    readySnapshots: s.ReadySnapshots ?? 0,
    exclusiveBytes: s.ExclusiveBytes ?? 0,
    referencedExtents: s.ReferencedExtents ?? 0,
    clonesCopying: s.ClonesCopying ?? 0,
    enabledSchedules: s.EnabledSchedules ?? 0,
  };
}

/** Map snapshot statistics. */
export function toSnapshotStatistics(s: Record<string, any>): SnapshotStatistics {
  return {
    applicable: s.Applicable ?? true,
    delaySeconds: s.DelaySeconds ?? 0,
    dirty: s.Dirty ?? 0,
    lagSeconds: s.LagSeconds ?? 0,
    maxLagSeconds: s.MaxLagSeconds ?? 0,
    stale: s.Stale ?? 0,
    written: s.Written ?? 0,
    skipped: s.Skipped ?? 0,
    superseded: s.Superseded ?? 0,
    failed: s.Failed ?? 0,
  };
}

/** Map the settings response, including the `Memory`, `StructuredValues`, and `RespDataTypes` blocks. */
export function toServerSettings(d: Record<string, any>): ServerSettings {
  const m = (d.Memory ?? {}) as Record<string, any>;
  const sv = (d.StructuredValues ?? {}) as Record<string, any>;
  const r = (d.RespDataTypes ?? {}) as Record<string, any>;
  const l = (d.Scripting ?? {}) as Record<string, any>;
  const dist = (d.Distributed ?? {}) as Record<string, any>;
  return {
    protocols: (d.Protocols ?? []).map((p: Record<string, any>) => ({
      name: p.Name ?? '',
      enabled: p.Enabled ?? false,
      running: p.Running,
      hostname: p.Hostname ?? '',
      port: p.Port ?? 0,
      scheme: p.Scheme ?? '',
      publicPort: p.PublicPort ?? 0,
    })),
    storageDriver: d.StorageDriver ?? '',
    storageDirectory: d.StorageDirectory ?? null,
    verifyChecksumOnRead: d.VerifyChecksumOnRead ?? false,
    databaseType: d.DatabaseType ?? '',
    databaseHostname: d.DatabaseHostname ?? '',
    databasePort: d.DatabasePort ?? 0,
    databaseName: d.DatabaseName ?? '',
    nodeId: d.NodeId ?? '',
    deleteCoordinationMode: d.DeleteCoordinationMode ?? '',
    requestHistoryEnabled: d.RequestHistoryEnabled ?? false,
    requestHistoryRetentionDays: d.RequestHistoryRetentionDays ?? 0,
    requestHistoryMaxRequestBodyBytes: d.RequestHistoryMaxRequestBodyBytes ?? 0,
    requestHistoryMaxResponseBodyBytes: d.RequestHistoryMaxResponseBodyBytes ?? 0,
    requestHistoryMemoryMaxEntries: d.RequestHistoryMemoryMaxEntries ?? 0,
    logMinimumSeverity: d.LogMinimumSeverity ?? '',
    mode: (d.Mode ?? 'Durable') as ServerMode,
    memory: {
      maxMemoryBytes: m.MaxMemoryBytes ?? 0,
      evictionPolicy: m.EvictionPolicy ?? 'noeviction',
      evictionSampleSize: m.EvictionSampleSize ?? 5,
      maxObjectBytes: m.MaxObjectBytes ?? 0,
      activeExpiryIntervalMs: m.ActiveExpiryIntervalMs ?? 100,
      activeExpirySampleSize: m.ActiveExpirySampleSize ?? 20,
      lockStripes: m.LockStripes ?? 4096,
    },
    structuredValues: {
      structuredSnapshotDelaySeconds: sv.StructuredSnapshotDelaySeconds ?? 0,
      maxStructuredWriteBytes: sv.MaxStructuredWriteBytes ?? 0,
      maxRenderMembers: sv.MaxRenderMembers ?? 0,
      maxJsonDocumentBytes: sv.MaxJsonDocumentBytes ?? 0,
      vectorExactScanThreshold: sv.VectorExactScanThreshold ?? 0,
    },
    respDataTypes: {
      notifyKeyspaceEvents: r.NotifyKeyspaceEvents ?? '',
      maxTransactionCommands: r.MaxTransactionCommands ?? 0,
      maxSubscriptionsPerConnection: r.MaxSubscriptionsPerConnection ?? 0,
      pubSubOutputBufferBytes: r.PubSubOutputBufferBytes ?? 0,
      streamNodeMaxEntries: r.StreamNodeMaxEntries ?? 0,
    },
    scripting: {
      enabled: l.Enabled ?? false,
      busyReplyThresholdMs: l.BusyReplyThresholdMs ?? 0,
      maxDurationMs: l.MaxDurationMs ?? 0,
      maxMemoryBytes: l.MaxMemoryBytes ?? 0,
      maxTotalMemoryBytes: l.MaxTotalMemoryBytes ?? 0,
      maxConcurrent: l.MaxConcurrent ?? 0,
      maxCommandsPerScript: l.MaxCommandsPerScript ?? 0,
      maxScriptBytes: l.MaxScriptBytes ?? 0,
      maxReplyDepth: l.MaxReplyDepth ?? 0,
      maxCachedScripts: l.MaxCachedScripts ?? 0,
      maxCacheBytes: l.MaxCacheBytes ?? 0,
      allowOnCommandInterface: l.AllowOnCommandInterface ?? false,
      allowOnMcp: l.AllowOnMcp ?? false,
      sharedPathEnabled: l.SharedPathEnabled ?? false,
      functionDirectory: l.FunctionDirectory ?? '',
    },
    distributed: {
      seeds: dist.Seeds ?? [],
      clusterKeySet: dist.ClusterKeySet ?? false,
      caCertificateFile: dist.CaCertificateFile ?? null,
      writeTimeoutMs: dist.WriteTimeoutMs ?? 0,
      hedgeAfterMs: dist.HedgeAfterMs ?? 0,
      storageNodeHealthIntervalSeconds: dist.StorageNodeHealthIntervalSeconds ?? 0,
      storageNodeSuspectAfterSeconds: dist.StorageNodeSuspectAfterSeconds ?? 0,
      storageNodeDownAfterSeconds: dist.StorageNodeDownAfterSeconds ?? 0,
      repairDelaySeconds: dist.RepairDelaySeconds ?? 0,
      repairConcurrency: dist.RepairConcurrency ?? 0,
      repairBytesPerSecond: dist.RepairBytesPerSecond ?? 0,
      orphanGraceSeconds: dist.OrphanGraceSeconds ?? 0,
      rebalanceTolerancePercent: dist.RebalanceTolerancePercent ?? 0,
      volumeErrorLimit: dist.VolumeErrorLimit ?? 0,
      runBackgroundJobs: dist.RunBackgroundJobs ?? false,
      scrubIntervalHours: dist.ScrubIntervalHours ?? 0,
      scrubBytesPerSecond: dist.ScrubBytesPerSecond ?? 0,
      inProcessVolumes: dist.InProcessVolumes ?? [],
    },
    analytics: toAnalyticsSettings(d.Analytics),
    smb: toSmbSettings(d.Smb),
    nfs: toNfsSettings(d.Nfs),
    files: toFilesSettings(d.Files),
    appliedLive: d.AppliedLive ?? [],
    restartRequired: d.RestartRequired ?? [],
    warnings: d.Warnings ?? [],
    setForCluster: d.SetForCluster ?? [],
    cluster: d.Cluster ? toClusterSettings(d.Cluster) : null,
  };
}

/** Map the settings of the cluster. Setting names and values stay as the server sends them. */
export function toClusterSettings(d: Record<string, any>): ClusterSettings {
  return {
    revision: d.Revision ?? 0,
    settings: d.Settings ?? {},
    updatedUtc: toOptionalDate(d.UpdatedUtc),
    updatedBy: d.UpdatedBy ?? null,
    controllers: (d.Controllers ?? []).map((c: Record<string, any>) => ({
      nodeId: c.NodeId ?? '',
      hostname: c.Hostname ?? '',
      state: (c.State ?? 'Pending') as SettingsState,
      restartRequired: c.RestartRequired ?? [],
      error: c.Error ?? null,
    })),
    storageNodes: (d.StorageNodes ?? []).map((n: Record<string, any>) => ({
      storageNodeId: n.StorageNodeId ?? '',
      hostname: n.Hostname ?? '',
      state: (n.State ?? 'Pending') as SettingsState,
      error: n.Error ?? null,
    })),
  };
}

/** Wire names of a settings update, in camelCase to PascalCase pairs. */
const settingsUpdateNames: Record<keyof SettingsUpdateRequest, string> = {
  logMinimumSeverity: 'LogMinimumSeverity',
  verifyChecksumOnRead: 'VerifyChecksumOnRead',
  deleteCoordinationMode: 'DeleteCoordinationMode',
  requestHistoryEnabled: 'RequestHistoryEnabled',
  requestHistoryRetentionDays: 'RequestHistoryRetentionDays',
  requestHistoryMaxRequestBodyBytes: 'RequestHistoryMaxRequestBodyBytes',
  requestHistoryMaxResponseBodyBytes: 'RequestHistoryMaxResponseBodyBytes',
  requestHistoryMemoryMaxEntries: 'RequestHistoryMemoryMaxEntries',
  mode: 'Mode',
  memoryMaxMemoryBytes: 'MemoryMaxMemoryBytes',
  memoryEvictionPolicy: 'MemoryEvictionPolicy',
  memoryEvictionSampleSize: 'MemoryEvictionSampleSize',
  memoryActiveExpiryIntervalMs: 'MemoryActiveExpiryIntervalMs',
  memoryActiveExpirySampleSize: 'MemoryActiveExpirySampleSize',
  memoryMaxObjectBytes: 'MemoryMaxObjectBytes',
  memoryLockStripes: 'MemoryLockStripes',
  structuredSnapshotDelaySeconds: 'StructuredSnapshotDelaySeconds',
  maxStructuredWriteBytes: 'MaxStructuredWriteBytes',
  maxRenderMembers: 'MaxRenderMembers',
  maxJsonDocumentBytes: 'MaxJsonDocumentBytes',
  vectorExactScanThreshold: 'VectorExactScanThreshold',
  respNotifyKeyspaceEvents: 'RespNotifyKeyspaceEvents',
  respMaxTransactionCommands: 'RespMaxTransactionCommands',
  respMaxSubscriptionsPerConnection: 'RespMaxSubscriptionsPerConnection',
  respPubSubOutputBufferBytes: 'RespPubSubOutputBufferBytes',
  respStreamNodeMaxEntries: 'RespStreamNodeMaxEntries',
  scriptingEnabled: 'ScriptingEnabled',
  scriptingBusyReplyThresholdMs: 'ScriptingBusyReplyThresholdMs',
  scriptingMaxDurationMs: 'ScriptingMaxDurationMs',
  scriptingMaxMemoryBytes: 'ScriptingMaxMemoryBytes',
  scriptingMaxTotalMemoryBytes: 'ScriptingMaxTotalMemoryBytes',
  scriptingMaxConcurrent: 'ScriptingMaxConcurrent',
  scriptingMaxCommandsPerScript: 'ScriptingMaxCommandsPerScript',
  scriptingMaxScriptBytes: 'ScriptingMaxScriptBytes',
  scriptingMaxReplyDepth: 'ScriptingMaxReplyDepth',
  scriptingMaxCachedScripts: 'ScriptingMaxCachedScripts',
  scriptingMaxCacheBytes: 'ScriptingMaxCacheBytes',
  scriptingAllowOnCommandInterface: 'ScriptingAllowOnCommandInterface',
  scriptingAllowOnMcp: 'ScriptingAllowOnMcp',
  scriptingSharedPathEnabled: 'ScriptingSharedPathEnabled',
  distributedSeeds: 'DistributedSeeds',
  distributedWriteTimeoutMs: 'DistributedWriteTimeoutMs',
  distributedHedgeAfterMs: 'DistributedHedgeAfterMs',
  distributedStorageNodeHealthIntervalSeconds: 'DistributedStorageNodeHealthIntervalSeconds',
  distributedStorageNodeSuspectAfterSeconds: 'DistributedStorageNodeSuspectAfterSeconds',
  distributedStorageNodeDownAfterSeconds: 'DistributedStorageNodeDownAfterSeconds',
  distributedRepairDelaySeconds: 'DistributedRepairDelaySeconds',
  distributedRepairConcurrency: 'DistributedRepairConcurrency',
  distributedRepairBytesPerSecond: 'DistributedRepairBytesPerSecond',
  distributedOrphanGraceSeconds: 'DistributedOrphanGraceSeconds',
  distributedRebalanceTolerancePercent: 'DistributedRebalanceTolerancePercent',
  distributedVolumeErrorLimit: 'DistributedVolumeErrorLimit',
  distributedRunBackgroundJobs: 'DistributedRunBackgroundJobs',
  distributedScrubIntervalHours: 'DistributedScrubIntervalHours',
  distributedScrubBytesPerSecond: 'DistributedScrubBytesPerSecond',
  ...analyticsSettingsUpdateNames,
  ...smbSettingsUpdateNames,
  ...filesSettingsUpdateNames,
  ...nfsSettingsUpdateNames,
};

/** The server's name of a setting, from that name or from the field of a {@link SettingsUpdateRequest}. */
export function settingWireName(name: string): string {
  return Object.hasOwn(settingsUpdateNames, name) ? settingsUpdateNames[name as keyof SettingsUpdateRequest] : name;
}

/** Serialize a settings update: only the fields that are set. */
export function settingsUpdateToWire(update: SettingsUpdateRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  for (const name of Object.keys(settingsUpdateNames) as (keyof SettingsUpdateRequest)[]) {
    const value = update[name];
    if (value !== undefined && value !== null) body[settingsUpdateNames[name]] = value;
  }
  return body;
}

/** Serialize a memory update: only the fields that are set. */
export function memoryUpdateToWire(update: MemoryUpdateRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (update.maxMemoryBytes != null) body.MaxMemoryBytes = update.maxMemoryBytes;
  if (update.evictionPolicy != null) body.EvictionPolicy = update.evictionPolicy;
  if (update.evictionSampleSize != null) body.EvictionSampleSize = update.evictionSampleSize;
  if (update.activeExpiryIntervalMs != null) body.ActiveExpiryIntervalMs = update.activeExpiryIntervalMs;
  if (update.activeExpirySampleSize != null) body.ActiveExpirySampleSize = update.activeExpirySampleSize;
  return body;
}

/**
 * Map a top-keys report, leniently: keys under `Keys`, `Objects`, or a bare array; container from
 * `ContainerName` or `Container`; bytes from `AccountedBytes` (the server's name), `Bytes`,
 * `SizeBytes`, or `MemoryBytes`.
 */
export function toTopKeys(data: unknown): TopKeysResponse {
  const record = (Array.isArray(data) ? {} : (data ?? {})) as Record<string, any>;
  const list: Record<string, any>[] = Array.isArray(data) ? data : (record.Keys ?? record.Objects ?? []);
  const keys: TopKeyEntry[] = list.map((k) => ({
    containerName: k.ContainerName ?? k.Container ?? '',
    ...readKey(k),
    valueType: (k.ValueType ?? 'String') as ValueType,
    bytes: k.AccountedBytes ?? k.Bytes ?? k.SizeBytes ?? k.MemoryBytes ?? 0,
    memberCount: k.MemberCount ?? 0,
    expiresUtc: toOptionalDate(k.ExpiresUtc),
    idleSeconds: k.IdleSeconds ?? 0,
  }));
  return {
    applicable: record.Applicable ?? true,
    mode: record.Mode ?? null,
    keysScanned: record.KeysScanned ?? 0,
    keys,
  };
}

/** Map a backup. */
export function toBackup(b: Record<string, any>): Backup {
  return {
    id: b.Id ?? '',
    name: b.Name ?? '',
    scope: b.Scope ?? (b.ContainerId ? 'Container' : 'Node'),
    containerId: b.ContainerId ?? null,
    containerName: b.ContainerName ?? null,
    state: b.State ?? 'Creating',
    nodeId: b.NodeId ?? null,
    createdUtc: toDate(b.CreatedUtc),
    completedUtc: toOptionalDate(b.CompletedUtc),
    expiresUtc: toOptionalDate(b.ExpiresUtc),
    objectCount: b.ObjectCount ?? 0,
    totalBytes: b.TotalBytes ?? 0,
    extentCount: b.ExtentCount ?? 0,
    plannedObjects: b.PlannedObjects ?? 0,
    processedObjects: b.ProcessedObjects ?? 0,
    progress: b.Progress ?? 0,
    exportLocation: b.ExportLocation ?? null,
    error: b.Error ?? null,
    lastUpdateUtc: toDate(b.LastUpdateUtc),
  };
}

/** Map a restore result. */
export function toRestoreResult(r: Record<string, any>): BackupRestoreResult {
  return {
    backupId: r.BackupId ?? '',
    objectsRestored: r.ObjectsRestored ?? 0,
    structuredRestored: r.StructuredRestored ?? 0,
    expiredSkipped: r.ExpiredSkipped ?? 0,
    failed: r.Failed ?? 0,
    bytesRestored: r.BytesRestored ?? 0,
    registered: r.Registered ?? false,
    containers: r.Containers ?? [],
    warnings: r.Warnings ?? [],
    durationMs: r.DurationMs ?? 0,
  };
}

/** Map a page. */
export function toPage<TWire, TResult>(
  payload: Record<string, any>,
  map: (item: TWire) => TResult,
): EnumerationResult<TResult> {
  return {
    success: payload.Success ?? true,
    maxResults: payload.MaxResults ?? 100,
    continuationToken: payload.ContinuationToken ?? null,
    endOfResults: payload.EndOfResults ?? true,
    totalRecords: payload.TotalRecords ?? 0,
    recordsRemaining: payload.RecordsRemaining ?? 0,
    objects: ((payload.Objects ?? []) as TWire[]).map(map),
  };
}

/** Build the wire form of an enumeration query. */
export function toWireQuery(query: EnumerationQuery = {}): Record<string, unknown> {
  const body: Record<string, unknown> = {
    MaxResults: query.maxResults ?? 100,
    Skip: query.skip ?? 0,
    Ordering: query.ordering ?? 'CreatedDescending',
    CaseInsensitive: query.caseInsensitive ?? false,
  };
  if (query.continuationToken != null) body.ContinuationToken = query.continuationToken;
  if (query.prefix != null) body.Prefix = query.prefix;
  if (query.suffix != null) body.Suffix = query.suffix;
  if (query.createdAfterUtc) body.CreatedAfterUtc = query.createdAfterUtc.toISOString();
  if (query.createdBeforeUtc) body.CreatedBeforeUtc = query.createdBeforeUtc.toISOString();
  if (query.labels?.length) body.Labels = query.labels;
  if (query.tags && Object.keys(query.tags).length > 0) body.Tags = query.tags;
  if (query.containers?.length) body.Containers = query.containers;
  if (query.valueTypes?.length) body.ValueTypes = query.valueTypes;
  return body;
}

// ---------------------------------------------------------------- snapshots

/** Map a container snapshot. */
export function toSnapshot(s: Record<string, any>): Snapshot {
  return {
    id: s.Id ?? '',
    containerId: s.ContainerId ?? '',
    containerName: s.ContainerName ?? '',
    name: s.Name ?? '',
    description: s.Description ?? null,
    state: s.State ?? 'Capturing',
    kind: s.Kind ?? 'Manual',
    nodeId: s.NodeId ?? null,
    asOfUtc: toOptionalDate(s.AsOfUtc),
    completedUtc: toOptionalDate(s.CompletedUtc),
    expiresUtc: toOptionalDate(s.ExpiresUtc),
    objectCount: s.ObjectCount ?? 0,
    versionCount: s.VersionCount ?? 0,
    totalBytes: s.TotalBytes ?? 0,
    exclusiveBytes: s.ExclusiveBytes ?? null,
    exclusiveBytesUtc: toOptionalDate(s.ExclusiveBytesUtc),
    scheduleId: s.ScheduleId ?? null,
    captureStallMs: s.CaptureStallMs ?? 0,
    error: s.Error ?? null,
    createdUtc: toDate(s.CreatedUtc),
    lastUpdateUtc: toDate(s.LastUpdateUtc),
  };
}

/** Map the record of an object in a snapshot. */
export function toSnapshotObjectRecord(r: Record<string, any>): SnapshotObjectRecord {
  return {
    containerId: r.ContainerId ?? '',
    containerName: r.ContainerName ?? '',
    key: readKey(r).key,
    extentId: r.ExtentId ?? '',
    valueType: r.ValueType ?? 'String',
    sizeBytes: r.SizeBytes ?? 0,
    sha256: r.Sha256 ?? '',
    md5: r.Md5 ?? null,
    etag: r.Etag ?? null,
    contentType: r.ContentType ?? null,
    labels: r.Labels ?? [],
    tags: r.Tags ?? {},
    createdUtc: toDate(r.CreatedUtc),
    expiresUtc: toOptionalDate(r.ExpiresUtc),
    version: r.Version ?? 0,
    memberCount: r.MemberCount ?? 0,
    versionId: r.VersionId ?? 'null',
    state: r.State ?? 'Active',
    isDeleteMarker: r.IsDeleteMarker ?? false,
    noncurrentSinceUtc: toOptionalDate(r.NoncurrentSinceUtc),
  };
}

/** Map a schedule preview. */
export function toSnapshotSchedulePreview(r: Record<string, any>): SnapshotSchedulePreview {
  return {
    kept: r.Kept ?? 0,
    deleted: r.Deleted ?? 0,
    freedBytes: r.FreedBytes ?? 0,
    snapshots: (r.Snapshots ?? []).map(toSnapshot),
  };
}

/** Map a rollback result. */
export function toSnapshotRollbackResult(r: Record<string, any>): SnapshotRollbackResult {
  return {
    containerName: r.ContainerName ?? '',
    snapshotId: r.SnapshotId ?? '',
    safetySnapshotId: r.SafetySnapshotId ?? null,
    safetySnapshotName: r.SafetySnapshotName ?? null,
    keysRestored: r.KeysRestored ?? 0,
    keysDeleted: r.KeysDeleted ?? 0,
    keysUnchanged: r.KeysUnchanged ?? 0,
    expiredSkipped: r.ExpiredSkipped ?? 0,
    failed: r.Failed ?? 0,
    succeeded: r.Succeeded ?? (r.Failed ?? 0) === 0,
    warnings: r.Warnings ?? [],
    dryRun: r.DryRun ?? false,
    changes:
      r.Changes?.map((c: Record<string, any>) => ({
        key: c.Key ?? null,
        keyBase64: c.KeyBase64 ?? null,
        change: c.Change,
      })) ?? null,
    changesTruncated: r.ChangesTruncated ?? false,
    durationMs: r.DurationMs ?? 0,
  };
}

/** Map a selective restore result. */
export function toSnapshotRestoreResult(r: Record<string, any>): SnapshotRestoreResult {
  return {
    snapshotId: r.SnapshotId ?? '',
    targetContainer: r.TargetContainer ?? '',
    keysRestored: r.KeysRestored ?? 0,
    bytesRestored: r.BytesRestored ?? 0,
    notFound: r.NotFound ?? 0,
    skipped: r.Skipped ?? 0,
    expiredSkipped: r.ExpiredSkipped ?? 0,
    failed: r.Failed ?? 0,
    succeeded: r.Succeeded ?? (r.Failed ?? 0) === 0,
    warnings: r.Warnings ?? [],
    durationMs: r.DurationMs ?? 0,
  };
}

/** Map a clone record. */
export function toCloneRecord(c: Record<string, any>): CloneRecord {
  return {
    containerId: c.ContainerId ?? '',
    containerName: c.ContainerName ?? '',
    sourceContainerId: c.SourceContainerId ?? '',
    sourceContainerName: c.SourceContainerName ?? '',
    sourceSnapshotId: c.SourceSnapshotId ?? '',
    sourceSnapshotName: c.SourceSnapshotName ?? '',
    implicitSnapshot: c.ImplicitSnapshot ?? false,
    keepSnapshot: c.KeepSnapshot ?? false,
    state: c.State ?? 'Copying',
    totalObjects: c.TotalObjects ?? 0,
    copiedObjects: c.CopiedObjects ?? 0,
    copiedBytes: c.CopiedBytes ?? 0,
    failedObjects: c.FailedObjects ?? 0,
    error: c.Error ?? null,
    nodeId: c.NodeId ?? null,
    createdUtc: toDate(c.CreatedUtc),
    completedUtc: toOptionalDate(c.CompletedUtc),
    lastUpdateUtc: toDate(c.LastUpdateUtc),
    percentComplete: c.PercentComplete ?? 0,
  };
}

/** Map a container's snapshot space. */
export function toContainerSnapshotSpace(s: Record<string, any>): ContainerSnapshotSpace {
  return {
    containerName: s.ContainerName ?? '',
    liveBytes: s.LiveBytes ?? 0,
    snapshotExclusiveBytes: s.SnapshotExclusiveBytes ?? 0,
    sharedBytes: s.SharedBytes ?? 0,
    snapshotCount: s.SnapshotCount ?? 0,
  };
}

/** Map a container's lineage. */
export function toContainerLineage(l: Record<string, any>): ContainerLineage {
  return {
    containerName: l.ContainerName ?? '',
    clonedFrom: l.ClonedFrom ? toCloneRecord(l.ClonedFrom) : null,
    clones: (l.Clones ?? []).map(toCloneRecord),
  };
}

/** Map a snapshot schedule. */
export function toSnapshotSchedule(s: Record<string, any>): SnapshotSchedule {
  return {
    id: s.Id ?? '',
    containerId: s.ContainerId ?? '',
    containerName: s.ContainerName ?? '',
    name: s.Name ?? '',
    cron: s.Cron ?? '',
    keepLast: s.KeepLast ?? null,
    keepHourly: s.KeepHourly ?? null,
    keepDaily: s.KeepDaily ?? null,
    keepWeekly: s.KeepWeekly ?? null,
    enabled: s.Enabled ?? true,
    nextRunUtc: toOptionalDate(s.NextRunUtc),
    lastRunUtc: toOptionalDate(s.LastRunUtc),
    lastSnapshotId: s.LastSnapshotId ?? null,
    lastError: s.LastError ?? null,
    createdUtc: toDate(s.CreatedUtc),
    lastUpdateUtc: toDate(s.LastUpdateUtc),
  };
}

/** Wire form of a snapshot request; what is not set is left out. */
export function snapshotCreateToWire(request: SnapshotCreateRequest = {}): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (request.name != null) body.Name = request.name;
  if (request.description != null) body.Description = request.description;
  if (request.retentionDays != null) body.RetentionDays = request.retentionDays;
  if (request.expiresUtc != null) body.ExpiresUtc = toWireTime(request.expiresUtc);
  return body;
}

/** WebSocket body of a snapshot listing. */
export function snapshotListToWire(request: SnapshotListRequest = {}): Record<string, unknown> {
  const body: Record<string, unknown> = { MaxResults: request.maxResults ?? 100 };
  if (request.skip) body.Skip = request.skip;
  if (request.continuationToken) body.ContinuationToken = request.continuationToken;
  if (request.kind != null) body.Kind = request.kind;
  return body;
}

/** WebSocket body of a snapshot object listing. */
export function snapshotObjectListToWire(request: SnapshotObjectListRequest = {}): Record<string, unknown> {
  const body: Record<string, unknown> = { MaxResults: request.maxResults ?? 100 };
  if (request.skip) body.Skip = request.skip;
  if (request.continuationToken) body.ContinuationToken = request.continuationToken;
  if (request.prefix != null) body.Prefix = request.prefix;
  if (request.includeVersions) body.IncludeVersions = true;
  return body;
}

/**
 * Query string of a snapshot, snapshot object, or schedule listing: `maxResults` always, then `skip` (when above 0),
 * `continuationToken`, and the filters that are set, in that order.
 */
export function snapshotQueryToString(
  request: SnapshotListRequest & SnapshotObjectListRequest & SnapshotScheduleListRequest = {},
  containers?: string[],
): string {
  const parts = [`maxResults=${request.maxResults ?? 100}`];
  if (request.skip) parts.push(`skip=${request.skip}`);
  if (request.continuationToken) parts.push(`continuationToken=${encodeURIComponent(request.continuationToken)}`);
  if (request.kind != null) parts.push(`kind=${encodeURIComponent(request.kind)}`);
  if (request.prefix != null) parts.push(`prefix=${encodeURIComponent(request.prefix)}`);
  if (request.includeVersions) parts.push('includeVersions=true');
  if (containers?.length) parts.push(`containers=${encodeURIComponent(containers.join(','))}`);
  return parts.join('&');
}

/** Wire form of a rollback request. */
export function snapshotRollbackToWire(request: SnapshotRollbackRequest = {}): Record<string, unknown> {
  const body: Record<string, unknown> = { PreserveCurrent: request.preserveCurrent ?? true };
  if (request.safetySnapshotName != null) body.SafetySnapshotName = request.safetySnapshotName;
  return body;
}

/** Wire form of a selective restore request. */
export function snapshotRestoreToWire(request: SnapshotRestoreRequest = {}): Record<string, unknown> {
  const body: Record<string, unknown> = { Overwrite: request.overwrite ?? true };
  if (request.keys != null) body.Keys = request.keys;
  if (request.keysBase64 != null) body.KeysBase64 = request.keysBase64;
  if (request.prefix != null) body.Prefix = request.prefix;
  if (request.all) body.All = true;
  if (request.targetContainer != null) body.TargetContainer = request.targetContainer;
  return body;
}

/** Wire form of a clone request. */
export function cloneCreateToWire(request: CloneCreateRequest): Record<string, unknown> {
  return { Name: request.name, KeepSnapshot: request.keepSnapshot ?? false, Wait: request.wait ?? false };
}

/** Wire form of a snapshot schedule. */
export function snapshotScheduleToWire(request: SnapshotScheduleRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { Cron: request.cron, Enabled: request.enabled ?? true };
  if (request.keepLast != null) body.KeepLast = request.keepLast;
  if (request.keepHourly != null) body.KeepHourly = request.keepHourly;
  if (request.keepDaily != null) body.KeepDaily = request.keepDaily;
  if (request.keepWeekly != null) body.KeepWeekly = request.keepWeekly;
  if (request.createOnly) body.CreateOnly = true;
  return body;
}

// --------------------------------------------------------------- key renames

/** Map a {@link KeyRename}. */
export function toKeyRename(data: Record<string, any>): KeyRename {
  return {
    id: data.Id ?? '',
    containerId: data.ContainerId ?? '',
    containerName: data.ContainerName ?? '',
    objectId: data.ObjectId ?? null,
    oldKey: data.OldKey ?? null,
    oldKeyBase64: data.OldKeyBase64 ?? null,
    newKey: data.NewKey ?? '',
    rule: data.Rule ?? 'EmptySegment',
    renamedUtc: toDate(data.RenamedUtc),
  };
}

/** Wire form of a {@link KeyRenameQuery}: the body of `POST /v1.0/admin/key-renames/enumerate`. */
export function keyRenameQueryToWire(query: KeyRenameQuery = {}): Record<string, unknown> {
  const body = toWireQuery(query);
  if (query.container != null) body.Container = query.container;
  if (query.rule != null) body.Rule = query.rule;
  return body;
}

/**
 * The filters of a {@link KeyRenameQuery} as the query string of `GET /v1.0/admin/key-renames`, without paging: empty, or
 * starting with `?`.
 */
export function keyRenameQueryToString(query: KeyRenameQuery = {}): string {
  const parts: string[] = [];
  if (query.container) parts.push(`container=${encodeURIComponent(query.container)}`);
  if (query.rule != null) parts.push(`rule=${encodeURIComponent(query.rule)}`);
  if (query.createdAfterUtc) parts.push(`createdAfterUtc=${encodeURIComponent(query.createdAfterUtc.toISOString())}`);
  if (query.createdBeforeUtc) parts.push(`createdBeforeUtc=${encodeURIComponent(query.createdBeforeUtc.toISOString())}`);
  return parts.length ? `?${parts.join('&')}` : '';
}

// ---------------------------------------------------------------- NFS exports

/** Largest user or group ID an NFS export accepts. */
export const NFS_MAX_ID = 4294967294;

/** Map an {@link NfsExport}. */
export function toNfsExport(data: Record<string, any>): NfsExport {
  return {
    id: data.Id ?? '',
    name: data.Name ?? '',
    containerName: data.ContainerName ?? '',
    containerId: data.ContainerId ?? '',
    path: data.Path ?? '',
    objectId: data.ObjectId ?? 0,
    clientNetworks: Array.isArray(data.ClientNetworks) ? [...data.ClientNetworks] : [],
    readOnly: data.ReadOnly ?? false,
    squash: data.Squash ?? 'Root',
    anonymousUid: data.AnonymousUid ?? 65534,
    anonymousGid: data.AnonymousGid ?? 65534,
    requireTls: data.RequireTls ?? false,
    lastClientAddress: data.LastClientAddress ?? null,
    lastClientUtc: toOptionalDate(data.LastClientUtc),
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
    warnings: Array.isArray(data.Warnings) ? [...data.Warnings] : null,
  };
}

function checkNfsId(value: number, field: string): number {
  if (!Number.isInteger(value) || value < 0 || value > NFS_MAX_ID) {
    throw new RangeError(`${field} must be an integer from 0 to ${NFS_MAX_ID}.`);
  }
  return value;
}

/**
 * Wire form of an {@link NfsExportRequest}: the body of create and replace, with every field (the defaults filled in),
 * since replace saves the whole export. Throws `RangeError` for a user or group ID outside 0 to 4294967294.
 */
export function nfsExportRequestToWire(request: NfsExportRequest): Record<string, unknown> {
  return {
    Name: request.name,
    ContainerName: request.containerName,
    Path: request.path ?? '',
    ClientNetworks: [...(request.clientNetworks ?? [])],
    ReadOnly: request.readOnly ?? false,
    Squash: request.squash ?? 'Root',
    AnonymousUid: checkNfsId(request.anonymousUid ?? 65534, 'anonymousUid'),
    AnonymousGid: checkNfsId(request.anonymousGid ?? 65534, 'anonymousGid'),
    RequireTls: request.requireTls ?? false,
  };
}

/** The request that replaces an export with its own current state, to change a few fields and send back. */
export function nfsExportToRequest(entry: NfsExport): NfsExportRequest {
  return {
    name: entry.name,
    containerName: entry.containerName,
    path: entry.path,
    clientNetworks: [...entry.clientNetworks],
    readOnly: entry.readOnly,
    squash: entry.squash,
    anonymousUid: entry.anonymousUid,
    anonymousGid: entry.anonymousGid,
    requireTls: entry.requireTls,
  };
}

/** Wire form of an {@link NfsExportQuery}: the body of `POST /v1.0/admin/nfs/exports/enumerate`. */
export function nfsExportQueryToWire(query: NfsExportQuery = {}): Record<string, unknown> {
  const body: Record<string, unknown> = {
    MaxResults: Math.max(1, Math.min(query.maxResults ?? 100, 1000)),
    Skip: query.skip ?? 0,
  };
  if (query.continuationToken != null) body.ContinuationToken = query.continuationToken;
  if (query.containerName != null) body.ContainerName = query.containerName;
  if (query.prefix != null) body.Prefix = query.prefix;
  return body;
}
