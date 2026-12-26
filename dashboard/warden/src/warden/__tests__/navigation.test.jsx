/**
 * Sidebar entries and section tabs (`navigation.js`): a short sidebar, tabs filtered by role, one URL per tab (back
 * and bookmarks), the old page URLs redirected to their tabs, page titles, and the tour's steps.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import App from '../../App.jsx';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';
import { allows as allowsFor } from '../auth/access.js';
import { tourSteps } from '../components/Tour.jsx';
import { LEGACY_PATHS, NAV_ENTRIES, NAV_ITEMS, itemForPath, pathFor, visibleGroups } from '../navigation.js';

const BASE = 'http://127.0.0.1:9000';

const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const TENANT_ADMIN = {
  principalType: 'User',
  principalId: 'usr2',
  email: 'owner@example.com',
  tenantId: 'ten1',
  tenantName: 'Acme',
  isAdmin: false,
  isTenantAdmin: true,
  roles: ['TenantAdmin'],
  permissions: [],
  expiresUtc: '2030-01-01T00:00:00Z',
};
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

/** Health, whoami, and empty pages; everything else answers 404. */
function mockServer(whoami) {
  return vi.fn(async (url) => {
    const { pathname } = new URL(url);
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 60_000 });
    if (pathname === '/v1.0/api/ready') return reply(200, { ready: true, draining: false });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/api/request-history/summary') return reply(200, { totalCount: 0, totalSuccess: 0, totalFailure: 0, buckets: [] });
    if (pathname === '/v1.0/api/request-history') return reply(200, { objects: [], totalRecords: 0 });
    return reply(404, { error: 'NotFound', message: `No route matches ${pathname}` });
  });
}

let navigateTo = null;
function LocationProbe() {
  const location = useLocation();
  navigateTo = useNavigate();
  return <output data-testid="location">{`${location.pathname}${location.search}${location.hash}`}</output>;
}

function renderAs(whoami, path) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType }));
  if (whoami === ADMIN) window.localStorage.setItem(TENANT_KEY, 'null');
  vi.stubGlobal('fetch', mockServer(whoami));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
      <LocationProbe />
    </MemoryRouter>,
  );
}

const location = () => screen.getByTestId('location').textContent;
const sidebarLabels = async () => {
  const nav = await screen.findByRole('navigation', { name: 'Main navigation' });
  return within(nav).getAllByRole('link').map((link) => link.textContent);
};
const tabLabels = (section) => within(screen.getByRole('navigation', { name: `${section} pages` })).getAllByRole('link').map((link) => link.textContent);

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('navigation table', () => {
  it('keeps the sidebar to thirteen entries over forty-one pages', () => {
    expect(NAV_ENTRIES).toHaveLength(13);
    expect(NAV_ITEMS).toHaveLength(41);
    expect(new Set(NAV_ITEMS.map((item) => item.id)).size).toBe(41);
    expect(new Set(NAV_ITEMS.map((item) => item.path)).size).toBe(41);
  });

  it('maps every old page URL to its tab', () => {
    expect(LEGACY_PATHS).toEqual({
      containers: 'data/containers',
      objects: 'data/objects',
      uploads: 'data/uploads',
      search: 'data/search',
      query: 'data/query',
      registry: 'data/registry',
      backups: 'data/backups',
      tenants: 'tenancy/tenants',
      accounts: 'tenancy/accounts',
      users: 'access/users',
      credentials: 'access/credentials',
      roles: 'access/roles',
      permissions: 'access/permissions',
      'role-permissions': 'access/role-permissions',
      assignments: 'access/assignments',
      'effective-permissions': 'access/effective-permissions',
      requests: 'activity/requests',
      audit: 'activity/audit',
      sessions: 'activity/sessions',
      capacity: 'node/capacity',
      clients: 'node/clients',
      'node-settings': 'node/settings',
      settings: 'system/settings',
      proxy: 'system/proxy',
      administrators: 'system/administrators',
      server: 'system/server',
    });
  });

  it('finds the page for a URL, a detail page included', () => {
    expect(itemForPath('/dashboard/node/settings').id).toBe('nodeSettings');
    expect(itemForPath('/dashboard/system/settings').id).toBe('settings');
    expect(itemForPath('/dashboard/data/containers/images').id).toBe('containers');
    expect(itemForPath('/dashboard/analytics/latency').id).toBe('analytics');
    expect(itemForPath('/dashboard/storage/rebalance/rbp_1').id).toBe('storageRebalance');
    expect(itemForPath('/dashboard/cluster/storage-nodes/stn_1').id).toBe('cluster');
    expect(itemForPath('/dashboard/access')).toBeNull();
    expect(pathFor('rolePermissions')).toBe('/dashboard/access/role-permissions');
  });

  it('names every entry, tab, and group in every locale', () => {
    for (const [locale, { translation }] of Object.entries(resources)) {
      const nav = translation.warden.nav;
      for (const entry of NAV_ENTRIES) expect(entry.tabs ? nav.section[entry.id] : nav[entry.id], `${locale} ${entry.id}`).toBeTruthy();
      for (const item of NAV_ITEMS) expect(nav[item.id], `${locale} ${item.id}`).toBeTruthy();
      for (const group of visibleGroups(() => true)) {
        expect(nav.group[group.id], `${locale} group ${group.id}`).toBeTruthy();
        expect(translation.warden.tour.groups[group.id], `${locale} tour ${group.id}`).toBeTruthy();
      }
      expect(translation.warden.shell.sectionTabs, locale).toContain('{{section}}');
      expect(translation.warden.tour.tabs, locale).toBeTruthy();
    }
  });
});

describe('role filtering', () => {
  it('shows a system administrator every tab', async () => {
    renderAs(ADMIN, '/dashboard/access');
    await waitFor(() => expect(location()).toBe('/dashboard/access/users'));
    expect(tabLabels('Access')).toEqual(['Users', 'Credentials', 'Roles', 'Permissions', 'Role permissions', 'Assignments', 'Effective permissions', 'File protocols']);
  });

  it('hides the tenant and node pages from a tenant administrator', async () => {
    renderAs(TENANT_ADMIN, '/dashboard/node');
    expect(await sidebarLabels()).toEqual(['Home', 'Setup wizard', 'Data', 'Analytics', 'Access', 'Activity', 'Controller', 'System', 'API Explorer']);
    // Node has only Capacity left, so it opens and shows no strip of one tab.
    await waitFor(() => expect(location()).toBe('/dashboard/node/capacity'));
    expect(screen.queryByRole('navigation', { name: 'Controller pages' })).not.toBeInTheDocument();
  });

  it('opens a viewer\'s only Access tab and refuses a typed tab they cannot use', async () => {
    renderAs(VIEWER, '/dashboard/access');
    await waitFor(() => expect(location()).toBe('/dashboard/access/effective-permissions'));
    expect(screen.queryByRole('navigation', { name: 'Access pages' })).not.toBeInTheDocument();
    cleanup();
    renderAs(VIEWER, '/dashboard/access/users');
    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('shows "not allowed" for a section with no tab for the role', async () => {
    renderAs(VIEWER, '/dashboard/tenancy');
    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('lists a viewer\'s Data tabs only', async () => {
    renderAs(VIEWER, '/dashboard/data');
    await waitFor(() => expect(location()).toBe('/dashboard/data/objects'));
    // Connect (S22.4) is for anyone: a viewer reads over S3 with its own credential.
    expect(tabLabels('Data')).toEqual(['Objects', 'Uploads', 'Search', 'Connect']);
  });
});

describe('tab URLs', () => {
  it('gives each tab its own URL, so back returns to the previous tab, and titles the page by its tab', async () => {
    renderAs(ADMIN, '/dashboard/system/server');
    await waitFor(() => expect(document.title).toContain('Server'));
    fireEvent.click(within(screen.getByRole('navigation', { name: 'System pages' })).getByRole('link', { name: 'Proxy' }));
    await waitFor(() => expect(location()).toBe('/dashboard/system/proxy'));
    expect(within(screen.getByRole('navigation', { name: 'System pages' })).getByRole('link', { name: 'Proxy' })).toHaveAttribute('aria-current', 'page');
    const nav = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).getByRole('link', { name: 'System' })).toHaveClass('is-active');
    await waitFor(() => expect(document.title).toContain('Proxy'));
    navigateTo(-1);
    await waitFor(() => expect(location()).toBe('/dashboard/system/server'));
  });

  it("names the container in the title of its Snapshots page (UXV-16)", async () => {
    renderAs(ADMIN, '/dashboard/data/snapshots?container=media');
    await waitFor(() => expect(document.title).toBe('PepperX Warden | Snapshots of media'));
    navigateTo('/dashboard/data/snapshots');
    await waitFor(() => expect(document.title).toBe('PepperX Warden | Snapshots'));
  });

  it.each([
    ['/dashboard/users?search=ann', '/dashboard/access/users?search=ann'],
    ['/dashboard/node-settings', '/dashboard/node/settings'],
    ['/dashboard/settings', '/dashboard/system/settings'],
    ['/dashboard/requests?statusCode=403', '/dashboard/activity/requests?statusCode=403'],
    ['/dashboard/containers/images?prefix=a', '/dashboard/data/containers/images?prefix=a'],
    ['/containers/images', '/dashboard/data/containers/images'],
    ['/objects?container=images', '/dashboard/data/objects?container=images'],
    ['/data/objects?container=images', '/dashboard/data/objects?container=images'],
    ['/settings#analytics-settings', '/dashboard/node/settings#analytics-settings'],
    ['/node/capacity', '/dashboard/node/capacity'],
    ['/dashboard/node/nothing', '/dashboard/node/capacity'],
  ])('redirects %s to %s', async (from, to) => {
    renderAs(ADMIN, from);
    await waitFor(() => expect(location()).toBe(to));
  });
});

describe('tour', () => {
  const allowing = (whoami) => (requires) => allowsFor(whoami, requires);

  it('walks each sidebar group the caller can see, then the tabs', () => {
    expect(tourSteps(allowing(ADMIN)).map((step) => step.id)).toEqual([
      'welcome', 'server', 'tenant', 'group-start', 'group-data', 'group-govern', 'group-system', 'tabs', 'finish',
    ]);
    // A viewer has no Setup wizard, but Home keeps the Start group.
    expect(tourSteps(allowing(VIEWER)).map((step) => step.id)).toEqual([
      'welcome', 'server', 'tenant', 'group-start', 'group-data', 'group-govern', 'group-system', 'tabs', 'finish',
    ]);
  });

  it('targets groups that are in the sidebar', async () => {
    renderAs(TENANT_ADMIN, '/dashboard/home');
    await screen.findByRole('navigation', { name: 'Main navigation' });
    for (const step of tourSteps(allowing(TENANT_ADMIN)).filter((item) => item.target?.startsWith('[data-tour="group-'))) {
      expect(document.querySelector(step.target), step.id).not.toBeNull();
    }
  });
});
