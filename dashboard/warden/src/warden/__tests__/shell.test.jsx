/**
 * The Warden shell end to end against a mocked management API (W16.3, W16.4, W16.7, W16.9): sign-in, session
 * restore, role-gated navigation, the "not available on this server" state for W15 routes, and the pseudo locales.
 */

import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n, { setLocale } from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';

const BASE = 'http://127.0.0.1:9000';

const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const VIEWER = {
  principalType: 'User',
  principalId: 'usr1',
  email: 'viewer@example.com',
  tenantId: 'ten1',
  tenantName: 'Acme',
  isAdmin: false,
  isTenantAdmin: false,
  roles: ['Reader'],
  permissions: [{ name: 'read', type: 'Permit', resourceTypes: ['Object'], operationTypes: ['Read'], scope: 'Tenant', role: 'Reader' }],
  expiresUtc: '2030-01-01T00:00:00Z',
};

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

/** A management API with the W1, W4, and W6 routes; every W15 route answers 404 "No route matches". */
function mockServer({ whoami = ADMIN, login = 'ok', history = 'ok' } = {}) {
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.1.0', uptimeMs: 60_000 });
    if (pathname === '/v1.0/api/ready') return reply(200, { ready: true, draining: false });
    if (pathname === '/v1.0/token' && method === 'POST') {
      return login === 'ok' ? reply(200, { token: 'tok', expiresUtc: '2030-01-01T00:00:00Z' }) : reply(401, { error: 'NotAuthorized', message: 'Invalid credentials.' });
    }
    if (pathname === '/v1.0/token' && method === 'DELETE') return reply(204);
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname.startsWith('/v1.0/api/request-history') && history === 'forbidden') {
      return reply(403, { error: 'AuthorizationDenied', message: 'You are not allowed to do that.' });
    }
    if (pathname === '/v1.0/api/request-history/summary') return reply(200, { totalCount: 0, totalSuccess: 0, totalFailure: 0, buckets: [] });
    if (pathname === '/v1.0/api/request-history') return reply(200, { objects: [], totalRecords: 0 });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

function storeSession(whoami) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType }));
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  // Unmount before the real fetch is back: a page still mounted would otherwise send its next poll to whatever
  // answers on 127.0.0.1:9000 (a local Warden answers 401, which ends the next test's session).
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('sign-in', () => {
  it('signs an administrator in and lands on Home with the full sidebar', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/');

    fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'admin@example.com' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret-password' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    await waitFor(() => {
      const nav = screen.getByRole('navigation', { name: 'Main navigation' });
      expect(within(nav).getAllByRole('link').map((link) => link.textContent)).toEqual([
        'Home', 'Setup wizard', 'Data', 'Analytics', 'Tenants', 'Access', 'Activity', 'Cluster', 'Storage', 'Jobs', 'Controller', 'System', 'API Explorer',
      ]);
    });
    expect(await screen.findByText('System administrator')).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'Home' })).toBeInTheDocument();

    const tokenCall = fetchMock.mock.calls.find(([url, init]) => url.endsWith('/v1.0/token') && init.method === 'POST');
    expect(tokenCall[1].headers['x-email']).toBe('admin@example.com');
    expect(tokenCall[1].headers['x-password']).toBe('secret-password');
  });

  it('explains rejected credentials and stays on the login page', async () => {
    vi.stubGlobal('fetch', mockServer({ login: 'fail' }));
    renderAt('/');
    fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'admin@example.com' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'wrong' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByText('Those credentials were not accepted.')).toBeInTheDocument();
  });

  it('lays the sign-in method switch out at the width of the fields beneath it', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/');
    const group = await screen.findByRole('group', { name: 'Sign-in method' });
    expect(group).toHaveClass('warden-login-method');
    expect(within(group).getAllByRole('button')).toHaveLength(2);

    // jsdom does no layout, so the rule itself is checked: the switch stretches across the card and the options
    // share it equally, at every breakpoint (no media query overrides it).
    const css = readFileSync(resolve(dirname(fileURLToPath(import.meta.url)), '../warden.css'), 'utf8');
    const rule = css.match(/\.warden-login-method \{([^}]*)\}/)[1];
    expect(rule).toMatch(/align-self: stretch/);
    expect(rule).toMatch(/width: 100%/);
    expect(css).toMatch(/\.warden-login-method \.segmented-option \{[^}]*flex: 1 1 0/);
    expect(css.match(/warden-login-method/g)).toHaveLength(2);
  });

  it('sends a signed-out visitor from a deep link back to login', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/users');
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
  });
});

describe('roles and missing routes', () => {
  it('restores a viewer session and hides administration pages', async () => {
    storeSession(VIEWER);
    vi.stubGlobal('fetch', mockServer({ whoami: VIEWER }));
    renderAt('/dashboard/home');

    const nav = await screen.findByRole('navigation', { name: 'Main navigation' });
    // A viewer with Object:Read: Data (objects, uploads, search), Access (only their effective permissions), Activity
    // (request history), System (only Server). No Tenants, Analytics, Node, or Setup.
    expect(within(nav).getAllByRole('link').map((link) => link.textContent)).toEqual(['Home', 'Data', 'Access', 'Activity', 'System', 'API Explorer']);
    expect(await screen.findByText('Viewer')).toBeInTheDocument();
  });

  it('says request history is not available for the role on Home when it is refused (UT-08)', async () => {
    storeSession(VIEWER);
    const fetchMock = mockServer({ whoami: VIEWER, history: 'forbidden' });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/home');

    await waitFor(() => expect(screen.getAllByText('Not available for your role.')).toHaveLength(2));
    expect(fetchMock.mock.calls.some(([url]) => new URL(url).pathname === '/v1.0/api/request-history/summary')).toBe(true);
    expect(screen.queryByText('None')).not.toBeInTheDocument();
    expect(screen.queryByText('No activity in this window.')).not.toBeInTheDocument();
    expect(screen.queryByText('Requests')).not.toBeInTheDocument();
    expect(screen.queryByText('Success rate')).not.toBeInTheDocument();
    expect(screen.queryByText('Inspect access denials')).not.toBeInTheDocument();
  });

  it('keeps the request KPIs on Home when request history answers', async () => {
    storeSession(VIEWER);
    vi.stubGlobal('fetch', mockServer({ whoami: VIEWER }));
    renderAt('/dashboard/home');

    expect(await screen.findByText('Success rate')).toBeInTheDocument();
    expect(screen.queryByText('Not available for your role.')).not.toBeInTheDocument();
  });

  it('offers the last 60 days of request history on Home and asks for six-hour buckets', async () => {
    storeSession(VIEWER);
    const fetchMock = mockServer({ whoami: VIEWER });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/home');

    fireEvent.click(await screen.findByRole('button', { name: 'Last 60 days' }));
    await waitFor(() => {
      const summaries = fetchMock.mock.calls.map(([url]) => new URL(url)).filter((url) => url.pathname === '/v1.0/api/request-history/summary');
      const last = summaries[summaries.length - 1];
      expect(last.searchParams.get('bucketMinutes')).toBe('360');
      expect((Date.parse(last.searchParams.get('toUtc')) - Date.parse(last.searchParams.get('fromUtc'))) / 86_400_000).toBeCloseTo(60, 3);
    });
    expect(screen.getByRole('button', { name: 'Last 60 days' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.queryByRole('button', { name: 'Last 90 days' })).toBeNull();
  });

  it('leaves the tenant count off Home and fills the KPI row without a gap', async () => {
    storeSession(ADMIN);
    window.localStorage.setItem(TENANT_KEY, 'null');
    vi.stubGlobal('fetch', mockServer());
    const { container } = renderAt('/dashboard/home');

    expect(await screen.findByText('Success rate')).toBeInTheDocument();
    const row = container.querySelector('.warden-home-kpis');
    expect(within(row).queryByText('Tenants')).not.toBeInTheDocument();
    expect(row.children).toHaveLength(4);
    expect(within(row).queryByText('Users')).not.toBeInTheDocument();
    expect(within(row).queryByText('Credentials')).not.toBeInTheDocument();
  });

  it('shows "not allowed" when a viewer types an administration URL', async () => {
    storeSession(VIEWER);
    vi.stubGlobal('fetch', mockServer({ whoami: VIEWER }));
    renderAt('/dashboard/tenants');
    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('shows "not available on this server" for a W15 route', async () => {
    storeSession(ADMIN);
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/tenants');
    expect(await screen.findByText('Not available on this server yet')).toBeInTheDocument();
    expect(screen.getByText(/GET \/v1\.0\/tenants/)).toBeInTheDocument();
  });

  it('asks an administrator to choose a tenant on a tenant page', async () => {
    storeSession(ADMIN);
    window.localStorage.setItem(TENANT_KEY, 'null');
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/users');
    expect(await screen.findByText('Choose a tenant')).toBeInTheDocument();
  });

  it('shows the effective permissions of the signed-in principal', async () => {
    storeSession(VIEWER);
    vi.stubGlobal('fetch', mockServer({ whoami: VIEWER }));
    renderAt('/dashboard/effective-permissions');
    expect(await screen.findByText('Your permissions')).toBeInTheDocument();
    expect(await screen.findByText('Reader', { selector: '.badge, span' })).toBeInTheDocument();
  });
});

describe('tenant switcher', () => {
  it('lists every tenant, past the first page', async () => {
    const tenants = Array.from({ length: 150 }, (_, index) => ({ id: `ten${index}`, name: `Tenant ${String(index).padStart(3, '0')}` }));
    const base = mockServer();
    const fetchMock = vi.fn(async (url, init = {}) => {
      const parsed = new URL(url);
      if (parsed.pathname !== '/v1.0/tenants') return base(url, init);
      const skip = Number(parsed.searchParams.get('skip'));
      const max = Math.min(Number(parsed.searchParams.get('maxResults')), 100);
      const objects = tenants.slice(skip, skip + max);
      return reply(200, { objects, totalRecords: tenants.length, endOfResults: skip + objects.length >= tenants.length });
    });
    storeSession(ADMIN);
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/home');

    const select = await screen.findByTitle('Switch tenant');
    await waitFor(() => expect(within(select).getByRole('option', { name: 'Tenant 149' })).toBeInTheDocument());
    expect(within(select).getAllByRole('option')).toHaveLength(151);
  });
});

describe('pseudo locales', () => {
  it('expands strings in en-XA with no raw keys', async () => {
    vi.stubGlobal('fetch', mockServer());
    setLocale('en-XA');
    renderAt('/');
    const buttons = await screen.findAllByRole('button', { name: /\[.*\]/ });
    expect(buttons.length).toBeGreaterThan(0);
    expect(document.body.textContent).not.toMatch(/warden\.[a-z]+\.[a-z]/i);
  });

  it('switches the document to right to left in ar-XB', async () => {
    vi.stubGlobal('fetch', mockServer());
    setLocale('ar-XB');
    renderAt('/');
    await screen.findAllByRole('button');
    await waitFor(() => expect(document.documentElement.dir).toBe('rtl'));
    expect(document.body.textContent).not.toMatch(/warden\.[a-z]+\.[a-z]/i);
    setLocale('en');
  });
});
