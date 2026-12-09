/**
 * The data plane client (W16.6): PepperX's REST paths, sent to Warden's REST port with the session token and the
 * active tenant, and Warden's camelCase refusals read like PepperX's PascalCase errors.
 */

import { afterEach, describe, expect, it, vi } from 'vitest';

import WardenDataClient from '../api/dataPlaneClient.js';
import { UNAUTHORIZED_EVENT } from '../api/transport.js';

const DATA = 'http://127.0.0.1:8000';

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

afterEach(() => vi.unstubAllGlobals());

describe('WardenDataClient', () => {
  it('adds the bearer token and the tenant to PepperX calls', async () => {
    const fetchMock = vi.fn(async () => reply(200, { Objects: [], TotalRecords: 0 }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new WardenDataClient(`${DATA}/`, { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    await client.enumerateContainers({});
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe(`${DATA}/v1.0/containers/enumerate`);
    expect(init.headers.Authorization).toBe('Bearer tok');
    expect(init.headers['x-tenant-guid']).toBe('ten_acme');
  });

  it("reads Warden's camelCase refusal and ends the session on 401", async () => {
    vi.stubGlobal('fetch', vi.fn(async () => reply(401, { error: 'AuthenticationFailed', message: 'The token has expired.' })));
    const listener = vi.fn();
    window.addEventListener(UNAUTHORIZED_EVENT, listener);
    const client = new WardenDataClient(DATA, { getToken: () => 'tok' });
    const error = await client.serverInfo().catch((caught) => caught);
    window.removeEventListener(UNAUTHORIZED_EVENT, listener);
    expect(error.status).toBe(401);
    expect(error.errorType).toBe('AuthenticationFailed');
    expect(error.message).toBe('The token has expired.');
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it("keeps PepperX's own errors as they are", async () => {
    vi.stubGlobal('fetch', vi.fn(async () => reply(409, { Error: 'NotSupportedInMode', Message: 'Backups are not available in Memory mode.' })));
    const error = await new WardenDataClient(DATA, { getToken: () => 'tok' }).serverInfo().catch((caught) => caught);
    expect(error.errorType).toBe('NotSupportedInMode');
    expect(error.message).toBe('Backups are not available in Memory mode.');
  });
});
