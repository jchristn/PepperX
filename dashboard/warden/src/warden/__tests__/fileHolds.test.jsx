/**
 * FP16.6, Activity > Open files and locks against a mocked management API: the camelCase records, the filters, the
 * release of one and of a client, a node that does not answer (503), and who may open the page.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';

const BASE = 'http://127.0.0.1:9000';
const T = '/v1.0/tenants/ten_acme';
const HOLDS = `${T}/file-protocols/holds`;

const TENANT_ADMIN = {
  principalType: 'user', principalId: 'usr_ta', userId: 'usr_ta', email: 'ta@acme.test', tenantId: 'ten_acme', tenantName: 'acme',
  isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z',
};
const EDITOR = {
  ...TENANT_ADMIN, isTenantAdmin: false, fullAccess: false, roles: ['Editor'],
  permissions: [{ name: 'edit', type: 'permit', resourceTypes: ['object', 'container'], operationTypes: ['read', 'write'], scope: 'tenant', role: 'Editor' }],
};
const ADMIN = { ...TENANT_ADMIN, principalType: 'administrator', principalId: 'adm_1', userId: null, tenantId: null, tenantName: null, isAdmin: true, isTenantAdmin: false };

const LOCK = {
  id: 'hold_1', kind: 'lock', protocol: 'nfs', clientProtocol: 'nfs4.1', clientId: 'nfs41:77', clientName: 'web1', container: 'shop', objectId: 12, path: 'db/main.lock', owner: 'x',
  access: 'none', deny: 'none', ranges: [{ offset: 0, length: 0, exclusive: true }], instanceId: 'warden-1', nodeId: 'node-a', instanceLive: true,
  sinceUtc: '2026-12-25T08:00:00Z', ageSeconds: 60, lastSeenUtc: null, expiresUtc: null, detached: false,
};
const OLD_SMB = { ...LOCK, id: 'hold_2', kind: 'open', protocol: 'smb', clientProtocol: 'smb', clientId: '0'.repeat(32), clientName: 'alice', access: 'both', deny: 'read', ranges: [] };

function reply(status, json) {
  return { ok: status < 300, status, headers: { get: () => null }, text: async () => (json === undefined ? '' : JSON.stringify(json)) };
}

function serve({ whoami = TENANT_ADMIN, list = () => reply(200, { objects: [LOCK, OLD_SMB], totalRecords: 2, endOfResults: true }), release } = {}) {
  const fetchMock = vi.fn(async (url, init = {}) => {
    const { pathname, searchParams } = new URL(url);
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.7.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === T) return reply(200, { id: 'ten_acme', name: 'acme', active: true });
    if (pathname === HOLDS) return list(Object.fromEntries(searchParams));
    if (pathname === `${HOLDS}/release`) return release(JSON.parse(init.body));
    return reply(404, { error: 'NotFound', message: `No route matches ${pathname}` });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const queries = (fetchMock) => fetchMock.mock.calls.map(([url]) => new URL(url)).filter((url) => url.pathname === HOLDS).map((url) => url.search);

function open(path = '/dashboard/activity/open-files') {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: 'user' }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

async function openMenu(client) {
  const row = (await screen.findByText(client)).closest('tr');
  fireEvent.click(within(row).getByRole('button', { name: /^Actions for/ }));
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('Activity > Open files and locks', () => {
  it('lists what the tenant\'s clients hold and filters it on the server', async () => {
    const fetchMock = serve();
    open();
    const row = (await screen.findByText('web1')).closest('tr');
    expect(within(row).getByText('shop/db/main.lock')).toBeInTheDocument();
    expect(within(row).getByText('The whole file, exclusive')).toBeInTheDocument();
    // The controller is a column to turn on, so that the row's actions fit beside the rest.
    expect(within(row).queryByText('through Warden')).toBeNull();
    expect(within(row).getByText('not known')).toBeInTheDocument();
    expect(screen.getByText('Others may not read')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Kind'), { target: { value: 'Open' } });
    fireEvent.change(screen.getByLabelText('Protocol'), { target: { value: 'Smb' } });
    await waitFor(() => expect(queries(fetchMock).at(-1)).toBe('?kind=Open&protocol=Smb&maxResults=25'));
  });

  it('releases one with a reason', async () => {
    const release = vi.fn(() => reply(200, { released: 1, pending: 0, failed: 0, items: [{ hold: LOCK, outcome: 'released', message: null }] }));
    serve({ release });
    open();
    await openMenu('web1');
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Release' }));
    const dialog = screen.getByRole('dialog', { name: 'Release this lock?' });
    expect(within(dialog).getByText(/An NFSv4 client gets an error on the file/)).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Reason (optional)'), { target: { value: 'web1 is gone' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await within(dialog).findByText('Released: 1. Pending: 0. Failed: 0.')).toBeInTheDocument();
    expect(release).toHaveBeenCalledWith({ id: 'hold_1', reason: 'web1 is gone' });
  });

  it('releases a client, shows what is pending, and offers that only for a client with an ID of its own', async () => {
    const release = vi.fn(() => reply(200, { released: 0, pending: 1, failed: 0, items: [{ hold: LOCK, outcome: 'pending', message: 'No answer yet.' }] }));
    const fetchMock = serve({ release });
    open();
    await openMenu('alice');
    expect(await screen.findByRole('menuitem', { name: /Release all of this client/ })).toHaveAttribute('aria-disabled', 'true');
    fireEvent.mouseDown(document.body);
    await openMenu('web1');
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Release all of this client' }));
    const dialog = screen.getByRole('dialog');
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Release' })).toBeEnabled());
    expect(queries(fetchMock).at(-1)).toBe('?clientId=nfs41%3A77&maxResults=50');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await within(dialog).findByText('No answer yet.')).toBeInTheDocument();
    expect(release).toHaveBeenCalledWith({ clientId: 'nfs41:77' });
  });

  it('says that no node answered, for the list and for a release', async () => {
    const unavailable = () => reply(503, { error: 'BackendUnavailable', message: 'x' });
    let lists = unavailable;
    serve({ list: () => lists(), release: unavailable });
    open();
    expect(await screen.findByText('No controller answered. Try again.')).toBeInTheDocument();
    lists = () => reply(200, { objects: [LOCK], totalRecords: 1 });
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await openMenu('web1');
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Release' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Release' }));
    expect(await screen.findByText(/It may have been released all the same/)).toBeInTheDocument();
  });

  it('is for administrators: an editor sees no tab and no list', async () => {
    const fetchMock = serve({ whoami: EDITOR });
    open();
    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open files and locks' })).not.toBeInTheDocument();
    expect(queries(fetchMock)).toEqual([]);
  });

  it('asks a system administrator to choose a tenant first', async () => {
    window.localStorage.setItem(TENANT_KEY, 'null');
    const fetchMock = serve({ whoami: ADMIN });
    open();
    expect(await screen.findByRole('heading', { level: 1, name: 'Open files and locks' })).toBeInTheDocument();
    expect(screen.getByText('Choose a tenant')).toBeInTheDocument();
    expect(queries(fetchMock)).toEqual([]);
  });
});
