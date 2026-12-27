/**
 * The API client, the access helpers, and the session timing (W16.3, W16.7): no React, no DOM beyond `window`.
 */

import { afterEach, describe, expect, it, vi } from 'vitest';

import { buildQuery, createTransport, fillPath, UNAUTHORIZED_EVENT, WardenApiError } from '../api/transport.js';
import { listAll, toEnumerationQuery, toPage, MAX_RESULTS } from '../api/enumeration.js';
import WardenApi, { ASSUMED_ROUTE_IDS, COLLECTIONS, WARDEN_ROUTES } from '../api/wardenApi.js';
import { allows, can, roleBadge } from '../auth/access.js';
import { refreshDelay } from '../auth/AuthContext.jsx';
import { loginErrorKey } from '../views/LoginView.jsx';
import { changedBody, flattenSettings } from '../views/SettingsView.jsx';
import { curlFor, previewPath } from '../views/ApiExplorerView.jsx';
import { requestWindow } from '../views/RequestHistoryView.jsx';
import SERVER_ROUTES from './fixtures/management-routes.json';

const BASE = 'http://127.0.0.1:9000';

function reply(status, json, headers = {}) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: (name) => headers[name] ?? null }, text: async () => body };
}

afterEach(() => vi.restoreAllMocks());

describe('transport', () => {
  it('builds queries without empty values and fills path parameters encoded', () => {
    expect(buildQuery({ a: 1, b: '', c: undefined, d: 'x y' })).toBe('?a=1&d=x+y');
    expect(buildQuery({})).toBe('');
    expect(fillPath('/v1.0/tenants/{tenantGuid}/users/{userGuid}', { tenantGuid: 't 1', userGuid: 'u/2' })).toBe('/v1.0/tenants/t%201/users/u%2F2');
    expect(() => fillPath('/v1.0/tenants/{tenantGuid}', {})).toThrow(/tenantGuid/);
  });

  it('sends the token, language, and correlation ID, and parses JSON', async () => {
    const fetchImpl = vi.fn(async () => reply(200, { ok: true }));
    const transport = createTransport({ baseUrl: `${BASE}/`, getToken: () => 'tok', getLocale: () => 'de', fetchImpl });
    await expect(transport.request('GET', '/v1.0/whoami', { query: { x: 1 } })).resolves.toEqual({ ok: true });
    const [url, init] = fetchImpl.mock.calls[0];
    expect(url).toBe(`${BASE}/v1.0/whoami?x=1`);
    expect(init.headers.Authorization).toBe('Bearer tok');
    expect(init.headers['Accept-Language']).toBe('de');
    expect(init.headers['x-correlation-id']).toBeTruthy();
  });

  it('normalizes ErrorResponse and recognizes a missing route', async () => {
    const fetchImpl = vi.fn(async () => reply(404, { error: 'NotFound', message: 'No route matches GET /v1.0/tenants', requestId: 'r1' }));
    const transport = createTransport({ baseUrl: BASE, fetchImpl });
    const error = await transport.request('GET', '/v1.0/tenants').catch((caught) => caught);
    expect(error).toBeInstanceOf(WardenApiError);
    expect(error.status).toBe(404);
    expect(error.code).toBe('NotFound');
    expect(error.requestId).toBe('r1');
    expect(error.isMissingRoute).toBe(true);
  });

  it('treats a record 404 as a normal failure, not a missing route', async () => {
    const fetchImpl = vi.fn(async () => reply(404, { error: 'NotFound', message: 'User not found.' }));
    const error = await createTransport({ baseUrl: BASE, fetchImpl }).request('GET', '/v1.0/x').catch((caught) => caught);
    expect(error.isMissingRoute).toBe(false);
  });

  it('reports an unreachable server as a network error', async () => {
    const fetchImpl = vi.fn(async () => {
      throw new TypeError('Failed to fetch');
    });
    const error = await createTransport({ baseUrl: BASE, fetchImpl }).request('GET', '/v1.0/x').catch((caught) => caught);
    expect(error.status).toBe(0);
    expect(error.isNetworkError).toBe(true);
  });

  it('announces a 401 on an authenticated call', async () => {
    const listener = vi.fn();
    window.addEventListener(UNAUTHORIZED_EVENT, listener);
    const fetchImpl = vi.fn(async () => reply(401, { error: 'NotAuthorized', message: 'expired' }));
    await createTransport({ baseUrl: BASE, getToken: () => 'tok', fetchImpl }).request('GET', '/v1.0/whoami').catch(() => null);
    window.removeEventListener(UNAUTHORIZED_EVENT, listener);
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('reads Retry-After on 429', async () => {
    const fetchImpl = vi.fn(async () => reply(429, { error: 'TooManyRequests', message: 'slow down' }, { 'Retry-After': '30' }));
    const error = await createTransport({ baseUrl: BASE, fetchImpl }).request('POST', '/v1.0/token', { authenticated: false }).catch((caught) => caught);
    expect(error.retryAfterSeconds).toBe(30);
  });
});

describe('enumeration', () => {
  it('turns table state into EnumerationQuery parameters', () => {
    expect(toEnumerationQuery({ page: 3, pageSize: 25, ordering: 'NameAscending', search: 'a' })).toEqual({ maxResults: 25, skip: 50, ordering: 'NameAscending', search: 'a' });
    expect(toEnumerationQuery({ pageSize: 99999 }).maxResults).toBe(MAX_RESULTS);
    expect(toEnumerationQuery({ ordering: 'Sideways' }).ordering).toBeUndefined();
    expect(toEnumerationQuery({ page: 4, continuationToken: 'c' })).toMatchObject({ skip: 0, continuationToken: 'c' });
  });

  it('reads camelCase and PascalCase results', () => {
    expect(toPage({ objects: [1], totalRecords: 9, endOfResults: false }).items).toEqual([1]);
    expect(toPage({ Objects: [2], TotalRecords: 4 }).totalRecords).toBe(4);
    expect(toPage(null)).toMatchObject({ items: [], totalRecords: 0, endOfResults: true });
  });

  it('lists every tenant across pages, advancing by what the server returned', async () => {
    const all = Array.from({ length: 250 }, (_, index) => ({ id: `ten${index}`, name: `Tenant ${String(index).padStart(3, '0')}` }));
    // The server clamps the page size to 100, below the 1000 asked for.
    const fetchImpl = vi.fn(async (url) => {
      const query = new URL(url).searchParams;
      const skip = Number(query.get('skip'));
      const max = Math.min(Number(query.get('maxResults')), 100);
      const objects = all.slice(skip, skip + max);
      return reply(200, { objects, totalRecords: all.length, endOfResults: skip + objects.length >= all.length });
    });
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    const items = await listAll(api.collection('tenants').list, { ordering: 'NameAscending' });
    expect(items).toHaveLength(250);
    expect(items[249].id).toBe('ten249');
    expect(fetchImpl).toHaveBeenCalledTimes(3);
    const first = new URL(fetchImpl.mock.calls[0][0]);
    expect(first.pathname).toBe('/v1.0/tenants');
    expect(first.searchParams.get('ordering')).toBe('NameAscending');
    expect(new URL(fetchImpl.mock.calls[2][0]).searchParams.get('skip')).toBe('200');
  });

  it('stops listing at the limit and on an empty page', async () => {
    const list = vi.fn(async (state, filters) => ({ items: [filters.skip, filters.skip + 1], totalRecords: 99, endOfResults: false }));
    expect(await listAll(list, { limit: 5 })).toEqual([0, 1, 2, 3, 4]);
    const empty = vi.fn(async () => ({ items: [], totalRecords: 10, endOfResults: false }));
    expect(await listAll(empty)).toEqual([]);
    expect(empty).toHaveBeenCalledTimes(1);
  });
});

describe('route table', () => {
  it('matches the live server: every route exists, none is assumed', () => {
    const server = new Set(SERVER_ROUTES.routes);
    for (const [id, route] of Object.entries(WARDEN_ROUTES)) {
      expect(route.path.startsWith('/'), id).toBe(true);
      expect(server.has(`${route.method} ${route.path}`), `${id} ${route.method} ${route.path}`).toBe(!route.assumed);
    }
    expect(ASSUMED_ROUTE_IDS).toEqual([]);
  });

  it('lists proxy nodes and instances through every page of the standard paged result', async () => {
    const nodes = Array.from({ length: 3 }, (_, index) => ({ id: `10.0.0.${index + 1}`, hostname: `10.0.0.${index + 1}`, healthy: true, reportedBy: 'warden-a' }));
    const fetchImpl = vi.fn(async (url) => {
      const { pathname, searchParams } = new URL(url);
      const skip = Number(searchParams.get('skip'));
      if (pathname === '/v1.0/proxy/nodes') {
        // The server pages at 2 here, below the size asked for.
        const objects = nodes.slice(skip, skip + 2);
        return reply(200, { success: true, objects, totalRecords: nodes.length, recordsRemaining: nodes.length - skip - objects.length, endOfResults: skip + objects.length >= nodes.length });
      }
      return reply(200, { success: true, objects: [{ id: 'warden-a', self: true, alive: true, leases: ['maintenance'] }], totalRecords: 1, endOfResults: true });
    });
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    expect((await api.proxyNodes()).map((node) => node.id)).toEqual(['10.0.0.1', '10.0.0.2', '10.0.0.3']);
    expect(await api.proxyInstances()).toEqual([{ id: 'warden-a', self: true, alive: true, leases: ['maintenance'] }]);
    const paths = fetchImpl.mock.calls.map(([url]) => new URL(url).pathname + '?skip=' + new URL(url).searchParams.get('skip'));
    expect(paths).toEqual(['/v1.0/proxy/nodes?skip=0', '/v1.0/proxy/nodes?skip=2', '/v1.0/proxy/instances?skip=0']);
  });

  it('drains by address or instance name and undrains, with the node ID encoded', async () => {
    const fetchImpl = vi.fn(async () => reply(200, { id: '10.0.0.7', drainRequested: true }));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    await api.drainNode('10.0.0.7');
    await api.drainNode('node-rest@10.0.0.7');
    await api.undrainNode('10.0.0.7');
    await api.drainNode('fd00::7', false);
    expect(fetchImpl.mock.calls.map(([url, init]) => `${init.method} ${url.replace(BASE, '')}`)).toEqual([
      'POST /v1.0/proxy/nodes/10.0.0.7/drain',
      'POST /v1.0/proxy/nodes/node-rest%4010.0.0.7/drain',
      'POST /v1.0/proxy/nodes/10.0.0.7/undrain',
      'POST /v1.0/proxy/nodes/fd00%3A%3A7/undrain',
    ]);
  });

  it('has a route for everything the server offers except the Swagger page', () => {
    const ours = new Set(Object.values(WARDEN_ROUTES).map((route) => `${route.method} ${route.path}`));
    const unused = SERVER_ROUTES.routes.filter((route) => !ours.has(route));
    expect(unused).toEqual(['GET /swagger']);
  });

  it('confirms a tenant nuke with the tenant ID and reports an incomplete nuke', async () => {
    const partial = { tenantId: 'ten1', completed: false, remainingContainers: [{ name: 'images', reason: 'backend down' }] };
    const fetchImpl = vi.fn(async () => reply(503, { error: 'TenantNukeIncomplete', message: '1 backend container(s) could not be deleted.', details: partial }));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    const error = await api.nukeTenant('ten1', 'ten1').catch((caught) => caught);
    const [url, init] = fetchImpl.mock.calls[0];
    expect(url).toBe(`${BASE}/v1.0/tenants/ten1/nuke?confirm=ten1`);
    expect(init.method).toBe('DELETE');
    expect(error.code).toBe('TenantNukeIncomplete');
    expect(error.details.remainingContainers).toHaveLength(1);
  });

  it('nukes a user, clones a role with a name, and sets a RESP index', async () => {
    const fetchImpl = vi.fn(async () => reply(200, {}));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    await api.nukeUser('ten1', 'usr1');
    await api.cloneRole('ten1', 'rol1', { name: 'Copy' });
    await api.setRespIndex('ten1', 'wct1', '4');
    await api.setFileAccess('ten1', 'wct1', { smb: false });
    await api.fileProtocolsConnect('ten1');
    await api.pruneAudit(null, '2026-01-01T00:00:00Z');
    expect(fetchImpl.mock.calls.map(([url, init]) => `${init.method} ${url.replace(BASE, '')} ${init.body || ''}`)).toEqual([
      'DELETE /v1.0/tenants/ten1/users/usr1/nuke ',
      'POST /v1.0/tenants/ten1/roles/rol1/clone {"name":"Copy"}',
      'PUT /v1.0/tenants/ten1/containers/wct1/resp-index {"index":4}',
      'PUT /v1.0/tenants/ten1/containers/wct1/file-access {"smb":false}',
      'GET /v1.0/tenants/ten1/file-protocols/connect ',
      'POST /v1.0/audit/prune {"olderThanUtc":"2026-01-01T00:00:00Z"}',
    ]);
  });

  it('points every collection operation at a known route', () => {
    for (const [name, definition] of Object.entries(COLLECTIONS)) {
      for (const routeId of Object.values(definition.routes)) expect(WARDEN_ROUTES[routeId], `${name} ${routeId}`).toBeTruthy();
    }
  });

  it('lists a tenant collection under the tenant with paging parameters', async () => {
    const fetchImpl = vi.fn(async () => reply(200, { objects: [{ id: 'u1' }], totalRecords: 1 }));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    const page = await api.collection('users', 'ten1').list({ page: 2, pageSize: 10 });
    expect(page.items).toEqual([{ id: 'u1' }]);
    expect(fetchImpl.mock.calls[0][0]).toBe(`${BASE}/v1.0/tenants/ten1/users?maxResults=10&skip=10`);
  });

  it('signs in with email and password headers and no token', async () => {
    const fetchImpl = vi.fn(async () => reply(200, { token: 'x', expiresUtc: '2030-01-01T00:00:00Z' }));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 'old', fetchImpl });
    await api.issueToken({ method: 'password', email: 'a@b.c', password: 'pw', tenantId: 't1' });
    const [url, init] = fetchImpl.mock.calls[0];
    expect(url).toBe(`${BASE}/v1.0/token`);
    expect(init.method).toBe('POST');
    expect(init.headers['x-email']).toBe('a@b.c');
    expect(init.headers['x-password']).toBe('pw');
    expect(init.headers['x-tenant-guid']).toBe('t1');
    expect(init.headers.Authorization).toBeUndefined();
  });

  it('signs in with an access key', async () => {
    const fetchImpl = vi.fn(async () => reply(200, { token: 'x' }));
    await new WardenApi({ baseUrl: BASE, fetchImpl }).issueToken({ method: 'accessKey', accessKey: 'AK', secretKey: 'SK' });
    const init = fetchImpl.mock.calls[0][1];
    expect(init.headers['x-access-key']).toBe('AK');
    expect(init.headers['x-secret-key']).toBe('SK');
  });
});

describe('access', () => {
  const viewer = { principalType: 'User', permissions: [{ type: 'Permit', resourceTypes: ['Object'], operationTypes: ['Read'], scope: 'Tenant' }] };
  const operator = { principalType: 'User', permissions: [{ type: 'Permit', resourceTypes: ['Container'], operationTypes: ['Write'], scope: 'Tenant' }] };

  it('derives the role badge', () => {
    expect(roleBadge({ isAdmin: true })).toBe('globalAdmin');
    expect(roleBadge({ isTenantAdmin: true })).toBe('tenantAdmin');
    expect(roleBadge(operator)).toBe('operator');
    expect(roleBadge(viewer)).toBe('viewer');
  });

  it('badges the users docker/factory/seed_warden.py creates (whoami as Warden returns it)', () => {
    const viewRead = { name: 'View container contents', type: 'permit', resourceTypes: ['container', 'object', 'searchIndex', 'channel'], operationTypes: ['read'], scope: 'tenant', role: 'Viewer' };
    const seededViewer = { isAdmin: false, isTenantAdmin: false, fullAccess: false, roles: ['Viewer'], permissions: [viewRead] };
    const seededPublisher = {
      isAdmin: false,
      isTenantAdmin: false,
      fullAccess: false,
      roles: ['ReportPublisher', 'Viewer'],
      permissions: [
        { name: 'report-publisher-objects', type: 'permit', resourceTypes: ['container', 'object'], operationTypes: ['read', 'create', 'update'], scope: 'resource', resourceId: 'wct_reports', role: 'ReportPublisher' },
        viewRead,
      ],
    };
    const seededEditor = {
      isAdmin: false,
      isTenantAdmin: false,
      fullAccess: false,
      roles: ['Editor'],
      permissions: [
        { type: 'permit', resourceTypes: ['container'], operationTypes: ['read'], scope: 'tenant', role: 'Editor' },
        { type: 'permit', resourceTypes: ['object', 'searchIndex', 'channel'], operationTypes: ['read', 'write', 'delete'], scope: 'tenant', role: 'Editor' },
      ],
    };
    expect(roleBadge({ isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: ['TenantAdmin'] })).toBe('tenantAdmin');
    expect(roleBadge(seededEditor)).toBe('operator');
    expect(roleBadge(seededViewer)).toBe('viewer');
    expect(roleBadge(seededPublisher)).toBe('operator');
  });

  it('lets Write cover Create, Update, and Delete, and a tenant Deny win', () => {
    expect(can(operator, 'Container', 'Delete')).toBe(true);
    expect(can(operator, 'Container', 'Read')).toBe(false);
    const denied = { permissions: [...operator.permissions, { type: 'Deny', resourceTypes: ['Container'], operationTypes: ['Delete'], scope: 'Tenant' }] };
    expect(can(denied, 'Container', 'Delete')).toBe(false);
    expect(can(denied, 'Container', 'Create')).toBe(true);
  });

  it('reads camelCase permission summaries the same as PascalCase ones', () => {
    const camelOperator = { principalType: 'user', permissions: [{ type: 'permit', resourceTypes: ['container'], operationTypes: ['write'], scope: 'tenant' }] };
    expect(roleBadge(camelOperator)).toBe('operator');
    expect(can(camelOperator, 'Container', 'Delete')).toBe(true);
    expect(can(camelOperator, 'Container', 'Read')).toBe(false);
    const denied = { permissions: [...camelOperator.permissions, { type: 'deny', resourceTypes: ['container'], operationTypes: ['delete'], scope: 'tenant' }] };
    expect(can(denied, 'Container', 'Delete')).toBe(false);
    expect(can(denied, 'Container', 'Create')).toBe(true);
  });

  it('gates navigation requirements', () => {
    expect(allows(null, 'any')).toBe(false);
    expect(allows(viewer, 'any')).toBe(true);
    expect(allows(viewer, 'tenantAdmin')).toBe(false);
    expect(allows({ isTenantAdmin: true }, 'tenantAdmin')).toBe(true);
    expect(allows({ isTenantAdmin: true }, 'globalAdmin')).toBe(false);
    expect(allows(viewer, { resource: 'Object', operation: 'Read' })).toBe(true);
    expect(allows(viewer, { resource: 'Audit', operation: 'Read' })).toBe(false);
  });
});

describe('session and pages', () => {
  it('refreshes before expiry, never sooner than the floor', () => {
    const now = Date.parse('2026-12-09T00:00:00Z');
    expect(refreshDelay('2026-12-09T01:00:00Z', now, now)).toBe(48 * 60_000);
    expect(refreshDelay('2026-12-09T00:00:01Z', now, now)).toBe(5_000);
    expect(refreshDelay('not a date', now)).toBeNull();
  });

  it('maps sign-in failures to messages', () => {
    expect(loginErrorKey(null)).toBeNull();
    expect(loginErrorKey({ isNetworkError: true })).toBe('warden.auth.errorUnreachable');
    expect(loginErrorKey({ status: 401 })).toBe('warden.auth.errorInvalid');
    expect(loginErrorKey({ status: 429 })).toBe('warden.auth.errorRateLimited');
    expect(loginErrorKey({ status: 404 })).toBe('warden.auth.errorNotWarden');
  });

  it('sends only changed settings and never a redacted secret', () => {
    const settings = { logging: { level: 'Info', servers: [] }, database: { password: '[redacted]' }, overriddenFields: ['logging.level'] };
    const original = Object.fromEntries(flattenSettings(settings));
    expect(Object.keys(original)).toEqual(['logging.level', 'logging.servers', 'database.password']);
    expect(changedBody(original, { ...original })).toEqual({});
    expect(changedBody(original, { ...original, 'logging.level': 'Debug' })).toEqual({ logging: { level: 'Debug' } });
    expect(changedBody(original, { ...original, 'database.password': 'new' })).toEqual({ database: { password: 'new' } });
  });

  it('builds a curl command with a token placeholder', () => {
    const curl = curlFor({ baseUrl: BASE, method: 'PUT', path: '/v1.0/tenants', query: { a: '1' }, body: '{"name":"x"}' });
    expect(curl).toContain(`'${BASE}/v1.0/tenants?a=1'`);
    expect(curl).toContain('$WARDEN_TOKEN');
    expect(curl).toContain(`--data '{"name":"x"}'`);
    expect(previewPath('/v1.0/tenants/{tenantGuid}/users', {})).toBe('/v1.0/tenants/{tenantGuid}/users');
    expect(previewPath('/v1.0/tenants/{tenantGuid}/users', { tenantGuid: 't1' })).toBe('/v1.0/tenants/t1/users');
  });

  it('takes a chart bucket window from the URL, else the range', () => {
    const now = Date.parse('2026-12-09T12:00:00Z');
    const custom = requestWindow('day', new URLSearchParams('fromUtc=2026-12-09T10:00:00Z&toUtc=2026-12-09T10:15:00Z'), now);
    expect(custom).toMatchObject({ custom: true, fromUtc: '2026-12-09T10:00:00.000Z' });
    const sixty = requestWindow('sixtyDays', new URLSearchParams(''), now);
    expect(sixty.bucketMinutes).toBe(360);
    expect((Date.parse(sixty.toUtc) - Date.parse(sixty.fromUtc)) / 86_400_000).toBe(60);
    const ranged = requestWindow('hour', new URLSearchParams(''), now);
    expect(ranged).toMatchObject({ custom: false, fromUtc: '2026-12-09T11:00:00.000Z', bucketMinutes: 1 });
  });
});
