/**
 * Analytics through Warden (W16.6): the copied PepperX page, limited to the views the caller may read, with a note
 * that says what Warden narrows; a view a tenant may not read lands on the default one.
 */

import React from 'react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import AnalyticsViewSelect from '../../components/analytics/AnalyticsViewSelect.jsx';
import { ANALYTICS_TABS } from '../../utils/analytics.js';
import AuthContext from '../auth/AuthContext.jsx';
import { TENANT_ANALYTICS_TABS, WardenAnalyticsView, analyticsTabsFor } from '../views/dataPlane/AnalyticsPage.jsx';

afterEach(() => cleanup());

const TENANT_ADMIN = { principalType: 'User', isAdmin: false, isTenantAdmin: true, tenantId: 'ten_acme', permissions: [] };
const SYSTEM = { principalType: 'Administrator', isAdmin: true, fullAccess: true, permissions: [] };

/** A client whose every analytics call answers an empty view. */
function stubClient() {
  return new Proxy({}, { get: (_target, name) => (name === 'then' ? undefined : vi.fn(async () => ({ Series: [], Rows: [], Bins: [], Containers: [] }))) });
}

function renderAt(path, whoami) {
  i18n.changeLanguage('en');
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AuthContext.Provider value={{ whoami, tenantId: 'ten_acme' }}>
        <AppContext.Provider value={{ client: stubClient(), notify: vi.fn(), mode: 'Memory', endpoint: 'http://127.0.0.1:8000', warden: true }}>
          <Routes>
            <Route path="/dashboard/analytics/:tab" element={<WardenAnalyticsView />} />
          </Routes>
        </AppContext.Provider>
      </AuthContext.Provider>
    </MemoryRouter>,
  );
}

describe('Analytics views by role', () => {
  it('gives tenants only the views built from per-container rollups', () => {
    expect(analyticsTabsFor(false)).toEqual(TENANT_ANALYTICS_TABS);
    expect(analyticsTabsFor(true)).toEqual(ANALYTICS_TABS);
    for (const tab of ['requests', 'connections', 'uploads', 'capacity', 'inventory', 'keyspace']) expect(TENANT_ANALYTICS_TABS).not.toContain(tab);
  });

  it('lists only the given views and drops the groups left empty', () => {
    i18n.changeLanguage('en');
    render(<AnalyticsViewSelect value="protocols" onChange={() => {}} views={TENANT_ANALYTICS_TABS} />);
    const select = screen.getByRole('combobox');
    const values = [...select.querySelectorAll('option')].map((option) => option.value);
    expect(values.sort()).toEqual([...TENANT_ANALYTICS_TABS].sort());
    expect([...select.querySelectorAll('optgroup')].map((group) => group.label)).not.toContain(i18n.t('analytics.view.groups.resources'));
  });

  it('shows a tenant the tenant note and only its views, without the Grafana link', async () => {
    renderAt('/dashboard/analytics/protocols', TENANT_ADMIN);
    expect(await screen.findByText(i18n.t('warden.analytics.tenantNote'))).toBeInTheDocument();
    const select = await screen.findByLabelText(i18n.t('analytics.view.label'));
    expect(within(select).queryByText(i18n.t('analytics.tabs.connections'))).toBeNull();
    expect(within(select).getByText(i18n.t('analytics.tabs.latency'))).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('analytics.grafana'))).toBeNull();
  });

  it('sends a tenant who opens a node-wide view to the default view', async () => {
    renderAt('/dashboard/analytics/connections', TENANT_ADMIN);
    const select = await screen.findByLabelText(i18n.t('analytics.view.label'));
    expect(select).toHaveValue('protocols');
  });

  it('gives a system administrator every view and the system note', async () => {
    renderAt('/dashboard/analytics/protocols', SYSTEM);
    expect(await screen.findByText(i18n.t('warden.analytics.systemNote'))).toBeInTheDocument();
    const select = await screen.findByLabelText(i18n.t('analytics.view.label'));
    expect(within(select).getByText(i18n.t('analytics.tabs.connections'))).toBeInTheDocument();
  });
});
