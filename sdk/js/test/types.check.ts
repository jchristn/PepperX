/**
 * Compile-time checks for every public type added in v0.2.0. Run with `npm run typecheck`
 * (`tsc --noEmit -p tsconfig.test.json`); nothing here executes.
 */

import {
  BloomFilterValue,
  CommandError,
  CommandNotAllowedError,
  CommandReply,
  ConditionalWriteConflictError,
  PreconditionFailedError,
  WardenError,
  WardenManagementClient,
  CountMinSketchValue,
  CuckooFilterValue,
  DataLossConfirmationRequiredError,
  HashValue,
  InsufficientStorageError,
  InvalidValueEnvelopeError,
  JsonValue,
  ListValue,
  SearchIndexAttribute,
  SearchIndexInfo,
  NotSupportedInModeError,
  PepperXClient,
  PepperXDataTypeClient,
  PepperXError,
  PepperXWebsocketClient,
  SetValue,
  SketchValue,
  SortedSetValue,
  StreamEntry,
  StreamValue,
  TDigestValue,
  TimeSeriesValue,
  TopKValue,
  ValueEnvelope,
  VectorSetValue,
  KeyFields,
  ObjectKey,
} from '../src/index.js';
import type {
  AnyValueEnvelope,
  ApiError,
  Backup,
  CloneRecord,
  CloneState,
  ContainerLineage,
  ContainerSnapshotStatistics,
  Snapshot,
  SnapshotKind,
  SnapshotObjectRecord,
  SnapshotSchedule,
  SnapshotState,
  BackupCreateRequest,
  BackupRestoreRequest,
  BackupRestoreResult,
  BackupState,
  BackupStatistics,
  ChecksumAlgorithm,
  ChecksumType,
  ClusterSettings,
  CommandArgument,
  CommandRequest,
  EnumerationQuery,
  EnumerationResult,
  HealthInfo,
  JsonData,
  MemoryStatistics,
  ObjectEvent,
  ObjectEventFilter,
  ObjectEventType,
  ObjectAttributes,
  FileAttributes,
  FileAttributesUpdate,
  ObjectMetadata,
  UpdateMetadataOptions,
  ObjectReadOptions,
  ObjectReadResult,
  ObjectWriteResult,
  ServerMode,
  ServerSettings,
  SettingsState,
  SortedSetEntry,
  Statistics,
  StreamGroup,
  TimeSeriesCreateOptions,
  TimeSeriesRangeOptions,
  TimeSeriesRule,
  TimeSeriesSample,
  TopKeyEntry,
  TopKeysResponse,
  TransactionRequest,
  TransactionResult,
  TransactionWatch,
  ValueEncoding,
  ValuePaging,
  ValueReadResult,
  ValueType,
  ValueTypeMap,
  VectorElement,
  VectorMatch,
  WriteObjectOptions,
  WriteValueOptions,
  WardenAuditListQuery,
  WardenAuditQuery,
  WardenFieldError,
  WardenS3ProtocolSettings,
  WardenS3ProtocolSettingsUpdate,
  WardenSettingsUpdateResult,
} from '../src/index.js';

type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends <T>() => T extends B ? 1 : 2 ? true : false;
function assertType<T extends true>(): T | void {}

assertType<Equal<ServerMode, 'Durable' | 'Memory'>>();
assertType<Equal<SettingsState, 'Applied' | 'Pending' | 'Failed' | 'Offline'>>();
assertType<Equal<ServerSettings['cluster'], ClusterSettings | null>>();
assertType<Equal<ClusterSettings['settings'], Record<string, JsonData>>>();
assertType<Equal<BackupState, 'Creating' | 'Completed' | 'Failed'>>();
assertType<Equal<ValueEncoding, 'Utf8' | 'Base64'>>();
assertType<Equal<CommandArgument, string | number | Uint8Array>>();
assertType<Equal<ObjectKey, string | Uint8Array>>();
assertType<Equal<KeyFields['key'], string | null>>();
assertType<Equal<ObjectMetadata['keyBytes'], Uint8Array | null>>();
assertType<Equal<ValueTypeMap['Hash'], HashValue>>();
assertType<Equal<ValueTypeMap['VectorSet'], VectorSetValue>>();
assertType<Equal<Exclude<ValueType, keyof ValueTypeMap>, 'String'>>();
assertType<Equal<AnyValueEnvelope['type'], keyof ValueTypeMap>>();

const apiErrors: ApiError[] = [
  'InsufficientStorage',
  'NotSupportedInMode',
  'DataLossConfirmationRequired',
  'InvalidValueEnvelope',
  'CommandError',
  'CommandNotAllowed',
];
const eventType: ObjectEventType = 'Modified';
const errors: PepperXError[] = [
  new InsufficientStorageError(507, 'm'),
  new NotSupportedInModeError(409, 'm'),
  new DataLossConfirmationRequiredError(409, 'm'),
  new InvalidValueEnvelopeError(400, 'm'),
  new CommandError(400, 'm'),
  new CommandNotAllowedError(400, 'm'),
];
const jsonPath: string | null = new InvalidValueEnvelopeError(400, 'm').jsonPath;
const redisMessage: string = new CommandError(400, 'm').redisMessage;

const envelopes: ValueEnvelope[] = [
  new HashValue({ fields: { a: '1' }, fieldExpiresUtc: { a: new Date() } }),
  new ListValue({ items: ['a'] }),
  new SetValue({ members: ['a'], encoding: 'Base64' }),
  new SortedSetValue({ entries: [{ member: 'a', score: 1 }] }),
  new StreamValue({ entries: [new StreamEntry('1-0', ['f', 'v'])] }),
  new JsonValue({ document: { a: 1 } }),
  new TimeSeriesValue({ samples: [{ timestamp: 1, value: 2 }] }),
  new VectorSetValue({ elements: [{ element: 'e', vector: [1], attributes: null }] }),
];
const sketches: SketchValue[] = [
  BloomFilterValue.fromWire({}),
  CuckooFilterValue.fromWire({}),
  CountMinSketchValue.fromWire({}),
  TopKValue.fromWire({}),
  TDigestValue.fromWire({}),
];
const sketchNumbers: (number | null)[] = [
  BloomFilterValue.fromWire({}).capacity,
  CuckooFilterValue.fromWire({}).itemsInserted,
  CountMinSketchValue.fromWire({}).width,
  TopKValue.fromWire({}).decay,
  TDigestValue.fromWire({}).compression,
];

const entry: SortedSetEntry = { member: 'm', score: Infinity };
const group: StreamGroup = { name: 'g', lastDeliveredId: '0-0', entriesRead: null, consumers: [], pending: 0 };
const rule: TimeSeriesRule = { destinationKey: 'd', aggregation: 'avg', bucketDuration: 1, alignTimestamp: 0 };
const sample: TimeSeriesSample = { timestamp: 1, value: 1 };
const element: VectorElement = { element: 'e', vector: [1], attributes: { a: 1 } };
const json: JsonData = { a: [1, 'x', null, true] };
const paging: ValuePaging = { offset: 0, count: 10 };
const watch: TransactionWatch = { key: 'k', version: 0 };
const command: CommandRequest = { key: null, command: 'FT._LIST', arguments: [], argumentEncoding: 'Base64' };
const transaction: TransactionRequest = { watch: [watch], commands: [command] };
const createBackup: BackupCreateRequest = { name: 'n', container: 'c', retentionDays: 1 };
const restoreBackup: BackupRestoreRequest = { targetContainer: 't', sourceContainer: 's', clearTarget: true };
const filter: ObjectEventFilter = { valueTypes: ['Hash'], eventTypes: ['Modified'] };
const query: EnumerationQuery = { valueTypes: ['Stream', 'Json'] };
const writeOptions: WriteValueOptions = { labels: ['l'], ttlSeconds: 10 };
const tsCreate: TimeSeriesCreateOptions = { retentionMs: 1, labels: { a: 'b' } };
const tsRange: TimeSeriesRangeOptions = { aggregation: 'avg', bucketMs: 1000 };

async function surface(rest: PepperXClient, ws: PepperXWebsocketClient): Promise<void> {
  const clients: PepperXDataTypeClient[] = [rest, ws];
  for (const client of clients) {
    const read: ValueReadResult | null = await client.readValue('c', 'k', paging);
    const hash: HashValue | null = await client.readValueAs('c', 'k', 'Hash');
    const reply: CommandReply = await client.executeCommand('c', 'k', 'HGET', 'f');
    const result: TransactionResult = await client.executeTransaction('c', transaction);
    const matches: VectorMatch[] = await client.vectorSimilar('c', 'k', [1, 2], 5);
    const samples: TimeSeriesSample[] = await client.timeSeriesRange('c', 'k', '-', '+', tsRange);
    const entries: StreamEntry[] = await client.streamReadGroup('c', 'k', 'g', 'w');
    const map: Map<string, CommandReply> = reply.asMap();
    for await (const page of client.readValuePages('c', 'k', 100)) void page;
    void [read, hash, result, matches, samples, entries, map];
  }
  const info: HealthInfo = await rest.healthInfo();
  const wsInfo: HealthInfo = await ws.healthInfo();
  const stats: Statistics = await rest.statistics();
  const memory: MemoryStatistics | null = stats.memory;
  const backupStats: BackupStatistics | null = stats.backups;
  const memory2: MemoryStatistics = await rest.memoryStatistics();
  const memory3: MemoryStatistics = await ws.memoryStatistics();
  const top: TopKeysResponse = await rest.topKeys(10, 'c');
  const applicable: boolean = memory2.applicable && top.applicable;
  const indexInfo: SearchIndexInfo = await rest.searchIndexInfo('c', 'idx');
  const wsIndexInfo: SearchIndexInfo = await ws.searchIndexInfo('c', 'idx');
  const restIndexInfo: SearchIndexInfo | null = await rest.readIndexInfo('c', 'idx');
  const indexAttribute: SearchIndexAttribute | null = indexInfo.attribute('name');
  const indexFlags: string[] = indexInfo.attributes[0].flags;
  const topEntry: TopKeyEntry | undefined = top.keys[0];
  const backup: Backup = await rest.createBackup(createBackup, true);
  const wsBackup: Backup = await ws.createBackup(createBackup);
  const backups: EnumerationResult<Backup> = await rest.listBackups(10, null, 'c');
  const restored: BackupRestoreResult = await rest.restoreBackup('id', restoreBackup);
  const written: ObjectWriteResult = await rest.writeValue('c', 'k', new HashValue(), writeOptions);
  const metadata: ObjectMetadata | null = await rest.readObjectMetadata('c', 'k');
  const objectRead: ObjectReadResult | null = await rest.readObject('c', 'k');
  const event: ObjectEvent | null = null;
  await rest.restart(false);
  void [info, wsInfo, memory, backupStats, memory2, memory3, topEntry, backup, wsBackup, backups, restored, written];
  void [applicable, wsIndexInfo, restIndexInfo, indexAttribute, indexFlags];
  void [metadata?.valueType, metadata?.version, objectRead?.memberCount, event];
}

// S24: object attributes, conditions, typed errors, and the Warden S3 settings.
assertType<Equal<ObjectMetadata['userMetadata'], Record<string, string>>>();
assertType<Equal<ObjectMetadata['partCount'], number | null>>();
assertType<Equal<ObjectMetadata['fileAttributes'], FileAttributes | null>>();
assertType<Equal<UpdateMetadataOptions['fileAttributes'], FileAttributesUpdate | undefined>>();
assertType<Equal<ObjectReadResult['notModified'], boolean>>();
assertType<Equal<ObjectReadResult['expiresHeader'], string | null>>();
assertType<Equal<Extract<keyof WriteValueOptions, keyof ObjectAttributes>, never>>();
const algorithm: ChecksumAlgorithm = 'Crc64Nvme';
const futureAlgorithm: ChecksumAlgorithm = 'Xxh3';
const checksumType: ChecksumType = 'Composite';
const attributes: ObjectAttributes = { userMetadata: { a: 'b' }, contentDisposition: 'inline', expiresHeader: 'x' };
const conditionalWrite: WriteObjectOptions = { ...attributes, ifMatch: '"e"', ifNoneMatch: '*' };
const conditionalValue: WriteValueOptions = { ifNoneMatch: '*', labels: ['l'] };
const conditionalRead: ObjectReadOptions = { versionId: 'null', ifNoneMatch: '"e"', ifModifiedSince: new Date(), ifUnmodifiedSince: 'x', ifMatch: '*' };
const s24Errors: PepperXError[] = [new PreconditionFailedError(412, 'm'), new ConditionalWriteConflictError(409, 'm')];
const fieldErrors: WardenFieldError[] = new WardenError(400, 'InvalidSettings', 'm').fieldErrors;
const auditList: WardenAuditListQuery = { protocol: 'S3', requestType: 'ObjectWrite', statusCode: 200, sessionId: 's' };
const auditQuery: WardenAuditQuery = { protocol: 's3', requestType: 'ContainerCreate', statusCode: 403 };
const s3Update: WardenS3ProtocolSettingsUpdate = { postObjectEnabled: false };

async function s24Surface(rest: PepperXClient, ws: PepperXWebsocketClient, warden: WardenManagementClient): Promise<void> {
  const read: ObjectReadResult | null = await rest.readObject('c', 'k', conditionalRead);
  const written: ObjectWriteResult = await rest.writeObject('c', 'k', 'x', conditionalWrite);
  const value: ObjectWriteResult = await rest.writeValue('c', 'k', new HashValue(), conditionalValue);
  const wsWritten: ObjectWriteResult = await ws.writeObject('c', 'k', new Uint8Array(), attributes);
  const s3: WardenS3ProtocolSettings = await warden.getS3ProtocolSettings();
  const updated: WardenSettingsUpdateResult = await warden.updateS3ProtocolSettings(s3Update);
  const overridden: string[] = await warden.getOverriddenFields();
  void [read?.notModified, written, value, wsWritten, s3.baseDomains, updated, overridden];
}

void [apiErrors, eventType, errors, jsonPath, redisMessage, envelopes, sketches, sketchNumbers];
void [algorithm, futureAlgorithm, checksumType, s24Errors, fieldErrors, auditList, auditQuery, s24Surface];
assertType<Equal<SnapshotState, 'Capturing' | 'Ready' | 'Failed' | 'Deleting'>>();
assertType<Equal<SnapshotKind, 'Manual' | 'Scheduled' | 'Implicit' | 'Safety'>>();
assertType<Equal<CloneState, 'Copying' | 'Ready' | 'Failed'>>();

async function snapshotSurface(rest: PepperXClient, ws: PepperXWebsocketClient): Promise<void> {
  const taken: Snapshot = await rest.createSnapshot('c', { name: 'n', retentionDays: 7 });
  const wsTaken: Snapshot = await ws.createSnapshot('c', { expiresUtc: new Date() });
  const page: EnumerationResult<Snapshot> = await rest.listAllSnapshots({ kind: 'Manual' }, ['c']);
  const records: EnumerationResult<SnapshotObjectRecord> = await ws.listSnapshotObjects('c', 'n', { includeVersions: true });
  const read: ObjectReadResult | null = await rest.readSnapshotObject('c', 'n', new Uint8Array([1]));
  const clone: CloneRecord = await rest.cloneContainer('c', { name: 'c2', keepSnapshot: true });
  const lineage: ContainerLineage | null = await rest.readLineage('c');
  const schedule: SnapshotSchedule = await rest.putSnapshotSchedule('c', 's', { cron: '@daily', keepDaily: 7 });
  const stats: ContainerSnapshotStatistics | null = (await rest.statistics()).containerSnapshots;
  void [taken, wsTaken, page, records, read, clone, lineage, schedule, stats];
}

void [entry, group, rule, sample, element, json, filter, query, tsCreate, surface, snapshotSurface];
