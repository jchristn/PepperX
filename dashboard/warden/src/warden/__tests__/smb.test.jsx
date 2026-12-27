/**
 * FP10, SMB through Warden: the pure helpers (settings, system limits, passwords, connect commands), the API client's
 * routes, and the pages against a mocked management API: Access > File protocols, a user's SMB password, and the SMB
 * card on Connect.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import WardenApi from '../api/wardenApi.js';
import { SESSION_KEY } from '../auth/AuthContext.jsx';
import { connectAnswer } from './connectAnswer.js';
import { nfsAddress, publicPort, smbAddress, smbChanges, smbCommands, smbDraft, smbHosts, smbMethodAllowed, smbPasswordProblem, smbProblem } from '../fileProtocols.js';

const BASE = 'http://127.0.0.1:9000';
const T = '/v1.0/tenants/ten_acme';
const OFF = { enabled: false, accessKey: false, password: false, kerberos: false, encryption: 'preferred' };

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

describe('SMB rules', () => {
  const system = { allowedSmbMethods: ['AccessKey', 'password', 'Kerberos'], smbKerberosAvailable: true };

  it('reads the settings, with encryption preferred unless the tenant chose otherwise', () => {
    expect(smbDraft(null)).toEqual(OFF);
    expect(smbDraft({ smb: { enabled: true, accessKey: true, encryption: 'Required' } })).toEqual({ ...OFF, enabled: true, accessKey: true, encryption: 'required' });
    expect(smbDraft({ smb: { encryption: 'later' } }).encryption).toBe('preferred');
  });

  it('refuses SMB without a method and a method the system does not allow, but keeps one it withdrew', () => {
    expect(smbProblem(OFF, { ...OFF, enabled: true }, system)).toBe('needsMethod');
    expect(smbProblem(OFF, { ...OFF, enabled: true, accessKey: true }, system)).toBeNull();
    expect(smbProblem(OFF, { ...OFF, kerberos: true }, { allowedSmbMethods: ['kerberos'] })).toBe('kerberosNotAllowed');
    expect(smbProblem(OFF, { ...OFF, enabled: true, kerberos: true }, system)).toBeNull();
    expect(smbProblem(OFF, { ...OFF, password: true }, { allowedSmbMethods: ['accessKey'] })).toBe('passwordNotAllowed');
    const on = { ...OFF, enabled: true, password: true };
    expect(smbProblem(on, { ...on, encryption: 'off' }, { allowedSmbMethods: [] })).toBeNull();
    expect(smbMethodAllowed(system, 'accessKey')).toBe(true);
    expect(smbMethodAllowed(undefined, 'accessKey')).toBe(false);
    expect(smbChanges(OFF, { ...OFF, enabled: true, accessKey: true })).toEqual({ enabled: true, accessKey: true });
  });

  it('checks a new password as the server does', () => {
    expect(smbPasswordProblem('short', 'short')).toBe('passwordLength');
    expect(smbPasswordProblem('x'.repeat(257), 'x'.repeat(257))).toBe('passwordLength');
    expect(smbPasswordProblem('long enough password', 'another')).toBe('passwordMismatch');
    expect(smbPasswordProblem('long enough password', 'long enough password')).toBeNull();
  });

  it('builds a command for each client, which asks for encryption where the tenant requires it', () => {
    const commands = smbCommands({ host: 'files.example.com', container: 'media', user: 'AK1', encryption: 'required' });
    expect(commands.windows).toBe('net use Z: \\\\files.example.com\\media /user:AK1 *');
    expect(commands.macos).toBe("open 'smb://AK1@files.example.com/media'");
    expect(commands.linux).toContain('mount -t cifs -o username=AK1,uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8,seal,nosharesock //files.example.com/media /mnt/media');
    expect(commands.smbclient).toBe("smbclient //files.example.com/media -U 'AK1' --client-protection=encrypt");
    // config.json knows the published port, also for people who cannot read the tenant's settings.
    expect(publicPort('smb', { smbPort: 445 }, { smbPort: 10446 })).toBe(10446);
    expect(publicPort('smb', undefined, { smbPort: 10446 })).toBe(10446);
    expect(publicPort('nfs', { nfsPort: 3049 }, {})).toBe(3049);
    expect(publicPort('nfs', undefined, {})).toBe(2049);
    expect(smbAddress('h', 'media', 10446)).toBe('smb://h:10446/media');
    expect(smbAddress('h', 'media')).toBe('\\\\h\\media');
    expect(nfsAddress('h', 'media', 12050)).toBe('nfs://h:12050/media');
    const other = smbCommands({ host: 'h', port: 1445, container: '', user: 'usr_1' });
    expect(other.linux).toContain('nosharesock,port=1445 //h/CONTAINER /mnt/pepperx');
    expect(other.linux).not.toContain('seal');
    expect(other.smbclient).toBe("smbclient //h/CONTAINER -U 'usr_1' -p 1445");
    const ticket = smbCommands({ host: 'files.example.com', container: 'media', kerberos: true, encryption: 'required' });
    expect(ticket.windows).toBe('net use Z: \\\\files.example.com\\media');
    expect(ticket.macos).toBe("open 'smb://files.example.com/media'");
    expect(ticket.linux).toContain('mount -t cifs -o sec=krb5,cruid=$(id -u),uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8,seal,nosharesock //files.example.com/media');
    expect(ticket.smbclient).toBe('smbclient //files.example.com/media --use-kerberos=required --client-protection=encrypt');
    expect(smbHosts({ smbHostnames: [] }, BASE)).toEqual(['127.0.0.1']);
    expect(smbHosts({ smbHostnames: ['files.example.com'] }, BASE)).toEqual(['files.example.com']);
  });
});

describe('API client (FP10 routes)', () => {
  it('sends SMB settings alone, and sets and removes an SMB password', async () => {
    const fetchImpl = vi.fn(async () => reply(200, {}));
    vi.stubGlobal('fetch', fetchImpl);
    const api = new WardenApi({ managementUrl: BASE, baseUrl: BASE, getToken: () => 'tok', fetchImpl });
    await api.updateSmbSettings('ten_acme', { enabled: true });
    await api.setSmbPassword('ten_acme', 'usr_1', 'a long smb password');
    await api.removeSmbPassword('ten_acme', 'usr_1');
    const calls = fetchImpl.mock.calls.map(([url, init]) => [init.method, new URL(url).pathname, init.body ? JSON.parse(init.body) : null]);
    expect(calls).toEqual([
      ['PUT', `${T}/file-protocols`, { smb: { enabled: true } }],
      ['PUT', `${T}/users/usr_1/smb-password`, { password: 'a long smb password' }],
      ['DELETE', `${T}/users/usr_1/smb-password`, null],
    ]);
  });
});

const WHOAMI = {
  principalType: 'User', principalId: 'usr_ta', userId: 'usr_ta', email: 'ta@acme.test', tenantId: 'ten_acme', tenantName: 'acme',
  isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z',
};
const ACME = { id: 'ten_acme', name: 'acme', isProtected: false, active: true, createdUtc: '2026-12-09T00:00:00Z' };

function mockServer({ smb = OFF, allowed = ['accessKey', 'password', 'kerberos'], listening = true, port = 445, smbPasswordSetUtc = null } = {}) {
  let current = {
    tenantId: 'ten_acme',
    nfs: { enabled: false, tls: 'off', kerberos: 'off', kerberosMinimumFlavor: 'krb5', kerberosFlavors: [] },
    smb,
    system: {
      nfsListening: true, allowedNfsMethods: ['tls'], nfsHostnames: ['nfs.acme.test'], nfsPort: 2049,
      smbListening: listening, allowedSmbMethods: allowed, smbKerberosAvailable: true, smbHostnames: ['files.acme.test'], smbPort: port, smbMinDialect: '2.0.2',
    },
  };
  let user = { id: 'usr_ada', tenantId: 'ten_acme', firstName: 'Ada', lastName: 'Long', email: 'ada@acme.test', active: true, smbPasswordSetUtc, createdUtc: '2026-12-09T00:00:00Z' };
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.7.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, WHOAMI);
    if (pathname === T && method === 'GET') return reply(200, ACME);
    if (pathname === `${T}/file-protocols` && method === 'GET') return reply(200, current);
    if (pathname === `${T}/file-protocols/connect`) return reply(200, connectAnswer(current));
    if (pathname === `${T}/file-protocols` && method === 'PUT') {
      current = { ...current, smb: { ...current.smb, ...JSON.parse(init.body).smb } };
      return reply(200, current);
    }
    if (pathname === `${T}/kerberos-realms`) return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === `${T}/users` && method === 'GET') return reply(200, { objects: [user], totalRecords: 1 });
    if (pathname === `${T}/users/usr_ada/smb-password` && method === 'PUT') {
      user = { ...user, smbPasswordSetUtc: '2026-12-20T00:00:00Z' };
      return reply(200, user);
    }
    if (pathname === `${T}/users/usr_ada/smb-password` && method === 'DELETE') return reply(204);
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: 'User' }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

const sent = (fetchMock, method, path) => fetchMock.mock.calls.filter(([url, init]) => url.endsWith(path) && init?.method === method);

describe('Access > File protocols, SMB', () => {
  it('needs a method, disables what the system does not allow, and saves only the changes', async () => {
    const fetchMock = mockServer({ allowed: ['accessKey'] });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/access/file-protocols');

    const enabled = await screen.findByLabelText('SMB on for this tenant');
    expect(document.getElementById('smb-kerberos')).toBeDisabled();
    expect(document.getElementById('smb-password')).toBeDisabled();
    expect(screen.getByText(/The system does not allow Kerberos for SMB/)).toBeInTheDocument();
    expect(screen.getByText(/The system does not allow SMB passwords/)).toBeInTheDocument();
    expect(screen.getByText('files.acme.test')).toBeInTheDocument();

    fireEvent.click(enabled);
    expect(await screen.findByText('Turn on access keys, SMB passwords, or Kerberos to turn SMB on.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save SMB settings' })).toBeDisabled();
    fireEvent.click(document.getElementById('smb-accessKey'));
    fireEvent.click(screen.getByRole('button', { name: 'Save SMB settings' }));
    await waitFor(() => expect(sent(fetchMock, 'PUT', '/file-protocols')).toHaveLength(1));
    expect(JSON.parse(sent(fetchMock, 'PUT', '/file-protocols')[0][1].body)).toEqual({ smb: { enabled: true, accessKey: true } });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Save SMB settings' })).toBeDisabled());
    expect(enabled).toBeChecked();
  });

  it('warns when the SMB listener is off', async () => {
    vi.stubGlobal('fetch', mockServer({ listening: false }));
    renderAt('/dashboard/access/file-protocols');
    expect(await screen.findByText(/SMB listener is off \(dataPlane\.smb\.enabled\)/)).toBeInTheDocument();
  });
});

describe("a user's SMB password", () => {
  async function openDialog() {
    renderAt('/dashboard/access/users');
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for Ada Long' }));
    fireEvent.click(within(await screen.findByRole('menu')).getByRole('menuitem', { name: 'SMB password' }));
    return screen.findByLabelText('New SMB password');
  }

  it('checks the length and the repeat before it sends, then sets the password', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    const field = await openDialog();
    expect(field).toHaveAttribute('type', 'password');
    expect(screen.getByText('This user has no SMB password.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove SMB password' })).not.toBeInTheDocument();

    fireEvent.change(field, { target: { value: 'a long smb password' } });
    fireEvent.submit(field.closest('form'));
    expect(await screen.findByText('The two passwords differ.')).toBeInTheDocument();
    expect(sent(fetchMock, 'PUT', '/smb-password')).toHaveLength(0);

    fireEvent.change(screen.getByLabelText('Repeat the SMB password'), { target: { value: 'a long smb password' } });
    fireEvent.submit(field.closest('form'));
    await waitFor(() => expect(sent(fetchMock, 'PUT', '/smb-password')).toHaveLength(1));
    expect(JSON.parse(sent(fetchMock, 'PUT', '/smb-password')[0][1].body)).toEqual({ password: 'a long smb password' });
    expect(await screen.findByText('SMB password set.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByLabelText('New SMB password')).not.toBeInTheDocument());
  });

  it('removes the password after a confirmation', async () => {
    const fetchMock = mockServer({ smbPasswordSetUtc: '2026-12-20T00:00:00Z' });
    vi.stubGlobal('fetch', fetchMock);
    await openDialog();
    fireEvent.click(screen.getByRole('button', { name: 'Remove SMB password' }));
    expect(await screen.findByText('Remove the SMB password of Ada Long?')).toBeInTheDocument();
    expect(sent(fetchMock, 'DELETE', '/smb-password')).toHaveLength(0);
    const buttons = screen.getAllByRole('button', { name: 'Remove SMB password' });
    fireEvent.click(buttons[buttons.length - 1]);
    await waitFor(() => expect(sent(fetchMock, 'DELETE', '/smb-password')).toHaveLength(1));
  });
});

describe('Connect, SMB', () => {
  it('explains a tenant with SMB off and shows no commands', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/data/connect');
    expect(await screen.findByText(/SMB is off for this tenant/)).toBeInTheDocument();
    expect(screen.queryByText(/net use/)).not.toBeInTheDocument();
  });

  it('shows only the methods the tenant allows, with commands that hold no password', async () => {
    vi.stubGlobal('fetch', mockServer({ smb: { ...OFF, enabled: true, password: true }, port: 1445 }));
    renderAt('/dashboard/data/connect');
    fireEvent.change(await screen.findByLabelText('Share (container)'), { target: { value: 'media' } });
    const method = screen.getByLabelText('Sign in with');
    expect(within(method).getAllByRole('option').map((option) => option.textContent)).toEqual(['SMB password']);
    expect(screen.getByText('net use Z: \\\\files.acme.test\\media /user:usr_ta * /TCPPORT:1445')).toBeInTheDocument();
    expect(screen.getByText(/The SMB port is 1445, not 445/)).toBeInTheDocument();
    expect(screen.getByText(/SMB 2 clients cannot encrypt/)).toBeInTheDocument();
  });

  it('uses the ticket the person has when the tenant takes Kerberos', async () => {
    vi.stubGlobal('fetch', mockServer({ smb: { ...OFF, enabled: true, accessKey: true, kerberos: true } }));
    renderAt('/dashboard/data/connect');
    fireEvent.change(await screen.findByLabelText('Share (container)'), { target: { value: 'media' } });
    const method = screen.getByLabelText('Sign in with');
    expect(within(method).getAllByRole('option')).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: /Troubleshooting/ }));
    expect(screen.getByText('mount error(13), Authentication error')).toBeInTheDocument();
    expect(screen.queryByText('mount error(126)')).not.toBeInTheDocument();
    fireEvent.change(method, { target: { value: 'kerberos' } });
    expect(screen.getByText('net use Z: \\\\files.acme.test\\media')).toBeInTheDocument();
    expect(document.getElementById('smb-user')).toBeNull();
    expect(screen.queryByText(/Each command asks for the password/)).not.toBeInTheDocument();
    expect(screen.getByText('mount error(126)')).toBeInTheDocument();
  });
});
