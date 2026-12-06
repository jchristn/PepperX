/**
 * PepperX client SDK.
 *
 * A typed TypeScript client for PepperX, a high-performance key-value store with rich metadata and
 * native Redis data types. PepperX is unauthenticated by design, so no credentials are required.
 *
 * @example
 * ```ts
 * import { PepperXClient } from '@pepperx/sdk';
 *
 * const client = new PepperXClient('http://localhost:8000');
 * await client.createContainer('photos');
 * await client.writeObject('photos', '2026/07/cat.jpg', bytes, { labels: ['animal'] });
 * await client.hashSet('app', 'session:42', { user: 'ada', visits: 1 });
 * ```
 */

export { PepperXClient, isEnvelope } from './client.js';
export type { ObjectPayload, PepperXClientOptions, WriteValueOptions } from './client.js';
export { PepperXDataTypeClient } from './datatypes.js';
export type { TimeSeriesCreateOptions, TimeSeriesRangeOptions, VectorMatch } from './datatypes.js';
export {
  CommandError,
  CommandNotAllowedError,
  DataLossConfirmationRequiredError,
  InsufficientStorageError,
  InvalidValueEnvelopeError,
  NotSupportedInModeError,
  PepperXError,
  createPepperXError,
  parseJsonPath,
} from './errors.js';
export {
  EMPTY_KEY_MESSAGE,
  assertTextKey,
  formatKey,
  isEmptyKey,
  isKeyBytes,
  isTextKey,
  keyBytesToText,
  keyOf,
  keyToBytes,
  keyToQuery,
  keyToWire,
  quoteBytes,
  readKey,
} from './keys.js';
export type { KeyFields, ObjectKey } from './keys.js';
export { PepperXWebsocketClient } from './websocket.js';
export type {
  NotificationListener,
  OverflowListener,
  PepperXWebsocketClientOptions,
  WebSocketLike,
} from './websocket.js';
export {
  BloomFilterValue,
  CommandReply,
  CountMinSketchValue,
  CuckooFilterValue,
  HashValue,
  JsonValue,
  ListValue,
  SearchIndexAttribute,
  SearchIndexInfo,
  SetValue,
  SketchValue,
  SortedSetValue,
  StreamEntry,
  StreamValue,
  TDigestValue,
  TimeSeriesValue,
  TopKValue,
  VALUE_ENVELOPE_CONTENT_TYPE,
  VALUE_TYPES,
  ValueEnvelope,
  VectorSetValue,
  base64ToBytes,
  bytesToBase64,
  commandToWire,
  parseValueEnvelope,
  transactionFromWire,
  transactionToWire,
} from './values.js';
export type {
  AnyValueEnvelope,
  CommandArgument,
  CommandRequest,
  JsonData,
  SortedSetEntry,
  StreamGroup,
  TimeSeriesRule,
  TimeSeriesSample,
  TransactionRequest,
  TransactionResult,
  TransactionWatch,
  ValueEncoding,
  ValueEnvelopeInit,
  ValuePaging,
  ValueReadResult,
  ValueType,
  ValueTypeMap,
  VectorElement,
} from './values.js';
export type {
  ApiError,
  Backup,
  BackupCreateRequest,
  BackupRestoreRequest,
  BackupRestoreResult,
  BackupState,
  BackupStatistics,
  Container,
  ContainerStatistics,
  CreateContainerOptions,
  EnumerationOrder,
  EnumerationQuery,
  EnumerationResult,
  ExpiryCondition,
  HealthInfo,
  MemoryContainerUsage,
  MemorySettings,
  MemoryStatistics,
  MemoryUpdateRequest,
  Node,
  ObjectEvent,
  ObjectEventFilter,
  ObjectEventType,
  ObjectExpiryResult,
  ObjectMetadata,
  ObjectNotification,
  ObjectReadResult,
  ObjectWriteResult,
  OverflowNotification,
  ProtocolSettings,
  RespDataTypeSettings,
  ServerMode,
  ServerSettings,
  SettingsUpdateRequest,
  SnapshotStatistics,
  Statistics,
  StructuredValueSettings,
  TopKeyEntry,
  TopKeysResponse,
  UpdateExpiryOptions,
  UpdateMetadataOptions,
  WriteObjectOptions,
} from './types.js';
