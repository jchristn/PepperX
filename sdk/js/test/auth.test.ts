/**
 * Unit tests for the authentication options (W18.1): the cross-SDK signing vectors generated from Warden's own signer
 * (`sdk/fixtures/auth/signing-vectors.json`), the headers each mode sends, session issue and refresh, the token
 * helpers, and the WebSocket upgrade. No node is needed.
 */

import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  PepperXAuthenticator,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  UNSIGNED_PAYLOAD,
  canonicalForUrl,
  formatSigningDate,
  newNonce,
  sha256Hex,
  signCanonical,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';

const FIXTURE = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures', 'auth', 'signing-vectors.json');

interface Captured {
  method: string;
  url: URL;
  headers: Record<string, string>;
  body: Uint8Array;
}

/** A fetch that records requests and answers Warden's token routes and a few PepperX routes. */
class FakeWarden {
  readonly requests: Captured[] = [];
  lifetimeMs = 600000;
  capRefresh = false;
  rejectToken: string | null = null;
  private issued = 0;
  private lastExpiry = new Date();

  readonly fetch = async (input: any, init: RequestInit = {}): Promise<Response> => {
    const url = new URL(String(input));
    const headers: Record<string, string> = {};
    for (const [name, value] of Object.entries((init.headers as Record<string, string>) ?? {})) headers[name.toLowerCase()] = value;
    let body: Uint8Array = new Uint8Array(0);
    if (typeof init.body === 'string') body = new TextEncoder().encode(init.body);
    else if (init.body instanceof Uint8Array) body = init.body;
    this.requests.push({ method: init.method ?? 'GET', url, headers, body });

    const auth = headers['authorization'];
    const presented = auth?.startsWith('Bearer ') ? auth.slice(7) : headers['x-token'];
    if (presented && presented === this.rejectToken) return json(401, { error: 'NotAuthorized', message: 'Authentication failed.' });

    const path = url.pathname;
    const method = init.method ?? 'GET';
    if (path === '/v1.0/token' && method === 'POST') return this.issue(headers['x-tenant-guid'] ?? null, null);
    if (path === '/v1.0/token/refresh') return this.issue(null, this.capRefresh ? this.lastExpiry : null);
    if (path === '/v1.0/token' && method === 'DELETE') return new Response(null, { status: 204 });
    if (path === '/v1.0/token') return json(200, { valid: true });
    if (path === '/v1.0/token/details') {
      return json(200, { principalType: 'User', principalId: 'usr_1', tenantId: 'ten_1', expiresUtc: '2026-12-09T16:00:00' });
    }
    if (path === '/v1.0/whoami') {
      return json(200, {
        principalType: 'Credential',
        tenantId: 'ten_1',
        roles: ['reader'],
        permissions: [{ name: 'read', type: 'Allow', resourceTypes: ['Object'], operationTypes: ['Read'], scope: 'Tenant', role: 'reader' }],
      });
    }
    if (path.endsWith('/object')) return json(200, { Key: 'k', Version: 1 });
    if (path === '/v1.0/containers/enumerate') return json(200, { Objects: [], TotalRecords: 0 });
    return json(404, { Error: 'NotFound', Message: 'missing' });
  };

  last(path: string): Captured {
    for (let i = this.requests.length - 1; i >= 0; i--) if (this.requests[i].url.pathname === path) return this.requests[i];
    throw new Error('No request to ' + path);
  }

  count(method: string, path: string): number {
    return this.requests.filter((r) => r.method === method && r.url.pathname === path).length;
  }

  private issue(tenant: string | null, fixedExpiry: Date | null): Response {
    this.issued++;
    this.lastExpiry = fixedExpiry ?? new Date(Date.now() + this.lifetimeMs);
    return json(200, {
      token: 't' + this.issued,
      expiresUtc: this.lastExpiry.toISOString(),
      sessionId: 'ses_1',
      principalType: 'User',
      tenantId: tenant,
    });
  }
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

afterEach(() => {
  vi.useRealTimers();
});

describe('signing vectors', () => {
  const fixture = JSON.parse(readFileSync(FIXTURE, 'utf8'));

  it('has vectors', () => {
    expect(fixture.vectors.length).toBeGreaterThanOrEqual(10);
  });

  for (const v of fixture.vectors) {
    it(`matches Warden byte for byte: ${v.name}`, async () => {
      const sha = v.unsignedPayload ? UNSIGNED_PAYLOAD : await sha256Hex(v.body);
      expect(sha).toBe(v.expected.contentSha256);
      const canonical = canonicalForUrl(v.method, v.url, v.host, v.date, v.nonce, v.tenantId, sha);
      expect(canonical).toBe(v.expected.canonical);
      expect(await signCanonical(canonical, v.secretKey)).toBe(v.expected.signature);
    });
  }

  it('formats dates and nonces the way Warden accepts them', () => {
    expect(formatSigningDate(new Date(Date.UTC(2026, 11, 9, 15, 4, 5, 999)))).toBe('2026-12-09T15:04:05Z');
    expect(newNonce()).toMatch(/^[0-9a-f]{32}$/);
    expect(newNonce()).not.toBe(newNonce());
  });
});

describe('request headers', () => {
  it('sends no credentials by default (a bare PepperX node)', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch });
    await client.readContainer('orders');
    const sent = warden.last('/v1.0/containers/orders');
    for (const name of ['authorization', 'x-token', 'x-access-key', 'x-secret-key', 'x-signature', 'x-tenant-guid']) {
      expect(sent.headers[name]).toBeUndefined();
    }
    expect(client.authenticator).toBeNull();
    expect(new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch, auth: {} }).authenticator).toBeNull();
  });

  it('sends a fixed token as a bearer or in x-token', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch, auth: { token: 'tok_1', tenantId: 'ten_1' } });
    await client.readContainer('orders');
    let sent = warden.last('/v1.0/containers/orders');
    expect(sent.headers['authorization']).toBe('Bearer tok_1');
    expect(sent.headers['x-tenant-guid']).toBe('ten_1');

    const xToken = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch, auth: { token: 'tok_2', useXTokenHeader: true } });
    await xToken.readContainer('other');
    sent = warden.last('/v1.0/containers/other');
    expect(sent.headers['x-token']).toBe('tok_2');
    expect(sent.headers['authorization']).toBeUndefined();
    expect(sent.headers['x-tenant-guid']).toBeUndefined();
  });

  it('sends direct access keys', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', {
      fetch: warden.fetch,
      auth: { accessKey: 'ak_1', secretKey: 'sk_1', tenantId: 'ten_1' },
    });
    await client.readContainer('orders');
    const sent = warden.last('/v1.0/containers/orders');
    expect(sent.headers['x-access-key']).toBe('ak_1');
    expect(sent.headers['x-secret-key']).toBe('sk_1');
    expect(sent.headers['x-tenant-guid']).toBe('ten_1');
    expect(sent.headers['x-signature']).toBeUndefined();
  });

  it('signs requests the way Warden verifies them, bodies included', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://Pepper.Example:8000', {
      fetch: warden.fetch,
      auth: { mode: 'signedRequest', accessKey: 'ak_1', secretKey: 'sk_s3cret', tenantId: 'ten_1' },
    });
    await client.writeObject("my orders", "a/b c'✓", new TextEncoder().encode('hello world'));
    await client.enumerateContainers({ maxResults: 5 });
    await client.readContainer('orders');
    expect(warden.requests).toHaveLength(3);
    for (const sent of warden.requests) {
      const sha = sent.headers['x-content-sha256'];
      expect(sha).toBe(await sha256Hex(sent.body));
      const canonical = canonicalForUrl(sent.method, sent.url.pathname + sent.url.search, sent.url.host, sent.headers['x-date'], sent.headers['x-nonce'], sent.headers['x-tenant-guid'], sha);
      expect(sent.headers['x-signature']).toBe(await signCanonical(canonical, 'sk_s3cret'));
      expect(sent.headers['x-access-key']).toBe('ak_1');
      expect(sent.headers['x-secret-key']).toBeUndefined();
    }

    const unsigned = new PepperXClient('http://127.0.0.1:8000', {
      fetch: warden.fetch,
      auth: { accessKey: 'ak_1', secretKey: 'sk_s3cret', tenantId: 'ten_1', sign: true, signPayload: false },
    });
    await unsigned.writeObject('orders', 'k', new TextEncoder().encode('payload'));
    expect(warden.last('/v1.0/containers/orders/object').headers['x-content-sha256']).toBe(UNSIGNED_PAYLOAD);
  });

  it('refuses incomplete options', () => {
    expect(() => new PepperXClient('http://127.0.0.1:8000', { auth: { mode: 'signedRequest', accessKey: 'a', secretKey: 's' } })).toThrow();
    expect(() => new PepperXClient('http://127.0.0.1:8000', { auth: { mode: 'sessionToken' } })).toThrow();
  });
});

describe('sessions', () => {
  it('signs in once, refreshes before expiry, and signs in again when refresh cannot extend the session', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    const warden = new FakeWarden();
    warden.lifetimeMs = 3000;
    const client = new PepperXClient('http://127.0.0.1:8000', {
      fetch: warden.fetch,
      auth: { email: 'ada@example.com', password: 'pw', tenantId: 'ten_1' },
    });
    await Promise.all([client.readContainer('a'), client.readContainer('b')]);
    expect(warden.count('POST', '/v1.0/token')).toBe(1);
    const issue = warden.last('/v1.0/token');
    expect(issue.headers['x-email']).toBe('ada@example.com');
    expect(issue.headers['x-password']).toBe('pw');
    expect(issue.headers['x-tenant-guid']).toBe('ten_1');
    expect(warden.last('/v1.0/containers/b').headers['authorization']).toBe('Bearer t1');

    vi.advanceTimersByTime(1800);
    await client.readContainer('c');
    expect(warden.count('POST', '/v1.0/token/refresh')).toBe(1);
    expect(warden.last('/v1.0/token/refresh').headers['authorization']).toBe('Bearer t1');
    expect(warden.last('/v1.0/containers/c').headers['authorization']).toBe('Bearer t2');

    warden.capRefresh = true;
    vi.advanceTimersByTime(1800);
    await client.readContainer('d');
    expect(warden.count('POST', '/v1.0/token/refresh')).toBe(2);
    expect(warden.count('POST', '/v1.0/token')).toBe(2);
    expect(warden.last('/v1.0/containers/d').headers['authorization']).toBe('Bearer t4');
  });

  it('drops a rejected token, signs in again, and logs out', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', {
      fetch: warden.fetch,
      auth: { accessKey: 'ak_1', secretKey: 'sk_1', exchange: true },
    });
    expect(client.authenticator?.mode).toBe('sessionToken');
    await client.readContainer('a');
    expect(warden.last('/v1.0/token').headers['x-access-key']).toBe('ak_1');
    warden.rejectToken = 't1';
    await expect(client.readContainer('b')).rejects.toMatchObject({ statusCode: 401, errorType: 'NotAuthorized' });
    await client.readContainer('c');
    expect(warden.count('POST', '/v1.0/token')).toBe(2);
    expect(warden.last('/v1.0/containers/c').headers['authorization']).toBe('Bearer t2');
    await client.logout();
    expect(warden.count('DELETE', '/v1.0/token')).toBe(1);
    expect(client.authenticator?.token).toBeNull();
  });

  it('refreshes a seeded session without credentials', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', {
      fetch: warden.fetch,
      auth: { token: 'seed', tokenExpiresUtc: new Date(Date.now() + 5000), refreshBeforeExpiryMs: 30000 },
    });
    await client.readContainer('a');
    expect(warden.last('/v1.0/token/refresh').headers['authorization']).toBe('Bearer seed');
    expect(warden.last('/v1.0/containers/a').headers['authorization']).toBe('Bearer t1');
  });
});

describe('token helpers', () => {
  it('call the token routes', async () => {
    const warden = new FakeWarden();
    const client = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch });
    const issued = await client.issueToken('root@example.com', 'pw');
    expect(issued.token).toBe('t1');
    expect(issued.expiresUtc).toBeInstanceOf(Date);
    expect(warden.last('/v1.0/token').headers['x-tenant-guid']).toBeUndefined();
    expect((await client.issueCredentialToken('ak', 'sk', 'ten_1')).tenantId).toBe('ten_1');
    expect((await client.refreshToken('t1')).token).toBe('t3');
    expect(await client.validateToken('t3')).toBe(true);
    warden.rejectToken = 'bad';
    expect(await client.validateToken('bad')).toBe(false);
    const details = await client.tokenDetails('t3');
    expect(details.principalType).toBe('User');
    expect(details.expiresUtc?.toISOString()).toBe('2026-12-09T16:00:00.000Z');
    await client.revokeToken('t3');
    expect(warden.last('/v1.0/token').headers['authorization']).toBe('Bearer t3');
    await expect(client.refreshToken('bad')).rejects.toBeInstanceOf(PepperXError);

    const keyed = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch, auth: { accessKey: 'ak', secretKey: 'sk' } });
    const me = await keyed.whoAmI();
    expect(warden.last('/v1.0/whoami').headers['x-access-key']).toBe('ak');
    expect(me.roles).toEqual(['reader']);
    expect(me.permissions[0].operationTypes).toEqual(['Read']);
  });
});

describe('WebSocket upgrade', () => {
  class FakeSocket implements WebSocketLike {
    static last: { url: string; args: any[] } | null = null;
    private readonly listeners = new Map<string, Array<(event: any) => void>>();
    constructor(url: string, ...args: any[]) {
      FakeSocket.last = { url, args };
      setTimeout(() => this.emit('open', {}), 0);
    }
    send(): void {}
    close(): void {}
    addEventListener(type: string, listener: (event: any) => void): void {
      this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
    }
    private emit(type: string, event: any): void {
      for (const listener of this.listeners.get(type) ?? []) listener(event);
    }
  }

  it('signs the upgrade for its path and host', async () => {
    const ws = new PepperXWebsocketClient('ws://127.0.0.1:8002/?x=1', {
      WebSocketImpl: FakeSocket,
      auth: { mode: 'signedRequest', accessKey: 'ak_ws', secretKey: 'sk_ws', tenantId: 'ten_ws' },
    });
    await ws.connect();
    const headers = FakeSocket.last!.args[1].headers as Record<string, string>;
    const canonical = canonicalForUrl('GET', '/?x=1', '127.0.0.1:8002', headers['x-date'], headers['x-nonce'], headers['x-tenant-guid'], headers['x-content-sha256']);
    expect(headers['x-signature']).toBe(await signCanonical(canonical, 'sk_ws'));
    await ws.close();
  });

  it('shares a REST client session, in headers or the access_token query parameter', async () => {
    const warden = new FakeWarden();
    const rest = new PepperXClient('http://127.0.0.1:8000', { fetch: warden.fetch, auth: { email: 'a@example.com', password: 'pw', tenantId: 'ten_1' } });
    const ws = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: FakeSocket, auth: rest.authenticator! });
    await ws.connect();
    expect(FakeSocket.last!.args[1].headers['Authorization']).toBe('Bearer t1');
    expect(FakeSocket.last!.args[1].headers['x-tenant-guid']).toBe('ten_1');
    await ws.close();

    const browser = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: FakeSocket, auth: rest.authenticator!, tokenInQuery: true });
    await browser.connect();
    expect(FakeSocket.last!.url).toBe('ws://127.0.0.1:8002/?access_token=t1');
    expect(FakeSocket.last!.args).toHaveLength(0);
    await browser.close();
    expect(warden.count('POST', '/v1.0/token')).toBe(1);
  });

  it('sends nothing by default', async () => {
    const ws = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: FakeSocket });
    await ws.connect();
    expect(FakeSocket.last!.args).toHaveLength(0);
    await ws.close();
  });

  it('needs tokenBaseUrl for a session of its own', async () => {
    const ws = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: FakeSocket, auth: { email: 'a@example.com', password: 'pw' } });
    await expect(ws.connect()).rejects.toThrow(/tokenBaseUrl/);
    const authenticator = new PepperXAuthenticator({ token: 'tok' });
    expect(authenticator.mode).toBe('bearerToken');
  });
});
