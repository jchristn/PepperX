/**
 * Multi-delete on the administration pages (`ResourcePage` with the shared `DataTable` `bulkDelete`) against a mocked
 * management API: a tenant-scoped page (Users) with the caller's own row and a system administrator left
 * unselectable, partial failures named by row, the protected system tenant and built-in roles, the caller's own
 * session, and no checkboxes for a caller who may not delete.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';

const BASE = 'http://127.0.0.1:9000';
const ADMIN = { principalType: 'administrator', principalId: 'adm_me', sessionId: 'ses_me', email: 'admin@pepperx', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const TENANT_ADMIN = {
  principalType: 'user',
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
const AUDIT_READER = {
  principalType: 'user',
  principalId: 'usr_view',
  userId: 'usr_view',
  tenantId: 'ten_acme',
  tenantName: 'acme',
  isAdmin: false,
  isTenantAdmin: false,
  fullAccess: false,
  roles: ['Viewer'],
  permissions: [{ name: 'Read audit', type: 'permit', resourceTypes: ['audit'], operationTypes: ['read'], scope: 'tenant' }],
  expiresUtc: '2030-01-01T00:00:00Z',
};

const created = '2026-12-09T00:00:00Z';
const user = (id, firstName, extra = {}) => ({ id, tenantId: 'ten_acme', firstName, email: `${firstName.toLowerCase()}@acme.test`, isAdmin: false, isTenantAdmin: false, active: true, createdUtc: created, ...extra });

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

/** A management API whose collections lose a record on a successful DELETE; `refuse` maps an ID to an error reply. */
function mockServer({ whoami, collections, refuse = {} }) {
  const store = Object.fromEntries(Object.entries(collections).map(([path, items]) => [path, [...items]]));
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/tenants/ten_acme' && method === 'GET') return reply(200, { id: 'ten_acme', name: 'acme', active: true, createdUtc: created });
    if (store[pathname] && method === 'GET') return reply(200, { objects: store[pathname], totalRecords: store[pathname].length });
    if (method === 'DELETE') {
      const slash = pathname.lastIndexOf('/');
      const parent = pathname.slice(0, slash);
      const id = pathname.slice(slash + 1);
      if (refuse[id]) return refuse[id];
      if (store[parent]) {
        store[parent] = store[parent].filter((item) => item.id !== id);
        return reply(204);
      }
    }
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path, whoami) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType, sessionId: whoami.sessionId }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

const deletes = (fetchMock) => fetchMock.mock.calls.filter(([, init]) => init?.method === 'DELETE').map(([url]) => new URL(url).pathname);

async function confirmBulk(label = 'Delete selected', count = null) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  const dialog = await screen.findByRole('dialog');
  if (count !== null) fireEvent.change(within(dialog).getByLabelText(`Type ${count} to confirm`), { target: { value: String(count) } });
  fireEvent.click(within(dialog).getByRole('button', { name: label }));
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('users (tenant-scoped)', () => {
  it('leaves the caller and a system administrator unselectable, deletes the rest, and names a refused row', async () => {
    const fetchMock = mockServer({
      whoami: TENANT_ADMIN,
      collections: {
        '/v1.0/tenants/ten_acme/users': [
          user('usr_ta', 'Tess', { isTenantAdmin: true }),
          user('usr_root', 'Root', { isAdmin: true }),
          user('usr_ed', 'Ed'),
          user('usr_flo', 'Flo'),
        ],
      },
      refuse: { usr_flo: reply(409, { error: 'Conflict', message: 'The user still owns a credential in use.' }) },
    });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/access/users', TENANT_ADMIN);

    const self = await screen.findByRole('checkbox', { name: 'Tess cannot be selected: You cannot delete yourself' });
    expect(self).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Root cannot be selected: Only a system administrator can delete a system administrator' })).toBeDisabled();

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    expect(screen.getByText('2 selected')).toBeInTheDocument();
    await confirmBulk();

    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('Deleted 1 of 2. These could not be deleted and stay selected:')).toBeInTheDocument();
    expect(within(alert).getByText('Flo')).toBeInTheDocument();
    expect(within(alert).getByText('The user still owns a credential in use.')).toBeInTheDocument();
    expect(deletes(fetchMock).sort()).toEqual(['/v1.0/tenants/ten_acme/users/usr_ed', '/v1.0/tenants/ten_acme/users/usr_flo']);
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'Select Ed' })).not.toBeInTheDocument());
    expect(screen.getByRole('checkbox', { name: 'Select Flo' })).toBeChecked();
  });
});

describe('where system administrators are', () => {
  it('tells an administrator that its own account is listed under System > Administrators', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: ADMIN, collections: {} }));
    renderAt('/dashboard/access/users', ADMIN);
    expect(await screen.findByRole('link', { name: i18n.t('warden.pages.users.openAdmins') })).toHaveAttribute('href', '/dashboard/system/administrators');
  });

  it('says nothing to a tenant administrator', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: TENANT_ADMIN, collections: { '/v1.0/tenants/ten_acme/users': [user('usr_ed', 'Ed')] } }));
    renderAt('/dashboard/access/users', TENANT_ADMIN);
    await screen.findByText('Ed');
    expect(screen.queryByRole('link', { name: i18n.t('warden.pages.users.openAdmins') })).not.toBeInTheDocument();
  });
});

describe('protected rows', () => {
  it('never selects the system tenant, and asks for the count before deleting tenants', async () => {
    const fetchMock = mockServer({
      whoami: ADMIN,
      collections: {
        '/v1.0/tenants': [
          { id: 'default', name: 'Default', isProtected: true, active: true, createdUtc: created },
          { id: 'ten_a', name: 'alpha', isProtected: false, active: true, createdUtc: created },
          { id: 'ten_b', name: 'beta', isProtected: false, active: true, createdUtc: created },
        ],
      },
      refuse: { ten_b: reply(409, { error: 'TenantHasContainers', message: 'The tenant still has 2 container(s).', details: { containerCount: 2 } }) },
    });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/tenancy/tenants', ADMIN);

    const system = await screen.findByRole('checkbox', { name: 'Default cannot be selected: The system tenant cannot be deleted' });
    expect(system).toBeDisabled();
    expect(system).toHaveAttribute('title', 'The system tenant cannot be deleted');
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    expect(system).not.toBeChecked();
    await confirmBulk('Delete selected', 2);

    expect(await screen.findByText('The tenant still has 2 container(s).')).toBeInTheDocument();
    expect(deletes(fetchMock)).not.toContain('/v1.0/tenants/default');
    expect(deletes(fetchMock).sort()).toEqual(['/v1.0/tenants/ten_a', '/v1.0/tenants/ten_b']);
  });

  it('leaves built-in roles unselectable', async () => {
    window.localStorage.setItem(TENANT_KEY, JSON.stringify('ten_acme'));
    vi.stubGlobal(
      'fetch',
      mockServer({
        whoami: ADMIN,
        collections: {
          '/v1.0/tenants/ten_acme/roles': [
            { id: 'rol_admin', name: 'Admin', isBuiltIn: true, createdUtc: created },
            { id: 'rol_custom', name: 'Custom', isBuiltIn: false, createdUtc: created },
          ],
        },
      }),
    );
    renderAt('/dashboard/access/roles', ADMIN);
    expect(await screen.findByRole('checkbox', { name: 'Admin cannot be selected: Built-in roles cannot be deleted' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Select Custom' })).toBeEnabled();
  });

  it('revokes selected sessions but never the caller\'s own', async () => {
    window.localStorage.setItem(TENANT_KEY, JSON.stringify('ten_acme'));
    const fetchMock = mockServer({
      whoami: ADMIN,
      collections: {
        '/v1.0/tenants/ten_acme/sessions': [
          { id: 'ses_me', administratorId: 'adm_me', principalType: 'administrator', expiresUtc: '2030-01-01T00:00:00Z', createdUtc: created },
          { id: 'ses_old', userId: 'usr_ed', principalType: 'user', expiresUtc: '2030-01-01T00:00:00Z', revokedUtc: created, createdUtc: created },
          { id: 'ses_ed', userId: 'usr_ed', principalType: 'user', expiresUtc: '2030-01-01T00:00:00Z', createdUtc: created },
        ],
      },
    });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/activity/sessions', ADMIN);

    expect(await screen.findByRole('checkbox', { name: /^ses_me cannot be selected: This is your current session/ })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'ses_old cannot be selected: Already revoked' })).toBeDisabled();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    expect(screen.getByText('1 selected')).toBeInTheDocument();
    await confirmBulk('Revoke selected');
    await waitFor(() => expect(deletes(fetchMock)).toEqual(['/v1.0/tenants/ten_acme/sessions/ses_ed']));
  });
});

describe('roles', () => {
  it('draws no checkboxes for a caller who may read but not delete', async () => {
    vi.stubGlobal(
      'fetch',
      mockServer({
        whoami: AUDIT_READER,
        collections: { '/v1.0/tenants/ten_acme/audit': [{ id: 'aud_1', eventType: 'authSuccess', principalId: 'usr_view', createdUtc: created }] },
      }),
    );
    renderAt('/dashboard/activity/audit', AUDIT_READER);
    expect(await screen.findByText('usr_view')).toBeInTheDocument();
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
  });
});
