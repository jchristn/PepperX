/**
 * The storage parts of Warden (ST18.3, ST24.3): who may open Cluster and Storage, publishing a protection policy to
 * tenants, what a tenant may choose for its containers, the texts of the refusals, and the audit events.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import App from '../../App.jsx';
import { ApiError } from '../../utils/api.js';
import { errorText } from '../../utils/storage.js';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';
import { MAX_CHOSEN_TENANTS } from '../components/PublishPolicyDialog.jsx';
import { toChoice } from '../protection.js';
import { AUDIT_EVENTS } from '../views/admin/resources.jsx';

const BASE = 'http://127.0.0.1:9000';
const DATA = 'http://127.0.0.1:8000';
const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const OWNER = { principalType: 'User', principalId: 'usr1', userId: 'usr1', email: 'owner@acme.test', tenantId: 'ten_acme', tenantName: 'acme', isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const VIEWER = {
  ...OWNER,
  principalId: 'usr2',
  userId: 'usr2',
  isTenantAdmin: false,
  fullAccess: false,
  roles: ['Viewer'],
  permissions: [{ name: 'view', type: 'permit', resourceTypes: ['container', 'object'], operationTypes: ['read'], scope: 'tenant', role: 'Viewer' }],
};

const POLICIES = [
  { Id: 'pol_default', Name: 'default', Scheme: 'Replication', Copies: 3, FailureDomainLevel: 'Host', IsDefault: true, IsSatisfiable: true, ContainerCount: 0, ExtentCount: 0, ExtentBytes: 0, OutdatedExtentCount: 0 },
  { Id: 'pol_archive', Name: 'archive', Scheme: 'ErasureCoding', DataShards: 4, ParityShards: 2, FailureDomainLevel: 'Rack', IsDefault: false, IsSatisfiable: true, ContainerCount: 2, ExtentCount: 0, ExtentBytes: 0, OutdatedExtentCount: 0 },
];
const offered = (id, name, fields = {}) => ({ id, name, scheme: 'replication', copies: 2, failureDomainLevel: 'host', storageOverhead: 2, isDefault: false, available: true, ...fields });
const TENANTS = Array.from({ length: 30 }, (_, index) => ({ id: `ten_${index + 1}`, name: `tenant-${String(index + 1).padStart(2, '0')}`, active: true }));

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}
const page = (objects, total = objects.length, skip = 0) => ({ success: true, maxResults: 1000, skip, endOfResults: skip + objects.length >= total, totalRecords: total, recordsRemaining: 0, objects });
const pascalPage = (items) => ({ Success: true, MaxResults: 1000, Skip: 0, EndOfResults: true, TotalRecords: items.length, RecordsRemaining: 0, Objects: items });

/** A Warden with PepperX behind it. `routes` answers first: `'METHOD /path': (body) => reply(...)`. */
function mockServer(whoami, { mode = 'Durable', publications = {}, policies = [], containers = [], protection = {}, routes = {} } = {}) {
  const calls = [];
  const fetchMock = vi.fn(async (url, init = {}) => {
    const { origin, pathname, searchParams } = new URL(url);
    const method = init.method || 'GET';
    const body = init.body ? JSON.parse(init.body) : null;
    calls.push({ origin, method, pathname, body });
    const own = routes[`${method} ${pathname}`];
    if (own) return own(body);
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.4.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/tenants') {
      const search = searchParams.get('search') ?? '';
      const found = TENANTS.filter((tenant) => tenant.name.includes(search));
      const skip = Number(searchParams.get('skip')) || 0;
      return reply(200, page(found.slice(skip, skip + Number(searchParams.get('maxResults') || 100)), found.length, skip));
    }
    const tenant = pathname.match(/^\/v1\.0\/tenants\/(ten_\d+)$/);
    if (tenant) return reply(200, TENANTS.find((entry) => entry.id === tenant[1]));
    const publication = pathname.match(/^\/v1\.0\/protection-policies\/([^/]+)\/publication$/);
    if (publication) {
      const id = publication[1];
      if (method === 'PUT') publications[id] = { scope: body.scope, tenantIds: body.tenantIds ?? [] };
      return reply(200, { policyId: id, policyName: id.slice(4), scope: 'none', tenantIds: [], ...publications[id] });
    }
    if (pathname === '/v1.0/tenants/ten_acme/protection-policies') return reply(200, page(policies));
    if (origin !== DATA) return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });

    if (pathname === '/') return reply(200, { Name: 'PepperX', Version: '0.4.0', Mode: mode });
    if (pathname === '/v1.0/admin/storage/policies') return reply(200, pascalPage(POLICIES));
    if (pathname === '/v1.0/admin/storage/nodes') return reply(200, pascalPage([]));
    if (pathname === '/v1.0/admin/jobs') return reply(200, pascalPage([{ Id: 'job_1', Kind: 'ExpirySweep', State: 'Running', Cancellable: true, Unit: 'objects', UnitsDone: 3, UnitsTotal: 10, Progress: 0.3, CreatedUtc: '2026-12-25T10:00:00Z' }]));
    if (pathname === '/v1.0/admin/jobs/summary') return reply(200, { Pending: 1, Failed: 0, LagSeconds: 0, Kinds: [{ Kind: 'ExpirySweep', Queued: 0, Running: 1, Failed: 0, LagSeconds: 0, UnitsPerSecond: 2 }] });
    if (pathname === '/v1.0/admin/jobs/kinds') return reply(200, []);
    if (pathname === '/v1.0/admin/jobs/schedules') return reply(200, [{ Id: 'jsc_1', Name: 'expiry-sweep', Kind: 'ExpirySweep', Enabled: true, IntervalSeconds: 60, Overridden: false, Runs: 1, Failures: 0 }]);
    if (pathname === '/v1.0/admin/jobs/liveness') return reply(200, [{ Name: 'jobs.scheduler', State: 'Healthy', ExpectedIntervalMs: 1000, LastTickUtc: '2026-12-25T10:00:00Z', SecondsSinceTick: 1, Ticks: 5, Failures: 0 }]);
    if (pathname === '/v1.0/containers/enumerate') return reply(200, pascalPage(containers));
    const container = pathname.match(/^\/v1\.0\/containers\/([^/]+)\/protection$/);
    if (container && protection[container[1]]) return reply(200, protection[container[1]]);
    if (pathname === '/v1.0/containers' && method === 'PUT') return reply(201, { Id: 'wct_new', Name: body.Name });
    return reply(404, { Error: 'NotFound', Message: `No route matches ${method} ${pathname}` });
  });
  return { fetchMock, calls };
}

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="location">{`${pathname}${search}`}</output>;
}

function renderAs(whoami, path, options) {
  const server = mockServer(whoami, options);
  vi.stubGlobal('fetch', server.fetchMock);
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: DATA, principalType: whoami.principalType }));
  if (whoami === ADMIN) window.localStorage.setItem(TENANT_KEY, 'null');
  render(
    <MemoryRouter initialEntries={[path]}>
      <App />
      <Where />
    </MemoryRouter>,
  );
  return server;
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('Cluster and Storage', () => {
  it('are closed to a tenant administrator, who asks the server for nothing there', async () => {
    const { calls } = renderAs(OWNER, '/dashboard/storage/policies');
    expect(await screen.findByText('Your role does not allow this.')).toBeInTheDocument();
    const nav = await screen.findByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).queryByText('Cluster')).toBeNull();
    expect(within(nav).queryByText('Storage')).toBeNull();
    expect(calls.some((call) => call.pathname.includes('/admin/'))).toBe(false);
  });

  it.each([
    ['/cluster', '/dashboard/cluster'],
    ['/cluster/storage-nodes/stn_1', '/dashboard/cluster/storage-nodes/stn_1'],
    ['/storage/jobs?node=stn_1', '/dashboard/storage/jobs?node=stn_1'],
    ['/dashboard/storage', '/dashboard/storage/overview'],
    ['/dashboard/cluster/nothing', '/dashboard/cluster'],
  ])('sends %s of the copied views to %s', async (from, to) => {
    renderAs(ADMIN, from);
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent(to));
  });

  it('say that every tenant shares the storage, and where controllers are drained', async () => {
    renderAs(ADMIN, '/dashboard/cluster');
    expect(await screen.findByRole('link', { name: 'Proxy' })).toHaveAttribute('href', '/dashboard/system/proxy');
    cleanup();
    renderAs(ADMIN, '/dashboard/storage/volumes');
    expect(await screen.findByText(/Storage is shared by every tenant/)).toBeInTheDocument();
  });
});

describe('Jobs', () => {
  it('is closed to a tenant administrator, who asks the server for nothing there', async () => {
    const { calls } = renderAs(OWNER, '/dashboard/jobs');
    expect(await screen.findByText('Your role does not allow this.')).toBeInTheDocument();
    const nav = await screen.findByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).queryByText('Jobs')).toBeNull();
    expect(calls.some((call) => call.pathname.includes('/admin/'))).toBe(false);
  });

  it('sends the links of the copied views to the Jobs page under /dashboard', async () => {
    renderAs(ADMIN, '/jobs?state=Failed');
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/dashboard/jobs?state=Failed'));
  });

  it('shows the jobs, schedules, and loops through the data plane, with the note that they serve every tenant', async () => {
    const { calls } = renderAs(ADMIN, '/dashboard/jobs');
    expect(await screen.findByText(/serve every tenant/)).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Actions for job job_1' })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Enable expiry-sweep' })).toBeChecked();
    expect(screen.getByText('jobs.scheduler')).toBeInTheDocument();
    for (const path of ['/v1.0/admin/jobs', '/v1.0/admin/jobs/summary', '/v1.0/admin/jobs/schedules', '/v1.0/admin/jobs/liveness']) {
      expect(calls.some((call) => call.origin === DATA && call.pathname === path)).toBe(true);
    }
  });
});

describe('publishing a policy', () => {
  const openDialog = async (name = 'archive') => {
    await screen.findByText('archive');
    fireEvent.click(await screen.findByRole('button', { name: `Actions for policy ${name}` }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Publish to tenants' }));
    return screen.findByRole('dialog', { name: `Publish ${name} to tenants` });
  };
  const rowOf = (name) => screen.getByRole('button', { name }).closest('tr');

  it('shows in the list who may choose each policy', async () => {
    renderAs(ADMIN, '/dashboard/storage/policies', { publications: { pol_default: { scope: 'all', tenantIds: [] }, pol_archive: { scope: 'tenants', tenantIds: ['ten_1', 'ten_2'] } } });
    expect(await screen.findByRole('columnheader', { name: 'Published to' })).toBeInTheDocument();
    await waitFor(() => expect(within(rowOf('archive')).getByText('2 tenants')).toBeInTheDocument());
    expect(within(rowOf('default')).getByText('All tenants')).toBeInTheDocument();
  });

  it('says when it could not be read, and tries again', async () => {
    let answers = 0;
    renderAs(ADMIN, '/dashboard/storage/policies', {
      routes: { 'GET /v1.0/protection-policies/pol_archive/publication': () => (answers++ ? reply(200, { policyId: 'pol_archive', policyName: 'archive', scope: 'all', tenantIds: [] }) : reply(503, { error: 'BackendUnavailable', message: 'No node.' })) },
    });
    await screen.findByText('archive');
    const row = within(rowOf('archive'));
    expect(await row.findByText('Could not be loaded')).toBeInTheDocument();
    fireEvent.click(row.getByRole('button', { name: 'Retry' }));
    expect(await row.findByText('All tenants')).toBeInTheDocument();
  });

  it('keeps chosen tenants across pages and searches on the server, and saves them', async () => {
    const { calls } = renderAs(ADMIN, '/dashboard/storage/policies', { publications: { pol_archive: { scope: 'tenants', tenantIds: ['ten_30'] } } });
    const dialog = within(await openDialog());
    // A tenant chosen before is named although the first page does not have it.
    expect(await dialog.findByRole('button', { name: 'Remove tenant-30' })).toBeInTheDocument();
    fireEvent.click(await dialog.findByRole('checkbox', { name: 'tenant-01' }));
    fireEvent.click(dialog.getByRole('button', { name: 'Next page' }));
    fireEvent.click(await dialog.findByRole('checkbox', { name: 'tenant-13' }));
    expect(dialog.getByText('3 tenants chosen')).toBeInTheDocument();
    fireEvent.change(dialog.getByLabelText('Search tenants'), { target: { value: 'tenant-01' } });
    await waitFor(() => expect(dialog.queryByRole('checkbox', { name: 'tenant-13' })).toBeNull());
    expect(dialog.getByRole('checkbox', { name: 'tenant-01' })).toBeChecked();
    fireEvent.click(dialog.getByRole('button', { name: 'Remove tenant-30' }));

    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Publishing of archive saved.')).toBeInTheDocument();
    expect(calls.find((call) => call.method === 'PUT').body).toEqual({ scope: 'tenants', tenantIds: ['ten_1', 'ten_13'] });
    expect(await within(rowOf('archive')).findByText('2 tenants')).toBeInTheDocument();
  });

  it('refuses an empty choice, and sends no tenants with another scope', async () => {
    const { calls } = renderAs(ADMIN, '/dashboard/storage/policies', { publications: { pol_archive: { scope: 'tenants', tenantIds: ['ten_1'] } } });
    const dialog = within(await openDialog());
    fireEvent.click(await dialog.findByRole('button', { name: 'Remove tenant-01' }));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(dialog.getByRole('alert')).toHaveTextContent('Choose at least one tenant, or choose Not published.');
    expect(calls.some((call) => call.method === 'PUT')).toBe(false);
    fireEvent.click(dialog.getByRole('radio', { name: 'All tenants, including new ones' }));
    expect(dialog.queryByRole('alert')).toBeNull();
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({ scope: 'all' }));
  });

  it('refuses more tenants than the server takes', async () => {
    const tenantIds = Array.from({ length: MAX_CHOSEN_TENANTS + 1 }, (_, index) => `ten_${index}`);
    const { calls } = renderAs(ADMIN, '/dashboard/storage/policies', { publications: { pol_archive: { scope: 'tenants', tenantIds } } });
    const dialog = within(await openDialog());
    expect(await dialog.findByText('1,001 tenants chosen')).toBeInTheDocument();
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(dialog.getByRole('alert')).toHaveTextContent('at most 1,000 chosen tenants');
    expect(calls.some((call) => call.method === 'PUT')).toBe(false);
  });

  it('keeps the dialog open with the reason when the save is refused', async () => {
    renderAs(ADMIN, '/dashboard/storage/policies', { routes: { 'PUT /v1.0/protection-policies/pol_archive/publication': () => reply(503, { error: 'BackendUnavailable', message: 'No node.' }) } });
    const dialog = within(await openDialog());
    fireEvent.click(await dialog.findByRole('radio', { name: 'All tenants, including new ones' }));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await dialog.findByText('PepperX did not answer, so nothing was changed. Try again.')).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Save' })).toBeEnabled();
  });

  it('is off in Memory mode, with the reason', async () => {
    renderAs(ADMIN, '/dashboard/storage/policies', { mode: 'Memory' });
    await screen.findByText('archive');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for policy archive' }));
    expect(screen.getByRole('menuitem', { name: /^Publish to tenants/ })).toHaveAttribute('aria-disabled', 'true');
  });
});

describe("a tenant's choice", () => {
  const container = (name, policyId = null) => ({ Id: `wct_${name}`, Name: name, ObjectCount: 1, TotalBytes: 5, Tags: {}, ProtectionPolicyId: policyId, Volatile: false, CreatedUtc: '2026-12-19T00:00:00Z', LastUpdateUtc: '2026-12-19T00:00:00Z' });
  const PAIRS = offered('pol_pairs', 'pairs');
  const WIDE = offered('pol_wide', 'wide', { copies: 5, available: false });
  const newContainer = async () => {
    fireEvent.click(await screen.findByRole('button', { name: 'New container' }));
    return within(await screen.findByRole('dialog'));
  };

  it('turns the answer of the management API into what the container form reads', () => {
    expect(toChoice(offered('pol_x', 'x', { scheme: 'erasureCoding', copies: undefined, dataShards: 4, parityShards: 2, failureDomainLevel: 'zone', isDefault: true }))).toEqual({
      Id: 'pol_x', Name: 'x', Scheme: 'ErasureCoding', Copies: undefined, DataShards: 4, ParityShards: 2, FailureDomainLevel: 'Zone', IsDefault: true, IsSatisfiable: true,
    });
  });

  it('offers the published policies only, without numbers, Volatile, or re-protecting', async () => {
    const { calls } = renderAs(OWNER, '/dashboard/data/containers', { policies: [WIDE, PAIRS] });
    const dialog = await newContainer();
    const select = await dialog.findByLabelText('Protection policy');
    expect([...select.options].map((option) => [option.textContent, option.disabled])).toEqual([
      ['Cluster default', false],
      ['pairs (2 copies, by host)', false],
      ['wide (not available right now)', true],
    ]);
    expect(dialog.queryByLabelText(i18n.t('containers.volatile'))).toBeNull();
    fireEvent.change(dialog.getByLabelText('Name'), { target: { value: 'images' } });
    fireEvent.change(select, { target: { value: 'pol_pairs' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(calls.find((call) => call.method === 'PUT')?.body).toMatchObject({ Name: 'images', ProtectionPolicyId: 'pol_pairs' }));
    expect(calls.find((call) => call.method === 'PUT').body).not.toHaveProperty('Volatile');
    expect(calls.some((call) => call.pathname.includes('/admin/storage'))).toBe(false);
  });

  it('names the default only when it is published', async () => {
    renderAs(OWNER, '/dashboard/data/containers', { policies: [offered('pol_default', 'default', { isDefault: true, copies: 3 }), PAIRS] });
    const select = await (await newContainer()).findByLabelText('Protection policy');
    expect(select.options[0].textContent).toBe('Cluster default (default, 3 copies, by host)');
    expect(select.options).toHaveLength(2);
  });

  it('says so in one sentence when nothing is published, and when the list could not be read', async () => {
    renderAs(OWNER, '/dashboard/data/containers');
    expect(await (await newContainer()).findByText(/Your tenant is not offered any other protection policy/)).toBeInTheDocument();
    cleanup();
    renderAs(OWNER, '/dashboard/data/containers', { routes: { 'GET /v1.0/tenants/ten_acme/protection-policies': () => reply(503, { error: 'BackendUnavailable', message: 'No node.' }) } });
    expect(await (await newContainer()).findByText('The policies offered to your tenant could not be loaded.')).toBeInTheDocument();
  });

  it.each([
    [403, 'ProtectionNotAllowed', 'This policy is not offered to your tenant. Choose another one.'],
    [409, 'PolicyUnsatisfiable', /The storage cannot hold data under this policy right now/],
  ])('puts a refusal (%i %s) on the policy', async (status, error, text) => {
    renderAs(OWNER, '/dashboard/data/containers', { policies: [PAIRS], routes: { 'PUT /v1.0/containers': () => reply(status, { error, message: 'English of the server.' }) } });
    const dialog = await newContainer();
    fireEvent.change(dialog.getByLabelText('Name'), { target: { value: 'images' } });
    fireEvent.change(await dialog.findByLabelText('Protection policy'), { target: { value: 'pol_pairs' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Create' }));
    expect(await dialog.findByRole('alert')).toHaveTextContent(text);
    expect(dialog.queryByText('English of the server.')).toBeNull();
  });

  it('keeps showing a policy that is no longer offered', async () => {
    renderAs(OWNER, '/dashboard/data/containers', {
      policies: [PAIRS],
      containers: [container('history', 'pol_old'), container('media', 'pol_pairs'), container('plain')],
      protection: { history: { PolicyId: 'pol_old', PolicyName: 'old', IsInherited: false, Volatile: false, ExtentCount: 1, ExtentBytes: 5, OutdatedExtentCount: 0 } },
    });
    const cell = await screen.findByText('No longer offered');
    expect(within(screen.getByText('media').closest('tr')).getByText('pairs')).toBeInTheDocument();
    expect(within(screen.getByText('plain').closest('tr')).getByText('Cluster default')).toBeInTheDocument();
    fireEvent.click(cell);
    const dialog = within(await screen.findByRole('dialog'));
    const select = await dialog.findByLabelText('Protection policy');
    expect(select.selectedOptions[0].textContent).toBe('old (no longer offered)');
    fireEvent.change(select, { target: { value: 'pol_pairs' } });
    // The way back stays open until the change is saved.
    expect([...select.options].map((option) => option.value)).toContain('pol_old');
    expect(dialog.queryByLabelText(/re-protect/i)).toBeNull();
  });

  it('does not tell the name of a default that is not published', async () => {
    renderAs(VIEWER, '/dashboard/data/containers', {
      policies: [PAIRS],
      containers: [container('plain')],
      protection: { plain: { PolicyId: 'pol_default', PolicyName: 'secret-name', IsInherited: true, Volatile: false, ExtentCount: 1, ExtentBytes: 5, OutdatedExtentCount: 0 } },
    });
    fireEvent.click(await screen.findByText('plain'));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText('Cluster default')).toBeInTheDocument();
    expect(dialog.queryByText(/secret-name/)).toBeNull();
  });

  it('is read-only for a viewer', async () => {
    renderAs(VIEWER, '/dashboard/data/containers', { policies: [PAIRS], containers: [container('media', 'pol_pairs')], protection: { media: { PolicyId: 'pol_pairs', PolicyName: 'pairs', IsInherited: false, Volatile: false, ExtentCount: 1, ExtentBytes: 5, OutdatedExtentCount: 0 } } });
    fireEvent.click(await screen.findByText('media'));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText(/2 copies, by host/)).toBeInTheDocument();
    // The connection instructions have a choice of their own; the policy has none here.
    expect(dialog.queryByLabelText('Protection policy')).toBeNull();
    expect(dialog.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'New container' })).toBeNull();
  });

  it('is absent in Memory mode', async () => {
    const { calls } = renderAs(OWNER, '/dashboard/data/containers', { mode: 'Memory', policies: [PAIRS] });
    const dialog = await newContainer();
    await act(async () => {});
    expect(dialog.queryByLabelText('Protection policy')).toBeNull();
    expect(dialog.queryByText(/protection policy/i)).toBeNull();
    expect(calls.some((call) => call.pathname.endsWith('/protection-policies'))).toBe(false);
  });
});

describe('texts', () => {
  it('explain a refusal in every language, with or without the numbers', async () => {
    const t = (...args) => i18n.t(...args);
    const withNumbers = new ApiError(409, 'PolicyUnsatisfiable', 'english');
    withNumbers.context = { PolicyName: 'wide', FailureDomainLevel: 'Host', RequiredDomains: 5, AvailableDomains: 4 };
    const seen = new Set();
    for (const locale of Object.keys(resources)) {
      await i18n.changeLanguage(locale);
      const texts = [errorText(t, new ApiError(403, 'ProtectionNotAllowed', 'english')), errorText(t, new ApiError(409, 'PolicyUnsatisfiable', 'english'))];
      for (const text of texts) {
        expect(text).not.toMatch(/english|warden\./);
        seen.add(text);
      }
      expect(errorText(t, withNumbers)).toMatch(/5/);
    }
    expect(seen.size).toBeGreaterThanOrEqual(12);
  });

  it('name every audit event in every language', () => {
    for (const event of ['containerPolicyChanged', 'protectionPolicyPublished', 'storageNodeStateChanged', 'nodeDrained', 'nodeUndrained']) expect(AUDIT_EVENTS).toContain(event);
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const event of AUDIT_EVENTS) expect(translation.warden.enum.auditEvent[event], `${locale} ${event}`).toBeTruthy();
    }
  });
});
