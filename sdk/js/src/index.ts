/**
 * PepperX client SDK.
 *
 * A typed TypeScript client for PepperX, a high-performance key-value store with rich metadata and
 * native Redis data types. PepperX is unauthenticated by design, so a bare node needs no credentials; pass `auth`
 * to reach it through PepperX.Warden.
 *
 * @example
 * ```ts
 * import { PepperXClient } from '@joelchristner/pepperx-sdk';
 *
 * const client = new PepperXClient('http://localhost:8000');
 * await client.createContainer('photos');
 * await client.writeObject('photos', '2026/07/cat.jpg', bytes, { labels: ['animal'] });
 * await client.hashSet('app', 'session:42', { user: 'ada', visits: 1 });
 * ```
 */

export {
  EMPTY_SHA256,
  PepperXAuthenticator,
  UNSIGNED_PAYLOAD,
  bodySha256,
  canonicalForUrl,
  canonicalString,
  formatSigningDate,
  hostWithoutPort,
  newNonce,
  parseSigningQuery,
  rfc3986,
  sha256Hex,
  signCanonical,
  signatureHeaders,
} from './auth.js';
export type { PepperXAuthMode, PepperXAuthOptions, SignatureInput, TokenDetails, TokenPermission, TokenResult } from './auth.js';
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

// Analytics (M25)
export {
  analyticsParams,
  analyticsPath,
  analyticsWebsocketBody,
  toAnalyticsBreakdown,
  toAnalyticsCatalog,
  toAnalyticsGauges,
  toAnalyticsHistogram,
  toAnalyticsLive,
  toAnalyticsReset,
  toAnalyticsSeries,
  toAnalyticsSettings,
  toAnalyticsSlowRequests,
  toAnalyticsTopKeys,
} from './analytics.js';
export type {
  AnalyticsBreakdownResponse,
  AnalyticsBreakdownRow,
  AnalyticsCapacityNow,
  AnalyticsCapacityProjection,
  AnalyticsCatalog,
  AnalyticsClientGroup,
  AnalyticsConnectionCount,
  AnalyticsGauge,
  AnalyticsGaugePoint,
  AnalyticsGaugeResponse,
  AnalyticsGaugeSeries,
  AnalyticsGroupBy,
  AnalyticsHistogramBin,
  AnalyticsHistogramMeasure,
  AnalyticsHistogramResponse,
  AnalyticsKeyFields,
  AnalyticsLatencyMeasure,
  AnalyticsLatencyStats,
  AnalyticsLiveResponse,
  AnalyticsMetric,
  AnalyticsNodeStatus,
  AnalyticsOperationCount,
  AnalyticsOrderBy,
  AnalyticsPoint,
  AnalyticsProtocol,
  AnalyticsQuery,
  AnalyticsRange,
  AnalyticsRequest,
  AnalyticsResetResult,
  AnalyticsResolution,
  AnalyticsSeries,
  AnalyticsSeriesResponse,
  AnalyticsSettings,
  AnalyticsSettingsUpdate,
  AnalyticsSlowRequest,
  AnalyticsSlowRequestPage,
  AnalyticsStatusClass,
  AnalyticsSummary,
  AnalyticsTierInfo,
  AnalyticsTopKey,
  AnalyticsTopKeysResponse,
  AnalyticsUploadInfo,
  AnalyticsView,
  AnalyticsWindow,
} from './analytics.js';
