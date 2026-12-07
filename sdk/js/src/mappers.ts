/**
 * Wire-to-model mapping shared by the REST and WebSocket clients.
 */

import { analyticsSettingsUpdateNames, toAnalyticsSettings } from './analytics.js';
import { readKey } from './keys.js';
import type {
  Backup,
  BackupRestoreResult,
  BackupStatistics,
  Container,
  EnumerationQuery,
  EnumerationResult,
  MemoryContainerUsage,
  MemoryStatistics,
  MemoryUpdateRequest,
  Node,
  ObjectEvent,
  ObjectExpiryResult,
  ObjectMetadata,
  ObjectWriteResult,
  ServerMode,
  ServerSettings,
  SettingsUpdateRequest,
  SnapshotStatistics,
  Statistics,
  TopKeyEntry,
  TopKeysResponse,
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
  };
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
  };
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
    sizeBytes: data.SizeBytes ?? null,
    expiresUtc: toOptionalDate(data.ExpiresUtc),
    nodeId: data.NodeId ?? '',
    timestampUtc: new Date(data.TimestampUtc ?? 0),
    valueType: data.ValueType ?? null,
    command: data.Command ?? null,
    version: data.Version ?? null,
  };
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
    })),
    storageTotalBytes: data.StorageTotalBytes ?? 0,
    storageFreeBytes: data.StorageFreeBytes ?? 0,
    databaseSizeBytes: data.DatabaseSizeBytes ?? 0,
    nodes: (data.Nodes ?? []).map(toNode),
    mode: (data.Mode ?? 'Durable') as ServerMode,
    memory: data.Memory ? toMemoryStatistics(data.Memory) : null,
    backups: data.Backups ? toBackupStatistics(data.Backups) : null,
    keysByType: data.KeysByType ?? {},
    snapshots: data.Snapshots ? toSnapshotStatistics(data.Snapshots) : null,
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
  return {
    protocols: (d.Protocols ?? []).map((p: Record<string, any>) => ({
      name: p.Name ?? '',
      enabled: p.Enabled ?? false,
      hostname: p.Hostname ?? '',
      port: p.Port ?? 0,
      scheme: p.Scheme ?? '',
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
    analytics: toAnalyticsSettings(d.Analytics),
    appliedLive: d.AppliedLive ?? [],
    restartRequired: d.RestartRequired ?? [],
    warnings: d.Warnings ?? [],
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
  ...analyticsSettingsUpdateNames,
};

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
