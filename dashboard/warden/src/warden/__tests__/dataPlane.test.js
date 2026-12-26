/**
 * The data plane client (W16.6): PepperX's REST paths, sent to Warden's REST port with the session token and the
 * active tenant, and Warden's camelCase refusals read like PepperX's PascalCase errors.
 */

import { afterEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../i18n/index.js';
import WardenDataClient, { STATS_CONTAINER_LIMIT, downloadFileName } from '../api/dataPlaneClient.js';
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
    vi.stubGlobal('fetch', vi.fn(async () => reply(401, { error: 'NotAuthorized', message: 'The token has expired.' })));
    const listener = vi.fn();
    window.addEventListener(UNAUTHORIZED_EVENT, listener);
    const client = new WardenDataClient(DATA, { getToken: () => 'tok' });
    const error = await client.serverInfo().catch((caught) => caught);
    window.removeEventListener(UNAUTHORIZED_EVENT, listener);
    expect(error.status).toBe(401);
    expect(error.errorType).toBe('NotAuthorized');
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

describe('tenant-scoped statistics for the summary cards', () => {
  function routeFetch(containers, counts, failing = []) {
    return vi.fn(async (url, init) => {
      const body = init.body ? JSON.parse(init.body) : {};
      if (url.endsWith('/v1.0/admin/stats')) return reply(403, { error: 'Forbidden', message: 'system administrators only' });
      if (url.endsWith('/v1.0/containers/enumerate')) {
        const items = containers.slice(body.Skip, body.Skip + body.MaxResults).map((name) => ({ Name: name }));
        const end = body.Skip + items.length >= containers.length;
        return reply(200, { Objects: items, TotalRecords: containers.length, EndOfResults: end });
      }
      const match = /\/v1\.0\/containers\/([^/]+)\/objects\/enumerate$/.exec(url);
      if (match) {
        const name = decodeURIComponent(match[1]);
        if (failing.includes(name)) return reply(403, { error: 'Forbidden', message: 'denied' });
        expect(body.MaxResults).toBe(1);
        return reply(200, { Objects: [], TotalRecords: counts[name] ?? 0, EndOfResults: true });
      }
      return reply(404, { error: 'NotFound', message: url });
    });
  }

  it('counts the tenant containers and objects through the data plane, never /v1.0/admin/stats', async () => {
    const fetchMock = routeFetch(['media', 'logs'], { media: 3, logs: 4 });
    vi.stubGlobal('fetch', fetchMock);
    const client = new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    const stats = await client.statistics();
    expect(stats.ContainerCount).toBe(2);
    expect(stats.ObjectCount).toBe(7);
    expect(stats.TotalBytes).toBeNull();
    expect(stats.StorageFreeBytes).toBeNull();
    expect(stats.Containers).toEqual([
      { Name: 'media', ObjectCount: 3, TotalBytes: null },
      { Name: 'logs', ObjectCount: 4, TotalBytes: null },
    ]);
    expect(fetchMock.mock.calls.some(([url]) => url.includes('/admin/stats'))).toBe(false);
    for (const [, init] of fetchMock.mock.calls) expect(init.headers['x-tenant-guid']).toBe('ten_acme');
  });

  it('pages through every container', async () => {
    const names = Array.from({ length: 130 }, (_, index) => `c${index}`);
    const fetchMock = routeFetch(names, {});
    vi.stubGlobal('fetch', fetchMock);
    const stats = await new WardenDataClient(DATA, { getToken: () => 'tok' }).statistics();
    expect(stats.ContainerCount).toBe(130);
    expect(stats.Containers).toHaveLength(130);
    expect(stats.ObjectCount).toBe(0);
  });

  it('leaves the object total unknown when a count fails', async () => {
    vi.stubGlobal('fetch', routeFetch(['media', 'secret'], { media: 3 }, ['secret']));
    const stats = await new WardenDataClient(DATA, { getToken: () => 'tok' }).statistics();
    expect(stats.ContainerCount).toBe(2);
    expect(stats.ObjectCount).toBeNull();
    expect(stats.Containers[1]).toEqual({ Name: 'secret', ObjectCount: null, TotalBytes: null });
  });

  it('stops counting objects past the container limit', async () => {
    const names = Array.from({ length: STATS_CONTAINER_LIMIT + 5 }, (_, index) => `c${index}`);
    vi.stubGlobal('fetch', routeFetch(names, {}));
    const stats = await new WardenDataClient(DATA, { getToken: () => 'tok' }).statistics();
    expect(stats.ContainerCount).toBe(STATS_CONTAINER_LIMIT + 5);
    expect(stats.Containers).toHaveLength(STATS_CONTAINER_LIMIT);
    expect(stats.ObjectCount).toBeNull();
  });
});

describe('object downloads through the data plane', () => {
  it('names the file after the last segment of a text key and falls back to object', () => {
    expect(downloadFileName('reports/2026/summary.pdf')).toBe('summary.pdf');
    expect(downloadFileName('a:b*c?.txt')).toBe('a_b_c_.txt');
    expect(downloadFileName('folder/')).toBe('folder');
    expect(downloadFileName('..')).toBe('object');
    expect(downloadFileName('')).toBe('object');
    expect(downloadFileName({ Key: null, KeyBase64: '/w==' })).toBe('object');
  });

  it('fetches the payload with the session headers and saves it from a blob', async () => {
    const blob = new Blob(['hello']);
    const fetchMock = vi.fn(async () => ({ ok: true, status: 200, headers: { get: () => null }, blob: async () => blob }));
    vi.stubGlobal('fetch', fetchMock);
    // jsdom has no object URLs.
    const createObjectURL = vi.fn(() => 'blob:download');
    const revokeObjectURL = vi.fn();
    URL.createObjectURL = createObjectURL;
    URL.revokeObjectURL = revokeObjectURL;
    const clicked = [];
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function record() {
      clicked.push({ href: this.getAttribute('href'), download: this.download });
    });
    const client = new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    const name = await client.downloadObject('media', 'docs/a b.txt');
    click.mockRestore();
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe(`${DATA}/v1.0/containers/media/object?key=docs%2Fa%20b.txt`);
    expect(init.method).toBe('GET');
    expect(init.headers.Authorization).toBe('Bearer tok');
    expect(init.headers['x-tenant-guid']).toBe('ten_acme');
    expect(name).toBe('a b.txt');
    expect(createObjectURL).toHaveBeenCalledWith(blob);
    expect(clicked).toEqual([{ href: 'blob:download', download: 'a b.txt' }]);
    await new Promise((resolve) => setTimeout(resolve, 5));
    expect(revokeObjectURL).toHaveBeenCalledWith('blob:download');
    delete URL.createObjectURL;
    delete URL.revokeObjectURL;
  });

  it('raises the refusal instead of saving an error page', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => reply(403, { error: 'AccessDenied', message: 'Not permitted.' })));
    const client = new WardenDataClient(DATA, { getToken: () => 'tok' });
    const error = await client.downloadObject('media', 'k').catch((caught) => caught);
    expect(error.status).toBe(403);
    expect(error.message).toBe('Not permitted.');
  });
});

describe('node pages and the analytics catalog', () => {
  it("reads the node's own /v1.0/admin/stats on a node page and the tenant figures otherwise", async () => {
    const fetchMock = vi.fn(async (url) => (url.endsWith('/v1.0/admin/stats') ? reply(200, { Mode: 'Memory', ContainerCount: 9 }) : reply(200, { Objects: [], TotalRecords: 0, EndOfResults: true })));
    vi.stubGlobal('fetch', fetchMock);
    const node = new WardenDataClient(DATA, { getToken: () => 'tok', nodeScope: true });
    expect(node.tenantScoped).toBe(false);
    expect(await node.statistics()).toEqual({ Mode: 'Memory', ContainerCount: 9 });
    const tenant = new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    expect(tenant.tenantScoped).toBe(true);
    const stats = await tenant.statistics();
    expect(stats.TenantScoped).toBe(true);
    expect(fetchMock.mock.calls.filter(([url]) => url.endsWith('/v1.0/admin/stats'))).toHaveLength(1);
  });

  it("builds a tenant's catalog from its own containers and never asks for the node's", async () => {
    const fetchMock = vi.fn(async (url) => {
      if (url.includes('/admin/analytics/catalog')) return reply(403, { error: 'AuthorizationDenied', message: 'system administrators only' });
      return reply(200, { Objects: [{ Id: 'wct_1', Name: 'media' }, { Id: 'wct_2', Name: 'logs' }], TotalRecords: 2, EndOfResults: true });
    });
    vi.stubGlobal('fetch', fetchMock);
    const catalog = await new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme' }).analyticsCatalog({ range: 'day' });
    expect(catalog.TenantScoped).toBe(true);
    expect(catalog.Containers).toEqual([{ Id: 'wct_1', Name: 'media' }, { Id: 'wct_2', Name: 'logs' }]);
    expect(catalog.Operations).toEqual([]);
    expect(catalog.Enabled).toBeNull();
    expect(fetchMock.mock.calls.some(([url]) => url.includes('/catalog'))).toBe(false);
  });

  it('asks the node for its catalog when the caller is a system administrator', async () => {
    const fetchMock = vi.fn(async () => reply(200, { Enabled: true, Containers: [{ Id: 'ctr_1', Name: 'wx-abc' }] }));
    vi.stubGlobal('fetch', fetchMock);
    const catalog = await new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme', systemAdmin: true }).analyticsCatalog({});
    expect(catalog.Enabled).toBe(true);
    expect(fetchMock.mock.calls[0][0]).toContain('/v1.0/admin/analytics/catalog');
  });
});

describe('a refused request', () => {
  it('names the permission that is missing, in the reader’s language', async () => {
    const client = new WardenDataClient('http://127.0.0.1:8000', { getToken: () => 't', getTenantId: () => 'ten_a' });
    const body = { error: 'AuthorizationDenied', message: 'The request is not permitted.', details: { reason: 'no permission grants Object:Create', requiredPermission: 'object:create' } };
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: false, status: 403, headers: { get: () => null }, text: async () => JSON.stringify(body) })));
    try {
      await i18n.changeLanguage('en');
      await expect(client.createContainer('x')).rejects.toMatchObject({ errorType: 'AuthorizationDenied', message: 'You are not allowed to do this. It needs the permission object:create; a tenant administrator can give it.' });
      await i18n.changeLanguage('de');
      await expect(client.createContainer('x')).rejects.toMatchObject({ message: expect.stringContaining('Berechtigung object:create') });
    } finally {
      await i18n.changeLanguage('en');
      vi.unstubAllGlobals();
    }
  });
});
