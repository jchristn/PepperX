/**
 * Clients and Node settings (W16.6): node-wide pages for system administrators only, rendered from the copied PepperX
 * views through the admin routes Warden forwards, with a note naming the node that answered.
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { allows } from '../auth/access.js';
import { NAV_ITEMS } from '../navigation.js';
import { WardenClientsView } from '../views/dataPlane/ClientsPage.jsx';
import { WardenNodeSettingsView } from '../views/dataPlane/NodeSettingsPage.jsx';

afterEach(() => cleanup());

const SETTINGS = {
  Protocols: [
    { Name: 'REST', Enabled: true, Hostname: '127.0.0.1', Port: 18100, Scheme: 'http' },
    { Name: 'RESP', Enabled: true, Hostname: '127.0.0.1', Port: 18105, Scheme: 'redis' },
  ],
};

function nodeClient() {
  return {
    serverSettings: vi.fn(async () => SETTINGS),
    rawServerSettings: vi.fn(async () => ({ Rest: { Port: 18100 } })),
    enumerateContainers: vi.fn(async () => ({ items: [{ Id: 'wct_1', Name: 'media' }] })),
    analyticsSettings: vi.fn(async () => null),
  };
}

function renderNode(element, client = nodeClient()) {
  i18n.changeLanguage('en');
  const value = {
    client,
    notify: vi.fn(),
    mode: 'Memory',
    endpoint: 'http://127.0.0.1:19100',
    serverInfo: { Name: 'PepperX', Version: '0.2.0', Mode: 'Memory' },
    warden: true,
    theme: 'light',
    setTheme: vi.fn(),
    locale: 'en',
    locales: {},
    setLocale: vi.fn(),
    dismissSetup: vi.fn(),
  };
  render(
    <MemoryRouter>
      <AppContext.Provider value={value}>{element}</AppContext.Provider>
    </MemoryRouter>,
  );
  return client;
}

describe('node pages', () => {
  it('are for system administrators only', () => {
    const tenantAdmin = { isAdmin: false, isTenantAdmin: true, permissions: [] };
    for (const id of ['clients', 'nodeSettings']) {
      const item = NAV_ITEMS.find((entry) => entry.id === id);
      expect(item.status).toBe('built');
      expect(allows({ isAdmin: true }, item.requires)).toBe(true);
      expect(allows(tenantAdmin, item.requires)).toBe(false);
    }
  });

  it("show the node's listeners on Clients with the note about Warden's ports", async () => {
    const client = renderNode(<WardenClientsView />);
    expect(screen.getByText(i18n.t('warden.nodePages.answeredBy', { name: 'PepperX', version: '0.2.0', mode: 'Memory', url: 'http://127.0.0.1:19100' }))).toBeInTheDocument();
    expect(screen.getByText(i18n.t('warden.nodePages.clientsNote'), { exact: false })).toBeInTheDocument();
    expect(await screen.findByText('redis://127.0.0.1:18105')).toBeInTheDocument();
    expect(client.serverSettings).toHaveBeenCalled();
  });

  it('edit the node on Node settings, link to Warden settings, and leave out Appearance', async () => {
    const client = renderNode(<WardenNodeSettingsView />);
    expect(screen.getByRole('link', { name: i18n.t('warden.nodePages.wardenSettingsLink') })).toHaveAttribute('href', '/dashboard/system/settings');
    expect(await screen.findByText(i18n.t('settings.protocols'))).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('settings.appearance'))).toBeNull();
    expect(client.rawServerSettings).toHaveBeenCalled();
  });
});
