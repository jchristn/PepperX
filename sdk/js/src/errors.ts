import type { ApiError } from './types.js';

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
];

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

/** Restarting a Memory-mode node discards its data; repeat with `confirmDataLoss`. */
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
}

/** The command is not allowed on the command interface (blocking, pub/sub, connection, and so on). */
export class CommandNotAllowedError extends PepperXError {
  constructor(statusCode: number, message: string, body: string | null = null) {
    super('CommandNotAllowed', statusCode, message, body);
    this.name = 'CommandNotAllowedError';
  }
}

/** Extract the JSON path from a message ending in `(at $.x.y)`, or null. */
export function parseJsonPath(message: string): string | null {
  const match = /\(at (\$[^)]*)\)\s*$/.exec(message ?? '');
  return match ? match[1] : null;
}

/**
 * Build the error for a server classification, choosing the subclass for the new error types.
 * Unknown classifications fall back to `InternalError`.
 */
export function createPepperXError(
  errorType: string | null | undefined,
  statusCode: number,
  message: string,
  body: string | null = null,
): PepperXError {
  const type = (errorType && KNOWN_ERRORS.includes(errorType) ? errorType : 'InternalError') as ApiError;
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
    default:
      return new PepperXError(type, statusCode, message, body);
  }
}
