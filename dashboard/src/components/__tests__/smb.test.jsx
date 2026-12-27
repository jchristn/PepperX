/**
 * SMB shares and accounts (FILE_PROTOCOLS_PLAN.md FP8, design/files/UX.md U3 to U5, U9, U11, U14): the client's routes,
 * validation and request bodies, the Connect commands per client (never with a secret), File sharing > SMB shares and
 * SMB accounts (banners, dialogs, field errors from `Context.Field`, a generated password shown once, read-only settings
 * accounts), the Connect SMB card, the Settings SMB card, the navigation, and the translations. Every server call goes
 * through a routed fetch mock.
 */

import { nfsListener } from '@utils/nfsSnippets.js';
import { s3BaseFromSettings } from '@utils/objectUrls.js';
import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import AppContext, { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import SmbSettings from '../SmbSettings.jsx';
import ApiClient from '../../utils/api.js';
import { PROTOCOLS, PROTOCOL_STYLE } from '../../utils/analytics.js';
import { SECTIONS } from '../../utils/navigation.js';
import {
  accountRequest,
  connectSharePath,
  isCidr,
  parseGroups,
  sharesPath,
  shareDraft,
  shareNameError,
  shareRequest,
  smbListener,
  smbRestartPending,
  uncPath,
  validateAccountDraft,
  validateShareDraft,
} from '../../utils/smb.js';
import { smbUpdate, toSmbDraft, validateSmbDraft } from '../../utils/smbSettings.js';
import { cifsVersion, isLoopbackHost, smbCommands } from '../../utils/smbSnippets.js';
import ClientsView from '../../views/ClientsView.jsx';
import HomeView from '../../views/HomeView.jsx';
import SmbAccountsView from '../../views/SmbAccountsView.jsx';
import SmbSharesView from '../../views/SmbSharesView.jsx';

const ENDPOINT = 'http://node:8000';

function response({ status = 200, json }) {
  const body = json !== undefined ? JSON.stringify(json) : '';
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

const SMB = {
  Enabled: true,
  Hostname: '*',
  Port: 445,
  MinDialect: '2.0.2',
  MaxDialect: '3.1.1',
  ServerName: null,
  EffectiveServerName: 'NODE',
  AllowGuest: false,
  GuestUid: 65534,
  GuestGid: 65534,
  MinAccountPasswordLength: 12,
  MaxConnections: 1024,
  MaxCredits: 8192,
  AccountKeySet: true,
  Accounts: ['backup'],
};

function settingsWith(smb = {}) {
  const merged = { ...SMB, ...smb };
  return {
    Mode: 'Durable',
    Protocols: [
      { Name: 'REST', Enabled: true, Hostname: '*', Port: 8000, Scheme: 'http' },
      { Name: 'SMB', Enabled: merged.Enabled, Hostname: merged.Hostname, Port: merged.Port, Scheme: 'smb' },
    ],
    Smb: merged,
  };
}

const SHOP = {
  Id: 'shr_1',
  Name: 'shop',
  ContainerName: 'shop',
  ContainerId: 'ctr_shop',
  Path: '',
  FolderObjectId: 1,
  ClientNetworks: ['10.0.4.0/24', '10.0.5.0/24'],
  ReadOnly: false,
  Accounts: null,
  GuestAccess: 'None',
  Encryption: 'Preferred',
  WriteThroughAlways: false,
  LastClientAddress: '10.0.4.17',
  LastClientUtc: '2026-12-25T09:00:00Z',
};

const MEDIA = {
  ...SHOP,
  Id: 'shr_2',
  Name: 'media',
  ContainerName: 'media',
  Path: 'films',
  ClientNetworks: ['0.0.0.0/0'],
  ReadOnly: true,
  Accounts: ['alice', 'bob'],
  GuestAccess: 'ReadOnly',
  Encryption: 'Required',
  LastClientAddress: null,
  LastClientUtc: null,
};

const ALICE = { Name: 'alice', Uid: 1000, Gid: 1000, Groups: [2000], HasPassword: true, PasswordSetUtc: '2026-12-22T09:00:00Z', Source: 'Api' };
const BACKUP = { Name: 'backup', Uid: 0, Gid: 0, Groups: [], HasPassword: true, PasswordSetUtc: null, Source: 'Settings' };

function page(objects, total = objects.length) {
  return { Objects: objects, TotalRecords: total, EndOfResults: true };
}

/**
 * Answers the SMB routes from `routes` (`{ 'GET /v1.0/admin/smb/shares': (query, body) => json | { status, json } }`)
 * and every other route as an idle node would.
 */
function routedFetch({ settings = settingsWith(), mode = 'Durable', routes = {} } = {}) {
  return vi.fn(async (url, init = {}) => {
    const full = String(url).replace(ENDPOINT, '');
    const [path, search = ''] = full.split('?');
    const method = init.method ?? 'GET';
    const query = Object.fromEntries(new URLSearchParams(search));
    const body = init.body ? JSON.parse(init.body) : undefined;
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.7.0', Mode: mode } });
    if (path === '/v1.0/admin/settings' && method === 'GET') return settings ? response({ json: settings }) : response({ status: 500, json: { Error: 'InternalError', Message: 'down' } });
    const handler = routes[`${method} ${path}`];
    if (handler) {
      const result = handler(query, body);
      return result && result.status ? response(result) : response({ json: result });
    }
    if (path === '/v1.0/admin/smb/shares' && method === 'GET') return response({ json: page([SHOP, MEDIA]) });
    if (path === '/v1.0/admin/smb/accounts' && method === 'GET') return response({ json: page([ALICE, BACKUP]) });
    if (path.startsWith('/v1.0/containers')) return response({ json: { Objects: [{ Id: 'ctr_shop', Name: 'shop' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

const calls = (fetchMock, method, prefix) =>
  fetchMock.mock.calls
    .map(([url, init]) => ({ path: String(url).replace(ENDPOINT, ''), method: init?.method ?? 'GET', body: init?.body ? JSON.parse(init.body) : undefined }))
    .filter((call) => call.method === method && call.path.startsWith(prefix));

function renderAt(path, routePath, element, fetchMock = routedFetch()) {
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        <Routes>
          <Route path={routePath} element={element} />
          <Route path="*" element={<div data-testid="elsewhere" />} />
        </Routes>
        <ToastHost />
      </AppProvider>
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

beforeEach(async () => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
  window.localStorage.setItem('pepperx.setupDismissed', 'true');
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

// ---------------------------------------------------------------------------------------------------- client

describe('client', () => {
  it('lists shares and accounts with filters and paging in the query string', async () => {
    const fetchMock = routedFetch();
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);
    const shares = await client.listSmbShares({ container: 'shop', prefix: 'sh', pageSize: 25, skip: 50 });
    expect(calls(fetchMock, 'GET', '/v1.0/admin/smb/shares')[0].path).toBe('/v1.0/admin/smb/shares?container=shop&prefix=sh&maxResults=25&skip=50');
    expect(shares.items).toHaveLength(2);
    await client.listSmbAccounts({ source: 'Settings', pageSize: 10 });
    expect(calls(fetchMock, 'GET', '/v1.0/admin/smb/accounts')[0].path).toBe('/v1.0/admin/smb/accounts?source=Settings&maxResults=10');
  });

  it('sends a typed or a generated password, and only the IDs on update', async () => {
    const fetchMock = routedFetch();
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);
    await client.setSmbAccountPassword('alice', { password: 'correct horse battery' });
    await client.setSmbAccountPassword('al ice', { generate: true });
    const puts = calls(fetchMock, 'PUT', '/v1.0/admin/smb/accounts');
    expect(puts[0]).toMatchObject({ path: '/v1.0/admin/smb/accounts/alice/password', body: { Password: 'correct horse battery' } });
    expect(puts[1]).toMatchObject({ path: '/v1.0/admin/smb/accounts/al%20ice/password', body: { Generate: true } });
    await client.updateSmbAccount('alice', { Uid: 1, Gid: 2, Groups: [3], Password: 'never' });
    expect(calls(fetchMock, 'PUT', '/v1.0/admin/smb/accounts/alice').find((call) => call.path === '/v1.0/admin/smb/accounts/alice').body).toEqual({ Uid: 1, Gid: 2, Groups: [3] });
  });

  it('keeps the field a refusal names', async () => {
    vi.stubGlobal(
      'fetch',
      routedFetch({ routes: { 'POST /v1.0/admin/smb/shares': () => ({ status: 400, json: { Error: 'BadRequest', Message: 'bad range', Context: { Field: 'ClientNetworks' } } }) } }),
    );
    await expect(new ApiClient(ENDPOINT).createSmbShare({})).rejects.toMatchObject({ status: 400, context: { Field: 'ClientNetworks' } });
  });
});

// ---------------------------------------------------------------------------------------------------- helpers

describe('validation and request bodies', () => {
  it('checks share names as Windows does', () => {
    expect(shareNameError('shop')).toBeNull();
    expect(shareNameError('a b')).toBeNull();
    expect(shareNameError('')).toEqual(['shares.nameRules']);
    expect(shareNameError('a/b')).toEqual(['shares.nameRules']);
    expect(shareNameError('trailing.')).toEqual(['shares.nameRules']);
    expect(shareNameError('x'.repeat(81))).toEqual(['shares.nameRules']);
    expect(shareNameError('admin$')).toEqual(['shares.nameReserved']);
    expect(shareNameError('IPC$')).toEqual(['shares.nameReserved']);
  });

  it('checks client networks as CIDR ranges', () => {
    for (const good of ['10.0.4.0/24', '0.0.0.0/0', 'fd00::/64', '::/0', '2001:db8::1/128']) expect(isCidr(good), good).toBe(true);
    for (const bad of ['10.0.4.0', '10.0.4.0/33', '300.1.1.1/8', 'fd00::/129', 'host/24', '']) expect(isCidr(bad), bad).toBe(false);
  });

  it('validates a share draft and builds the request: null accounts means every account', () => {
    const draft = { ...shareDraft(null, { container: 'shop' }), ClientNetworks: '10.0.4.0/24\n, 10.0.5.0/24', Path: '/reports/' };
    expect(validateShareDraft(draft)).toEqual({});
    expect(shareRequest(draft)).toEqual({
      Name: 'shop',
      ContainerName: 'shop',
      Path: 'reports',
      ClientNetworks: ['10.0.4.0/24', '10.0.5.0/24'],
      ReadOnly: false,
      Accounts: null,
      GuestAccess: 'ReadWrite',
      Encryption: 'Preferred',
      WriteThroughAlways: false,
    });
    expect(validateShareDraft({ ...draft, ClientNetworks: '' }).ClientNetworks).toEqual(['shares.clientNetworksEmpty']);
    expect(validateShareDraft({ ...draft, ClientNetworks: 'nope' }).ClientNetworks).toEqual(['shares.clientNetworkInvalid', { value: 'nope' }]);
    expect(validateShareDraft({ ...draft, AccountsMode: 'only', Accounts: [] }).Accounts).toEqual(['shares.accountsNone']);
    expect(shareRequest({ ...draft, AccountsMode: 'only', Accounts: ['alice'] }).Accounts).toEqual(['alice']);
    // Duplicate keeps everything but the name.
    expect(shareDraft(MEDIA, { duplicate: true })).toMatchObject({ Name: '', ContainerName: 'media', AccountsMode: 'only', Accounts: ['alice', 'bob'], GuestAccess: 'ReadOnly' });
  });

  it('validates accounts: name, IDs, groups, and the password length from settings', () => {
    const draft = { Name: 'alice', Uid: '1000', Gid: '1000', Groups: '2000, 2001 2000', Password: 'x'.repeat(12), Confirm: 'x'.repeat(12), Generate: false };
    expect(validateAccountDraft(draft, { minLength: 12 })).toEqual({});
    expect(accountRequest(draft)).toEqual({ Name: 'alice', Uid: 1000, Gid: 1000, Groups: [2000, 2001], Password: 'x'.repeat(12) });
    expect(accountRequest({ ...draft, Generate: true })).not.toHaveProperty('Password');
    expect(accountRequest(draft, { mode: 'edit' })).toEqual({ Uid: 1000, Gid: 1000, Groups: [2000, 2001] });
    const bad = validateAccountDraft({ ...draft, Name: 'bad name', Uid: '-1', Groups: '20x', Password: 'short', Confirm: 'short' }, { minLength: 12 });
    expect(Object.keys(bad).sort()).toEqual(['Groups', 'Name', 'Password', 'Uid']);
    expect(validateAccountDraft({ ...draft, Confirm: 'other' }, { minLength: 12 }).Confirm).toEqual(['smbAccounts.passwordMismatch']);
    expect(parseGroups('1, 2,,3')).toEqual({ groups: [1, 2, 3], bad: null });
  });

  it('takes the listener from the settings, with the dashboard host for a wildcard', () => {
    expect(smbListener(settingsWith(), 'http://files.example:8000')).toEqual({ host: 'files.example', port: 445, enabled: true });
    expect(smbListener(settingsWith({ Hostname: 'smb.example', Port: 4450, Enabled: false }), ENDPOINT)).toEqual({ host: 'smb.example', port: 4450, enabled: false });
    const published = { Protocols: [{ Name: 'SMB', Hostname: '*', Port: 445, PublicPort: 10445, Enabled: true }], Smb: { Port: 445 } };
    expect(smbListener(published, 'http://files.example:8000').port).toBe(10445);
    expect(smbCommands({ host: 'h', port: 10445, share: 'team', account: 'a' }).macos.finder).toBe('smb://a@h:10445/team');
    expect(uncPath('h', 'team')).toBe('\\\\h\\team');
    expect(uncPath('h', 'team', 10445)).toBe('smb://h:10445/team');
    expect(nfsListener({ Protocols: [{ Name: 'NFS', Port: 2049, PublicPort: 12049 }, { Name: 'MOUNT', Port: 20048, PublicPort: 30048 }] }, ENDPOINT)).toMatchObject({ port: 12049, mountPort: 30048 });
    expect(s3BaseFromSettings({ Protocols: [{ Name: 'REST', Port: 8000, PublicPort: 18200 }, { Name: 'S3', Port: 8001, PublicPort: 19999, Hostname: '*', Scheme: 'http' }] }, 'http://127.0.0.1:18200')).toBe('http://127.0.0.1:19999');
    expect(sharesPath('my shop')).toBe('/files/shares?container=my%20shop');
    expect(connectSharePath('shop')).toBe('/node/clients?share=shop#smb');
  });
});

describe('Connect commands', () => {
  it('builds Windows commands that prompt for the password, with /TCPPORT off port 445', () => {
    const plain = smbCommands({ host: 'pepperx.example', share: 'shop', account: 'alice' });
    expect(plain.windows.command).toBe('net use Z: \\\\pepperx.example\\shop /user:alice *');
    expect(plain.windows.explorer).toBe('\\\\pepperx.example\\shop');
    expect(smbCommands({ host: 'h', port: 4450, share: 'shop', account: 'alice' }).windows.command).toBe('net use Z: \\\\h\\shop /TCPPORT:4450 /user:alice *');
    expect(smbCommands({ host: 'h', port: 4450, share: 'shop', account: 'alice' }).windows.explorer).toBeNull();
    // A guest has no command on Windows, which refuses guest access.
    expect(smbCommands({ host: 'h', share: 'shop' }).windows.command).toBeNull();
  });

  it('builds macOS and Linux commands, with seal, the port, and the version from settings', () => {
    const mac = smbCommands({ host: 'h', share: 'shop', account: 'alice' });
    expect(mac.macos.finder).toBe('smb://alice@h/shop');
    expect(mac.macos.terminal).toBe('mkdir -p ~/shop && mount_smbfs //alice@h/shop ~/shop');
    expect(smbCommands({ host: 'h', port: 4450, share: 'shop', account: 'alice' }).macos.finder).toBe('smb://alice@h:4450/shop');
    expect(mac.linux.mount).toBe(
      'sudo mkdir -p /mnt/shop &&\n  sudo mount -t cifs //h/shop /mnt/shop -o credentials=/etc/pepperx-shop.cred,uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8',
    );
    // Asks for the password without showing it, and writes the file that the mount reads for root only.
    expect(mac.linux.credentials).toBe(
      `sudo sh -c 'umask 077; printf "Password for alice: "; stty -echo; IFS= read -r p; stty echo; echo; printf "username=alice\\npassword=%s\\n" "$p" > /etc/pepperx-shop.cred'`,
    );
    const sealed = smbCommands({ host: 'h', port: 4450, share: 'shop', account: 'alice', encryptionRequired: true, maxDialect: '3.0.2' });
    expect(sealed.linux.mount).toContain('vers=3.02,iocharset=utf8,seal,port=4450');
    const guest = smbCommands({ host: 'h', share: 'my share' });
    expect(guest.linux.mount).toContain("'//h/my share' /mnt/my_share -o guest,");
    expect(guest.linux.credentials).toBeNull();
    expect(guest.macos.terminal).toContain('mount_smbfs -N //guest@h/my%20share');
    expect(cifsVersion('2.1')).toBe('2.1');
    expect(isLoopbackHost('127.0.0.1')).toBe(true);
    expect(isLoopbackHost('localhost')).toBe(true);
    expect(isLoopbackHost('files.example')).toBe(false);
  });

  it('never puts a password in a command', () => {
    const all = JSON.stringify(smbCommands({ host: 'h', share: 'shop', account: 'alice' }));
    expect(all.replace('password=%s', '')).not.toMatch(/password=/);
    expect(all).not.toMatch(/\/user:alice [^*]/);
  });
});

describe('Settings SMB fields', () => {
  it('sends only what changed, and checks dialect order and the server name', () => {
    const settings = settingsWith();
    const draft = { ...toSmbDraft(settings), Port: '4450', AllowGuest: true, ServerName: ' FILES ' };
    expect(smbUpdate(settings, draft)).toEqual({ SmbPort: 4450, SmbAllowGuest: true, SmbServerName: 'FILES' });
    expect(validateSmbDraft({ ...draft, MinDialect: '3.1.1', MaxDialect: '3.0' }).MaxDialect).toEqual({ code: 'fileSettings.dialectOrder' });
    expect(validateSmbDraft({ ...draft, ServerName: 'way-too-long-for-netbios' }).ServerName).toEqual({ code: 'fileSettings.serverNameInvalid' });
    expect(validateSmbDraft({ ...draft, MinAccountPasswordLength: '7' }).MinAccountPasswordLength).toEqual({ code: 'settings.storageErrors.min', params: { min: 8 } });
    expect(validateSmbDraft({ ...draft, MaxConnections: '1000001' }).MaxConnections).toEqual({ code: 'settings.storageErrors.max', params: { max: 1000000 } });
    expect(validateSmbDraft({ ...draft, MaxCredits: '65536' }).MaxCredits).toEqual({ code: 'settings.storageErrors.max', params: { max: 65535 } });
    expect(smbUpdate(settings, { ...toSmbDraft(settings), MaxCredits: '512' })).toEqual({ SmbMaxCredits: 512 });
    const versions = settingsWith({ PreviousVersions: true });
    expect(smbUpdate(versions, { ...toSmbDraft(versions), PreviousVersions: false })).toEqual({ SmbPreviousVersions: false });
  });

  it('shows each field with Live or Restart and saves the change', async () => {
    const client = { updateServerSettings: vi.fn(async () => ({ ...settingsWith({ Port: 4450 }), AppliedLive: [], RestartRequired: ['Smb.Port'] })) };
    const notify = vi.fn();
    render(
      <AppContext.Provider value={{ client, notify, mode: 'Durable', endpoint: ENDPOINT }}>
        <MemoryRouter>
          <SmbSettings settings={settingsWith()} onSaved={() => {}} />
        </MemoryRouter>
      </AppContext.Provider>,
    );
    const port = screen.getByLabelText(/^Port/);
    expect(port.closest('.form-field')).toHaveTextContent('Needs restart');
    expect(screen.getByText('Allow guest access').closest('.form-field')).toHaveTextContent('Applies now');
    expect(screen.getAllByRole('option', { name: '2.0.2 (No encryption. Signing only.)' })).toHaveLength(2);
    fireEvent.change(port, { target: { value: '4450' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ SmbPort: 4450 }));
    expect(await screen.findByText('Smb.Port')).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------------------------------- shares page

describe('SMB waiting for a restart', () => {
  const pending = settingsWith();
  pending.Protocols = pending.Protocols.map((entry) => (entry.Name === 'SMB' ? { ...entry, Running: false } : entry));

  it('is said on the shares page, and not once the listener runs', async () => {
    renderAt('/files/shares', '/files/shares', <SmbSharesView />, routedFetch({ settings: pending }));
    expect(await screen.findByText(/SMB is turned on but the controller has not restarted yet\./)).toBeInTheDocument();
    expect(smbRestartPending(settingsWith())).toBe(false);
    expect(smbRestartPending(settingsWith({ Enabled: false }))).toBe(false);
    expect(smbRestartPending(null)).toBe(false);
  });

  it('is said on Home', async () => {
    renderAt('/', '/', <HomeView />, routedFetch({ settings: pending }));
    const line = await screen.findByText(/SMB is turned on but the controller has not restarted yet\./);
    expect(within(line.closest('li')).getByRole('link', { name: 'Open SMB settings' })).toHaveAttribute('href', '/node/settings#smb-settings');
  });

  it('a link to the settings card scrolls to it, though the settings arrive later', () => {
    const scrolled = vi.fn();
    Element.prototype.scrollIntoView = scrolled;
    const view = (settings) => (
      <AppContext.Provider value={{ client: {}, notify: vi.fn(), mode: 'Durable', endpoint: ENDPOINT }}>
        <MemoryRouter initialEntries={['/node/settings#smb-settings']}>
          <SmbSettings settings={settings} onSaved={() => {}} />
        </MemoryRouter>
      </AppContext.Provider>
    );
    const { rerender } = render(view(null));
    expect(scrolled).not.toHaveBeenCalled();
    rerender(view(settingsWith()));
    expect(scrolled).toHaveBeenCalledTimes(1);
    delete Element.prototype.scrollIntoView;
  });
});

describe('File sharing > SMB shares', () => {
  it('lists shares with their container, folder, networks, access, accounts, guest, encryption, and last client', async () => {
    renderAt('/files/shares', '/files/shares', <SmbSharesView />);
    const table = await screen.findByRole('table');
    const shop = (await within(table).findByRole('button', { name: 'shop' })).closest('tr');
    expect(within(shop).getByText('10.0.4.0/24')).toBeInTheDocument();
    expect(within(shop).getByText('+1')).toBeInTheDocument();
    expect(within(shop).getByText('Every account')).toBeInTheDocument();
    expect(within(shop).getByText('10.0.4.17')).toBeInTheDocument();
    const media = within(table).getByRole('button', { name: 'media' }).closest('tr');
    expect(within(media).getByText('/films')).toBeInTheDocument();
    expect(within(media).getByText('Any address')).toBeInTheDocument();
    expect(within(media).getByText('alice and bob')).toBeInTheDocument();
    expect(within(media).getAllByText('Read only')).toHaveLength(2);
    expect(within(media).getByText('Required')).toBeInTheDocument();
    // media wants guests, but guests are off on the controller.
    expect(screen.getByText(/1 share allows guest access, but guest access is off/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'SMB shares' })).toBeInTheDocument();
  });

  it('says SMB is off, with the setting and the restart, and warns in Memory mode', async () => {
    renderAt('/files/shares', '/files/shares', <SmbSharesView />, routedFetch({ settings: settingsWith({ Enabled: false }), mode: 'Memory' }));
    const off = await screen.findByText(/SMB is off on this controller\. Shares are saved/);
    expect(within(off.closest('.banner')).getByRole('link', { name: 'Open SMB settings' })).toHaveAttribute('href', '/node/settings#smb-settings');
    expect(off.closest('.banner')).toHaveTextContent('restart needed');
    expect(await screen.findByText(/This controller runs in Memory mode/)).toBeInTheDocument();
  });

  it('says when the settings cannot be read, and still lists the shares', async () => {
    renderAt('/files/shares', '/files/shares', <SmbSharesView />, routedFetch({ settings: null }));
    expect(await screen.findByText('Could not read whether SMB is on.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'shop' })).toBeInTheDocument();
  });

  it('has an empty state with the add button, and filters from the link', async () => {
    const { fetchMock } = renderAt(
      '/files/shares?container=media',
      '/files/shares',
      <SmbSharesView />,
      routedFetch({ routes: { 'GET /v1.0/admin/smb/shares': () => page([]) } }),
    );
    expect(await screen.findByText('No shares match these filters.')).toBeInTheDocument();
    expect(calls(fetchMock, 'GET', '/v1.0/admin/smb/shares')[0].path).toContain('container=media');
    cleanup();
    renderAt('/files/shares', '/files/shares', <SmbSharesView />, routedFetch({ routes: { 'GET /v1.0/admin/smb/shares': () => page([]) } }));
    expect(await screen.findByText(/No SMB shares yet\./)).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Add share' }).length).toBeGreaterThan(1);
  });

  it('adds a share: checks the name as typed, warns about weak settings, and shows the warnings the server sent', async () => {
    const created = vi.fn(() => ({ status: 201, json: { ...SHOP, Id: 'shr_9', Name: 'reports', Warnings: ['SMB is off on this controller (Smb.Enabled is false).'] } }));
    const { fetchMock } = renderAt('/files/shares?add=shop', '/files/shares', <SmbSharesView />, routedFetch({ routes: { 'POST /v1.0/admin/smb/shares': created } }));
    const dialog = await screen.findByRole('dialog', { name: 'Add SMB share' });
    const name = within(dialog).getByLabelText('Name');
    expect(name).toHaveValue('shop');
    fireEvent.change(name, { target: { value: 'reports$' } });
    expect(within(dialog).getByText('Names ending in $ are hidden administrative shares on Windows and are reserved.')).toBeInTheDocument();
    fireEvent.change(name, { target: { value: 'reports' } });
    expect(within(dialog).getByText('Clients connect to \\\\node\\reports')).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '0.0.0.0/0' } });
    expect(within(dialog).getByText(/Any address can connect to this share/)).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Encryption'), { target: { value: 'Off' } });
    expect(within(dialog).getByText('File contents cross the network unencrypted.')).toBeInTheDocument();
    // Guests are off on the controller: the guest choices are disabled with the reason.
    expect(within(dialog).getByRole('option', { name: 'Read and write' })).toBeDisabled();
    expect(within(dialog).getByText('Guest access is off on this controller.')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByLabelText('Commit every write before answering'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(created).toHaveBeenCalled());
    expect(calls(fetchMock, 'POST', '/v1.0/admin/smb/shares')[0].body).toEqual({
      Name: 'reports',
      ContainerName: 'shop',
      Path: '',
      ClientNetworks: ['0.0.0.0/0'],
      ReadOnly: false,
      Accounts: null,
      GuestAccess: 'ReadWrite',
      Encryption: 'Off',
      WriteThroughAlways: true,
    });
    expect(await screen.findByText('SMB is off on this controller (Smb.Enabled is false).')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'How to connect' })).toHaveAttribute('href', '/node/clients?share=reports#smb');
  });

  it('shows a refusal next to the field the server names, and a name clash in the reader\'s language', async () => {
    let answer = { status: 400, json: { Error: 'BadRequest', Message: "ClientNetworks has 'x', which is not a CIDR range.", Context: { Field: 'ClientNetworks' } } };
    renderAt('/files/shares?add=shop', '/files/shares', <SmbSharesView />, routedFetch({ routes: { 'POST /v1.0/admin/smb/shares': () => answer } }));
    const dialog = await screen.findByRole('dialog', { name: 'Add SMB share' });
    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '10.0.4.0/24' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    const error = await within(dialog).findByText("ClientNetworks has 'x', which is not a CIDR range.");
    expect(within(dialog).getByLabelText('Client networks')).toHaveAttribute('aria-describedby', error.id);
    answer = { status: 409, json: { Error: 'Conflict', Message: 'taken' } };
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('A share named shop already exists. Share names ignore case.')).toBeInTheDocument();
  });

  it('checks the form before sending', async () => {
    const { fetchMock } = renderAt('/files/shares?add=', '/files/shares', <SmbSharesView />);
    const dialog = await screen.findByRole('dialog', { name: 'Add SMB share' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Choose the container to share.')).toBeInTheDocument();
    expect(within(dialog).getByText(/Add at least one client network/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByLabelText('Only these'));
    expect(await within(dialog).findByLabelText('alice')).toBeInTheDocument();
    expect(calls(fetchMock, 'POST', '/v1.0/admin/smb/shares')).toHaveLength(0);
  });

  it('edits on row click with PUT, and deletes after a confirmation that names the share', async () => {
    const put = vi.fn(() => ({ ...MEDIA, ReadOnly: false }));
    const del = vi.fn(() => ({ status: 204 }));
    renderAt('/files/shares', '/files/shares', <SmbSharesView />, routedFetch({ routes: { 'PUT /v1.0/admin/smb/shares/shr_2': put, 'DELETE /v1.0/admin/smb/shares/shr_2': del } }));
    const table = await screen.findByRole('table');
    fireEvent.click(within(table).getByText('/films'));
    const dialog = await screen.findByRole('dialog', { name: 'Edit SMB share media' });
    // Editing a share that already allows guests keeps its choice selectable.
    expect(within(dialog).getByLabelText('Guest')).toHaveValue('ReadOnly');
    expect(within(dialog).getByLabelText('alice')).toBeChecked();
    fireEvent.click(within(dialog).getByLabelText('Read only'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(put).toHaveBeenCalled());
    expect(put.mock.calls[0][1]).toMatchObject({ Name: 'media', Path: 'films', ReadOnly: false, Accounts: ['alice', 'bob'], GuestAccess: 'ReadOnly', Encryption: 'Required' });

    fireEvent.click(within(table).getByRole('button', { name: 'Actions for SMB share media' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('dialog', { name: 'Delete SMB share media?' });
    expect(within(confirm).getByText(/The files are not deleted\./)).toBeInTheDocument();
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(del).toHaveBeenCalled());
  });

  it('offers View, Edit, Duplicate, Connect, View JSON, and Delete per row', async () => {
    renderAt('/files/shares', '/files/shares', <SmbSharesView />);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for SMB share shop' }));
    const names = (await screen.findAllByRole('menuitem')).map((item) => item.textContent);
    expect(names).toEqual(['View', 'Edit', 'Duplicate', 'Connect', 'View JSON', 'Delete']);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Duplicate' }));
    const dialog = await screen.findByRole('dialog', { name: 'Duplicate SMB share shop' });
    expect(within(dialog).getByLabelText('Name')).toHaveValue('');
    expect(within(dialog).getByLabelText('Client networks')).toHaveValue('10.0.4.0/24\n10.0.5.0/24');
  });
});

// ---------------------------------------------------------------------------------------------------- accounts page

describe('File sharing > SMB accounts', () => {
  it('lists accounts with IDs, password state, and source; settings accounts are read-only', async () => {
    renderAt('/files/accounts', '/files/accounts', <SmbAccountsView />);
    const table = await screen.findByRole('table');
    const alice = (await within(table).findByText('alice')).closest('tr');
    expect(within(alice).getAllByText('1000')).toHaveLength(2);
    expect(within(alice).getByText(/^Set /)).toBeInTheDocument();
    expect(within(alice).getByText('Dashboard')).toBeInTheDocument();
    const backup = within(table).getByText('backup').closest('tr');
    expect(within(backup).getByText('Set')).toBeInTheDocument();
    fireEvent.click(within(backup).getByRole('button', { name: 'Actions for SMB account backup' }));
    expect((await screen.findAllByRole('menuitem')).map((item) => item.textContent)).toEqual(['View', 'View JSON']);
    fireEvent.click(screen.getByRole('menuitem', { name: 'View' }));
    expect(await screen.findByText('Defined in pepperx.json and the environment. Change it there and restart.')).toBeInTheDocument();
    expect(screen.getByText(/Accounts let Windows, macOS, and Linux connect/)).toBeInTheDocument();
  });

  it('filters by source in the query string', async () => {
    const { fetchMock } = renderAt('/files/accounts', '/files/accounts', <SmbAccountsView />);
    await screen.findByRole('table');
    fireEvent.change(screen.getByLabelText('Source'), { target: { value: 'Settings' } });
    await waitFor(() => expect(calls(fetchMock, 'GET', '/v1.0/admin/smb/accounts').at(-1).path).toContain('source=Settings'));
  });

  it('adds an account with a generated password and shows it once', async () => {
    const post = vi.fn((query, body) => ({ status: 201, json: { ...ALICE, Name: body.Name, HasPassword: false, PasswordSetUtc: null } }));
    const password = vi.fn(() => ({ Name: 'carol', Password: 'Gen-3rated-Secret-Value', PasswordSetUtc: '2026-12-25T10:00:00Z' }));
    renderAt('/files/accounts?add=1', '/files/accounts', <SmbAccountsView />, routedFetch({ routes: { 'POST /v1.0/admin/smb/accounts': post, 'PUT /v1.0/admin/smb/accounts/carol/password': password } }));
    const dialog = await screen.findByRole('dialog', { name: 'Add SMB account' });
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'carol' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Generate a password' }));
    expect(within(dialog).queryByLabelText('Password')).toBeNull();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(password).toHaveBeenCalled());
    expect(post.mock.calls[0][1]).toEqual({ Name: 'carol', Uid: 65534, Gid: 65534, Groups: [] });
    expect(password.mock.calls[0][1]).toEqual({ Generate: true });
    const shown = await screen.findByRole('dialog', { name: 'Password for carol' });
    expect(within(shown).getByText('Gen-3rated-Secret-Value')).toBeInTheDocument();
    expect(within(shown).getByText('Copy it now. It is not shown again.')).toBeInTheDocument();
    expect(within(shown).getByRole('button', { name: 'Copy password' })).toBeInTheDocument();
    fireEvent.click(within(shown).getByRole('button', { name: 'I have copied it' }));
    await waitFor(() => expect(screen.queryByText('Gen-3rated-Secret-Value')).toBeNull());
  });

  it('checks a typed password against the length in settings and the confirmation', async () => {
    const post = vi.fn(() => ({ status: 201, json: ALICE }));
    renderAt('/files/accounts?add=1', '/files/accounts', <SmbAccountsView />, routedFetch({ settings: settingsWith({ MinAccountPasswordLength: 16 }), routes: { 'POST /v1.0/admin/smb/accounts': post } }));
    const dialog = await screen.findByRole('dialog', { name: 'Add SMB account' });
    await within(dialog).findByText('At least 16 characters.');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'dave' } });
    fireEvent.change(within(dialog).getByLabelText('Password'), { target: { value: 'short' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(await within(dialog).findByText('Use at least 16 characters.')).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Password'), { target: { value: 'a'.repeat(16) } });
    fireEvent.change(within(dialog).getByLabelText('Confirm'), { target: { value: 'b'.repeat(16) } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(await within(dialog).findByText('The two passwords are not the same.')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
    // The reveal control shows what was typed.
    const field = within(dialog).getByLabelText('Password');
    expect(field).toHaveAttribute('type', 'password');
    fireEvent.click(within(dialog).getAllByRole('button', { name: 'Show' })[0]);
    expect(field).toHaveAttribute('type', 'text');
  });

  it('shows a name clash next to the name, edits IDs only, and sets a typed password', async () => {
    const put = vi.fn(() => ALICE);
    const password = vi.fn(() => ({ Name: 'alice', PasswordSetUtc: '2026-12-25T10:00:00Z' }));
    renderAt(
      '/files/accounts',
      '/files/accounts',
      <SmbAccountsView />,
      routedFetch({
        routes: {
          'POST /v1.0/admin/smb/accounts': () => ({ status: 409, json: { Error: 'Conflict', Message: 'taken' } }),
          'PUT /v1.0/admin/smb/accounts/alice': put,
          'PUT /v1.0/admin/smb/accounts/alice/password': password,
        },
      }),
    );
    const table = await screen.findByRole('table');
    fireEvent.click(await within(table).findByText('alice'));
    const edit = await screen.findByRole('dialog', { name: 'Edit SMB account alice' });
    expect(within(edit).queryByLabelText('Password')).toBeNull();
    fireEvent.change(within(edit).getByLabelText('Groups'), { target: { value: '2000, 3000' } });
    fireEvent.click(within(edit).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(put).toHaveBeenCalled());
    expect(put.mock.calls[0][1]).toEqual({ Uid: 1000, Gid: 1000, Groups: [2000, 3000] });

    fireEvent.click(within(table).getByRole('button', { name: 'Actions for SMB account alice' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Set password' }));
    const set = await screen.findByRole('dialog', { name: 'Set password for alice' });
    fireEvent.change(within(set).getByLabelText('Password'), { target: { value: 'p'.repeat(12) } });
    fireEvent.change(within(set).getByLabelText('Confirm'), { target: { value: 'p'.repeat(12) } });
    fireEvent.click(within(set).getByRole('button', { name: 'Set password' }));
    await waitFor(() => expect(password).toHaveBeenCalled());
    expect(password.mock.calls[0][1]).toEqual({ Password: 'p'.repeat(12) });
    // A typed password is never shown back.
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Set password for alice' })).toBeNull());
    expect(screen.queryByText('p'.repeat(12))).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    const add = await screen.findByRole('dialog', { name: 'Add SMB account' });
    fireEvent.change(within(add).getByLabelText('Name'), { target: { value: 'alice' } });
    fireEvent.change(within(add).getByLabelText('Password'), { target: { value: 'q'.repeat(12) } });
    fireEvent.change(within(add).getByLabelText('Confirm'), { target: { value: 'q'.repeat(12) } });
    fireEvent.click(within(add).getByRole('button', { name: 'Add' }));
    expect(await within(add).findByText('An account named alice already exists.')).toBeInTheDocument();
  });

  it('explains accounts when there are none', async () => {
    renderAt('/files/accounts', '/files/accounts', <SmbAccountsView />, routedFetch({ routes: { 'GET /v1.0/admin/smb/accounts': () => page([]) } }));
    expect(await screen.findByText(/No accounts yet\. Windows needs an account to connect/)).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------------------------------- Connect card

describe('Controller > Connect, SMB card', () => {
  it('builds the commands from the listener settings and preselects the share from the link', async () => {
    renderAt('/node/clients?share=media#smb', '/node/clients', <ClientsView />, routedFetch({ settings: settingsWith({ Port: 4450, MaxDialect: '3.0.2' }) }));
    const card = (await screen.findByRole('heading', { name: 'SMB' })).closest('section.card');
    await waitFor(() => expect(within(card).getByLabelText('Share')).toHaveValue('media'));
    // media allows alice and bob, and guests.
    const signIn = within(card).getByLabelText('Sign in as');
    expect(within(signIn).getAllByRole('option').map((option) => option.textContent)).toEqual(['alice', 'bob', 'Guest']);
    expect(within(card).getByText('net use Z: \\\\node\\media /TCPPORT:4450 /user:alice *')).toBeInTheDocument();
    expect(within(card).getByText(/Ports other than 445 need Windows 11 24H2/)).toBeInTheDocument();
    fireEvent.click(within(card).getByRole('tab', { name: 'Linux' }));
    expect(within(card).getByText(/vers=3\.02,iocharset=utf8,seal,port=4450/)).toBeInTheDocument();
    expect(within(card).getByText(/password=%s.*pepperx-media\.cred'$/)).toBeInTheDocument();
    fireEvent.click(within(card).getByRole('tab', { name: 'macOS' }));
    expect(within(card).getByText('smb://alice@node:4450/media')).toBeInTheDocument();
    expect(within(card).getByText('No client has connected yet.')).toBeInTheDocument();
  });

  it('tells Windows users that guests are refused and offers an account', async () => {
    renderAt('/node/clients?share=media', '/node/clients', <ClientsView />);
    const card = (await screen.findByRole('heading', { name: 'SMB' })).closest('section.card');
    await waitFor(() => expect(within(card).getByLabelText('Share')).toHaveValue('media'));
    fireEvent.change(within(card).getByLabelText('Sign in as'), { target: { value: '\u0000guest' } });
    expect(within(card).getByText(/Windows 11 refuses guest access by default/)).toBeInTheDocument();
    expect(within(card).getByRole('link', { name: 'Add an account' })).toHaveAttribute('href', '/files/accounts?add=1');
    expect(within(card).queryByText(/^net use/)).toBeNull();
  });

  it('says when SMB is off or there are no shares', async () => {
    renderAt('/node/clients', '/node/clients', <ClientsView />, routedFetch({ settings: settingsWith({ Enabled: false }), routes: { 'GET /v1.0/admin/smb/shares': () => page([]) } }));
    expect(await screen.findByText('SMB is off on this controller.')).toBeInTheDocument();
    expect(await screen.findByText('No shares yet.')).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------------------------------- navigation, analytics, i18n

describe('navigation, analytics, and translations', () => {
  it('puts SMB shares and SMB accounts after NFS exports and before Renamed keys under File sharing', () => {
    expect(SECTIONS.files.tabs.map((tab) => tab.id)).toEqual(['exports', 'shares', 'accounts', 'open-files', 'key-renames']);
  });

  it('charts NFS and SMB as protocols with their own styles', () => {
    expect(PROTOCOLS.slice(-2)).toEqual(['Nfs', 'Smb']);
    expect(PROTOCOL_STYLE.Smb.color).toBeTruthy();
    expect(PROTOCOL_STYLE.Nfs.color).not.toBe(PROTOCOL_STYLE.Smb.color);
    for (const { translation } of Object.values(resources)) {
      expect(translation.analytics.protocols.Nfs).toBe('NFS');
      expect(translation.analytics.protocols.Smb).toBe('SMB');
    }
  });

  it('has every SMB string in all six languages, with the same placeholders and no em dash', () => {
    const flat = (object, prefix = '') =>
      Object.entries(object).flatMap(([key, value]) => (typeof value === 'string' ? [[`${prefix}${key}`, value]] : flat(value, `${prefix}${key}.`)));
    const pick = (translation) => ({ shares: translation.shares, smbAccounts: translation.smbAccounts, fileSettings: translation.fileSettings, clients: translation.clients });
    const source = Object.fromEntries(flat(pick(resources.en.translation)));
    for (const [locale, { translation }] of Object.entries(resources)) {
      const entries = Object.fromEntries(flat(pick(translation)));
      expect(Object.keys(entries).sort(), locale).toEqual(Object.keys(source).sort());
      for (const [key, text] of Object.entries(entries)) {
        expect(text.includes('\u2014'), `${locale} ${key}`).toBe(false);
        const placeholders = (value) => (value.match(/\{\{\w+\}\}/g) ?? []).sort();
        expect(placeholders(text), `${locale} ${key}`).toEqual(placeholders(source[key]));
      }
    }
  });
});
