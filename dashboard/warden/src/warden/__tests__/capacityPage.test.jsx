/**
 * Capacity through Warden (W16.6): a tenant sees what Warden can count for it (containers and objects, `-` for
 * bytes); a system administrator sees the node's figures and can switch to the active tenant.
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import AuthContext from '../auth/AuthContext.jsx';
import CapacityPage, { NO_FIGURE, TenantCapacityView } from '../views/dataPlane/CapacityPage.jsx';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const TENANT_STATS = {
  ContainerCount: 2,
  ObjectCount: 17,
  TotalBytes: null,
  StorageFreeBytes: null,
  Containers: [
    { Name: 'logs', ObjectCount: 5, TotalBytes: null },
    { Name: 'media', ObjectCount: 12, TotalBytes: null },
  ],
  TenantScoped: true,
};

function reply(status, json) {
  const body = JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

describe('Capacity, tenant view', () => {
  it('shows the tenant counts, - for bytes, and the containers by object count', async () => {
    i18n.changeLanguage('en');
    const client = { tenantStatistics: vi.fn(async () => TENANT_STATS) };
    render(
      <MemoryRouter>
        <AuthContext.Provider value={{ tenantId: 'ten_acme', tenantName: 'acme' }}>
          <AppContext.Provider value={{ client, notify: vi.fn() }}>
            <TenantCapacityView />
          </AppContext.Provider>
        </AuthContext.Provider>
      </MemoryRouter>,
    );
    expect(await screen.findByText(i18n.t('warden.capacity.tenantSubtitle', { tenant: 'acme' }))).toBeInTheDocument();
    expect(await screen.findByText('17')).toBeInTheDocument();
    expect(screen.getAllByText(i18n.t('warden.capacity.noTenantBytes'))).toHaveLength(2);
    const rows = screen.getAllByRole('row').slice(1);
    expect(within(rows[0]).getByText('media')).toBeInTheDocument();
    expect(within(rows[0]).getByText(NO_FIGURE)).toBeInTheDocument();
    expect(within(rows[1]).getByText('logs')).toBeInTheDocument();
    expect(client.tenantStatistics).toHaveBeenCalledTimes(1);
  });

  it('says the object total is unknown when a count failed', async () => {
    i18n.changeLanguage('en');
    const client = { tenantStatistics: vi.fn(async () => ({ ...TENANT_STATS, ObjectCount: null })) };
    render(
      <MemoryRouter>
        <AuthContext.Provider value={{ tenantId: 'ten_acme' }}>
          <AppContext.Provider value={{ client, notify: vi.fn() }}>
            <TenantCapacityView />
          </AppContext.Provider>
        </AuthContext.Provider>
      </MemoryRouter>,
    );
    expect(await screen.findByText(i18n.t('warden.capacity.objectsIncomplete', { count: 200 }))).toBeInTheDocument();
  });
});

describe('Capacity, by role', () => {
  function renderPage(whoami, tenantId, fetchMock) {
    vi.stubGlobal('fetch', fetchMock);
    i18n.changeLanguage('en');
    return render(
      <MemoryRouter>
        <AuthContext.Provider value={{ whoami, tenantId, tenantName: 'acme', dataUrl: 'http://127.0.0.1:8000', getToken: () => 'tok' }}>
          <AppContext.Provider value={{ notify: vi.fn() }}>
            <CapacityPage />
          </AppContext.Provider>
        </AuthContext.Provider>
      </MemoryRouter>,
    );
  }

  function node() {
    return vi.fn(async (url) => {
      const { pathname } = new URL(url);
      if (pathname === '/') return reply(200, { Name: 'PepperX', Version: '0.2.0', Mode: 'Durable' });
      if (pathname === '/v1.0/admin/stats') return reply(200, { Mode: 'Durable', TotalBytes: 2048, Containers: [{ Id: 'c1', Name: 'wx-abc', TotalBytes: 2048, ObjectCount: 3 }], Nodes: [] });
      if (pathname === '/v1.0/containers/enumerate') return reply(200, { Objects: [{ Name: 'media' }], TotalRecords: 1, EndOfResults: true });
      if (pathname.endsWith('/objects/enumerate')) return reply(200, { Objects: [], TotalRecords: 4, EndOfResults: true });
      return reply(404, { error: 'NotFound', message: pathname });
    });
  }

  it("shows a system administrator the node's figures, then the tenant's", async () => {
    const fetchMock = node();
    renderPage({ isAdmin: true }, 'ten_acme', fetchMock);
    expect(await screen.findByText('wx-abc')).toBeInTheDocument();
    expect(screen.getByText(i18n.t('warden.capacity.nodeNote'))).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: i18n.t('warden.capacity.views.tenant') }));
    expect(await screen.findByText(i18n.t('warden.capacity.tenantSubtitle', { tenant: 'acme' }))).toBeInTheDocument();
    expect(await screen.findByText('media')).toBeInTheDocument();
  });

  it('keeps the tenant view closed to a system administrator with no tenant chosen', async () => {
    renderPage({ isAdmin: true }, null, node());
    expect(await screen.findByText('wx-abc')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: i18n.t('warden.capacity.views.tenant') })).toBeDisabled();
  });

  it("never asks a tenant principal's way to /v1.0/admin/stats", async () => {
    const fetchMock = node();
    renderPage({ isAdmin: false, isTenantAdmin: true, tenantId: 'ten_acme' }, 'ten_acme', fetchMock);
    expect(await screen.findByText('media')).toBeInTheDocument();
    expect(screen.queryByRole('tab')).toBeNull();
    expect(fetchMock.mock.calls.some(([url]) => url.includes('/admin/'))).toBe(false);
  });
});
