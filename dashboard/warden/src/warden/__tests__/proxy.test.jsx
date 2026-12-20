/**
 * The Proxy page (W14.5) against a mocked management API: nodes and replicas from the paged lists, the replica the
 * counts belong to, the drain deadline, drain and undrain behind a confirmation, and the 403 a non-system
 * administrator gets.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY } from '../auth/AuthContext.jsx';
import { answeredBy, nodeState } from '../views/admin/ProxyView.jsx';

const BASE = 'http://127.0.0.1:9000';
const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const TENANT_ADMIN = {
  principalType: 'User',
  principalId: 'usr_ta',
  userId: 'usr_ta',
  email: 'ta@acme.test',
  tenantId: 'ten_acme',
  tenantName: 'acme',
  isAdmin: false,
  isTenantAdmin: true,
  fullAccess: true,
  roles: [],
  permissions: [],
  expiresUtc: '2030-01-01T00:00:00Z',
};

const IN_ROTATION = {
  id: '10.0.0.5',
  hostname: '10.0.0.5',
  port: 8000,
  present: true,
  healthy: true,
  draining: false,
  drainRequested: false,
  lastCheckUtc: '2026-12-09T12:00:00Z',
  inFlightRequests: 3,
  tcpConnections: 2,
  webSocketConnections: 1,
  idle: false,
  surfaces: [
    { origin: 'node-rest', instance: 'node-rest@10.0.0.5', port: 8000, healthy: true, draining: false, inFlightRequests: 3, tcpConnections: 0 },
    { origin: 'node-resp', instance: 'node-resp@10.0.0.5', port: 6379, healthy: true, draining: false, inFlightRequests: 0, tcpConnections: 2 },
  ],
  reportedBy: 'warden-a-1f2e',
};
const DRAINING = {
  id: '10.0.0.6',
  hostname: '10.0.0.6',
  port: 8000,
  present: true,
  healthy: true,
  draining: true,
  drainRequested: true,
  drainStartedUtc: '2026-12-09T12:00:00Z',
  drainDeadlineUtc: '2026-12-09T12:00:30Z',
  lastCheckUtc: '2026-12-09T12:00:00Z',
  inFlightRequests: 0,
  tcpConnections: 0,
  webSocketConnections: 0,
  idle: true,
  surfaces: [],
  reportedBy: 'warden-a-1f2e',
};
const STORAGE_NODES = [
  { Id: 'stn_b', Hostname: 'storage-b', Address: 'http://10.0.1.12:8010', State: 'Down', LastSeenUtc: '2026-12-09T11:50:00Z' },
  { Id: 'stn_a', Hostname: 'storage-a', Address: 'http://10.0.1.11:8010', State: 'Healthy', LastSeenUtc: '2026-12-09T12:00:00Z' },
];
const INSTANCES = [
  { id: 'warden-a-1f2e', hostname: 'warden-a', version: '0.3.0', self: true, alive: true, draining: false, startedUtc: '2026-12-09T11:00:00Z', lastHeartbeatUtc: '2026-12-09T12:00:00Z', expiresUtc: '2026-12-09T12:00:30Z', leases: ['maintenance', 'reconciler'] },
  { id: 'warden-b-9c8d', hostname: 'warden-b', self: false, alive: true, draining: true, startedUtc: '2026-12-09T11:00:00Z', lastHeartbeatUtc: '2026-12-09T12:00:00Z', expiresUtc: '2026-12-09T12:00:30Z', leases: [] },
];

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

const page = (objects) => ({ success: true, maxResults: 1000, skip: 0, endOfResults: true, totalRecords: objects.length, recordsRemaining: 0, objects });

/** A page as PepperX answers it. */
const pascalPage = (items) => ({ Success: true, MaxResults: 1000, Skip: 0, EndOfResults: true, TotalRecords: items.length, RecordsRemaining: 0, Objects: items });

function mockServer({ whoami = ADMIN, nodes = [IN_ROTATION, DRAINING], instances = INSTANCES, deny = false, storage = () => reply(200, pascalPage(STORAGE_NODES)) } = {}) {
  const state = { nodes: nodes.map((node) => ({ ...node })) };
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/tenants' && method === 'GET') return reply(200, page([]));
    if (pathname.startsWith('/v1.0/proxy/') && deny) {
      return reply(403, { error: 'AuthorizationDenied', message: 'The request is not permitted.', details: { reason: 'system administrators only' } });
    }
    if (pathname === '/v1.0/proxy/nodes') return reply(200, page(state.nodes));
    if (pathname === '/v1.0/proxy/instances') return reply(200, page(instances));
    if (pathname === '/v1.0/admin/storage/nodes') return storage();
    const action = pathname.match(/^\/v1\.0\/proxy\/nodes\/([^/]+)\/(drain|undrain)$/);
    if (action && method === 'POST') {
      const address = decodeURIComponent(action[1]).split('@').pop();
      const node = state.nodes.find((entry) => entry.id === address);
      if (!node) return reply(404, { error: 'NotFound', message: `No node ${address} is known to this replica.` });
      const drain = action[2] === 'drain';
      Object.assign(node, drain
        ? { draining: true, drainRequested: true, drainStartedUtc: '2026-12-09T12:01:00Z', drainDeadlineUtc: '2026-12-09T12:01:30Z' }
        : { draining: false, drainRequested: false, drainStartedUtc: undefined, drainDeadlineUtc: undefined });
      return reply(200, node);
    }
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path, whoami = ADMIN) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

function rowOf(text) {
  return screen.getByText(text).closest('tr');
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  window.localStorage.clear();
});

describe('nodeState', () => {
  it('tells a recorded drain from one this replica has applied, a node leaving DNS, and a vanished node', () => {
    expect(nodeState({ present: true, draining: false, drainRequested: false })).toBe('inRotation');
    expect(nodeState({ present: true, draining: true, drainRequested: true })).toBe('draining');
    expect(nodeState({ present: true, draining: false, drainRequested: true })).toBe('drainPending');
    expect(nodeState({ present: true, draining: true, drainRequested: false })).toBe('leaving');
    expect(nodeState({ present: false, draining: true, drainRequested: true })).toBe('notResolving');
  });
});

describe('answeredBy', () => {
  const nodesFromA = [{ id: '10.0.0.5', reportedBy: 'warden-a-1f2e' }];
  const instancesFromB = [
    { id: 'warden-a-1f2e', self: false },
    { id: 'warden-b-9c8d', self: true },
  ];

  it('takes the replica from the node list, whichever replica answered the replica list', () => {
    expect(answeredBy(nodesFromA, instancesFromB)).toBe('warden-a-1f2e');
  });

  it('falls back to the replica list when there are no nodes, and to null with neither', () => {
    expect(answeredBy([], instancesFromB)).toBe('warden-b-9c8d');
    expect(answeredBy([], [])).toBeNull();
    expect(answeredBy(undefined, undefined)).toBeNull();
  });
});

describe('proxy page', () => {
  it('lists nodes with their state, deadline, and counts, names the replica that answered, and lists the replicas', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/proxy');

    expect(await screen.findByText('10.0.0.5:8000')).toBeInTheDocument();
    expect(screen.getByText(/are for the replica that answered, warden-a-1f2e/)).toBeInTheDocument();

    const busy = within(rowOf('10.0.0.5:8000'));
    expect(busy.getByText('In rotation')).toBeInTheDocument();
    expect(busy.getByText('3')).toBeInTheDocument();
    expect(busy.getByText('2')).toBeInTheDocument();
    expect(busy.getByRole('button', { name: 'Drain 10.0.0.5' })).toBeInTheDocument();

    const drained = within(rowOf('10.0.0.6:8000'));
    expect(drained.getByText('Draining')).toBeInTheDocument();
    expect(drained.getByText('Idle')).toBeInTheDocument();
    expect(drained.getByText('Passed')).toBeInTheDocument();
    expect(drained.getByRole('button', { name: 'Resume 10.0.0.6' })).toBeInTheDocument();

    const self = within(rowOf('warden-a-1f2e'));
    expect(self.getByText('This replica')).toBeInTheDocument();
    expect(self.getByText('0.3.0')).toBeInTheDocument();
    expect(within(rowOf('warden-b-9c8d')).getByText('Shutting down')).toBeInTheDocument();
    expect(within(rowOf('warden-b-9c8d')).getByText('Unknown')).toBeInTheDocument();
    expect(within(rowOf('warden-b-9c8d')).queryByText('This replica')).toBeNull();
  });

  it('marks the replica the banner names when the edge sends the two lists to different replicas', async () => {
    // The node list comes from warden-a, the replica list from warden-b (its self flag is on warden-b's row).
    const fromB = INSTANCES.map((instance) => ({ ...instance, version: '0.3.0', self: instance.id === 'warden-b-9c8d' }));
    vi.stubGlobal('fetch', mockServer({ instances: fromB }));
    renderAt('/dashboard/proxy');

    expect(await screen.findByText(/are for the replica that answered, warden-a-1f2e/)).toBeInTheDocument();
    await waitFor(() => expect(within(rowOf('warden-a-1f2e')).getByText('This replica')).toBeInTheDocument());
    expect(within(rowOf('warden-b-9c8d')).queryByText('This replica')).toBeNull();
    expect(screen.getAllByText('This replica')).toHaveLength(1);
    expect(screen.queryByText('Unknown')).toBeNull();
    expect(within(rowOf('warden-b-9c8d')).getByText('0.3.0')).toBeInTheDocument();
  });

  it('names and marks the replica that answered the replica list when there are no nodes', async () => {
    const fromB = INSTANCES.map((instance) => ({ ...instance, self: instance.id === 'warden-b-9c8d' }));
    vi.stubGlobal('fetch', mockServer({ nodes: [], instances: fromB }));
    renderAt('/dashboard/proxy');

    expect(await screen.findByText(/are for the replica that answered, warden-b-9c8d/)).toBeInTheDocument();
    await waitFor(() => expect(within(rowOf('warden-b-9c8d')).getByText('This replica')).toBeInTheDocument());
    expect(screen.getAllByText('This replica')).toHaveLength(1);
  });

  it('drains a node after confirmation and shows the deadline', async () => {
    const fetchMock = mockServer({ nodes: [IN_ROTATION] });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/proxy');

    fireEvent.click(await screen.findByRole('button', { name: 'Drain 10.0.0.5' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Drain controller?')).toBeInTheDocument();
    expect(within(dialog).getByText(/Applies on every Warden replica within 10 seconds/)).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Drain' }));
    expect(await screen.findByText('10.0.0.5 is draining.')).toBeInTheDocument();
    await waitFor(() => expect(within(rowOf('10.0.0.5:8000')).getByText('Draining')).toBeInTheDocument());
    expect(within(rowOf('10.0.0.5:8000')).getByText('Passed')).toBeInTheDocument();
    expect(screen.getByText(/this page refreshes every 5 seconds/)).toBeInTheDocument();

    const posts = fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST');
    expect(posts.map(([url]) => url)).toEqual([`${BASE}/v1.0/proxy/nodes/10.0.0.5/drain`]);
  });

  it('cancels a drain without calling the server, and resumes a drained node', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/proxy');

    fireEvent.click(await screen.findByRole('button', { name: 'Drain 10.0.0.5' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Resume 10.0.0.6' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Resume controller?')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Resume' }));
    expect(await screen.findByText('10.0.0.6 is back in rotation.')).toBeInTheDocument();
    await waitFor(() => expect(within(rowOf('10.0.0.6:8000')).getByText('In rotation')).toBeInTheDocument());

    const posts = fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST');
    expect(posts.map(([url]) => url)).toEqual([`${BASE}/v1.0/proxy/nodes/10.0.0.6/undrain`]);
  });

  it('shows a node\'s surfaces and the counts\' replica in its details', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/proxy');
    fireEvent.click(await screen.findByRole('button', { name: 'Details for 10.0.0.5' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Controller 10.0.0.5')).toBeInTheDocument();
    expect(within(dialog).getAllByText('node-resp@10.0.0.5').length).toBeGreaterThan(0);
    expect(within(dialog).getByText(/Counts are for warden-a-1f2e/)).toBeInTheDocument();
  });

  it('lists the storage nodes by name, read-only, with the way to the Cluster page', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/proxy');
    const first = await screen.findByRole('link', { name: 'storage-a' });
    expect(first).toHaveAttribute('href', '/dashboard/cluster/storage-nodes/stn_a');
    const card = first.closest('table');
    expect(within(card).getAllByRole('link').map((link) => link.textContent)).toEqual(['storage-a', 'storage-b']);
    expect(within(rowOf('storage-b')).getByText('Down')).toBeInTheDocument();
    expect(within(rowOf('storage-b')).getByText('10.0.1.12:8010')).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Drain|Resume/ })).toBeNull();
    expect(screen.getByRole('link', { name: 'See storage nodes on the Cluster page' })).toHaveAttribute('href', '/dashboard/cluster');
  });

  it('keeps the controllers when the storage nodes cannot be read, and tries again', async () => {
    let answers = 0;
    vi.stubGlobal('fetch', mockServer({ storage: () => (answers++ ? reply(200, pascalPage(STORAGE_NODES)) : reply(503, { Error: 'ServiceUnavailable', Message: 'The database does not answer.' })) }));
    renderAt('/dashboard/proxy');
    expect(await screen.findByText('The database does not answer.')).toBeInTheDocument();
    expect(await screen.findByText('10.0.0.5:8000')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByRole('link', { name: 'storage-a' })).toBeInTheDocument();
  });

  it('explains a vanished node before its drain record is removed', async () => {
    const gone = { ...DRAINING, id: '10.0.0.9', hostname: '10.0.0.9', present: false, healthy: false };
    vi.stubGlobal('fetch', mockServer({ nodes: [gone] }));
    renderAt('/dashboard/proxy');
    fireEvent.click(await screen.findByRole('button', { name: 'Resume 10.0.0.9' }));
    expect(within(rowOf('10.0.0.9:8000')).getByText('No longer resolves')).toBeInTheDocument();
    expect(await screen.findByText('The controller no longer resolves, so resuming removes its drain record.')).toBeInTheDocument();
  });

  it('says the role is not allowed when the server answers 403', async () => {
    vi.stubGlobal('fetch', mockServer({ deny: true }));
    renderAt('/dashboard/proxy');
    expect((await screen.findAllByText('Your role does not allow this.')).length).toBe(2);
    expect(screen.queryByText(/No route matches/)).not.toBeInTheDocument();
  });

  it('keeps tenant administrators out without calling the proxy routes', async () => {
    const fetchMock = mockServer({ whoami: TENANT_ADMIN });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/proxy', TENANT_ADMIN);
    expect(await screen.findByText('Your role does not allow this.')).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([url]) => url.includes('/v1.0/proxy/'))).toBe(false);
  });
});
