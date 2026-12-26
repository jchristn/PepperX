/**
 * Analytics through Warden (W16.6): the copied PepperX page, limited to the views the caller may read, with a note
 * that says what Warden narrows; a view a tenant may not read lands on the default one.
 */

import React from 'react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import AnalyticsViewSelect from '../../components/analytics/AnalyticsViewSelect.jsx';
import de from '../../i18n/de.json';
import en from '../../i18n/en.json';
import es from '../../i18n/es.json';
import fr from '../../i18n/fr.json';
import ja from '../../i18n/ja.json';
import zh from '../../i18n/zh.json';
import { ANALYTICS_TABS, PROTOCOLS, PROTOCOL_STYLE } from '../../utils/analytics.js';
import AuthContext from '../auth/AuthContext.jsx';
import { TENANT_ANALYTICS_TABS, WardenAnalyticsView, analyticsTabsFor } from '../views/dataPlane/AnalyticsPage.jsx';

afterEach(() => cleanup());

const TENANT_ADMIN = { principalType: 'User', isAdmin: false, isTenantAdmin: true, tenantId: 'ten_acme', permissions: [] };
const SYSTEM = { principalType: 'Administrator', isAdmin: true, fullAccess: true, permissions: [] };

/** A client whose every analytics call answers an empty view. */
function stubClient() {
  return new Proxy({}, { get: (_target, name) => (name === 'then' ? undefined : vi.fn(async () => ({ Series: [], Rows: [], Bins: [], Containers: [] }))) });
}

/**
 * A tenant-scoped client, as the data plane pages build it (`tenantScoped`), that records every analytics request
 * and answers it empty, the way Warden answers a tenant with no containers yet.
 */
function recordingClient() {
  const calls = [];
  const empty = { Series: [], Rows: [], Bins: [], Keys: [], Entries: [], Containers: [], Totals: { Count: 0 }, TotalCount: 0, Count: 0 };
  const client = new Proxy({}, {
    get: (_target, name) => {
      if (name === 'then') return undefined;
      if (name === 'tenantScoped') return true;
      if (name === 'calls') return calls;
      return vi.fn(async (query) => {
        calls.push({ name, query: query || {} });
        return empty;
      });
    },
  });
  return client;
}

/** The groupings, measures, and filters the node does not keep per container: refused (400) with a container filter. */
const NODE_ONLY = new Set(['operation', 'commandFamily', 'statusClass', 'statusCode', 'client', 'errorKind']);

function renderAt(path, whoami, client = stubClient()) {
  i18n.changeLanguage('en');
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AuthContext.Provider value={{ whoami, tenantId: 'ten_acme' }}>
        <AppContext.Provider value={{ client, notify: vi.fn(), mode: 'Durable', endpoint: 'http://127.0.0.1:8000', warden: true }}>
          <Routes>
            <Route path="/dashboard/analytics/:tab" element={<WardenAnalyticsView />} />
          </Routes>
        </AppContext.Provider>
      </AuthContext.Provider>
    </MemoryRouter>,
  );
}

describe('File protocols', () => {
  it('offers NFS and SMB as protocols, each with its own style and name in every language', () => {
    expect(PROTOCOLS.slice(-2)).toEqual(['Nfs', 'Smb']);
    expect(PROTOCOL_STYLE.Nfs.color).not.toBe(PROTOCOL_STYLE.Smb.color);
    for (const catalog of [de, en, es, fr, ja, zh]) {
      expect(catalog.analytics.protocols.Nfs).toBe('NFS');
      expect(catalog.analytics.protocols.Smb).toBe('SMB');
    }
  });
});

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

  it('never asks the node for a figure it does not keep per container, on any tenant view, and says why', async () => {
    for (const whoami of [TENANT_ADMIN, SYSTEM]) {
      for (const tab of TENANT_ANALYTICS_TABS) {
        const client = recordingClient();
        const view = renderAt(`/dashboard/analytics/${tab}`, whoami, client);
        expect((await screen.findAllByText(i18n.t('analytics.empty.notPerContainer'))).length).toBeGreaterThan(0);
        await waitFor(() => expect(client.calls.length).toBeGreaterThan(0));
        const scoped = client.calls.filter((call) => ['analyticsSeries', 'analyticsBreakdown', 'analyticsHistogram'].includes(call.name));
        expect(scoped.length).toBeGreaterThan(0);
        for (const call of scoped) {
          expect(NODE_ONLY.has(call.query.groupBy), `${tab}: ${call.name} groupBy=${call.query.groupBy}`).toBe(false);
          expect(call.query.excludeStatus, `${tab}: excludeStatus`).toBeFalsy();
          if (call.name === 'analyticsHistogram') expect(call.query.measure, `${tab}: histogram measure`).toBe('total');
        }
        expect(screen.queryByRole('alert')).toBeNull();
        view.unmount();
      }
    }
  });

  it('gives a system administrator every view and the system note', async () => {
    renderAt('/dashboard/analytics/protocols', SYSTEM);
    expect(await screen.findByText(i18n.t('warden.analytics.systemNote'))).toBeInTheDocument();
    const select = await screen.findByLabelText(i18n.t('analytics.view.label'));
    expect(within(select).getByText(i18n.t('analytics.tabs.connections'))).toBeInTheDocument();
  });
});
