/**
 * Unit tests for error classification: PepperX's own codes, PepperX.Warden's codes, and the status fallback for
 * codes the SDK does not know, over REST and WebSockets. No node is needed.
 */

import WebSocket, { WebSocketServer } from 'ws';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import {
  CommandError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  WARDEN_ERROR_TYPES,
  classifyError,
  createPepperXError,
  errorTypeForStatus,
  type WebSocketLike,
} from '../src/index.js';

/** A fetch that answers every request with one status and body. */
function answer(status: number, body: string): typeof fetch {
  return (async () => new Response(body, { status, headers: { 'Content-Type': 'application/json' } })) as typeof fetch;
}

async function restError(status: number, body: string): Promise<PepperXError> {
  const client = new PepperXClient('http://127.0.0.1:8000', { fetch: answer(status, body) });
  const error = await client.enumerateContainers().catch((e: unknown) => e);
  expect(error).toBeInstanceOf(PepperXError);
  return error as PepperXError;
}

describe('classifyError', () => {
  it('keeps PepperX classifications', () => {
    expect(classifyError('CommandError', 400)).toBe('CommandError');
    expect(classifyError('NotSupportedInMode', 409)).toBe('NotSupportedInMode');
    expect(classifyError('InternalError', 500)).toBe('InternalError');
    expect(classifyError('NotAuthorized', 401)).toBe('NotAuthorized');
  });

  it("maps Warden's codes", () => {
    const cases: Array<[string, number, string]> = [
      ['AuthenticationFailed', 401, 'NotAuthorized'],
      ['Unauthorized', 401, 'NotAuthorized'],
      ['AuthorizationDenied', 403, 'Forbidden'],
      ['AuthorizationDenied', 401, 'NotAuthorized'],
      ['AuthorizationFailed', 403, 'Forbidden'],
      ['TenantRequired', 400, 'BadRequest'],
      ['TenantConflict', 400, 'BadRequest'],
      ['ConfirmationRequired', 400, 'BadRequest'],
      ['TooManyContainers', 400, 'BadRequest'],
      ['LengthRequired', 411, 'BadRequest'],
      ['UpgradeRequired', 426, 'BadRequest'],
      ['BackendContainerNotFound', 404, 'NotFound'],
      ['Protected', 409, 'Conflict'],
      ['BuiltIn', 409, 'Conflict'],
      ['TenantHasContainers', 409, 'Conflict'],
      ['IndexInUse', 409, 'Conflict'],
      ['PayloadTooLarge', 413, 'TooLarge'],
      ['TenantNukeIncomplete', 503, 'InternalError'],
      ['BackendUnavailable', 503, 'InternalError'],
      ['BadGateway', 502, 'InternalError'],
    ];
    for (const [code, status, expected] of cases) expect(classifyError(code, status), code).toBe(expected);
    expect(Object.keys(WARDEN_ERROR_TYPES)).toContain('AuthenticationFailed');
  });

  it('falls back to the status for a missing or unknown code', () => {
    const statuses = [400, 401, 403, 404, 409, 413, 429, 501, 500, 503, 418];
    expect(statuses.map((s) => classifyError('SomethingNew', s))).toEqual([
      'BadRequest',
      'NotAuthorized',
      'Forbidden',
      'NotFound',
      'Conflict',
      'TooLarge',
      'TooManyRequests',
      'NotImplemented',
      'InternalError',
      'InternalError',
      'InternalError',
    ]);
    expect(classifyError(null, 401)).toBe('NotAuthorized');
    expect(classifyError(undefined, 404)).toBe('NotFound');
    expect(classifyError('', 403)).toBe('Forbidden');
    expect(statuses.map(errorTypeForStatus)).toEqual(statuses.map((s) => classifyError(null, s)));
  });

  it('builds the error through createPepperXError', () => {
    const error = createPepperXError('AuthenticationFailed', 401, 'Authentication failed.');
    expect(error.errorType).toBe('NotAuthorized');
    expect(error.statusCode).toBe(401);
    expect(createPepperXError('CommandError', 400, 'WRONGTYPE x')).toBeInstanceOf(CommandError);
  });
});

describe('REST errors', () => {
  it("classifies Warden's camelCase errors", async () => {
    const bad = await restError(401, '{"error":"AuthenticationFailed","message":"Authentication failed.","requestId":"r1"}');
    expect([bad.errorType, bad.statusCode, bad.message]).toEqual(['NotAuthorized', 401, 'Authentication failed.']);
    const denied = await restError(403, '{"error":"AuthorizationDenied","message":"The request is not permitted."}');
    expect(denied.errorType).toBe('Forbidden');
    const anonymous = await restError(401, '{"error":"AuthorizationDenied","message":"The request is not permitted."}');
    expect(anonymous.errorType).toBe('NotAuthorized');
    const tenant = await restError(400, '{"error":"TenantRequired","message":"Name the tenant."}');
    expect(tenant.errorType).toBe('BadRequest');
  });

  it("keeps PepperX's PascalCase errors and falls back to the status", async () => {
    const mode = await restError(409, '{"Error":"NotSupportedInMode","Message":"No backups in Memory mode."}');
    expect(mode.errorType).toBe('NotSupportedInMode');
    expect((await restError(403, '{"error":"SomethingNew","message":"x"}')).errorType).toBe('Forbidden');
    expect((await restError(401, '')).errorType).toBe('NotAuthorized');
    expect((await restError(429, 'not json')).errorType).toBe('TooManyRequests');
    expect((await restError(500, '')).errorType).toBe('InternalError');
  });
});

describe('WebSocket errors', () => {
  let server: WebSocketServer;
  let url: string;

  beforeAll(async () => {
    server = new WebSocketServer({ host: '127.0.0.1', port: 0 });
    await new Promise<void>((resolve) => server.once('listening', () => resolve()));
    const address = server.address();
    url = `ws://127.0.0.1:${typeof address === 'object' && address ? address.port : 0}/`;
    // Every request is refused the way Warden refuses it: an error envelope with the request's ID.
    server.on('connection', (socket) => {
      socket.on('message', (data) => {
        const request = JSON.parse(String(data));
        const [code, status] = request.Container === 'anon' ? ['AuthorizationDenied', 401] : request.Container === 'new' ? ['SomethingNew', 404] : ['AuthorizationDenied', 403];
        socket.send(
          JSON.stringify({
            RequestId: request.RequestId,
            Type: 'Response',
            Success: false,
            StatusCode: status,
            Error: { Error: code, Message: 'The request is not permitted.', StatusCode: status },
          }),
        );
      });
    });
  });

  afterAll(async () => {
    await new Promise<void>((resolve) => server.close(() => resolve()));
  });

  it("classifies Warden's error envelopes", async () => {
    const ws = new PepperXWebsocketClient(url, { WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike, timeoutMs: 5000 });
    await ws.connect();
    try {
      const denied = await ws.readObjectMetadata('c', 'k').catch((e: unknown) => e);
      expect(denied).toBeInstanceOf(PepperXError);
      expect([(denied as PepperXError).errorType, (denied as PepperXError).statusCode]).toEqual(['Forbidden', 403]);
      const anonymous = (await ws.readObjectMetadata('anon', 'k').catch((e: unknown) => e)) as PepperXError;
      expect(anonymous.errorType).toBe('NotAuthorized');
      const unknown = (await ws.deleteContainer('new').catch((e: unknown) => e)) as PepperXError;
      expect([unknown.errorType, unknown.statusCode]).toEqual(['NotFound', 404]);
    } finally {
      await ws.close();
    }
  });
});
