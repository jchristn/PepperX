import { toCloneRecord } from './mappers.js';
import type { FailureDomainLevel } from './storage.js';
import type { ApiError, CloneRecord, InvalidKeyReason } from './types.js';

const KNOWN_ERRORS: readonly string[] = [
  'BadRequest',
  'NotFound',
  'Conflict',
  'NotEmpty',
  'TooLarge',
  'Deleting',
  'NotImplemented',
  'InternalError',
  'InsufficientStorage',
  'NotSupportedInMode',
  'DataLossConfirmationRequired',
  'InvalidValueEnvelope',
  'CommandError',
  'CommandNotAllowed',
  'NotAuthorized',
  'Forbidden',
  'TooManyRequests',
  'InvalidVersioningTransition',
  'NoSuchVersion',
  'MethodNotAllowed',
  'PreconditionFailed',
  'StorageUnavailable',
  'PolicyUnsatisfiable',
  'SnapshotNotFound',
  'SnapshotNotReady',
  'SnapshotLimitReached',
  'SnapshotsDisabled',
  'CloneInProgress',
  'CloneFailed',
  'CaptureTimeout',
  'ClusterUpgradeRequired',
  'InvalidKey',
  'AlreadyExists',
  'NotADirectory',
  'IsADirectory',
  'NotAFile',
  'RenameCycle',
  'NameCaseConflict',
  'LockConflict',
  'ShareModeConflict',
  'TooManyLinks',
  'StaleObject',
  'WriteBufferFull',
];

/**
 * PepperX.Warden's error codes and the classification each one gets. Warden answers with these in `error`
 * (REST data port and management port) or `Error.Error` (WebSocket data port) when it refuses a request before it
 * reaches a node; codes PepperX shares (`BadRequest`, `NotFound`, `Conflict`, `Forbidden`, `NotAuthorized`,
 * `TooManyRequests`, `InternalError`) are classified as themselves. `AuthorizationDenied` and `AuthorizationFailed`
 * are `NotAuthorized` when the status is 401 (a request with no credentials) and `Forbidden` otherwise.
 */
export const WARDEN_ERROR_TYPES: Readonly<Record<string, ApiError>> = Object.freeze({
  AuthenticationFailed: 'NotAuthorized',
  Unauthorized: 'NotAuthorized',
  AuthorizationDenied: 'Forbidden',
  AuthorizationFailed: 'Forbidden',
  ConfirmationRequired: 'BadRequest',
  InvalidSettings: 'BadRequest',
  InvalidName: 'BadRequest',
  ReservedName: 'BadRequest',
  IndexOutOfRange: 'BadRequest',
  TenantRequired: 'BadRequest',
  TenantConflict: 'BadRequest',
  TooManyContainers: 'BadRequest',
  LengthRequired: 'BadRequest',
  UpgradeRequired: 'BadRequest',
  BackendContainerNotFound: 'NotFound',
  Protected: 'Conflict',
  BuiltIn: 'Conflict',
  TenantHasContainers: 'Conflict',
  IndexInUse: 'Conflict',
  PayloadTooLarge: 'TooLarge',
  TenantNukeIncomplete: 'InternalError',
  BackendUnavailable: 'InternalError',
  Unavailable: 'InternalError',
  BadGateway: 'InternalError',
  Cancelled: 'InternalError',
});

/** The classification for an HTTP status alone, used when an error carries no code the SDK knows. */
export function errorTypeForStatus(statusCode: number): ApiError {
  switch (statusCode) {
    case 400:
      return 'BadRequest';
    case 401:
      return 'NotAuthorized';
    case 403:
      return 'Forbidden';
    case 404:
      return 'NotFound';
    case 405:
      return 'MethodNotAllowed';
    case 409:
      return 'Conflict';
    case 412:
      return 'PreconditionFailed';
    case 413:
      return 'TooLarge';
    case 429:
      return 'TooManyRequests';
    case 501:
      return 'NotImplemented';
    default:
      return 'InternalError';
  }
}

/**
 * Classify an error from its code and HTTP status: a PepperX classification is kept, a Warden code is mapped with
 * {@link WARDEN_ERROR_TYPES}, and a missing or unknown code falls back to {@link errorTypeForStatus}.
 */
export function classifyError(code: string | null | undefined, statusCode: number): ApiError {
  if (code && KNOWN_ERRORS.includes(code)) return code as ApiError;
  if (code && Object.prototype.hasOwnProperty.call(WARDEN_ERROR_TYPES, code)) {
    const type = WARDEN_ERROR_TYPES[code];
    return type === 'Forbidden' && statusCode === 401 ? 'NotAuthorized' : type;
  }
  return errorTypeForStatus(statusCode);
}

/**
 * Thrown when a PepperX server returns an error response.
 *
 * Carries the server's typed classification and status code so callers can branch on values rather
 * than parsing message text. Errors with their own meaning are thrown as subclasses (for example
 * {@link CommandError}); {@link createPepperXError} picks the class.
 */
export class PepperXError extends Error {
  /** Machine-readable error classification reported by the server. */
  readonly errorType: ApiError;

  /** HTTP status code reported by the server. */
  readonly statusCode: number;

  /** Raw response body, when available. */
  readonly body: string | null;

  /**
   * @param errorType Error classification.
   * @param statusCode HTTP status code.
   * @param message Human-readable message.
   * @param body Raw response body, when available.
   */
  constructor(errorType: ApiError, statusCode: number, message: string, body: string | null = null) {
    super(message);
    this.name = 'PepperXError';
    this.errorType = errorType;
    this.statusCode = statusCode;
    this.body = body;
  }
}

/** Memory mode: the write needs more memory than the limit allows and nothing can be evicted (507). */
export class InsufficientStorageError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('InsufficientStorage', statusCode, message, body);
    this.name = 'InsufficientStorageError';
  }
}

/**
 * The operation is not available in the node's mode (409): backups or rehydrate in Memory mode, or
 * changing memory settings (`PUT /v1.0/admin/memory`) on a Durable node. Reading memory statistics
 * or top keys on a Durable node does not throw; the reply has `applicable` false.
 */
export class NotSupportedInModeError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('NotSupportedInMode', statusCode, message, body);
    this.name = 'NotSupportedInModeError';
  }
}

/**
 * The call would lose data and was not confirmed (409): restarting a Memory-mode node or retiring a storage node or
 * volume needs `confirmDataLoss`, and purging files needs `confirm`. Nothing was done.
 */
export class DataLossConfirmationRequiredError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('DataLossConfirmationRequired', statusCode, message, body);
    this.name = 'DataLossConfirmationRequiredError';
  }
}

/** A value envelope was malformed. `jsonPath` names the offending element, when reported. */
export class InvalidValueEnvelopeError extends PepperXError {
  /** JSON path of the problem, for example `$.Value[0].Score`, or null. */
  readonly jsonPath: string | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('InvalidValueEnvelope', statusCode, message, body);
    this.name = 'InvalidValueEnvelopeError';
    this.jsonPath = parseJsonPath(message);
  }
}

/** A command returned a Redis error. `redisMessage` is the Redis text verbatim. */
export class CommandError extends PepperXError {
  /** The Redis error text, for example `WRONGTYPE Operation against a key holding the wrong kind of value`. */
  readonly redisMessage: string;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('CommandError', statusCode, message, body);
    this.name = 'CommandError';
    this.redisMessage = message;
  }

  /** The Redis error code: the first word of the message, for example `WRONGTYPE` or `ERR`. */
  get errorCode(): string {
    return this.message.split(' ', 1)[0];
  }

  /** Whether the node does not know the script of an `EVALSHA`, so nothing ran and the source must be sent. */
  get isNoScript(): boolean {
    return this.message.startsWith('NOSCRIPT No matching script');
  }
}

/**
 * The command is not allowed on the command interface: blocking, pub/sub, connection, server, and transaction-control
 * commands, `SCRIPT`, and `FUNCTION` run only over RESP. Scripts and functions are refused unless the node's setting
 * `Resp.Scripting.AllowOnCommandInterface` is on.
 */
export class CommandNotAllowedError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('CommandNotAllowed', statusCode, message, body);
    this.name = 'CommandNotAllowedError';
  }
}

/** A versioned container cannot return to `Unversioned`; it can only be `Enabled` or `Suspended` (400). */
export class InvalidVersioningTransitionError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('InvalidVersioningTransition', statusCode, message, body);
    this.name = 'InvalidVersioningTransitionError';
  }
}

/** The key has no version with the requested version ID (404). */
export class NoSuchVersionError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('NoSuchVersion', statusCode, message, body);
    this.name = 'NoSuchVersionError';
  }
}

/**
 * The version ID names a delete marker, which has no content to read or restore (405). Over REST the response also
 * carries `x-pepperx-delete-marker: true`.
 */
export class MethodNotAllowedError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('MethodNotAllowed', statusCode, message, body);
    this.name = 'MethodNotAllowedError';
  }
}

/**
 * A condition did not hold (412 `PreconditionFailed`): a conditional write's `ifMatch` or `ifNoneMatch`, or a
 * conditional read's `ifMatch` or `ifUnmodifiedSince`. Nothing was written.
 */
export class PreconditionFailedError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('PreconditionFailed', statusCode, message, body);
    this.name = 'PreconditionFailedError';
  }
}

/**
 * A conditional write (`ifMatch` or `ifNoneMatch`) lost a race (409 `Conflict`): its condition held when checked, but
 * another write or delete of the key committed before it did, so nothing was written. Read the key again and retry.
 * A 409 on an unconditional or `noOverwrite` write stays a plain `Conflict` {@link PepperXError}.
 */
export class ConditionalWriteConflictError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('Conflict', statusCode, message, body);
    this.name = 'ConditionalWriteConflictError';
  }
}

/**
 * Too few storage nodes answer to write, or to read, an object now (503). Retrying may work; `storageHealth()` says what
 * is wrong.
 */
export class StorageUnavailableError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('StorageUnavailable', statusCode, message, body);
    this.name = 'StorageUnavailableError';
  }
}

/**
 * The storage nodes that exist cannot hold a protection policy (409). Retrying does not help: add storage nodes, or
 * change the policy. The numbers come from the `Context` of the error and are null when the server sent none.
 */
export class PolicyUnsatisfiableError extends PepperXError {
  /** Name of the policy, or null. */
  readonly policyName: string | null;
  /** What two shards of an extent must not share, or null. */
  readonly failureDomainLevel: FailureDomainLevel | null;
  /** Zones, racks, or hosts that the policy needs, or null. */
  readonly requiredDomains: number | null;
  /** Zones, racks, or hosts that there are, or null. */
  readonly availableDomains: number | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('PolicyUnsatisfiable', statusCode, message, body);
    this.name = 'PolicyUnsatisfiableError';
    let context: Record<string, any> = {};
    try {
      context = (body ? JSON.parse(body)?.Context : null) ?? {};
    } catch {
      // The body is not a typed error; the message is all there is.
    }
    this.policyName = context.PolicyName ?? null;
    this.failureDomainLevel = context.FailureDomainLevel ?? null;
    this.requiredDomains = context.RequiredDomains ?? null;
    this.availableDomains = context.AvailableDomains ?? null;
  }
}

/**
 * A clone's copy ended `Failed` (`CloneFailed`): thrown by `waitForClone`, or when the server answers a clone with
 * `wait: true` with 409 `CloneFailed`. The clone container holds a partial copy; delete it and clone again. `clone` is
 * the record (from the error's `Context.Clone` for a server error), or null when the server sent none.
 */
export class CloneFailedError extends PepperXError {
  /** The clone record, or null. */
  readonly clone: CloneRecord | null;

  constructor(statusCode: number, message: string, body: string | null = null, clone: CloneRecord | null = null) {
    super('CloneFailed', statusCode, message, body);
    this.name = 'CloneFailedError';
    if (clone == null) {
      try {
        const wire = body ? JSON.parse(body)?.Context?.Clone : null;
        if (wire && typeof wire === 'object') clone = toCloneRecord(wire);
      } catch {
        // The body is not a typed error; the message is all there is.
      }
    }
    this.clone = clone;
  }

  /** Why the copy failed, from the record, or null. */
  get cloneError(): string | null {
    return this.clone?.error ?? null;
  }

  /** The error for a clone record read in state `Failed`. */
  static fromRecord(clone: CloneRecord): CloneFailedError {
    const message =
      `The copy into clone '${clone.containerName}' failed` +
      (clone.error ? `: ${clone.error.replace(/\.+$/, '')}` : '') +
      '. The container holds a partial copy; delete it and clone again.';
    return new CloneFailedError(409, message, null, clone);
  }
}

/**
 * The key cannot be a file path (400 `InvalidKey`): an empty part, a leading `/`, a `.` or `..` part, a NUL byte, a part
 * over 255 bytes, a folder that is a file, or content under a key ending in `/`. Every protocol refuses such a key at
 * write. `key`, `reason`, and `part` come from the `Context` of the error and are null when the server sent none.
 */
export class InvalidKeyError extends PepperXError {
  /** The key that was refused, or null. */
  readonly key: string | null;
  /** Why the key cannot be a file path, as the server sent it, or null. */
  readonly reason: InvalidKeyReason | null;
  /** The part of the key at fault, or null. Empty for an empty part. */
  readonly part: string | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('InvalidKey', statusCode, message, body);
    this.name = 'InvalidKeyError';
    let context: Record<string, any> = {};
    try {
      const parsed = body ? JSON.parse(body) : null;
      const found = parsed && typeof parsed === 'object' ? (parsed.Context ?? parsed.context) : null;
      if (found && typeof found === 'object') context = found;
    } catch {
      // The body is not a typed error; the message is all there is.
    }
    const text = (value: unknown): string | null => (typeof value === 'string' ? value : null);
    this.key = text(context.Key ?? context.key);
    this.reason = text(context.Reason ?? context.reason) as InvalidKeyReason | null;
    this.part = text(context.Part ?? context.part);
  }
}

/** The name already exists in its folder (409). Choose another name, or rename with `replace` to rename over it. */
export class AlreadyExistsError extends PepperXError {
  /** Object ID of the existing entry, from `Context.ObjectId` of a filesystem error, or null. */
  readonly objectId: number | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('AlreadyExists', statusCode, message, body);
    this.name = 'AlreadyExistsError';
    const id = errorContext(body).ObjectId;
    this.objectId = typeof id === 'number' ? id : null;
  }
}

/** A path goes through a file as if it were a folder (409): nothing can be inside a file. */
export class NotADirectoryError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('NotADirectory', statusCode, message, body);
    this.name = 'NotADirectoryError';
  }
}

/** The path is a folder where a file was expected (409). Read and write files; list a folder's entries instead. */
export class IsADirectoryError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('IsADirectory', statusCode, message, body);
    this.name = 'IsADirectoryError';
  }
}

/**
 * The path is a structured value or a link where a file was expected (409). Change a structured value over RESP or the
 * value routes; resolve a link first.
 */
export class NotAFileError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('NotAFile', statusCode, message, body);
    this.name = 'NotAFileError';
  }
}

/** A folder cannot move into itself or one of its descendants (409). */
export class RenameCycleError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('RenameCycle', statusCode, message, body);
    this.name = 'RenameCycleError';
  }
}

/**
 * A case-insensitive container already holds a name that differs only in case (409). The container treats both as the
 * same name; choose another.
 */
export class NameCaseConflictError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('NameCaseConflict', statusCode, message, body);
    this.name = 'NameCaseConflictError';
  }
}

/**
 * The object ID no longer names anything in the container (404 `StaleObject`): the object was removed. Resolve the path
 * again. `objectId` comes from the error's `Context`.
 */
export class StaleObjectError extends PepperXError {
  /** The object ID that names nothing, or null. */
  readonly objectId: number | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('StaleObject', statusCode, message, body);
    this.name = 'StaleObjectError';
    const id = errorContext(body).ObjectId;
    this.objectId = typeof id === 'number' ? id : null;
  }
}

/**
 * A file client holds a byte-range lock that conflicts with the request (409). Retry after the lock is released.
 * `holder` is the lock from the error's `Context.Holder` as the server sent it (`ClientId`, `Owner`, `Offset`, `Length`,
 * ...), or null.
 */
export class LockConflictError extends PepperXError {
  /** The conflicting lock, as sent (PascalCase), or null. */
  readonly holder: Record<string, unknown> | null;

  constructor(statusCode: number, message: string, body: string | null = null) {
    super('LockConflict', statusCode, message, body);
    this.name = 'LockConflictError';
    const holder = errorContext(body).Holder;
    this.holder = holder && typeof holder === 'object' ? (holder as Record<string, unknown>) : null;
  }
}

/** A file client holds the name open and does not allow the access asked for (409). Retry after it is closed. */
export class ShareModeConflictError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('ShareModeConflict', statusCode, message, body);
    this.name = 'ShareModeConflictError';
  }
}

/** The file already has as many names as `Files.MaxLinkCount` allows (409). */
export class TooManyLinksError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('TooManyLinks', statusCode, message, body);
    this.name = 'TooManyLinksError';
  }
}

/**
 * The controller's write-back buffer is full (503): writes are draining to storage. Retry after `retryAfter` seconds,
 * from the `Retry-After` header, else the error's `Context.RetryAfter`, else 1.
 */
export class WriteBufferFullError extends PepperXError {
  /** Seconds to wait before retrying. */
  readonly retryAfter: number;

  constructor(statusCode: number, message: string, body: string | null = null, retryAfter: number | null = null) {
    super('WriteBufferFull', statusCode, message, body);
    this.name = 'WriteBufferFullError';
    const fromContext = errorContext(body).RetryAfter;
    this.retryAfter = retryAfter ?? (typeof fromContext === 'number' ? fromContext : 1);
  }
}

/** The `Context` object of a typed error body (`Context` or `context`), or an empty object. */
export function errorContext(body: string | null | undefined): Record<string, any> {
  if (!body) return {};
  try {
    const parsed = JSON.parse(body);
    const found = parsed && typeof parsed === 'object' ? (parsed.Context ?? parsed.context) : null;
    return found && typeof found === 'object' ? found : {};
  } catch {
    return {};
  }
}

/** Seconds from a `Retry-After` header given in seconds, or null. */
export function parseRetryAfter(value: string | null | undefined): number | null {
  if (value == null || value.trim() === '') return null;
  const seconds = Number(value.trim());
  return Number.isFinite(seconds) && seconds >= 0 ? seconds : null;
}

/**
 * `waitForClone` gave up: the clone was still copying when the timeout passed. Only the wait ended; the copy keeps
 * running on the server. Wait again, or read progress with `readClone`.
 */
export class CloneWaitTimeoutError extends Error {
  /** The clone container waited for. */
  readonly container: string;
  /** The last clone record read. */
  readonly clone: CloneRecord;
  /** How long the wait lasted, in milliseconds. */
  readonly timeoutMs: number;

  constructor(container: string, clone: CloneRecord, timeoutMs: number) {
    super(
      `Clone '${container}' is still ${clone.state} (${clone.percentComplete}% complete) after ${timeoutMs} ms; ` +
        'the copy keeps running on the server.',
    );
    this.name = 'CloneWaitTimeoutError';
    this.container = container;
    this.clone = clone;
    this.timeoutMs = timeoutMs;
  }
}

/** Extract the JSON path from a message ending in `(at $.x.y)`, or null. */
export function parseJsonPath(message: string): string | null {
  const match = /\(at (\$[^)]*)\)\s*$/.exec(message ?? '');
  return match ? match[1] : null;
}

/**
 * Build the error for a server classification, choosing the subclass for the new error types. The code is
 * classified with {@link classifyError}: Warden's codes are mapped, and a missing or unknown code is classified by
 * the HTTP status. `retryAfter` is the `Retry-After` header in seconds, when the response had one.
 */
export function createPepperXError(
  errorType: string | null | undefined,
  statusCode: number,
  message: string,
  body: string | null = null,
  retryAfter: number | null = null,
): PepperXError {
  const type = classifyError(errorType, statusCode);
  switch (type) {
    case 'InsufficientStorage':
      return new InsufficientStorageError(statusCode, message, body);
    case 'NotSupportedInMode':
      return new NotSupportedInModeError(statusCode, message, body);
    case 'DataLossConfirmationRequired':
      return new DataLossConfirmationRequiredError(statusCode, message, body);
    case 'InvalidValueEnvelope':
      return new InvalidValueEnvelopeError(statusCode, message, body);
    case 'CommandError':
      return new CommandError(statusCode, message, body);
    case 'CommandNotAllowed':
      return new CommandNotAllowedError(statusCode, message, body);
    case 'InvalidVersioningTransition':
      return new InvalidVersioningTransitionError(statusCode, message, body);
    case 'NoSuchVersion':
      return new NoSuchVersionError(statusCode, message, body);
    case 'MethodNotAllowed':
      return new MethodNotAllowedError(statusCode, message, body);
    case 'PreconditionFailed':
      return new PreconditionFailedError(statusCode, message, body);
    case 'StorageUnavailable':
      return new StorageUnavailableError(statusCode, message, body);
    case 'PolicyUnsatisfiable':
      return new PolicyUnsatisfiableError(statusCode, message, body);
    case 'CloneFailed':
      return new CloneFailedError(statusCode, message, body);
    case 'InvalidKey':
      return new InvalidKeyError(statusCode, message, body);
    case 'AlreadyExists':
      return new AlreadyExistsError(statusCode, message, body);
    case 'NotADirectory':
      return new NotADirectoryError(statusCode, message, body);
    case 'IsADirectory':
      return new IsADirectoryError(statusCode, message, body);
    case 'NotAFile':
      return new NotAFileError(statusCode, message, body);
    case 'RenameCycle':
      return new RenameCycleError(statusCode, message, body);
    case 'NameCaseConflict':
      return new NameCaseConflictError(statusCode, message, body);
    case 'StaleObject':
      return new StaleObjectError(statusCode, message, body);
    case 'LockConflict':
      return new LockConflictError(statusCode, message, body);
    case 'ShareModeConflict':
      return new ShareModeConflictError(statusCode, message, body);
    case 'TooManyLinks':
      return new TooManyLinksError(statusCode, message, body);
    case 'WriteBufferFull':
      return new WriteBufferFullError(statusCode, message, body, retryAfter);
    default:
      return new PepperXError(type, statusCode, message, body);
  }
}
