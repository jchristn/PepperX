/**
 * Unit tests for the Warden management client (W18.2): routes, query strings, request bodies, paging, date parsing,
 * and error mapping, against a fake fetch. No server is needed; `warden.live.test.ts` runs the same client against a
 * real Warden.
 */

import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

import {
  PepperXAuthenticator,
  PepperXError,
  WardenError,
  WardenManagementClient,
  toS3ProtocolSettings,
  wardenErrorType,
  wardenQueryString,
  wardenRequestBody,
} from '../src/index.js';

interface Captured {
  method: string;
  url: URL;
  headers: Record<string, string>;
  body: any;
}

type Handler = (request: Captured) => Response | undefined;

function json(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } });
}

function page(objects: unknown[], token: string | null, end: boolean): Record<string, unknown> {
  const result: Record<string, unknown> = { success: true, maxResults: 2, skip: 0, endOfResults: end, totalRecords: 5, recordsRemaining: 0, totalMs: 1, objects };
  if (token) result.continuationToken = token;
  return result;
}

function fake(handler: Handler): { fetch: typeof globalThis.fetch; requests: Captured[] } {
  const requests: Captured[] = [];
  const fetchImpl = (async (input: any, init: RequestInit = {}) => {
    const headers: Record<string, string> = {};
    for (const [name, value] of Object.entries((init.headers as Record<string, string>) ?? {})) headers[name.toLowerCase()] = value;
    const captured: Captured = {
      method: init.method ?? 'GET',
      url: new URL(String(input)),
      headers,
      body: typeof init.body === 'string' ? JSON.parse(init.body) : undefined,
    };
    requests.push(captured);
    return handler(captured) ?? json(404, { error: 'NotFound', message: 'Not found.', requestId: 'req-1' });
  }) as typeof globalThis.fetch;
  return { fetch: fetchImpl, requests };
}

const BASE = 'http://127.0.0.1:9000';

describe('WardenManagementClient construction', () => {
  it('refuses auth and apiKey together', () => {
    expect(() => new WardenManagementClient(BASE, { apiKey: 'k', auth: { token: 't' } })).toThrow(/not both/);
  });

  it('sends x-api-key with apiKey and no auth headers on health', async () => {
    const f = fake((r) => (r.url.pathname === '/v1.0/api/health' ? json(200, { status: 'Healthy', uptimeMs: 5, startTimeUtc: '2026-12-09T10:00:00Z' }) : json(200, page([], null, true))));
    const client = new WardenManagementClient(BASE + '/', { apiKey: 'secret-key', fetch: f.fetch });
    expect(client.baseUrl).toBe(BASE);
    await client.tenants.list();
    expect(f.requests[0].headers['x-api-key']).toBe('secret-key');
    const health = await client.health();
    expect(health.startTimeUtc).toBeInstanceOf(Date);
    expect(f.requests[1].headers['x-api-key']).toBeUndefined();
  });

  it('issues session tokens against the management base URL', async () => {
    const f = fake((r) => {
      if (r.url.pathname === '/v1.0/token' && r.method === 'POST') return json(200, { token: 'tok', expiresUtc: '2099-01-01T00:00:00Z', sessionId: 'ses', principalType: 'administrator' });
      if (r.url.pathname === '/v1.0/whoami') return json(200, { principalType: 'administrator', isAdmin: true });
      return undefined;
    });
    const client = new WardenManagementClient(BASE, { auth: { email: 'a@b.c', password: 'p' }, fetch: f.fetch });
    const me = await client.whoAmI();
    expect(me.isAdmin).toBe(true);
    expect(f.requests[0].url.origin).toBe(BASE);
    expect(f.requests[0].headers['x-email']).toBe('a@b.c');
    expect(f.requests[0].headers['x-tenant-guid']).toBeUndefined();
    expect(f.requests[1].headers['authorization']).toBe('Bearer tok');
  });

  it('accepts a shared authenticator', () => {
    const shared = new PepperXAuthenticator({ token: 'abc' });
    const client = new WardenManagementClient(BASE, { auth: shared });
    expect(client.authenticator).toBe(shared);
  });

  it('returns the readiness body on 503', async () => {
    const f = fake(() => json(503, { ready: false, draining: true, timestampUtc: '2026-12-09T10:00:00Z', checks: [{ name: 'nodes', ready: false }] }));
    const ready = await new WardenManagementClient(BASE, { fetch: f.fetch }).ready();
    expect(ready.ready).toBe(false);
    expect(ready.draining).toBe(true);
    expect(ready.checks[0].name).toBe('nodes');
  });
});

describe('Warden collections', () => {
  it('builds the routes for every collection', async () => {
    const f = fake((r) => {
      if (r.method === 'DELETE') return new Response(null, { status: 204 });
      if (r.url.pathname.endsWith('/builtin')) return json(200, [{ id: 'rol_builtin_viewer', name: 'Viewer' }]);
      if (r.method === 'PUT' && r.url.pathname.endsWith('/credentials')) return json(201, { credential: { id: 'cred_1', secretKeyLast4: 'abcd' }, secretKey: 'xyzabcd' });
      if (r.method === 'GET' && /\/v1\.0\/tenants\/[^/]+$/.test(r.url.pathname)) return json(200, { id: 'ten_1', name: 't', createdUtc: '2026-12-09T10:00:00' });
      return json(200, { id: 'x', ...page([], null, true) });
    });
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const t = client.tenant('ten_1');

    const tenant = await client.tenants.read('ten_1');
    expect(tenant?.createdUtc).toBeInstanceOf(Date);
    expect(tenant?.createdUtc.toISOString()).toBe('2026-12-09T10:00:00.000Z');
    const secret = await t.credentials.create({ userId: 'usr_1', name: 'ci', authMode: 'hybrid', expiresUtc: undefined });
    expect(secret.secretKey).toBe('xyzabcd');
    expect(f.requests.at(-1)!.body).toEqual({ userId: 'usr_1', name: 'ci', authMode: 'hybrid' });
    expect((await t.roles.builtIn())[0].name).toBe('Viewer');

    await client.accounts.list({ maxResults: 2, ordering: 'nameAscending' });
    await client.administrators.enumerate({ maxResults: 3 });
    await t.users.update('usr_1', { firstName: 'Ada' });
    await t.users.delete('usr_1');
    await t.users.nuke('usr_1');
    await t.users.revokeSessions('usr_1');
    await t.users.permissions('usr_1');
    await t.credentials.rotate('cred_1');
    await t.credentials.permissions('cred_1');
    await t.sessions.revoke('ses_1');
    await t.roles.clone('rol_1', { name: 'copy' });
    await t.permissions.create({ name: 'p', permissionType: 'permit', resourceTypes: ['object'], operationTypes: ['read'] });
    await t.rolePermissionMaps.list();
    await t.userRoleAssignments.create({ userId: 'usr_1', roleName: 'Viewer', resourceScope: 'tenant' });
    await t.userRoleMaps.list();
    await t.credentialScopeAssignments.list();
    await t.audit.list({ eventType: 'tenantNuked' });
    await t.containers.adopt('backend-1', 'photos');
    await t.containers.release('con_1');
    await t.containers.setRespIndex('con_1', 3);
    await client.audit.deleteMatching({ eventTypes: ['authFailure'] });
    await client.audit.prune(new Date('2026-01-01T00:00:00Z'));
    await client.requestHistory.summary(5, new Date('2026-12-09T00:00:00Z'), '2026-12-10T00:00:00Z', { statusCode: 200 });
    await client.requestHistory.deleteMatching({ method: 'GET' });
    await client.containerFindings({ maxResults: 10 }, true);
    await client.tenant('ten_1').protectionPolicies.list({ maxResults: 2 });
    await client.getPolicyPublication('pol_1');
    await client.publishPolicy('pol_1', { scope: 'tenants', tenantIds: ['ten_1'] });
    await client.getSettings();
    await client.restart();

    const seen = f.requests.map((r) => `${r.method} ${r.url.pathname}${r.url.search}`);
    expect(seen).toEqual([
      'GET /v1.0/tenants/ten_1',
      'PUT /v1.0/tenants/ten_1/credentials',
      'GET /v1.0/tenants/ten_1/roles/builtin',
      'GET /v1.0/accounts?maxResults=2&ordering=nameAscending',
      'POST /v1.0/admins/enumerate',
      'PUT /v1.0/tenants/ten_1/users/usr_1',
      'DELETE /v1.0/tenants/ten_1/users/usr_1',
      'DELETE /v1.0/tenants/ten_1/users/usr_1/nuke',
      'DELETE /v1.0/tenants/ten_1/users/usr_1/sessions',
      'GET /v1.0/tenants/ten_1/users/usr_1/permissions',
      'POST /v1.0/tenants/ten_1/credentials/cred_1/rotate',
      'GET /v1.0/tenants/ten_1/credentials/cred_1/permissions',
      'DELETE /v1.0/tenants/ten_1/sessions/ses_1',
      'POST /v1.0/tenants/ten_1/roles/rol_1/clone',
      'PUT /v1.0/tenants/ten_1/permissions',
      'GET /v1.0/tenants/ten_1/rolepermissionmaps',
      'PUT /v1.0/tenants/ten_1/userroleassignments',
      'GET /v1.0/tenants/ten_1/userrolemaps',
      'GET /v1.0/tenants/ten_1/credentialscopeassignments',
      'GET /v1.0/tenants/ten_1/audit?eventType=tenantNuked',
      'POST /v1.0/tenants/ten_1/containers/adopt',
      'POST /v1.0/tenants/ten_1/containers/con_1/release',
      'PUT /v1.0/tenants/ten_1/containers/con_1/resp-index',
      'POST /v1.0/audit/delete',
      'POST /v1.0/audit/prune',
      'GET /v1.0/api/request-history/summary?statusCode=200&bucketMinutes=5&fromUtc=2026-12-09T00%3A00%3A00.000Z&toUtc=2026-12-10T00%3A00%3A00Z',
      'DELETE /v1.0/api/request-history?method=GET',
      'GET /v1.0/containers/findings?maxResults=10&refresh=true',
      'GET /v1.0/tenants/ten_1/protection-policies?maxResults=2',
      'GET /v1.0/protection-policies/pol_1/publication',
      'PUT /v1.0/protection-policies/pol_1/publication',
      'GET /v1.0/settings',
      'POST /v1.0/restart',
    ]);
    const body = (path: string): any => f.requests.find((r) => r.url.pathname === path)!.body;
    expect(body('/v1.0/admins/enumerate')).toEqual({ maxResults: 3 });
    expect(body('/v1.0/tenants/ten_1/containers/adopt')).toEqual({ backendName: 'backend-1', name: 'photos' });
    expect(body('/v1.0/tenants/ten_1/containers/con_1/resp-index')).toEqual({ index: 3 });
    expect(body('/v1.0/audit/delete')).toEqual({ eventTypes: ['authFailure'] });
    expect(body('/v1.0/audit/prune')).toEqual({ olderThanUtc: '2026-01-01T00:00:00.000Z' });
  });

  it('sends the tenant nuke confirmation only as given', async () => {
    const f = fake(() => json(200, { tenantId: 'ten_1', completed: true, remainingContainers: [] }));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const result = await client.tenants.nuke('ten_1', 'ten_1');
    expect(result.completed).toBe(true);
    await client.tenants.nuke('ten_1', '');
    expect(f.requests.map((r) => `${r.method} ${r.url.pathname}${r.url.search}`)).toEqual([
      'DELETE /v1.0/tenants/ten_1/nuke?confirm=ten_1',
      'DELETE /v1.0/tenants/ten_1/nuke',
    ]);
  });

  it('follows the continuation token in all() and stops on the last page', async () => {
    const pages: Record<string, Record<string, unknown>> = {
      '': page([{ id: 'a' }, { id: 'b' }], 'b', false),
      b: page([{ id: 'c' }, { id: 'd' }], 'd', false),
      d: page([{ id: 'e' }], null, true),
    };
    const f = fake((r) => json(200, pages[r.body?.continuationToken ?? '']));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const ids: string[] = [];
    for await (const user of client.tenant('ten_1').users.all({ maxResults: 2, skip: 0 })) ids.push(user.id);
    expect(ids).toEqual(['a', 'b', 'c', 'd', 'e']);
    expect(f.requests.map((r) => r.body)).toEqual([
      { maxResults: 2, skip: 0 },
      { maxResults: 2, continuationToken: 'b' },
      { maxResults: 2, continuationToken: 'd' },
    ]);
  });

  it('never loops forever on a repeated token or an empty page', async () => {
    const repeat = fake(() => json(200, page([{ id: 'a' }], 'same', false)));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: repeat.fetch });
    const ids: string[] = [];
    for await (const t of client.tenants.all()) ids.push(t.id);
    expect(ids).toEqual(['a', 'a']);
    expect(repeat.requests).toHaveLength(2);

    const empty = fake(() => json(200, page([], 'next', false)));
    const other = new WardenManagementClient(BASE, { apiKey: 'k', fetch: empty.fetch });
    for await (const _ of other.tenants.all()) throw new Error('no records expected');
    expect(empty.requests).toHaveLength(1);
  });

  it('reads a missing record as null and throws on other failures', async () => {
    const f = fake((r) => (r.method === 'DELETE' ? json(404, { error: 'NotFound', message: 'Not found.', requestId: 'req-9' }) : undefined));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    expect(await client.tenants.read('ten_missing')).toBeNull();
    const error = await client.tenants.delete('ten_missing').catch((e) => e);
    expect(error).toBeInstanceOf(WardenError);
    expect(error).toBeInstanceOf(PepperXError);
    expect(error.errorType).toBe('NotFound');
    expect(error.code).toBe('NotFound');
    expect(error.requestId).toBe('req-9');
  });
});

describe('WardenError', () => {
  it('maps status codes to error types', () => {
    expect([400, 401, 403, 404, 409, 413, 429, 501, 503, 499].map(wardenErrorType)).toEqual([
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
    ]);
  });

  it('carries the code, request ID, trace ID, and details', async () => {
    const f = fake(() =>
      json(403, {
        error: 'AuthorizationDenied',
        message: 'Denied.',
        requestId: 'r1',
        traceId: 't1',
        details: { reason: 'NoGrant', requiredPermission: 'Admin' },
      }),
    );
    const error = await new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenants.list().catch((e) => e);
    expect(error).toBeInstanceOf(WardenError);
    expect(error.statusCode).toBe(403);
    expect(error.errorType).toBe('Forbidden');
    expect(error.code).toBe('AuthorizationDenied');
    expect(error.message).toBe('Denied.');
    expect(error.traceId).toBe('t1');
    expect(error.details).toEqual({ reason: 'NoGrant', requiredPermission: 'Admin' });
    expect(error.tenantNukeResult).toBeNull();
  });

  it('exposes a partial tenant nuke result', async () => {
    const f = fake(() =>
      json(503, {
        error: 'TenantNukeIncomplete',
        message: 'Some containers remain.',
        requestId: 'r2',
        details: { tenantId: 'ten_1', completed: false, containersDeleted: 1, remainingContainers: [{ containerId: 'con_2', name: 'b', state: 'deleting', reason: 'busy' }], scriptFailures: ['node-1: refused'] },
      }),
    );
    const error = (await new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenants.nuke('ten_1', 'ten_1').catch((e) => e)) as WardenError;
    expect(error.errorType).toBe('InternalError');
    expect(error.statusCode).toBe(503);
    expect(error.tenantNukeResult?.completed).toBe(false);
    expect(error.tenantNukeResult?.remainingContainers[0].containerId).toBe('con_2');
    expect(error.tenantNukeResult?.scriptFailures).toEqual(['node-1: refused']);
  });

  it('keeps the status-derived code for a body without one', async () => {
    const f = fake(() => new Response('oops', { status: 409 }));
    const error = await new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenants.list().catch((e) => e);
    expect(error.code).toBe('Conflict');
    expect(error.errorType).toBe('Conflict');
    expect(error.body).toBe('oops');
  });
});

describe('Warden wire helpers', () => {
  it('leaves unset fields out of bodies and query strings', () => {
    expect(wardenRequestBody({ a: 1, b: null, c: undefined, d: false, e: new Date('2026-12-09T00:00:00Z') })).toEqual({
      a: 1,
      d: false,
      e: '2026-12-09T00:00:00.000Z',
    });
    expect(wardenQueryString({ a: 'x y', b: null, c: undefined, d: '', e: 0 })).toBe('?a=x+y&e=0');
    expect(wardenQueryString({})).toBe('');
  });

  it('keeps unknown enum values and parses timestamps in pages', async () => {
    const f = fake(() => json(200, page([{ id: 'c1', authMode: 'quantumKey', createdUtc: '2026-12-09T10:00:00.1234567Z' }], null, true)));
    const result = await new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenant('ten_1').credentials.list();
    expect(result.objects[0].authMode).toBe('quantumKey');
    expect(result.objects[0].createdUtc).toBeInstanceOf(Date);
    expect(result.objects[0].createdUtc.toISOString()).toBe('2026-12-09T10:00:00.123Z');
    expect(result.continuationToken).toBeNull();
  });
});

describe('Warden S3 settings and audit filters (S24.4)', () => {
  const WARDEN_FIXTURES = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures', 'warden');
  const wardenFixture = (name: string): any => JSON.parse(readFileSync(join(WARDEN_FIXTURES, name), 'utf8'));

  it('reads dataPlane.s3Protocol and overriddenFields from the settings', async () => {
    const f = fake((r) => (r.method === 'GET' && r.url.pathname === '/v1.0/settings' ? json(200, wardenFixture('settings.json')) : undefined));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const s3 = await client.getS3ProtocolSettings();
    expect(s3).toEqual({
      regions: ['us-west-1'],
      service: 's3',
      clockSkewSeconds: 900,
      maxPresignedExpirySeconds: 604800,
      listBufferLimitBytes: 8388608,
      errorBufferLimitBytes: 65536,
      deleteObjectsBodyLimitBytes: 4194304,
      baseDomains: ['s3.localhost'],
      postObjectEnabled: true,
    });
    expect(await client.getOverriddenFields()).toEqual(['Bootstrap.AdministratorEmail', 'Bootstrap.AdministratorPassword']);
    expect(toS3ProtocolSettings({}).postObjectEnabled).toBe(true);
    expect(toS3ProtocolSettings({}).baseDomains).toEqual([]);
  });

  it('sends only the fields set, under dataPlane.s3Protocol', async () => {
    const f = fake(() => json(200, { settings: {}, appliedLive: ['DataPlane.S3Protocol.PostObjectEnabled'], restartRequired: [], warnings: [], persisted: true }));
    const result = await new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).updateS3ProtocolSettings({ postObjectEnabled: false, baseDomains: ['s3.example.com'] });
    expect(f.requests[0].method).toBe('PUT');
    expect(f.requests[0].url.pathname).toBe('/v1.0/settings');
    expect(f.requests[0].body).toEqual({ dataPlane: { s3Protocol: { postObjectEnabled: false, baseDomains: ['s3.example.com'] } } });
    expect([result.appliedLive, result.persisted]).toEqual([['DataPlane.S3Protocol.PostObjectEnabled'], true]);
  });

  it('exposes the refused field of 400 InvalidSettings', async () => {
    const sample = wardenFixture('settings-invalid-base-domain.json');
    const f = fake(() => json(sample.StatusCode, sample.Body));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const error = (await client.updateS3ProtocolSettings({ baseDomains: ['bad domain!'] }).catch((e) => e)) as WardenError;
    expect(error).toBeInstanceOf(WardenError);
    expect([error.statusCode, error.code, error.errorType]).toEqual([400, 'InvalidSettings', 'BadRequest']);
    expect(error.fieldErrors.map((d) => d.field)).toEqual(['DataPlane.S3Protocol.BaseDomains']);
    expect(error.fieldErrors[0].message).toContain('bad domain!');
    expect(new WardenError(400, 'BadRequest', 'm').fieldErrors).toEqual([]);
  });

  it('sends protocol, requestType, statusCode, and sessionId on the audit list and enumerate', async () => {
    const f = fake(() => json(200, wardenFixture('audit-s3-filtered.json')));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const listed = await client.tenant('ten_1').audit.list({ protocol: 'S3', requestType: 'ContainerCreate', statusCode: 200, sessionId: 'ses_1' });
    expect(f.requests[0].url.pathname + f.requests[0].url.search).toBe(
      '/v1.0/tenants/ten_1/audit?protocol=S3&requestType=ContainerCreate&statusCode=200&sessionId=ses_1',
    );
    expect(listed.totalRecords).toBe(2);
    expect(listed.objects.map((r) => [r.protocol, r.requestType, r.statusCode, r.eventType])).toEqual([
      ['s3', 'ContainerCreate', 200, 'containerProvisioned'],
      ['s3', 'ContainerCreate', 200, 'containerProvisioned'],
    ]);
    expect(listed.objects[0].createdUtc).toBeInstanceOf(Date);

    await client.audit.enumerate({ protocol: 's3', requestType: 'ObjectWrite', statusCode: 200, maxResults: 10 });
    expect(f.requests[1].url.pathname).toBe('/v1.0/audit/enumerate');
    expect(f.requests[1].body).toEqual({ protocol: 's3', requestType: 'ObjectWrite', statusCode: 200, maxResults: 10 });
  });
});
