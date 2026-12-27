/**
 * The setup wizard and the tour (W16.10) against a mocked Warden: a system administrator provisions a tenant end to
 * end (tenant, user, credential with its one-time secret, container through the data plane), and the tour walks the
 * shell and can be replayed.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import { SESSION_KEY } from '../auth/AuthContext.jsx';

const BASE = 'http://127.0.0.1:9000';
const DATA = 'http://127.0.0.1:8000';
const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

function mockServer(calls, { policies = [], mode = 'Durable', roleRefused = false } = {}) {
  return vi.fn(async (url, init = {}) => {
    const { origin, pathname } = new URL(url);
    const method = init.method || 'GET';
    const body = init.body ? JSON.parse(init.body) : null;
    calls.push({ origin, method, pathname, body, headers: init.headers || {} });
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, ADMIN);
    if (pathname === '/v1.0/tenants' && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === '/v1.0/tenants' && method === 'PUT') return reply(201, { id: 'ten_new', name: body.name, active: true });
    if (pathname === '/v1.0/tenants/ten_new/users' && method === 'PUT') return reply(201, { id: 'usr_new', tenantId: 'ten_new', email: body.email });
    if (pathname === '/v1.0/tenants/ten_new/credentials' && method === 'PUT') {
      return reply(201, { credential: { id: 'crd_new', accessKey: 'access_abc', userId: body.userId }, secretKey: 'secret_xyz' });
    }
    if (pathname === '/v1.0/tenants/ten_new/roles/builtin') return reply(200, { objects: [{ id: 'rol_v', name: 'Viewer' }, { id: 'rol_e', name: 'Editor' }], totalRecords: 2 });
    if (pathname === '/v1.0/tenants/ten_new/credentialscopeassignments' && method === 'PUT') return roleRefused ? reply(403, { error: 'AuthorizationDenied', message: 'Not yours to give.' }) : reply(201, { id: 'csa_new' });
    if (pathname === '/v1.0/tenants/ten_new/userroleassignments' && method === 'PUT') return roleRefused ? reply(403, { error: 'AuthorizationDenied', message: 'Not yours to give.' }) : reply(201, { id: 'ura_new' });
    if (pathname === '/v1.0/tenants/ten_new/protection-policies') return reply(200, { objects: policies, totalRecords: policies.length, endOfResults: true });
    if (origin === DATA && pathname === '/') return reply(200, { Name: 'PepperX', Version: '0.4.0', Mode: mode });
    if (origin === DATA && pathname === '/v1.0/containers' && method === 'PUT') return reply(201, { Name: body.Name });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: DATA, principalType: 'Administrator' }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('setup wizard', () => {
  it('provisions a tenant end to end', async () => {
    const calls = [];
    vi.stubGlobal('fetch', mockServer(calls));
    renderAt('/dashboard/setup');

    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));

    fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'hank@globex.test' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }));

    const owner = await screen.findByLabelText('Owner (user ID)');
    expect(owner).toHaveValue('usr_new');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'ci' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create credential' }));

    expect(await screen.findByText('secret_xyz')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('checkbox', { name: /I have saved the secret key/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));

    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'images' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create container' }));

    expect(await screen.findByRole('link', { name: 'Open the container' })).toHaveAttribute('href', '/dashboard/data/containers/images');
    expect(screen.getByText('hank@globex.test')).toBeInTheDocument();

    const posted = calls.filter((call) => call.method === 'PUT').map((call) => `${call.origin} ${call.pathname}`);
    expect(posted).toEqual([`${BASE} /v1.0/tenants`, `${BASE} /v1.0/tenants/ten_new/users`, `${BASE} /v1.0/tenants/ten_new/credentials`, `${DATA} /v1.0/containers`]);
    const container = calls.find((call) => call.origin === DATA);
    expect(container.headers['x-tenant-guid']).toBe('ten_new');
    expect(container.headers.Authorization).toBe('Bearer tok');
  });

  it.each([false, true])('gives the credential the role chosen, and shows its secret even when that is refused (%j)', async (roleRefused) => {
    const calls = [];
    vi.stubGlobal('fetch', mockServer(calls, { roleRefused }));
    renderAt('/dashboard/setup');
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Skip' }));
    fireEvent.change(await screen.findByLabelText('Owner (user ID)'), { target: { value: 'usr_x' } });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'ci' } });
    fireEvent.change(screen.getByLabelText('Role of the credential'), { target: { value: 'Editor' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create credential' }));
    expect(await screen.findByText('secret_xyz')).toBeInTheDocument();
    await waitFor(() => expect(calls.find((call) => call.pathname.endsWith('/credentialscopeassignments'))?.body).toEqual({ credentialId: 'crd_new', roleId: 'rol_e', resourceScope: 'Tenant' }));
    if (roleRefused) expect(await screen.findByText(/its role was not assigned: Not yours to give\./)).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Create container', hidden: true })).toBeInTheDocument();
  });

  it.each([false, true])('gives the user the role chosen, and goes on when that is refused (%j)', async (roleRefused) => {
    const calls = [];
    vi.stubGlobal('fetch', mockServer(calls, { roleRefused }));
    renderAt('/dashboard/setup');
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));
    fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'hank@globex.test' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } });
    fireEvent.change(screen.getByLabelText('Role'), { target: { value: 'Editor' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }));
    expect(await screen.findByLabelText('Owner (user ID)')).toHaveValue('usr_new');
    expect(calls.find((call) => call.pathname.endsWith('/userroleassignments'))?.body).toEqual({ userId: 'usr_new', roleId: 'rol_e', resourceScope: 'Tenant' });
    if (roleRefused) expect(await screen.findByText(/the role was not assigned: Not yours to give\./)).toBeInTheDocument();
  });

  it('asks for no role for a tenant administrator', async () => {
    const calls = [];
    vi.stubGlobal('fetch', mockServer(calls));
    renderAt('/dashboard/setup');
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));
    fireEvent.change(await screen.findByLabelText('Role'), { target: { value: 'Editor' } });
    fireEvent.click(screen.getByLabelText('Tenant administrator'));
    expect(screen.queryByLabelText('Role')).toBeNull();
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'hank@globex.test' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }));
    await screen.findByLabelText('Owner (user ID)');
    expect(calls.some((call) => call.pathname.endsWith('/userroleassignments'))).toBe(false);
  });

  it('offers the policies published to the tenant with the container', async () => {
    const calls = [];
    const pairs = { id: 'pol_pairs', name: 'pairs', scheme: 'replication', copies: 2, failureDomainLevel: 'host', isDefault: false, available: true };
    const toContainer = async () => {
      fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
      fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));
      fireEvent.click(await screen.findByRole('button', { name: 'Skip' }));
      await screen.findByRole('button', { name: 'Create credential' });
      fireEvent.click(screen.getByRole('button', { name: 'Skip' }));
      await screen.findByRole('button', { name: 'Create container' });
    };
    vi.stubGlobal('fetch', mockServer(calls, { policies: [pairs] }));
    const { unmount } = renderAt('/dashboard/setup');
    await toContainer();
    fireEvent.change(await screen.findByLabelText('Protection policy'), { target: { value: 'pol_pairs' } });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'images' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create container' }));
    await waitFor(() => expect(calls.find((call) => call.origin === DATA && call.method === 'PUT')?.body).toMatchObject({ Name: 'images', ProtectionPolicyId: 'pol_pairs' }));
    unmount();

    // In Memory mode a policy changes nothing, so the step asks for the name alone.
    calls.length = 0;
    vi.stubGlobal('fetch', mockServer(calls, { policies: [pairs], mode: 'Memory' }));
    renderAt('/dashboard/setup');
    await toContainer();
    await waitFor(() => expect(calls.some((call) => call.origin === DATA && call.pathname === '/')).toBe(true));
    expect(screen.queryByLabelText('Protection policy')).toBeNull();
  });

  it('shows a refused step and lets it be skipped', async () => {
    const calls = [];
    const server = mockServer(calls);
    vi.stubGlobal('fetch', vi.fn(async (url, init = {}) => {
      if (new URL(url).pathname.endsWith('/users') && init.method === 'PUT') return reply(400, { error: 'BadRequest', message: 'The email is already in use.' });
      return server(url, init);
    }));
    renderAt('/dashboard/setup');
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'globex' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create tenant' }));
    fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'hank@globex.test' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The email is already in use.');
    fireEvent.click(screen.getByRole('button', { name: 'Skip' }));
    expect(await screen.findByRole('button', { name: 'Create credential' })).toBeInTheDocument();
  });
});

describe('tour', () => {
  it('walks the shell from Home and can be replayed', async () => {
    vi.stubGlobal('fetch', mockServer([]));
    renderAt('/dashboard/home');
    fireEvent.click(await screen.findByRole('button', { name: 'Take the tour' }));
    expect(screen.getByRole('dialog', { name: 'Welcome to Warden' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(screen.getByRole('dialog', { name: 'The server' })).toBeInTheDocument();
    await waitFor(() => expect(document.querySelector('[data-tour="server"]')).toHaveClass('warden-tour-target'));
    fireEvent.click(screen.getByRole('button', { name: 'End tour' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(document.querySelector('.warden-tour-target')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Take the tour' }));
    expect(screen.getByText(/^Step 1 of/)).toBeInTheDocument();
  });
});
