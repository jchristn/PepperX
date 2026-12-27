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
  toFilesSettings,
  toNfsSettings,
  toS3ProtocolSettings,
  wardenErrorType,
  wardenQueryString,
  wardenRequestBody,
} from '../src/index.js';
import type { WardenAuditEventType, WardenClientCertificate, WardenKerberosRealm } from '../src/index.js';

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
    await t.containers.setFileAccess('con_1', { smb: false, readOnly: undefined });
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
      'PUT /v1.0/tenants/ten_1/containers/con_1/file-access',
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
    expect(body('/v1.0/tenants/ten_1/containers/con_1/file-access')).toEqual({ smb: false });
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

describe('Warden file protocols (FP9)', () => {
  const routes = (f: { requests: Captured[] }): string[] => f.requests.map((r) => `${r.method} ${r.url.pathname}${r.url.search}`);

  it('reads and updates a tenant\'s file-protocol settings', async () => {
    const answer = {
      tenantId: 'ten_1',
      nfs: { enabled: true, tls: 'allowed', kerberos: 'required', kerberosMinimumFlavor: 'krb5i', kerberosFlavors: ['krb5i', 'krb5p'] },
      smb: { enabled: true, accessKey: true, password: false, kerberos: false, encryption: 'required' },
      system: {
        nfsListening: true, allowedNfsMethods: ['tls', 'kerberos'], nfsHostnames: ['nfs.example'], nfsPort: 2049,
        smbListening: true, allowedSmbMethods: ['accessKey', 'password', 'kerberos'], smbKerberosAvailable: true, smbHostnames: ['files.example'], smbPort: 445, smbMinDialect: '2.0.2',
      },
      createdUtc: '2026-12-01T00:00:00Z',
      lastUpdateUtc: '2026-12-02T00:00:00Z',
    };
    const f = fake(() => json(200, answer));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const scope = client.tenant('ten_1');
    expect(scope.fileProtocols.path).toBe('/v1.0/tenants/ten_1/file-protocols');
    const read = await scope.fileProtocols.get();
    expect(read.nfs.kerberosFlavors).toEqual(['krb5i', 'krb5p']);
    expect(read.system?.allowedNfsMethods).toEqual(['tls', 'kerberos']);
    expect(read.lastUpdateUtc).toBeInstanceOf(Date);
    const updated = await scope.fileProtocols.update({ nfs: { enabled: true, kerberos: 'required', kerberosMinimumFlavor: 'krb5i', tls: undefined } });
    expect(updated.nfs.kerberos).toBe('required');
    expect(routes(f)).toEqual(['GET /v1.0/tenants/ten_1/file-protocols', 'PUT /v1.0/tenants/ten_1/file-protocols']);
    expect(f.requests[1].body).toEqual({ nfs: { enabled: true, kerberos: 'required', kerberosMinimumFlavor: 'krb5i' } });
    await scope.fileProtocols.update({});
    expect(f.requests[2].body).toEqual({});
    expect(read.smb).toEqual({ enabled: true, accessKey: true, password: false, kerberos: false, encryption: 'required' });
    expect(read.system?.smbMinDialect).toBe('2.0.2');
    await scope.fileProtocols.update({ smb: { password: true, encryption: 'preferred', kerberos: undefined } });
    expect(f.requests[3].body).toEqual({ smb: { password: true, encryption: 'preferred' } });
  });

  it('reads what connecting needs, and a container\'s file access', async () => {
    const connect = {
      tenantId: 'ten_1',
      nfs: { enabled: true, listening: true, tls: 'required', kerberos: 'off', kerberosFlavors: [], hostnames: ['nfs.example'], port: 2049 },
      smb: { enabled: true, listening: true, accessKey: true, password: false, kerberos: false, encryption: 'preferred', hostnames: [], port: 445, minDialect: '2.0.2' },
    };
    const f = fake((r) => json(200, r.url.pathname.endsWith('/connect') ? connect : { id: 'con_1', name: 'media', fileAccess: { nfs: true, smb: false, readOnly: true } }));
    const scope = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenant('ten_1');
    expect(await scope.fileProtocols.getConnect()).toEqual(connect);
    expect(routes(f)).toEqual(['GET /v1.0/tenants/ten_1/file-protocols/connect']);
    expect((await scope.containers.read('con_1'))?.fileAccess).toEqual({ nfs: true, smb: false, readOnly: true });
  });

  it('sets and removes a user\'s SMB password', async () => {
    const f = fake((r) => (r.method === 'DELETE' ? new Response(null, { status: 204 }) : json(200, { id: 'usr 1', tenantId: 'ten_1', email: 'a@x.test', smbPasswordSetUtc: '2026-12-02T00:00:00Z' })));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const user = await client.tenant('ten_1').users.setSmbPassword('usr 1', 'an smb password');
    expect(user.smbPasswordSetUtc).toBeInstanceOf(Date);
    await client.tenant('ten_1').users.removeSmbPassword('usr 1');
    expect(routes(f)).toEqual(['PUT /v1.0/tenants/ten_1/users/usr%201/smb-password', 'DELETE /v1.0/tenants/ten_1/users/usr%201/smb-password']);
    expect(f.requests[0].body).toEqual({ password: 'an smb password' });
  });

  it('reads and updates the SMB listener settings', async () => {
    const f = fake((r) => (r.method === 'GET'
      ? json(200, { files: { allowedSmbMethods: ['password'] }, dataPlane: { smb: { enabled: true, port: 1445, minDialect: '3.0' } } })
      : json(200, { settings: {}, appliedLive: [], restartRequired: ['DataPlane.Smb.MinDialect'], persisted: true })));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    expect((await client.getFilesSettings()).allowedSmbMethods).toEqual(['password']);
    expect(await client.getSmbSettings()).toEqual({
      enabled: true, hostname: '*', serverHostnames: [], port: 1445, minDialect: '3.0', maxDialect: '3.1.1', maxConnections: 1024, nodeTimeoutMs: 30000, nodeConnections: 64, previousVersions: true,
      proxyProtocol: { enabled: false, trustedProxies: [], headerTimeoutMs: 5000 },
    });
    const result = await client.updateSmbSettings({ minDialect: '3.1.1', port: undefined, proxyProtocol: { enabled: true, headerTimeoutMs: undefined } });
    expect(result.restartRequired).toEqual(['DataPlane.Smb.MinDialect']);
    expect(f.requests[2].body).toEqual({ dataPlane: { smb: { minDialect: '3.1.1', proxyProtocol: { enabled: true } } } });
  });

  it('manages the client certificates of a credential', async () => {
    const certificate = {
      id: 'ccr_1',
      tenantId: 'ten_1',
      credentialId: 'cre_1',
      userId: 'usr_1',
      name: 'laptop',
      thumbprint: 'a'.repeat(64),
      subject: 'CN=laptop',
      issuer: 'CN=ca',
      serialNumber: '01',
      notBeforeUtc: '2026-01-01T00:00:00Z',
      notAfterUtc: '2027-01-01T00:00:00Z',
      certificatePem: '-----BEGIN CERTIFICATE-----',
      active: true,
      lastUsedUtc: null,
      createdUtc: '2026-12-01T00:00:00Z',
      lastUpdateUtc: '2026-12-01T00:00:00Z',
    };
    const f = fake((r) => {
      if (r.method === 'DELETE') return new Response(null, { status: 204 });
      if (r.url.pathname.endsWith('/certificates') && r.method === 'GET') return json(200, page([certificate], null, true));
      if (r.url.pathname.endsWith('/enumerate')) return json(200, page([certificate], null, true));
      if (r.method === 'PUT' && r.url.pathname.endsWith('/certificates')) return json(201, certificate);
      return json(200, certificate);
    });
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const certificates = client.tenant('ten_1').credentials.certificates('cre_1');
    expect(certificates.path).toBe('/v1.0/tenants/ten_1/credentials/cre_1/certificates');
    expect(() => client.tenant('ten_1').credentials.certificates('')).toThrow(TypeError);
    const listed = await certificates.list({ maxResults: 5 });
    expect(listed.objects[0].thumbprint).toHaveLength(64);
    await certificates.enumerate({ maxResults: 5 });
    const all: WardenClientCertificate[] = [];
    for await (const c of certificates.all()) all.push(c);
    expect(all.map((c) => c.id)).toEqual(['ccr_1']);
    const created = await certificates.create({ certificatePem: certificate.certificatePem, name: 'laptop' });
    expect(created.notAfterUtc).toBeInstanceOf(Date);
    expect(created.lastUsedUtc).toBeNull();
    await certificates.read('ccr_1');
    await certificates.update('ccr_1', { active: false });
    await certificates.delete('ccr_1');
    expect(routes(f)).toEqual([
      'GET /v1.0/tenants/ten_1/credentials/cre_1/certificates?maxResults=5',
      'POST /v1.0/tenants/ten_1/credentials/cre_1/certificates/enumerate',
      'POST /v1.0/tenants/ten_1/credentials/cre_1/certificates/enumerate',
      'PUT /v1.0/tenants/ten_1/credentials/cre_1/certificates',
      'GET /v1.0/tenants/ten_1/credentials/cre_1/certificates/ccr_1',
      'PUT /v1.0/tenants/ten_1/credentials/cre_1/certificates/ccr_1',
      'DELETE /v1.0/tenants/ten_1/credentials/cre_1/certificates/ccr_1',
    ]);
    expect(f.requests[1].body).toEqual({ maxResults: 5 });
    expect(f.requests[3].body).toEqual({ certificatePem: '-----BEGIN CERTIFICATE-----', name: 'laptop' });
    expect(f.requests[5].body).toEqual({ active: false });
  });

  it('manages Kerberos realms, keytabs, and principal mappings', async () => {
    const realm = {
      id: 'krb_1',
      tenantId: 'ten_1',
      realm: 'CORP.EXAMPLE',
      kdcs: ['kdc.corp.example'],
      mappingRule: 'nameAtDomain',
      mappingDomain: 'corp.example',
      hasKeytab: true,
      keytabEntries: [{ principal: 'nfs/host@CORP.EXAMPLE', keyVersion: 2, encryptionType: 18, encryptionTypeName: 'aes256-cts-hmac-sha1-96', supported: true }],
      keytabUploadedUtc: '2026-12-03T00:00:00Z',
      active: true,
      createdUtc: '2026-12-01T00:00:00Z',
      lastUpdateUtc: '2026-12-03T00:00:00Z',
    };
    const map = { id: 'kpm_1', tenantId: 'ten_1', realmId: 'krb_1', principal: 'alice', userId: 'usr_1', createdUtc: '2026-12-01T00:00:00Z', lastUpdateUtc: '2026-12-01T00:00:00Z' };
    const f = fake((r) => {
      if (r.method === 'DELETE') return new Response(null, { status: 204 });
      const isPrincipals = r.url.pathname.includes('/principals');
      const record = isPrincipals ? map : realm;
      if (r.method === 'GET' && (r.url.pathname.endsWith('/kerberos-realms') || r.url.pathname.endsWith('/principals'))) return json(200, page([record], null, true));
      if (r.url.pathname.endsWith('/enumerate')) return json(200, page([record], null, true));
      return json(r.method === 'PUT' && (r.url.pathname.endsWith('/kerberos-realms') || r.url.pathname.endsWith('/principals')) ? 201 : 200, record);
    });
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const realms = client.tenant('ten_1').kerberosRealms;
    expect(realms.path).toBe('/v1.0/tenants/ten_1/kerberos-realms');
    await realms.list();
    await realms.enumerate({ maxResults: 10 });
    const all: WardenKerberosRealm[] = [];
    for await (const r of realms.all()) all.push(r);
    expect(all).toHaveLength(1);
    const created = await realms.create({ realm: 'CORP.EXAMPLE', kdcs: ['kdc.corp.example'], mappingRule: 'nameAtDomain', mappingDomain: 'corp.example' });
    expect(created.keytabEntries[0].supported).toBe(true);
    expect(created.keytabUploadedUtc).toBeInstanceOf(Date);
    await realms.read('krb_1');
    await realms.update('krb_1', { active: false });
    const keytab = new Uint8Array([0x05, 0x02, 0xff, 0x00]);
    const uploaded = await realms.uploadKeytab('krb_1', keytab);
    expect(uploaded.hasKeytab).toBe(true);
    await realms.uploadKeytab('krb_1', keytab.buffer);
    await realms.uploadKeytab('krb_1', Buffer.from(keytab));
    await realms.uploadKeytabBase64('krb_1', 'BQL/AA==');
    await realms.removeKeytab('krb_1');
    const principals = realms.principals('krb_1');
    expect(principals.path).toBe('/v1.0/tenants/ten_1/kerberos-realms/krb_1/principals');
    expect(() => realms.principals('')).toThrow(TypeError);
    const mapped = await principals.list();
    expect(mapped.objects[0].principal).toBe('alice');
    await principals.enumerate();
    for await (const m of principals.all()) expect(m.userId).toBe('usr_1');
    const createdMap = await principals.create({ principal: 'alice', userId: 'usr_1' });
    expect(createdMap.createdUtc).toBeInstanceOf(Date);
    await principals.read('kpm_1');
    await principals.delete('kpm_1');
    await realms.delete('krb_1');
    const base = '/v1.0/tenants/ten_1/kerberos-realms';
    expect(routes(f)).toEqual([
      `GET ${base}`,
      `POST ${base}/enumerate`,
      `POST ${base}/enumerate`,
      `PUT ${base}`,
      `GET ${base}/krb_1`,
      `PUT ${base}/krb_1`,
      `PUT ${base}/krb_1/keytab`,
      `PUT ${base}/krb_1/keytab`,
      `PUT ${base}/krb_1/keytab`,
      `PUT ${base}/krb_1/keytab`,
      `DELETE ${base}/krb_1/keytab`,
      `GET ${base}/krb_1/principals`,
      `POST ${base}/krb_1/principals/enumerate`,
      `POST ${base}/krb_1/principals/enumerate`,
      `PUT ${base}/krb_1/principals`,
      `GET ${base}/krb_1/principals/kpm_1`,
      `DELETE ${base}/krb_1/principals/kpm_1`,
      `DELETE ${base}/krb_1`,
    ]);
    expect(f.requests[3].body).toEqual({ realm: 'CORP.EXAMPLE', kdcs: ['kdc.corp.example'], mappingRule: 'nameAtDomain', mappingDomain: 'corp.example' });
    expect(f.requests[5].body).toEqual({ active: false });
    for (const i of [6, 7, 8, 9]) expect(f.requests[i].body).toEqual({ keytabBase64: 'BQL/AA==' });
    expect(f.requests[14].body).toEqual({ principal: 'alice', userId: 'usr_1' });
  });

  it('carries POSIX ids on users and credentials', async () => {
    const f = fake((r) => {
      if (r.url.pathname.includes('/users')) return json(201, { id: 'usr_1', tenantId: 'ten_1', email: 'a@b.c', isAdmin: false, isTenantAdmin: false, posixUid: 100000, posixGid: 100000, isProtected: false, active: true, createdUtc: '2026-12-01T00:00:00Z', lastUpdateUtc: '2026-12-01T00:00:00Z' });
      return json(201, { credential: { id: 'cre_1', tenantId: 'ten_1', userId: 'usr_1', accessKey: 'ak', authMode: 'hybrid', posixUid: 100001, posixGid: 100000, isProtected: false, active: true, createdUtc: '2026-12-01T00:00:00Z', lastUpdateUtc: '2026-12-01T00:00:00Z' }, secretKey: 'sk' });
    });
    const scope = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch }).tenant('ten_1');
    const user = await scope.users.create({ email: 'a@b.c', posixUid: 5000, posixGid: 5000 });
    expect([user.posixUid, user.posixGid]).toEqual([100000, 100000]);
    const secret = await scope.credentials.create({ userId: 'usr_1', posixUid: 5001 });
    expect([secret.credential.posixUid, secret.credential.posixGid]).toEqual([100001, 100000]);
    await scope.credentials.update('cre_1', { posixGid: 6000 });
    expect(f.requests[0].body).toEqual({ email: 'a@b.c', posixUid: 5000, posixGid: 5000 });
    expect(f.requests[1].body).toEqual({ userId: 'usr_1', posixUid: 5001 });
    expect(f.requests[2].body).toEqual({ posixGid: 6000 });
  });

  it('reads and updates the files and dataPlane.nfs settings', async () => {
    const f = fake((r) =>
      r.method === 'GET'
        ? json(200, {
            files: { allowedNfsMethods: ['kerberos'], enforceModeBits: true, posixIdFirst: 200000, posixIdLast: 300000 },
            dataPlane: { nfs: { enabled: true, serverHostnames: ['nfs.example'], port: 3049, rpcBindPort: 0, nsmPort: 662, enableNsmUdp: true, enableV3: false, snapshotDirectory: false, pemCertificateFile: '/etc/cert.pem', proxyProtocol: { enabled: true, trustedProxies: ['10.0.0.1'] } } },
          })
        : json(200, { settings: {}, appliedLive: ['Files.EnforceModeBits'], restartRequired: ['DataPlane.Nfs.Port'], warnings: [], persisted: true }),
    );
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    expect(await client.getFilesSettings()).toEqual({ allowedNfsMethods: ['kerberos'], allowedSmbMethods: ['accessKey', 'password', 'kerberos'], enforceModeBits: true, posixIdFirst: 200000, posixIdLast: 300000 });
    const nfs = await client.getNfsSettings();
    expect(nfs.enabled).toBe(true);
    expect(nfs.port).toBe(3049);
    expect(nfs.rpcBindPort).toBe(0);
    expect([nfs.nsmPort, nfs.enableNsmUdp]).toEqual([662, true]);
    expect(nfs.enableV3).toBe(false);
    expect(nfs.snapshotDirectory).toBe(false);
    expect(nfs.enableV42).toBe(true);
    expect(nfs.mountPort).toBe(20048);
    expect(nfs.pemCertificateFile).toBe('/etc/cert.pem');
    expect(nfs.clientCaPemFile).toBeNull();
    expect(nfs.proxyProtocol).toEqual({ enabled: true, trustedProxies: ['10.0.0.1'], headerTimeoutMs: 5000 });
    expect(toFilesSettings({})).toEqual({ allowedNfsMethods: ['tls', 'kerberos'], allowedSmbMethods: ['accessKey', 'password', 'kerberos'], enforceModeBits: false, posixIdFirst: 100000, posixIdLast: 2147483646 });
    const defaults = toNfsSettings({});
    expect([defaults.enabled, defaults.hostname, defaults.port, defaults.lockManagerPort, defaults.nsmPort, defaults.enableNsmUdp, defaults.maxConnections, defaults.maxIoBytes, defaults.attributeCacheMs, defaults.nodeTimeoutMs, defaults.nodeConnections, defaults.lockClientTimeoutSeconds, defaults.snapshotDirectory]).toEqual([
      false, '*', 2049, 32803, 0, false, 1024, 1048576, 1000, 30000, 64, 600, true,
    ]);
    await client.updateFilesSettings({ enforceModeBits: true });
    const result = await client.updateNfsSettings({ port: 3049, serverHostnames: ['nfs.example'], proxyProtocol: { enabled: false } });
    expect(result.restartRequired).toEqual(['DataPlane.Nfs.Port']);
    expect(f.requests[2].body).toEqual({ files: { enforceModeBits: true } });
    expect(f.requests[3].body).toEqual({ dataPlane: { nfs: { port: 3049, serverHostnames: ['nfs.example'], proxyProtocol: { enabled: false } } } });
  });

  it('types the new audit event, protocol, and auth scheme values', async () => {
    const events: WardenAuditEventType[] = ['fileProtocolsUpdated', 'fileHoldsReleased', 'clientCertificateRegistered', 'kerberosKeytabUploaded', 'posixIdsChanged'];
    const f = fake(() => json(200, page([{ id: 'aud_1', eventType: 'kerberosPrincipalMapped', protocol: 'nfs', authScheme: 'clientCertificate', principalType: 'credential', createdUtc: '2026-12-01T00:00:00Z' }], null, true)));
    const client = new WardenManagementClient(BASE, { apiKey: 'k', fetch: f.fetch });
    const records = await client.tenant('ten_1').audit.enumerate({ eventTypes: events, protocol: 'nfs' });
    expect(records.objects[0].protocol).toBe('nfs');
    expect(records.objects[0].authScheme).toBe('clientCertificate');
    expect(f.requests[0].body).toEqual({ eventTypes: events, protocol: 'nfs' });
    const smb: WardenAuditEventType[] = ['smbPasswordSet', 'smbPasswordRemoved', 'containerFileAccessUpdated'];
    await client.tenant('ten_1').audit.enumerate({ eventTypes: smb, protocol: 'smb' });
    expect(f.requests[1].body).toEqual({ eventTypes: smb, protocol: 'smb' });
  });
});
