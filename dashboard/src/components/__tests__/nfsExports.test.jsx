/**
 * NFS exports (design/files/UX.md, "NFS exports", "NFS export: add, edit, duplicate", "Delete export, share, account"):
 * the client's routes, the dialog's rules, File sharing > NFS exports (columns, filters, the NFS-off and Memory banners,
 * the empty state), the add dialog with its checks and the server's refusals, the delete confirmation, and the NFS card
 * on the settings page. Every server call goes through a routed fetch mock, except the settings card's.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import AppContext, { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import NfsSettings from '../NfsSettings.jsx';
import ApiClient from '../../utils/api.js';
import { SECTIONS } from '../../utils/navigation.js';
import {
  anyAddressFamilies,
  exportErrorField,
  folderPath,
  isValidCidr,
  isValidExportName,
  nfsConnectPath,
  nfsExportsPath,
  nfsState,
  toExportDraft,
  toExportRequest,
  validateExportDraft,
} from '../../utils/nfsExports.js';
import { nfsUpdate, toNfsDraft, validateNfsDraft } from '../../utils/nfsSettings.js';
import { pageLabel } from '../../utils/pageTitle.js';
import NfsExportsView from '../../views/NfsExportsView.jsx';

const ENDPOINT = 'http://node:8000';

function response({ status = 200, json, text, headers = {} }) {
  const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
  const body = json !== undefined ? JSON.stringify(json) : text ?? '';
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name) => lower[name.toLowerCase()] ?? null },
    text: async () => body,
  };
}

const EXPORTS = [
  {
    Id: 'nfx_shop',
    Name: 'shop',
    ContainerName: 'shop',
    ContainerId: 'ctr_shop',
    Path: '',
    ObjectId: 0,
    ClientNetworks: ['10.0.4.0/24'],
    ReadOnly: false,
    Squash: 'Root',
    AnonymousUid: 65534,
    AnonymousGid: 65534,
    RequireTls: true,
    LastClientAddress: '10.0.4.17',
    LastClientUtc: '2026-12-23T10:20:00.0000000Z',
    CreatedUtc: '2026-12-23T10:20:00.0000000Z',
    LastUpdateUtc: '2026-12-23T10:20:00.0000000Z',
  },
  {
    Id: 'nfx_media',
    Name: 'media',
    ContainerName: 'media',
    ContainerId: 'ctr_media',
    Path: 'films',
    ObjectId: 12,
    ClientNetworks: ['0.0.0.0/0', '10.0.0.0/8'],
    ReadOnly: true,
    Squash: 'All',
    AnonymousUid: 65534,
    AnonymousGid: 65534,
    RequireTls: false,
    LastClientAddress: null,
    LastClientUtc: null,
    CreatedUtc: '2026-12-23T10:20:00.0000000Z',
    LastUpdateUtc: '2026-12-23T10:20:00.0000000Z',
  },
];

function page(objects, { total = objects.length, token = null } = {}) {
  return { Objects: objects, TotalRecords: total, ContinuationToken: token, EndOfResults: !token };
}

const NFS_ON = { Nfs: { Enabled: true, Port: 2049, Tls: { PemCertificateFile: '', PemPrivateKeyFile: '', Required: false } }, Protocols: [{ Name: 'NFS', Scheme: 'nfs', Port: 2049, Enabled: true }] };
const NFS_OFF = { Nfs: { Enabled: false, Port: 2049, Tls: { PemCertificateFile: '', PemPrivateKeyFile: '', Required: false } }, Protocols: [{ Name: 'REST', Port: 8000, Enabled: true }] };

/**
 * Answers the export routes from `exports(query)` and `write(method, path, body)`, settings with `settings` (or a
 * failure when it is null), and every other route as an idle node would.
 */
function routedFetch({ exports = () => page(EXPORTS), write = () => response({ status: 201, json: { ...EXPORTS[0], Warnings: [] } }), settings = NFS_ON, mode = 'Durable' } = {}) {
  return vi.fn(async (url, init = {}) => {
    const path = String(url).replace(ENDPOINT, '');
    const method = init.method ?? 'GET';
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.7.0', Mode: mode } });
    if (path.startsWith('/v1.0/admin/nfs/exports')) {
      if (method !== 'GET') return write(method, path, init.body ? JSON.parse(init.body) : null);
      const query = Object.fromEntries(new URL(`http://x${path}`).searchParams);
      return response({ json: exports(query) });
    }
    if (path.startsWith('/v1.0/admin/settings')) {
      return settings ? response({ json: settings }) : response({ status: 500, json: { Error: 'InternalError', Message: 'Settings unavailable.' } });
    }
    if (path.startsWith('/v1.0/containers/enumerate')) return response({ json: { Objects: [{ Id: 'ctr_shop', Name: 'shop' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

let currentLocation = '';
function LocationProbe() {
  const location = useLocation();
  currentLocation = `${location.pathname}${location.search}${location.hash}`;
  return null;
}

function renderView(path = '/files/exports', fetchMock = routedFetch()) {
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        <Routes>
          <Route path="/files/exports" element={<NfsExportsView />} />
          <Route path="*" element={<div data-testid="elsewhere" />} />
        </Routes>
        <LocationProbe />
        <ToastHost />
      </AppProvider>
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

const exportCalls = (fetchMock) =>
  fetchMock.mock.calls
    .map(([url, init]) => ({ path: String(url).replace(ENDPOINT, ''), init: init ?? {} }))
    .filter((call) => call.path.startsWith('/v1.0/admin/nfs/exports'));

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

describe('client', () => {
  it('lists with the filters and paging in the query string', async () => {
    const fetchMock = routedFetch();
    vi.stubGlobal('fetch', fetchMock);
    const result = await new ApiClient(ENDPOINT).listNfsExports({ container: 'shop', prefix: 'sh', maxResults: 25, continuationToken: 'tok' });
    const [call] = exportCalls(fetchMock);
    expect(call.path).toBe('/v1.0/admin/nfs/exports?container=shop&prefix=sh&maxResults=25&continuationToken=tok');
    expect(result.items).toHaveLength(2);
  });

  it('creates with POST, replaces with PUT, and deletes by ID', async () => {
    const seen = [];
    const fetchMock = routedFetch({
      write: (method, path, body) => {
        seen.push({ method, path, body });
        return method === 'DELETE' ? response({ status: 204 }) : response({ status: method === 'POST' ? 201 : 200, json: { ...EXPORTS[0], Warnings: [] } });
      },
    });
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);
    await client.createNfsExport({ Name: 'shop' });
    await client.updateNfsExport('nfx_shop', { Name: 'shop' });
    await client.deleteNfsExport('nfx_shop');
    expect(seen.map(({ method, path }) => `${method} ${path}`)).toEqual([
      'POST /v1.0/admin/nfs/exports',
      'PUT /v1.0/admin/nfs/exports/nfx_shop',
      'DELETE /v1.0/admin/nfs/exports/nfx_shop',
    ]);
  });
});

describe('helpers', () => {
  it('checks export names with the server rules', () => {
    expect(isValidExportName('shop')).toBe(true);
    expect(isValidExportName('team/shop-2026.v1')).toBe(true);
    expect(isValidExportName('')).toBe(false);
    expect(isValidExportName('/shop')).toBe(false);
    expect(isValidExportName('shop/')).toBe(false);
    expect(isValidExportName('a//b')).toBe(false);
    expect(isValidExportName('has space')).toBe(false);
    expect(isValidExportName('x'.repeat(65))).toBe(false);
  });

  it('takes IPv4 and IPv6 ranges and bare addresses, and refuses the rest', () => {
    for (const value of ['10.0.4.0/24', '10.0.4.17', '0.0.0.0/0', 'fd00::/64', '::/0', '::1', '2001:db8::1/128', '::ffff:10.0.0.1']) expect(isValidCidr(value), value).toBe(true);
    for (const value of ['10.0.4.0/33', '256.1.1.1', '10.0.4', 'fd00::/129', 'fd00:::1', 'shop', '10.0.0.0/8/1', '']) expect(isValidCidr(value), value).toBe(false);
  });

  it('names the families a list opens to every address', () => {
    expect(anyAddressFamilies(['10.0.0.0/8'])).toEqual([]);
    expect(anyAddressFamilies(['::/0', '0.0.0.0/0'])).toEqual(['IPv4', 'IPv6']);
  });

  it('builds the request from the draft, with the folder relative to the container root', () => {
    const draft = { ...toExportDraft(null, { container: 'shop' }), ClientNetworks: '10.0.4.0/24\n10.0.5.0/24, 10.0.4.0/24', Path: '/films/2026/' };
    expect(draft.Name).toBe('shop');
    expect(toExportRequest(draft)).toEqual({
      Name: 'shop',
      ContainerName: 'shop',
      Path: 'films/2026',
      ClientNetworks: ['10.0.4.0/24', '10.0.5.0/24'],
      ReadOnly: false,
      Squash: 'Root',
      AnonymousUid: 65534,
      AnonymousGid: 65534,
      RequireTls: false,
    });
    expect(folderPath('/')).toBe('');
    expect(toExportDraft(EXPORTS[1], { mode: 'duplicate' }).Name).toBe('media-copy');
    expect(toExportDraft(EXPORTS[1], { mode: 'edit' }).Path).toBe('/films');
  });

  it('reports every invalid field of a draft', () => {
    const errors = validateExportDraft({ ...toExportDraft(), Name: 'a b', ClientNetworks: '10.0.4.0/24\nnope', AnonymousUid: '-1', AnonymousGid: '4294967295' });
    expect(errors.Name).toEqual(['exports.nameRules']);
    expect(errors.ContainerName).toEqual(['exports.containerRequired']);
    expect(errors.ClientNetworks).toEqual(['exports.clientNetworkInvalid', { value: 'nope' }]);
    expect(errors.AnonymousUid[0]).toBe('exports.anonymousIdInvalid');
    expect(errors.AnonymousGid[0]).toBe('exports.anonymousIdInvalid');
    expect(validateExportDraft({ ...toExportDraft(null, { container: 'shop' }) }).ClientNetworks).toEqual(['exports.clientNetworksEmpty']);
  });

  it('puts each refusal of the server on the field it is about', () => {
    const draft = { Name: 'shop', ContainerName: 'shop', Path: '/films' };
    const error = (errorType, message, context = null) => ({ errorType, message, context });
    expect(exportErrorField(error('Conflict', 'Name taken.'), draft)).toEqual({ field: 'Name', message: ['exports.nameTaken', { name: 'shop' }] });
    expect(exportErrorField(error('Conflict', 'RequireTls needs an Nfs.Tls certificate.'), draft).field).toBe('RequireTls');
    expect(exportErrorField(error('NotFound', 'Container not found.'), draft).field).toBe('ContainerName');
    expect(exportErrorField(error('NotFound', 'Folder films not found.'), draft).field).toBe('Path');
    expect(exportErrorField(error('NotADirectory', 'Not a directory.'), draft)).toEqual({ field: 'Path', message: ['exports.notADirectory', { folder: '/films' }] });
    expect(exportErrorField(error('BadRequest', 'Bad CIDR 10.0.0.0/40.', { Field: 'ClientNetworks' }), draft)).toEqual({ field: 'ClientNetworks', message: 'Bad CIDR 10.0.0.0/40.' });
    expect(exportErrorField(error('BadRequest', 'Something else.'), draft)).toBeNull();
    expect(exportErrorField(error('InternalError', 'Boom.'), draft)).toBeNull();
  });

  it('tells whether NFS is on from the settings', () => {
    expect(nfsState(NFS_ON)).toBe('on');
    expect(nfsState(NFS_OFF)).toBe('off');
    expect(nfsState({ Nfs: { Enabled: true }, Protocols: [{ Name: 'REST', Enabled: true }] })).toBe('pending');
    expect(nfsState({ Nfs: { Enabled: true }, Protocols: [{ Name: 'NFS', Enabled: true, Running: false }] })).toBe('pending');
    expect(nfsState({ Nfs: { Enabled: true }, Protocols: [{ Name: 'NFS', Enabled: true, Running: true }] })).toBe('on');
    expect(nfsState({})).toBe('unknown');
    expect(nfsState(null)).toBe('unknown');
  });

  it('builds the links other pages rely on', () => {
    expect(nfsExportsPath()).toBe('/files/exports');
    expect(nfsExportsPath('my shop')).toBe('/files/exports?container=my%20shop');
    expect(nfsConnectPath('team/shop')).toBe('/node/clients?export=team%2Fshop#nfs');
  });

  it('puts NFS exports first under File sharing, before Renamed keys, and names the page', () => {
    expect(SECTIONS.files.tabs.map((tab) => tab.id)).toEqual(['exports', 'shares', 'accounts', 'open-files', 'key-renames']);
    expect(pageLabel(i18n.t.bind(i18n), '/files/exports')).toBe('NFS exports');
  });

  it('has the export and NFS settings texts in every locale', () => {
    const english = resources.en.translation;
    for (const [locale, { translation }] of Object.entries(resources)) {
      expect(Object.keys(translation.exports), locale).toEqual(Object.keys(english.exports));
      expect(Object.keys(translation.fileSettings), locale).toEqual(Object.keys(english.fileSettings));
      expect(translation.nav.filesExports, locale).toBeTruthy();
      if (locale === 'en') continue;
      expect(translation.exports.deleteText, locale).not.toBe(english.exports.deleteText);
      expect(translation.fileSettings.enforceModeBitsOffHint, locale).not.toBe(english.fileSettings.enforceModeBitsOffHint);
    }
  });
});

describe('File sharing > NFS exports', () => {
  it('lists every export with its name, container, folder, networks, access, squash, and last client', async () => {
    renderView();
    expect(await screen.findByText('/shop')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'NFS exports' })).toBeInTheDocument();
    const shopRow = screen.getByText('/shop').closest('tr');
    expect(within(shopRow).getByText('TLS')).toBeInTheDocument();
    expect(within(shopRow).getByText('Read and write')).toBeInTheDocument();
    expect(within(shopRow).getByText('Root to anonymous')).toBeInTheDocument();
    expect(within(shopRow).getByText('10.0.4.17')).toBeInTheDocument();
    expect(within(shopRow).getByRole('link', { name: 'shop' })).toHaveAttribute('href', '/data/containers/shop');

    const mediaRow = screen.getByText('/media').closest('tr');
    expect(within(mediaRow).getByText('/films')).toBeInTheDocument();
    expect(within(mediaRow).getByText('Any address')).toBeInTheDocument();
    expect(within(mediaRow).getByText('Read only')).toBeInTheDocument();
    expect(within(mediaRow).getByText('All to anonymous')).toBeInTheDocument();
    expect(within(mediaRow).getByText('None yet')).toBeInTheDocument();
    // The second network hides behind "+1" until asked for.
    expect(within(mediaRow).queryByText('10.0.0.0/8')).toBeNull();
    fireEvent.click(within(mediaRow).getByRole('button', { name: 'Show 1 more client network' }));
    expect(within(mediaRow).getByText('10.0.0.0/8')).toBeInTheDocument();

    expect(screen.getByText('2 exports')).toBeInTheDocument();
    expect(screen.queryByText(/NFS is off on this controller/)).toBeNull();
  });

  it('says that NFS is off, which setting turns it on, and that a restart is needed', async () => {
    renderView('/files/exports', routedFetch({ settings: NFS_OFF }));
    expect(await screen.findByText(/NFS is off on this controller\. Exports are saved, but clients cannot mount them until Nfs\.Enabled is on\./)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open NFS settings' })).toHaveAttribute('href', '/node/settings#nfs-settings');
    expect(screen.getByText(/restart needed/)).toBeInTheDocument();
  });

  it('says when it cannot tell whether NFS is on, and still lists the exports', async () => {
    renderView('/files/exports', routedFetch({ settings: null }));
    expect(await screen.findByText('Could not read whether NFS is on.')).toBeInTheDocument();
    expect(await screen.findByText('/shop')).toBeInTheDocument();
  });

  it('warns on a Memory controller that the exports are lost at the next restart', async () => {
    renderView('/files/exports', routedFetch({ mode: 'Memory' }));
    expect(await screen.findByText(/This controller runs in Memory mode\. Exports, shares, and accounts made here are lost when it restarts\./)).toBeInTheDocument();
  });

  it('offers to add the first export when there is none', async () => {
    renderView('/files/exports', routedFetch({ exports: () => page([]) }));
    expect(await screen.findByText('No NFS exports yet. Add one to let NFS clients mount a container.')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Add export' }).length).toBeGreaterThanOrEqual(2);
  });

  it('takes the container filter from the link, and filters by name prefix', async () => {
    const { fetchMock } = renderView('/files/exports?container=shop', routedFetch({ exports: (query) => page(query.prefix ? [] : EXPORTS.slice(0, 1)) }));
    await screen.findByText('/shop');
    expect(exportCalls(fetchMock)[0].path).toContain('container=shop');
    expect(screen.getByLabelText('Container')).toHaveValue('shop');
    const prefix = screen.getByRole('searchbox', { name: 'Name' });
    fireEvent.change(prefix, { target: { value: '/zz' } });
    fireEvent.keyDown(prefix, { key: 'Enter' });
    expect(await screen.findByText('No exports match these filters.')).toBeInTheDocument();
    expect(exportCalls(fetchMock).at(-1).path).toContain('prefix=zz');
    expect(currentLocation).toBe('/files/exports?container=shop&prefix=zz');
  });

  it('shows an error with Retry when the list cannot be read', async () => {
    const failing = routedFetch();
    const wrapped = vi.fn(async (url, init) => {
      if (String(url).includes('/v1.0/admin/nfs/exports')) return response({ status: 403, json: { Error: 'Forbidden', Message: 'Not allowed through this proxy.' } });
      return failing(url, init);
    });
    renderView('/files/exports', wrapped);
    expect(await screen.findByText(/Not allowed through this proxy\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });

  it('opens Connect with the export chosen', async () => {
    renderView();
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for NFS export /shop' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Connect' }));
    expect(currentLocation).toBe('/node/clients?export=shop#nfs');
  });
});

describe('the add dialog', () => {
  const openAdd = async (fetchMock) => {
    const utils = renderView('/files/exports?container=shop', fetchMock);
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Add export' }));
    return { ...utils, dialog: await screen.findByRole('dialog', { name: 'Add NFS export' }) };
  };

  it('checks the networks and the name before it sends anything', async () => {
    const { dialog, fetchMock } = await openAdd(routedFetch());
    // The container of the filter is chosen, and the name follows it.
    expect(within(dialog).getByLabelText('Container')).toHaveValue('shop');
    expect(within(dialog).getByLabelText('Name')).toHaveValue('shop');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Add at least one client network. Use 0.0.0.0/0 to allow any IPv4 address.')).toBeInTheDocument();

    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '10.0.4.0/24\n10.0.4.0/40' } });
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'bad name' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('10.0.4.0/40 is not an address range. Write it as 10.0.4.0/24 or fd00::/64.')).toBeInTheDocument();
    expect(within(dialog).getByText('1 to 64 characters: letters, digits, ., _, -, and / between parts.')).toBeInTheDocument();
    expect(exportCalls(fetchMock).filter((call) => call.init.method === 'POST')).toHaveLength(0);
  });

  it('warns beside the field when the networks open to every address and when client IDs are trusted', async () => {
    const { dialog } = await openAdd(routedFetch());
    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '0.0.0.0/0\n::/0' } });
    expect(within(dialog).getByText('Any IPv4 address can mount this export. Use this only on a network you control.')).toBeInTheDocument();
    expect(within(dialog).getByText('Any IPv6 address can mount this export. Use this only on a network you control.')).toBeInTheDocument();
    expect(within(dialog).queryByText(/Anyone on these networks who is root/)).toBeNull();
    fireEvent.click(within(dialog).getByLabelText('Trust client IDs: root on the client is root here'));
    expect(within(dialog).getByText('Anyone on these networks who is root on their own machine can read and change every file in this export.')).toBeInTheDocument();
  });

  it('offers TLS only once NFS settings have a certificate', async () => {
    const { dialog } = await openAdd(routedFetch());
    expect(within(dialog).getByLabelText('Require TLS (RPC-with-TLS)')).toBeDisabled();
    expect(within(dialog).getByText('Add a certificate in NFS settings first.')).toBeInTheDocument();
  });

  it('sends the export and shows the server warnings in the toast', async () => {
    const posted = [];
    const fetchMock = routedFetch({
      settings: NFS_OFF,
      write: (method, path, body) => {
        posted.push(body);
        return response({ status: 201, json: { ...EXPORTS[0], ...body, Id: 'nfx_new', Warnings: ['NFS is off on this controller (Nfs.Enabled is false).'] } });
      },
    });
    const { dialog } = await openAdd(fetchMock);
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'shop2' } });
    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '10.0.4.0/24' } });
    fireEvent.click(within(dialog).getByLabelText('Read only'));
    fireEvent.click(within(dialog).getByLabelText('Map everyone to anonymous: every client user acts as 65534'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Created NFS export /shop2. NFS is off on this controller (Nfs.Enabled is false).')).toBeInTheDocument();
    expect(posted).toEqual([
      { Name: 'shop2', ContainerName: 'shop', Path: '', ClientNetworks: ['10.0.4.0/24'], ReadOnly: true, Squash: 'All', AnonymousUid: 65534, AnonymousGid: 65534, RequireTls: false },
    ]);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('puts a taken name and a missing folder on their fields', async () => {
    let answer = { status: 409, json: { Error: 'Conflict', Message: "An NFS export named 'shop' already exists." } };
    const { dialog } = await openAdd(routedFetch({ write: () => response(answer) }));
    fireEvent.change(within(dialog).getByLabelText('Client networks'), { target: { value: '10.0.4.0/24' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('An export named /shop already exists on this controller.')).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Name')).toHaveAttribute('aria-invalid', 'true');

    answer = { status: 409, json: { Error: 'NotADirectory', Message: 'films is a file.' } };
    fireEvent.change(within(dialog).getByLabelText('Folder'), { target: { value: '/films' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('/films is a file, not a folder.')).toBeInTheDocument();

    answer = { status: 400, json: { Error: 'BadRequest', Message: 'ClientNetworks[0] is not a CIDR range.', Context: { Field: 'ClientNetworks' } } };
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('ClientNetworks[0] is not a CIDR range.')).toBeInTheDocument();
  });

  it('edits with PUT from a row click, keeping the name', async () => {
    const seen = [];
    const fetchMock = routedFetch({
      write: (method, path, body) => {
        seen.push({ method, path, body });
        return response({ status: 200, json: { ...EXPORTS[1], ...body, Warnings: [] } });
      },
    });
    renderView('/files/exports', fetchMock);
    fireEvent.click(await screen.findByText('/media'));
    const dialog = await screen.findByRole('dialog', { name: 'Edit NFS export /media' });
    expect(within(dialog).getByLabelText('Folder')).toHaveValue('/films');
    expect(within(dialog).getByLabelText('Client networks')).toHaveValue('0.0.0.0/0\n10.0.0.0/8');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved NFS export /media.')).toBeInTheDocument();
    expect(seen[0].method).toBe('PUT');
    expect(seen[0].path).toBe('/v1.0/admin/nfs/exports/nfx_media');
    expect(seen[0].body.Path).toBe('films');
  });
});

describe('the folder picker', () => {
  const folder = (Name, ObjectId) => ({ Name, Path: Name, ObjectId, Kind: 'Directory' });
  const file = (Name, ObjectId) => ({ Name, Path: Name, ObjectId, Kind: 'File' });
  const entries = (items, token = null) => ({ json: { Objects: items, ContinuationToken: token, EndOfResults: !token } });
  const notFound = { status: 404, json: { Error: 'NotFound', Message: 'No such path.' } };

  /** The add dialog for `shop`, with the filesystem routes answered by `fs(path, query)`. */
  async function openPicker(fs, typed = null) {
    const base = routedFetch();
    const asked = [];
    const fetchMock = vi.fn(async (url, init) => {
      const parsed = new URL(String(url));
      const prefix = '/v1.0/containers/shop/fs/';
      if (!parsed.pathname.startsWith(prefix)) return base(url, init);
      const query = Object.fromEntries(parsed.searchParams);
      const path = parsed.pathname.slice(prefix.length);
      // The picker asks for the ID of the root first.
      if (path === 'resolve' && !query.path) return response({ json: { Path: '', Object: { ObjectId: 'root' } } });
      asked.push({ path, query });
      return response(await fs(path, query));
    });
    renderView('/files/exports?container=shop', fetchMock);
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Add export' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add NFS export' });
    if (typed !== null) fireEvent.change(within(dialog).getByLabelText('Folder'), { target: { value: typed } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Choose...' }));
    return { dialog, asked, picker: await screen.findByRole('dialog', { name: 'Choose a folder in shop' }) };
  }

  it('walks down the folders, leaves files out, and puts the chosen path in the field', async () => {
    const tree = { root: [folder('films', 7), file('readme.txt', 8)], 7: [folder('2026', 9)], 9: [] };
    const { dialog, picker, asked } = await openPicker((path) => entries(tree[path.split('/')[1]]));
    fireEvent.click(await within(picker).findByRole('button', { name: 'Open folder films' }));
    expect(within(picker).queryByText('readme.txt')).toBeNull();
    fireEvent.click(await within(picker).findByRole('button', { name: 'Open folder 2026' }));
    expect(await within(picker).findByText('There are no folders in here.')).toBeInTheDocument();
    expect(asked.map(({ path }) => path)).toEqual(['objects/root/entries', 'objects/7/entries', 'objects/9/entries']);
    expect(asked[0].query).toEqual({ maxResults: '1000', includeAttributes: 'true' });

    fireEvent.click(within(picker).getByRole('button', { name: 'films' }));
    expect(await within(picker).findByRole('button', { name: 'Open folder 2026' })).toBeInTheDocument();
    fireEvent.click(within(picker).getByRole('button', { name: 'Choose this folder' }));
    expect(within(dialog).getByLabelText('Folder')).toHaveValue('/films');
    expect(screen.queryByRole('dialog', { name: 'Choose a folder in shop' })).toBeNull();
  });

  it('reads past pages without folders, and offers the next page once it has some', async () => {
    const pages = { first: entries([file('a', 1)], 't1'), t1: entries([folder('b', 2)], 't2'), t2: entries([folder('c', 3)]) };
    const { picker, asked } = await openPicker((path, query) => pages[query.continuationToken ?? 'first']);
    expect(await within(picker).findByRole('button', { name: 'Open folder b' })).toBeInTheDocument();
    expect(asked).toHaveLength(2);
    fireEvent.click(within(picker).getByRole('button', { name: 'More folders' }));
    expect(await within(picker).findByRole('button', { name: 'Open folder c' })).toBeInTheDocument();
    expect(within(picker).getByRole('button', { name: 'Open folder b' })).toBeInTheDocument();
    expect(within(picker).queryByRole('button', { name: 'More folders' })).toBeNull();
  });

  it('stops after a few pages without folders and does not claim that there are none', async () => {
    let page = 0;
    const { picker, asked } = await openPicker(() => entries([file(`f${page}`, 100 + page)], `t${(page += 1)}`));
    expect(await within(picker).findByRole('button', { name: 'More folders' })).toBeInTheDocument();
    expect(asked).toHaveLength(5);
    expect(within(picker).queryByText('There are no folders in here.')).toBeNull();
  });

  it('opens at the typed path, or at the root when that is not a folder', async () => {
    const known = await openPicker((path) => (path === 'resolve' ? { json: { Path: 'films/2026', Object: { ObjectId: 9 } } } : entries([folder('raw', 11)])), '/films/2026');
    expect(await within(known.picker).findByRole('button', { name: 'Open folder raw' })).toBeInTheDocument();
    expect(known.asked).toEqual([
      { path: 'resolve', query: { path: 'films/2026' } },
      { path: 'objects/9/entries', query: { maxResults: '1000', includeAttributes: 'true' } },
    ]);
    cleanup();

    const unknown = await openPicker((path) => (path === 'resolve' ? notFound : entries([folder('films', 7)])), '/nowhere');
    expect(await within(unknown.picker).findByRole('button', { name: 'Open folder films' })).toBeInTheDocument();
    fireEvent.click(within(unknown.picker).getByRole('button', { name: 'Cancel' }));
    expect(within(unknown.dialog).getByLabelText('Folder')).toHaveValue('/nowhere');
  });

  it('says why the folders cannot be read, and tries again', async () => {
    let fails = true;
    const { picker } = await openPicker(() => (fails ? { status: 500, json: { Error: 'InternalError', Message: 'The database is away.' } } : entries([folder('films', 7)])));
    expect(await within(picker).findByText(/The database is away\./)).toBeInTheDocument();
    expect(within(picker).getByRole('button', { name: 'Choose this folder' })).toBeDisabled();
    fails = false;
    fireEvent.click(within(picker).getByRole('button', { name: 'Retry' }));
    expect(await within(picker).findByRole('button', { name: 'Open folder films' })).toBeInTheDocument();
  });

  it('needs a container first', async () => {
    renderView();
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Add export' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add NFS export' });
    expect(within(dialog).getByRole('button', { name: 'Choose...' })).toBeDisabled();
  });
});

describe('deleting an export', () => {
  it('asks with the exact copy, then deletes it and says so', async () => {
    const seen = [];
    const fetchMock = routedFetch({
      write: (method, path) => {
        seen.push(`${method} ${path}`);
        return response({ status: 204 });
      },
    });
    renderView('/files/exports', fetchMock);
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for NFS export /shop' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete NFS export /shop?' });
    expect(within(dialog).getByText('Clients that have it mounted get errors on their next operation. The files are not deleted.')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('Deleted NFS export /shop.')).toBeInTheDocument();
    expect(seen).toEqual(['DELETE /v1.0/admin/nfs/exports/nfx_shop']);
  });

  it('keeps the dialog open with the reason when the server refuses', async () => {
    renderView('/files/exports', routedFetch({ write: () => response({ status: 404, json: { Error: 'NotFound', Message: 'That export no longer exists.' } }) }));
    await screen.findByText('/shop');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for NFS export /shop' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete NFS export /shop?' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    expect(await within(dialog).findByText('That export no longer exists.')).toBeInTheDocument();
  });
});

const SETTINGS = {
  NodeId: 'node_1',
  Nfs: {
    Enabled: false,
    Hostname: '*',
    Port: 2049,
    MountPort: 20048,
    LockManagerPort: 32803,
    RpcBindPort: 111,
    EnableV3: true,
    EnableV40: true,
    EnableV41: true,
    EnableV42: true,
    GracePeriodSeconds: 90,
    Tls: { PemCertificateFile: '', PemPrivateKeyFile: '', Required: false },
    ProxyProtocol: { Enabled: false, TrustedProxies: [], HeaderTimeoutMs: 5000 },
    MaxConnections: 1024,
    MaxIoBytes: 1048576,
  },
  Files: { EnforceModeBits: true, MaxLinkCount: 65000, MaxSymlinkDepth: 40 },
};

describe('NFS settings', () => {
  it('sends only what changed, with the flat names', () => {
    const draft = { ...toNfsDraft(SETTINGS), Enabled: true, GracePeriodSeconds: '120', EnableV3: false, TrustedProxies: '10.0.0.0/8\n10.0.0.0/8', EnforceModeBits: false };
    expect(nfsUpdate(SETTINGS, draft)).toEqual({ NfsEnabled: true, NfsGracePeriodSeconds: 120, NfsEnableV3: false, NfsTrustedProxies: ['10.0.0.0/8'], FilesEnforceModeBits: false });
    expect(validateNfsDraft({ ...draft, GracePeriodSeconds: '5', MaxIoBytes: '1', TrustedProxies: 'proxy' }, SETTINGS)).toEqual({
      GracePeriodSeconds: { code: 'settings.storageErrors.min', params: { min: 15 } },
      MaxIoBytes: { code: 'settings.storageErrors.min', params: { min: 65536 } },
      TrustedProxies: { code: 'exports.clientNetworkInvalid', params: { value: 'proxy' } },
    });
  });

  it('sends the link limits, checks their bounds, and leaves them out for an older node', () => {
    const draft = toNfsDraft(SETTINGS);
    expect(nfsUpdate(SETTINGS, { ...draft, MaxLinkCount: '1000', MaxSymlinkDepth: '8' })).toEqual({ FilesMaxLinkCount: 1000, FilesMaxSymlinkDepth: 8 });
    expect(validateNfsDraft({ ...draft, MaxLinkCount: '1', MaxSymlinkDepth: '256' }, SETTINGS)).toEqual({
      MaxLinkCount: { code: 'settings.storageErrors.min', params: { min: 2 } },
      MaxSymlinkDepth: { code: 'settings.storageErrors.max', params: { max: 255 } },
    });
    const older = { ...SETTINGS, Files: { EnforceModeBits: true } };
    expect(validateNfsDraft(toNfsDraft(older), older)).toEqual({});
    expect(nfsUpdate(older, toNfsDraft(older))).toEqual({});
  });

  it('sends the hostname and the PROXY header timeout, and takes an empty hostname as every address', () => {
    const draft = toNfsDraft(SETTINGS);
    expect(draft).toMatchObject({ Hostname: '*', ProxyHeaderTimeoutMs: '5000' });
    expect(nfsUpdate(SETTINGS, { ...draft, Hostname: ' ' })).toEqual({});
    expect(nfsUpdate(SETTINGS, { ...draft, Hostname: ' 10.0.4.2 ', ProxyHeaderTimeoutMs: '2500' })).toEqual({ NfsHostname: '10.0.4.2', NfsProxyProtocolHeaderTimeoutMs: 2500 });
    const bound = { ...SETTINGS, Nfs: { ...SETTINGS.Nfs, Hostname: '10.0.4.2' } };
    expect(nfsUpdate(bound, { ...toNfsDraft(bound), Hostname: '' })).toEqual({ NfsHostname: '*' });
    expect(validateNfsDraft({ ...draft, ProxyHeaderTimeoutMs: '99' }, SETTINGS)).toEqual({ ProxyHeaderTimeoutMs: { code: 'settings.storageErrors.min', params: { min: 100 } } });
    expect(validateNfsDraft({ ...draft, ProxyHeaderTimeoutMs: '60001' }, SETTINGS)).toEqual({ ProxyHeaderTimeoutMs: { code: 'settings.storageErrors.max', params: { max: 60000 } } });
  });

  it('is scrolled to by a link, though the settings arrive later', () => {
    const scrolled = vi.fn();
    Element.prototype.scrollIntoView = scrolled;
    const view = (settings) => (
      <AppContext.Provider value={{ client: {}, notify: vi.fn(), mode: 'Durable' }}>
        <MemoryRouter initialEntries={['/node/settings#nfs-settings']}>
          <NfsSettings settings={settings} />
        </MemoryRouter>
      </AppContext.Provider>
    );
    const { rerender } = render(view(null));
    rerender(view(SETTINGS));
    expect(scrolled).toHaveBeenCalledTimes(1);
    delete Element.prototype.scrollIntoView;
  });

  it('sends the status monitor fields and the names clients mount by, and leaves them out for an older controller', async () => {
    const current = { ...SETTINGS, Nfs: { ...SETTINGS.Nfs, NsmPort: 0, EnableNsmUdp: false, ServerHostnames: ['files.example'] } };
    const draft = toNfsDraft(current);
    expect(draft).toMatchObject({ NsmPort: '0', EnableNsmUdp: false, ServerHostnames: 'files.example' });
    expect(nfsUpdate(current, { ...draft, NsmPort: '662', EnableNsmUdp: true, ServerHostnames: 'files.example\n10.0.4.2' })).toEqual({ NfsNsmPort: 662, NfsEnableNsmUdp: true, NfsServerHostnames: ['files.example', '10.0.4.2'] });
    expect(validateNfsDraft({ ...draft, ServerHostnames: 'fd00::7\nnot/a/name' }, current)).toEqual({ ServerHostnames: { code: 'fileSettings.serverHostnameInvalid', params: { value: 'not/a/name' } } });
    expect(validateNfsDraft(toNfsDraft(SETTINGS), SETTINGS)).toEqual({});
    expect(nfsUpdate(SETTINGS, toNfsDraft(SETTINGS))).toEqual({});

    const view = (settings) => (
      <AppContext.Provider value={{ client: {}, notify: vi.fn(), mode: 'Durable' }}>
        <MemoryRouter>
          <NfsSettings key={settings.Nfs.NsmPort} settings={settings} />
        </MemoryRouter>
      </AppContext.Provider>
    );
    const { rerender } = render(view(current));
    expect(screen.getByLabelText(/^Names clients mount by/).closest('.form-field')).toHaveTextContent('Applies now');
    expect(screen.getByText('Status monitor over UDP').closest('.form-field')).toHaveTextContent('Such a message can be forged');
    rerender(view(SETTINGS));
    expect(screen.queryByText('Status monitor over UDP')).toBeNull();
  });

  it('edits the hostname and the PROXY header timeout, and only says how the file handle secret is set', async () => {
    const updateServerSettings = vi.fn(async () => ({ ...SETTINGS, AppliedLive: [], RestartRequired: ['Nfs.Hostname', 'Nfs.ProxyProtocol.HeaderTimeoutMs'] }));
    render(
      <AppContext.Provider value={{ client: { updateServerSettings }, notify: vi.fn(), mode: 'Durable' }}>
        <MemoryRouter>
          <NfsSettings settings={SETTINGS} />
        </MemoryRouter>
      </AppContext.Provider>,
    );
    const hostname = screen.getByLabelText(/^Listens on/);
    const timeout = screen.getByLabelText(/^PROXY header timeout/);
    expect(hostname.closest('.form-field')).toHaveTextContent('Needs restart');
    expect(timeout.closest('.form-field')).toHaveTextContent('Needs restart');
    fireEvent.change(hostname, { target: { value: 'files.example' } });
    fireEvent.change(timeout, { target: { value: '750' } });
    expect(screen.getByText(/It can be set only with PEPPERX_NFS_FILE_HANDLE_SECRET/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/secret/i)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateServerSettings).toHaveBeenCalledWith({ NfsHostname: 'files.example', NfsProxyProtocolHeaderTimeoutMs: 750 }));
    expect(await screen.findByText(/Nfs.Hostname, Nfs.ProxyProtocol.HeaderTimeoutMs/)).toBeInTheDocument();
  });

  it('shows each field with its Live or Restart badge and saves through the settings PUT', async () => {
    const updateServerSettings = vi.fn(async () => ({ ...SETTINGS, AppliedLive: ['FilesEnforceModeBits'], RestartRequired: ['NfsEnabled'] }));
    const notify = vi.fn();
    const onSaved = vi.fn();
    render(
      <AppContext.Provider value={{ client: { updateServerSettings }, notify, mode: 'Durable' }}>
        <MemoryRouter initialEntries={['/node/settings#nfs-settings']}>
          <NfsSettings settings={SETTINGS} onSaved={onSaved} />
        </MemoryRouter>
      </AppContext.Provider>,
    );
    expect(screen.getByRole('heading', { name: 'NFS' })).toBeInTheDocument();
    expect(document.getElementById('nfs-settings')).not.toBeNull();
    const grace = screen.getByLabelText(/Grace period/);
    expect(grace.closest('.form-field')).toHaveTextContent('Applies now');
    expect(screen.getByText('Snapshots in .snapshot').closest('.form-field')).toHaveTextContent('Applies now');
    expect(nfsUpdate({ Nfs: { SnapshotDirectory: true } }, { ...toNfsDraft({ Nfs: { SnapshotDirectory: true } }), SnapshotDirectory: false })).toEqual({ NfsSnapshotDirectory: false });
    expect(screen.getByLabelText(/^Port/).closest('.form-field')).toHaveTextContent('Needs restart');
    expect(screen.getByText('Enforce permission bits').closest('.form-field')).toHaveTextContent('Applies now');

    fireEvent.click(screen.getByLabelText('NFSv3'));
    fireEvent.click(document.getElementById('nfs-Enabled-input'));
    fireEvent.click(document.getElementById('nfs-EnforceModeBits-input'));
    expect(screen.getAllByText('Off: every client can read and write every file its export or share allows.').length).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateServerSettings).toHaveBeenCalledWith({ NfsEnabled: true, NfsEnableV3: false, FilesEnforceModeBits: false }));
    expect(notify).toHaveBeenCalledWith('Saved the NFS settings.', 'success');
    expect(onSaved).toHaveBeenCalled();
  });

  it('shows nothing on a node without the Nfs section', () => {
    const { container } = render(
      <AppContext.Provider value={{ client: {}, notify: vi.fn() }}>
        <MemoryRouter>
          <NfsSettings settings={{ NodeId: 'node_1' }} />
        </MemoryRouter>
      </AppContext.Provider>,
    );
    expect(container).toBeEmptyDOMElement();
  });
});
