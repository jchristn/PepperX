/**
 * The administration pages against a mocked W15 management API (W16.7, D18): the tenant delete refused while
 * containers exist, the tenant nuke with typed confirmation, its incomplete result and retry, the user nuke, and the
 * `IsAdmin` / `IsTenantAdmin` toggles shown only to callers who may set them, and the credential form's user picker
 * (UT-10).
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';
import { initialValues } from '../components/RecordModal.jsx';
import { mayEditUser, mayNukeUser } from '../views/admin/resources.jsx';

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
const ACME = { id: 'ten_acme', name: 'acme', isProtected: false, active: true, createdUtc: '2026-12-09T00:00:00Z' };
const USERS = [
  { id: 'usr_ed', tenantId: 'ten_acme', email: 'ed@acme.test', firstName: 'Ed', isAdmin: false, isTenantAdmin: false, active: true, createdUtc: '2026-12-09T00:00:00Z' },
  { id: 'usr_root', tenantId: 'ten_acme', email: 'root@acme.test', firstName: 'Root', isAdmin: true, isTenantAdmin: false, active: true, createdUtc: '2026-12-09T00:00:00Z' },
];

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

function mockServer({ whoami = ADMIN, nukeAnswers = [] } = {}) {
  const nukes = [...nukeAnswers];
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/tenants' && method === 'GET') return reply(200, { objects: [ACME], totalRecords: 1 });
    if (pathname === '/v1.0/tenants/ten_acme' && method === 'GET') return reply(200, ACME);
    if (pathname === '/v1.0/tenants/ten_gone' && method === 'GET') return reply(404, { error: 'NotFound', message: 'Not found.' });
    if (pathname === '/v1.0/tenants/ten_acme' && method === 'DELETE') {
      return reply(409, { error: 'TenantHasContainers', message: 'The tenant still has 2 container(s).', details: { containerCount: 2 } });
    }
    if (pathname === '/v1.0/tenants/ten_acme/nuke') return nukes.shift() ?? reply(500, { error: 'Unexpected', message: 'no more answers' });
    if (pathname === '/v1.0/tenants/ten_acme/users' && method === 'GET') {
      const search = (new URL(url).searchParams.get('search') || '').toLowerCase();
      const found = USERS.filter((user) => !search || `${user.firstName} ${user.email}`.toLowerCase().includes(search));
      return reply(200, { objects: found, totalRecords: found.length });
    }
    const userRead = pathname.match(/^\/v1\.0\/tenants\/ten_acme\/users\/(usr_[a-z]+)$/);
    if (userRead && method === 'GET') {
      const user = USERS.find((entry) => entry.id === userRead[1]);
      return user ? reply(200, user) : reply(404, { error: 'NotFound', message: 'The user does not exist.' });
    }
    if (pathname === '/v1.0/tenants/ten_acme/credentials' && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === '/v1.0/tenants/ten_acme/credentials' && method === 'PUT') {
      const body = JSON.parse(init.body);
      return reply(201, { credential: { id: 'cred_1', tenantId: 'ten_acme', accessKey: 'access_1', authMode: 'hybrid', active: true, ...body }, secretKey: 'secret_1' });
    }
    if (pathname === '/v1.0/tenants/ten_acme/users/usr_ed/nuke') return reply(200, { tenantId: 'ten_acme', userId: 'usr_ed', credentialsDeleted: 2, sessionsDeleted: 1 });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path, whoami) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

async function openRowMenu(name) {
  fireEvent.click(await screen.findByRole('button', { name: `Actions for ${name}` }));
  return screen.findByRole('menu');
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('tenants (D18)', () => {
  it('explains a delete refused because containers remain', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/tenants', ADMIN);
    const menu = await openRowMenu('acme');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Delete' }));
    fireEvent.change(await screen.findByLabelText('Type acme to confirm'), { target: { value: 'acme' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Delete' }).at(-1));
    expect(await screen.findByText('acme still has containers')).toBeInTheDocument();
    expect(screen.getByText('The tenant was not deleted: it still has 2 containers.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open container registry' })).toBeInTheDocument();
  });

  it('nukes a tenant after the ID is typed, shows an incomplete result, and retries', async () => {
    const incomplete = reply(503, {
      error: 'TenantNukeIncomplete',
      message: '1 backend container(s) could not be deleted.',
      details: { tenantId: 'ten_acme', completed: false, containersDeleted: 1, remainingContainers: [{ containerId: 'wct1', name: 'images', backendName: 'wx-1', reason: 'backend unavailable' }], scriptFailures: ['node-2: connection refused'] },
    });
    const done = reply(200, { tenantId: 'ten_acme', completed: true, containersDeleted: 1, usersDeleted: 3, auditRecordId: 'aud_1' });
    const fetchMock = mockServer({ nukeAnswers: [incomplete, done] });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/tenants', ADMIN);

    const menu = await openRowMenu('acme');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Nuke tenant' }));
    const button = screen.getAllByRole('button', { name: 'Nuke tenant' }).at(-1);
    expect(button).toBeDisabled();
    fireEvent.change(screen.getByLabelText('To confirm, type this tenant ID'), { target: { value: 'ten_acme' } });
    fireEvent.click(button);

    expect(await screen.findByText('Not finished.')).toBeInTheDocument();
    expect(screen.getByText('node-2: connection refused')).toBeInTheDocument();
    expect(screen.getByText('backend unavailable')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Run again' }));
    expect(await screen.findByText(/Done\. Everything listed below was deleted/)).toBeInTheDocument();
    expect(screen.getByText('aud_1')).toBeInTheDocument();

    const nukeCalls = fetchMock.mock.calls.filter(([url]) => url.includes('/nuke'));
    expect(nukeCalls).toHaveLength(2);
    expect(nukeCalls[0][0]).toBe(`${BASE}/v1.0/tenants/ten_acme/nuke?confirm=ten_acme`);
    expect(nukeCalls[0][1].method).toBe('DELETE');
  });
});

describe('users (D18 flags and nuke)', () => {
  it('shows a tenant administrator the IsTenantAdmin toggle but not IsAdmin, and no nuke for a system administrator', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: TENANT_ADMIN }));
    renderAt('/dashboard/users', TENANT_ADMIN);
    fireEvent.click(await screen.findByRole('button', { name: /Add/ }));
    expect(await screen.findByLabelText('Tenant administrator')).toBeInTheDocument();
    expect(screen.queryByLabelText('System administrator')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    const rootMenu = await openRowMenu('Root');
    expect(within(rootMenu).queryByRole('menuitem', { name: 'Nuke user' })).not.toBeInTheDocument();
    expect(within(rootMenu).queryByRole('menuitem', { name: 'Edit' })).not.toBeInTheDocument();
  });

  it('lets a system administrator set IsAdmin and nuke a user', async () => {
    window.localStorage.setItem(TENANT_KEY, JSON.stringify('ten_acme'));
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/users', ADMIN);
    fireEvent.click(await screen.findByRole('button', { name: /Add/ }));
    expect(await screen.findByLabelText('System administrator')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    const menu = await openRowMenu('Ed');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Nuke user' }));
    fireEvent.change(await screen.findByLabelText("To confirm, type the user's email"), { target: { value: 'ed@acme.test' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Nuke user' }).at(-1));
    await waitFor(() => expect(fetchMock.mock.calls.some(([url, init]) => url === `${BASE}/v1.0/tenants/ten_acme/users/usr_ed/nuke` && init.method === 'DELETE')).toBe(true));
    expect(await screen.findByText(/Done\./)).toBeInTheDocument();
  });
});

describe('users page and administrator records', () => {
  it('tells a signed-in administrator record where it is listed', async () => {
    vi.stubGlobal('fetch', mockServer());
    window.localStorage.setItem(TENANT_KEY, 'ten_acme');
    renderAt('/dashboard/access/users', ADMIN);
    expect(await screen.findByText(/belong to no tenant and are not listed here/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Administrators' })).toHaveAttribute('href', '/dashboard/system/administrators');
  });

  it('says nothing to a tenant administrator', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: TENANT_ADMIN }));
    renderAt('/dashboard/access/users', TENANT_ADMIN);
    expect(await screen.findByText('ed@acme.test')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open Administrators' })).not.toBeInTheDocument();
  });
});

describe('remembered tenant', () => {
  it('forgets a tenant that no longer exists, so tenant pages ask for one', async () => {
    window.localStorage.setItem(TENANT_KEY, JSON.stringify('ten_gone'));
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/users', ADMIN);
    expect(await screen.findByText('Choose a tenant')).toBeInTheDocument();
    expect(window.localStorage.getItem(TENANT_KEY)).toBeNull();
  });
});

describe('credentials (UT-10 user picker)', () => {
  it('finds the owner by name and sends the user ID', async () => {
    const fetchMock = mockServer({ whoami: TENANT_ADMIN });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/credentials', TENANT_ADMIN);
    fireEvent.click(await screen.findByRole('button', { name: /Add/ }));

    const owner = await screen.findByRole('combobox', { name: /Owner/ });
    fireEvent.change(within(owner.closest('form')).getByLabelText(/^Name/), { target: { value: 'ci' } });
    fireEvent.focus(owner);
    fireEvent.change(owner, { target: { value: 'ed' } });
    const option = await screen.findByRole('option', { name: /Ed <ed@acme\.test>/ });
    expect(screen.queryByRole('option', { name: /Root/ })).not.toBeInTheDocument();
    fireEvent.mouseDown(option);

    expect(owner).toHaveValue('usr_ed');
    expect(screen.getByText('Selected: Ed <ed@acme.test>')).toBeInTheDocument();
    // jsdom does not submit a form from a button outside it (the modal footer's form="..."), so submit the form.
    fireEvent.submit(owner.closest('form'));
    await waitFor(() => {
      const create = fetchMock.mock.calls.find(([url, init]) => url.endsWith('/v1.0/tenants/ten_acme/credentials') && init.method === 'PUT');
      expect(JSON.parse(create[1].body)).toMatchObject({ name: 'ci', userId: 'usr_ed' });
    });
  });

  it('still takes a pasted user ID and says whose it is', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: TENANT_ADMIN }));
    renderAt('/dashboard/credentials', TENANT_ADMIN);
    fireEvent.click(await screen.findByRole('button', { name: /Add/ }));

    const owner = await screen.findByRole('combobox', { name: /Owner/ });
    fireEvent.change(owner, { target: { value: 'usr_root' } });
    expect(await screen.findByText('Selected: Root <root@acme.test>')).toBeInTheDocument();
    expect(owner).toHaveValue('usr_root');
  });
});

describe('rules', () => {
  it('decides who may nuke and edit a user as the server does', () => {
    const ed = USERS[0];
    const root = USERS[1];
    expect(mayNukeUser(ADMIN, 'ten_acme', root)).toBe(true);
    expect(mayNukeUser(TENANT_ADMIN, 'ten_acme', ed)).toBe(true);
    expect(mayNukeUser(TENANT_ADMIN, 'ten_acme', root)).toBe(false);
    expect(mayNukeUser(TENANT_ADMIN, 'ten_other', ed)).toBe(false);
    expect(mayNukeUser(TENANT_ADMIN, 'ten_acme', { id: 'usr_ta' })).toBe(false);
    expect(mayNukeUser({ ...TENANT_ADMIN, isTenantAdmin: false }, 'ten_acme', ed)).toBe(false);
    expect(mayNukeUser(ADMIN, 'ten_acme', { ...ed, isProtected: true })).toBe(false);
    expect(mayEditUser(TENANT_ADMIN, root)).toBe(false);
    expect(mayEditUser(ADMIN, root)).toBe(true);
  });

  it('matches camelCase enum values from the server to the form options', () => {
    const fields = [
      { name: 'authMode', type: 'select', options: [{ value: 'Hybrid' }, { value: 'DirectHeader' }] },
      { name: 'resourceTypes', type: 'multiselect', options: [{ value: 'Container' }, { value: 'Object' }] },
    ];
    expect(initialValues(fields, { authMode: 'hybrid', resourceTypes: ['container', 'object'] }, 'edit')).toEqual({ authMode: 'Hybrid', resourceTypes: ['Container', 'Object'] });
  });
});
