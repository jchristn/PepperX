/**
 * FP15.3: the tenant's containers as exports and shares (Data > Shares), the links into Connect, the controls that follow
 * the caller's permissions on the Files, Objects, and Containers pages, and the warning about a node that clients can
 * reach without Warden. The real App runs against a mocked management API and data plane.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import AppContext from '../../context/AppContext.jsx';
import { saveObject } from '../../utils/download.js';
import { SESSION_KEY } from '../auth/AuthContext.jsx';
import { connectAnswer } from './connectAnswer.js';
import { WardenNodeSettingsView } from '../views/dataPlane/NodeSettingsPage.jsx';
import { protocolState } from '../views/dataPlane/SharesPage.jsx';

const BASE = 'http://127.0.0.1:9000';
const DATA = 'http://127.0.0.1:8000';
const T = '/v1.0/tenants/ten_acme';
const ON = {
  nfs: { enabled: true, tls: 'required', kerberos: 'off', kerberosMinimumFlavor: 'krb5', kerberosFlavors: [] },
  smb: { enabled: true, accessKey: true, password: true, kerberos: false, encryption: 'preferred' },
  system: { nfsListening: true, allowedNfsMethods: ['tls'], nfsHostnames: ['nfs.acme.test'], nfsPort: 2049, smbListening: true, allowedSmbMethods: ['accessKey', 'password'], smbHostnames: ['files.acme.test'], smbPort: 445 },
};
const ADMIN = { principalType: 'User', principalId: 'usr_a', userId: 'usr_a', email: 'a@acme.test', tenantId: 'ten_acme', tenantName: 'acme', isAdmin: false, isTenantAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const permission = (resourceType, operationType) => ({ type: 'Permit', scope: 'Tenant', resourceTypes: [resourceType], operationTypes: [operationType] });
/** A user with only the named rights. */
const withRights = (...rights) => ({ ...ADMIN, isTenantAdmin: false, fullAccess: false, permissions: rights.map(([resource, operation]) => permission(resource, operation)) });

function reply(status, json) {
  const text = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => text };
}

const OFFERED = { nfs: true, smb: true, readOnly: false };

/** `access` is the file access of `shop`; `listed` whether the caller may list the tenant's registry. */
function mockServer({ whoami = ADMIN, protocols = ON, containers = ['media', 'shop'], access = OFFERED, listed = true } = {}) {
  let shop = { id: 'wct_shop', tenantId: 'ten_acme', name: 'shop', fileAccess: access };
  const media = { id: 'wct_media', tenantId: 'ten_acme', name: 'media', fileAccess: OFFERED };
  return vi.fn(async (url, init = {}) => {
    const { origin, pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.7.0', uptimeMs: 1 });
    if (pathname === `${T}/file-protocols/connect`) return protocols ? reply(200, connectAnswer(protocols)) : reply(500, { error: 'InternalError', message: 'No.' });
    if (pathname === `${T}/containers` && method === 'GET') return listed ? reply(200, { objects: [media, shop], totalRecords: 2, endOfResults: true }) : reply(403, { error: 'AuthorizationDenied', message: 'No.' });
    if (pathname === `${T}/containers/wct_media`) return reply(200, media);
    if (pathname === `${T}/containers/wct_shop`) return reply(200, shop);
    if (pathname === `${T}/containers/wct_shop/file-access` && method === 'PUT') {
      shop = { ...shop, fileAccess: { ...shop.fileAccess, ...JSON.parse(init.body) } };
      return reply(200, shop);
    }
    if (pathname.startsWith('/v1.0/containers/shop/') && method === 'PUT') return reply(200, { Id: 'wct_shop', Name: 'shop' });
    if (pathname === T) return reply(200, { id: 'ten_acme', name: 'acme' });
    if (origin === DATA && pathname === '/') return reply(200, { Name: 'PepperX', Version: '0.7.0', Mode: 'Durable' });
    if (pathname === '/v1.0/containers/enumerate') return reply(200, { Objects: containers.map((name) => ({ Id: `wct_${name}`, Name: name, NameCase: 'Sensitive', PieceBytes: 8388608 })), TotalRecords: 60, RecordsRemaining: 0, EndOfResults: true });
    if (pathname === '/v1.0/containers/shop') return reply(200, { Id: 'wct_shop', Name: 'shop' });
    if (pathname === '/v1.0/containers/shop/fs/resolve') return reply(200, { Path: '', Object: { ObjectId: 1, Kind: 'Directory' } });
    if (pathname === '/v1.0/containers/shop/fs/objects/1/entries' && method === 'GET') return reply(200, { Objects: [{ Name: 'a.txt', ObjectId: 2, Kind: 'File', Attributes: { SizeBytes: 1 } }], TotalRecords: 1, EndOfResults: true });
    if (pathname === '/v1.0/containers/shop/objects/enumerate') return reply(200, { Objects: [{ Key: 'a.txt', SizeBytes: 1, ValueType: 'String' }], TotalRecords: 1, EndOfResults: true });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path, options) {
  const fetchMock = mockServer(options);
  vi.stubGlobal('fetch', fetchMock);
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: DATA, principalType: 'User' }));
  render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
  return fetchMock;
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

describe('Data > Shares', () => {
  it('tells off, on, listener off, and not readable apart', () => {
    const answer = connectAnswer(ON);
    expect(protocolState(null, 'nfs')).toBe('unknown');
    expect(protocolState(answer, 'nfs')).toBe('on');
    expect(protocolState({ ...answer, smb: { enabled: false } }, 'smb')).toBe('off');
    expect(protocolState({ ...answer, smb: { ...answer.smb, listening: false } }, 'smb')).toBe('listenerOff');
  });

  it('lists each container with its export and share, a page at a time', async () => {
    const fetchMock = renderAt('/dashboard/data/shares');
    expect(await screen.findByText('nfs.acme.test:/media')).toBeInTheDocument();
    expect(screen.getByText('\\\\files.acme.test\\media')).toBeInTheDocument();
    expect(screen.getByText('NFS is on.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'shop' })).toHaveAttribute('href', '/dashboard/data/connect?container=shop');
    const bodies = fetchMock.mock.calls.filter(([url]) => url.endsWith('/containers/enumerate')).map(([, init]) => JSON.parse(init.body));
    expect(bodies[0].MaxResults).toBe(25);
  });

  it('shows no address of a protocol that is off, and links an administrator to the settings', async () => {
    renderAt('/dashboard/data/shares', { protocols: { ...ON, nfs: { ...ON.nfs, enabled: false } } });
    expect(await screen.findByText(/^NFS is off for this tenant/)).toBeInTheDocument();
    expect(await screen.findByText('\\\\files.acme.test\\media')).toBeInTheDocument();
    expect(screen.queryByText(/:\/media/)).toBeNull();
    expect(screen.getByRole('link', { name: 'File protocol settings' })).toHaveAttribute('href', '/dashboard/access/file-protocols');
  });

  it('says when what is offered could not be read', async () => {
    renderAt('/dashboard/data/shares', { protocols: null });
    expect(await screen.findByText('Whether NFS is on could not be read.')).toBeInTheDocument();
  });

  it.each([true, false])('shows a withdrawn and a read-only container, also to someone who may read single containers only (%s)', async (listed) => {
    renderAt('/dashboard/data/shares', { access: { nfs: false, smb: true, readOnly: true }, listed });
    const row = within((await screen.findByRole('link', { name: 'shop' })).closest('tr'));
    expect(row.getByText('Withdrawn')).toBeInTheDocument();
    expect(row.getByText('\\\\files.acme.test\\shop')).toBeInTheDocument();
    expect(row.getByText('Read-only')).toBeInTheDocument();
    expect(screen.getByText('nfs.acme.test:/media')).toBeInTheDocument();
    expect(screen.getAllByText('Read-only')).toHaveLength(1);
  });

  it('tells a viewer what is on, and offers no link to the settings', async () => {
    renderAt('/dashboard/data/shares', { whoami: withRights(['Container', 'Read']) });
    expect(await screen.findByText('NFS is on.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'File protocol settings' })).toBeNull();
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for container media' }));
    expect((await screen.findAllByRole('menuitem')).map((item) => item.textContent)).toEqual(['How to connect']);
  });
});

describe('How to connect to one container', () => {
  it('opens from its menu, with its commands and no field for another container', async () => {
    renderAt('/dashboard/data/containers');
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for container shop' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'How to connect' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText(/^net use .*files\.acme\.test\\shop/)).toBeInTheDocument();
    expect(dialog.queryByLabelText('Share (container)')).toBeNull();
    fireEvent.click(dialog.getByRole('tab', { name: 'NFS' }));
    expect(await dialog.findByText(/xprtsec=mtls nfs\.acme\.test:\/shop \/mnt\/shop$/)).toBeInTheDocument();
    expect(dialog.getByRole('link', { name: 'All clients and examples' })).toHaveAttribute('href', '/dashboard/data/connect?container=shop');
  });

  it('opens from the Objects page, for a reader too', async () => {
    renderAt('/dashboard/data/containers/shop', { whoami: withRights(['Container', 'Read'], ['Object', 'Read']) });
    fireEvent.click(await screen.findByRole('button', { name: 'How to connect' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText(/^net use .*\\shop/)).toBeInTheDocument();
  });

  it('is part of the details, which fill the window', async () => {
    renderAt('/dashboard/data/containers');
    fireEvent.click(await screen.findByText('shop'));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveClass('modal-full');
    expect(await within(dialog).findByText(/^net use .*files\.acme\.test\\shop/)).toBeInTheDocument();
  });

  it('gives a viewer the methods that are on, and no others', async () => {
    const protocols = { ...ON, smb: { ...ON.smb, accessKey: false } };
    renderAt('/dashboard/data/connect?container=shop', { whoami: withRights(['Container', 'Read']), protocols });
    const method = await screen.findByLabelText('Sign in with');
    expect(within(method).getAllByRole('option').map((option) => option.textContent)).toEqual(['SMB password']);
    expect(await screen.findByText('Kerberos is off for this tenant.')).toBeInTheDocument();
  });

  it('gives no commands for a protocol the container is withdrawn from, and says so', async () => {
    renderAt('/dashboard/data/connect?container=shop', { access: { nfs: true, smb: false, readOnly: true } });
    expect(await screen.findByText(/^The container shop is not offered over SMB/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/^SMB user name/)).toBeNull();
    expect(screen.queryByText(/net use/)).toBeNull();
    expect(await screen.findByText(/^The container shop is read-only for NFS and SMB/)).toBeInTheDocument();
    expect(screen.getByText(/xprtsec=mtls nfs\.acme\.test:\/shop/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Share (container)'), { target: { value: 'other' } });
    expect(await screen.findByText(/^net use .*\\other/)).toBeInTheDocument();
  });
});

describe('File access in the container details', () => {
  const files = async (dialog) => {
    fireEvent.click(dialog.getByRole('tab', { name: 'Files' }));
    return within(await dialog.findByRole('tabpanel', { name: 'Files' }));
  };

  it('is edited by who may change the container, and only what changed is sent', async () => {
    const fetchMock = renderAt('/dashboard/data/containers');
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for container shop' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Edit' }));
    const dialog = within(await screen.findByRole('dialog'));
    const panel = await files(dialog);
    expect(await panel.findByLabelText('Offer over SMB')).toBeChecked();
    expect(panel.getByLabelText('Read-only for NFS and SMB')).not.toBeChecked();
    fireEvent.click(panel.getByLabelText('Offer over NFS'));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      const puts = fetchMock.mock.calls.filter(([url]) => url.endsWith('/containers/wct_shop/file-access'));
      expect(puts.map(([, init]) => [init.method, JSON.parse(init.body)])).toEqual([['PUT', { nfs: false }]]);
    });
  });

  it('is shown to a viewer without a way to change it', async () => {
    renderAt('/dashboard/data/containers', { whoami: withRights(['Container', 'Read']), access: { nfs: true, smb: false, readOnly: false } });
    fireEvent.click(await screen.findByText('shop'));
    const panel = await files(within(await screen.findByRole('dialog')));
    expect((await panel.findByText('Offer over SMB')).nextSibling).toHaveTextContent('No');
    expect(panel.getByText('Offer over NFS').nextSibling).toHaveTextContent('Yes');
    expect(panel.queryAllByRole('checkbox')).toEqual([]);
  });
});

describe('Connect, from a link', () => {
  it('fills the container in for both protocols, as single-line commands', async () => {
    renderAt('/dashboard/data/connect?container=shop');
    expect(await screen.findByText('sudo mkdir -p /mnt/shop && sudo mount -t nfs -o vers=4.2,xprtsec=mtls nfs.acme.test:/shop /mnt/shop')).toBeInTheDocument();
    expect(await screen.findByLabelText('Share (container)')).toHaveValue('shop');
    expect(screen.getByText(/openssl req -x509/)).toHaveTextContent('/etc/pki/nfs/client.key');
  });

  it('signs in with the access key of a credential, and lets it be typed over without breaking the command', async () => {
    renderAt('/dashboard/data/connect?container=shop&accessKey=AK_OTHER');
    expect(await screen.findByText(/username=AK_OTHER,uid=\$\(id -u\)/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('SMB user name (access key)'), { target: { value: 'AK2; rm x' } });
    expect(await screen.findByText(/username=AK2rmx,/)).toBeInTheDocument();
  });
});

describe('controls that follow permissions', () => {
  it('offers uploads for Update and folders for Create, each on its own', async () => {
    renderAt('/dashboard/data/containers/shop/files', { whoami: withRights(['Container', 'Read'], ['Object', 'Read'], ['Object', 'Update']) });
    expect(await screen.findByRole('button', { name: 'a.txt' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Upload files' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New folder' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Actions for a.txt' }));
    const items = (await screen.findAllByRole('menuitem')).map((item) => item.textContent);
    expect(items).toContain('Rename');
    expect(items).not.toContain('Delete');
  });

  it('gives a reader of objects no way to write or delete one, but the way to its folder', async () => {
    renderAt('/dashboard/data/containers/shop', { whoami: withRights(['Container', 'Read'], ['Object', 'Read']) });
    const row = (await screen.findByText('a.txt')).closest('tr');
    expect(screen.queryByRole('button', { name: 'Upload' })).toBeNull();
    fireEvent.click(within(row).getAllByRole('button').pop());
    const items = (await screen.findAllByRole('menuitem')).map((item) => item.textContent);
    expect(items).toContain('Open in Files');
    for (const item of ['Edit', 'Delete']) expect(items).not.toContain(item);
    expect(within(screen.getByRole('navigation', { name: 'Pages of container shop' })).getByRole('link', { name: 'Files' })).toHaveAttribute('href', '/dashboard/data/containers/shop/files');
  });
});

describe('the rest', () => {
  it('fetches a large file with the session instead of opening a link that would be refused', async () => {
    const client = { signsRequests: true, fetchBlob: vi.fn(async () => Promise.reject(new Error('stop here'))) };
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    await expect(saveObject(client, 'u', 'a', 2 ** 40)).rejects.toThrow('stop here');
    expect(open).not.toHaveBeenCalled();
  });

  it.each([
    [{ Nfs: { Enabled: true } }, true],
    [{ Nfs: { Enabled: false }, Smb: { Enabled: false } }, false],
  ])('warns when the controller behind Warden shares files itself: %j', async (settings, warns) => {
    const client = new Proxy({ serverSettings: vi.fn(async () => settings) }, { get: (target, name) => target[name] ?? vi.fn(async () => ({ items: [] })) });
    render(
      <MemoryRouter>
        <AppContext.Provider value={{ client, notify: vi.fn(), mode: 'Durable', warden: true }}>
          <WardenNodeSettingsView />
        </AppContext.Provider>
      </MemoryRouter>,
    );
    await waitFor(() => expect(client.serverSettings).toHaveBeenCalled());
    if (warns) expect(await screen.findByText(/Clients could reach its data without Warden/)).toBeInTheDocument();
    else expect(screen.queryByText(/Clients could reach its data without Warden/)).toBeNull();
  });
});
