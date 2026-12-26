/** FP29.3: identical denials on the Audit page share a row that can show each; every record stays its own. */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY } from '../auth/AuthContext.jsx';
import { groupDenials } from '../auditGroups.js';

const at = (seconds) => new Date(Date.UTC(2026, 11, 26, 12, 0, 0) - seconds * 1000).toISOString();
const denial = (id, seconds, more = {}) => ({
  id, createdUtc: at(seconds), requestId: `req_${id}`, eventType: 'authorizationDenied', authorizationResult: 'deniedImplicit', principalId: 'usr_v', protocol: 'nfs',
  requestType: 'WRITE', urlPath: '/shop/a.txt', denialReason: 'Role Viewer', ...more,
});
const ids = (groups) => groups.map((group) => group.map((record) => record.id));

describe('groupDenials', () => {
  it('groups what differs only in time and request, up to 10 seconds from the first, whatever is between', () => {
    expect(ids(groupDenials([denial('a', 0), denial('b', 1, { urlPath: '/shop/b.txt' }), denial('c', 2), denial('d', 10), denial('e', 11), denial('f', 12)]))).toEqual([['a', 'c', 'd'], ['b'], ['e', 'f']]);
  });

  it('groups in ascending order too', () => {
    expect(ids(groupDenials([denial('a', 9), denial('b', 0)]))).toEqual([['a', 'b']]);
  });

  it.each(['principalId', 'tenantId', 'protocol', 'requestType', 'urlPath', 'denialReason', 'requiredPermission', 'sourceIp'])('keeps denials with another %s apart', (field) => {
    expect(groupDenials([denial('a', 0), denial('b', 1, { [field]: 'other' })])).toHaveLength(2);
  });

  it('never groups anything but denials', () => {
    const signIn = { eventType: 'authSuccess', authorizationResult: null };
    expect(groupDenials([denial('a', 0, signIn), denial('b', 0, signIn)])).toHaveLength(2);
  });
});

describe('Activity > Audit', () => {
  const ADMIN = { principalType: 'User', principalId: 'usr_a', userId: 'usr_a', email: 'a@acme.test', tenantId: 'ten_acme', tenantName: 'acme', isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
  const reply = (status, json) => ({ ok: status < 300, status, headers: { get: () => null }, text: async () => JSON.stringify(json) });

  beforeEach(async () => {
    window.localStorage.clear();
    await i18n.changeLanguage('en');
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    window.localStorage.clear();
  });

  it('shows one row with the count, then each record, and deletes no record that is not on screen', async () => {
    const records = [denial('aud_1', 0), denial('aud_2', 1), denial('aud_3', 2), denial('aud_4', 3, { urlPath: '/shop/b.txt' })];
    vi.stubGlobal('fetch', vi.fn(async (url) => {
      const { pathname } = new URL(url);
      if (pathname === '/v1.0/whoami') return reply(200, ADMIN);
      if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.7.0', uptimeMs: 1 });
      if (pathname === '/v1.0/tenants/ten_acme/audit') return reply(200, { objects: records, totalRecords: 60, endOfResults: false });
      return reply(404, { error: 'NotFound', message: pathname });
    }));
    window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: 'http://127.0.0.1:9000', dataUrl: 'http://127.0.0.1:8000', principalType: 'User' }));
    render(
      <MemoryRouter initialEntries={['/dashboard/activity/audit']}>
        <App />
      </MemoryRouter>,
    );

    const show = await screen.findByRole('button', { name: '3 identical, show each' });
    const table = within(screen.getByRole('table'));
    expect(table.getAllByRole('row')).toHaveLength(3);
    expect(table.getAllByRole('checkbox').map((box) => box.disabled)).toEqual([false, true, false]);
    expect(document.querySelector('.table-pagination')).toHaveTextContent('60');

    fireEvent.click(show);
    expect(table.getAllByRole('row')).toHaveLength(5);
    expect(table.getAllByRole('checkbox').every((box) => !box.disabled)).toBe(true);
    expect(screen.queryByRole('dialog')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: '3 identical, show one row' }));
    expect(table.getAllByRole('row')).toHaveLength(3);
  });
});
