/**
 * Renamed keys (F20, design/files/UX.md U13): the client's routes, File sharing > Renamed keys (filters, paging with
 * continuation tokens, CSV download, empty states), a container's Renamed keys tab shown only when it has any, and the
 * Home "Needs attention" line until dismissed. Every server call goes through a routed fetch mock.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import ContainerTabs from '../snapshots/ContainerTabs.jsx';
import ApiClient, { KEY_RENAME_RULES } from '../../utils/api.js';
import { clearKeyRenameCache, csvFileName, dismissedCount, keyRenamesPath, oldKeyOf } from '../../utils/keyRenames.js';
import { pageLabel } from '../../utils/pageTitle.js';
import KeyRenamesView from '../../views/KeyRenamesView.jsx';
import HomeView from '../../views/HomeView.jsx';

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

const RENAMES = [
  {
    Id: 'kre_1',
    ContainerId: 'ctr_shop',
    ContainerName: 'shop',
    ObjectId: 5120,
    OldKey: 'logs//2026/a.txt',
    OldKeyBase64: null,
    NewKey: 'logs/_/2026/a.txt',
    Rule: 'EmptySegment',
    RenamedUtc: '2026-12-21T04:00:12.0000000Z',
  },
  {
    Id: 'kre_2',
    ContainerId: 'ctr_shop',
    ContainerName: 'shop',
    ObjectId: 5121,
    OldKey: null,
    OldKeyBase64: 'Y2ZnAC94',
    NewKey: 'cfg%00/x',
    Rule: 'NulByte',
    RenamedUtc: '2026-12-21T04:00:12.0000000Z',
  },
  {
    Id: 'kre_3',
    ContainerId: 'ctr_media',
    ContainerName: 'media',
    ObjectId: 77,
    OldKey: 'a',
    OldKeyBase64: null,
    NewKey: 'a.file',
    Rule: 'FileDirectoryClash',
    RenamedUtc: '2026-12-21T04:00:12.0000000Z',
  },
];

function page(objects, { total = objects.length, token = null } = {}) {
  return { Objects: objects, TotalRecords: total, ContinuationToken: token, EndOfResults: !token };
}

/** Answers the key-renames route from `renames(query)`, every other route as an idle node would. */
function routedFetch(renames = () => page(RENAMES), { mode = 'Durable', csv = 'container,old_key\n' } = {}) {
  return vi.fn(async (url, init = {}) => {
    const path = String(url).replace(ENDPOINT, '');
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.7.0', Mode: mode } });
    if (path.startsWith('/v1.0/admin/key-renames')) {
      if (init.headers?.Accept === 'text/csv') return response({ text: csv, headers: { 'Content-Type': 'text/csv' } });
      const query = Object.fromEntries(new URL(`http://x${path}`).searchParams);
      return response({ json: renames(query) });
    }
    if (path.startsWith('/v1.0/containers/enumerate')) return response({ json: { Objects: [{ Id: 'ctr_shop', Name: 'shop' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

let currentLocation = '';
function LocationProbe() {
  const location = useLocation();
  currentLocation = `${location.pathname}${location.search}`;
  return null;
}

function renderAt(path, routePath, element, fetchMock = routedFetch()) {
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        <Routes>
          <Route path={routePath} element={element} />
          <Route path="*" element={<div data-testid="elsewhere" />} />
        </Routes>
        <LocationProbe />
        <ToastHost />
      </AppProvider>
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

const renameCalls = (fetchMock) =>
  fetchMock.mock.calls
    .map(([url, init]) => ({ path: String(url).replace(ENDPOINT, ''), init: init ?? {} }))
    .filter((call) => call.path.startsWith('/v1.0/admin/key-renames'));

beforeEach(async () => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
  window.localStorage.setItem('pepperx.setupDismissed', 'true');
  clearKeyRenameCache();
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
    const result = await new ApiClient(ENDPOINT).listKeyRenames({ container: 'shop', rule: 'NulByte', maxResults: 25, continuationToken: 'tok' });
    const [call] = renameCalls(fetchMock);
    expect(call.path).toBe('/v1.0/admin/key-renames?container=shop&rule=NulByte&maxResults=25&continuationToken=tok');
    expect(result.items).toHaveLength(3);
    expect(result.totalCount).toBe(3);
  });

  it('asks for CSV with Accept: text/csv and no paging', async () => {
    const fetchMock = routedFetch(undefined, { csv: 'container,old_key\nshop,a\n' });
    vi.stubGlobal('fetch', fetchMock);
    const text = await new ApiClient(ENDPOINT).exportKeyRenamesCsv({ container: 'shop' });
    const [call] = renameCalls(fetchMock);
    expect(call.path).toBe('/v1.0/admin/key-renames?container=shop');
    expect(call.init.headers.Accept).toBe('text/csv');
    expect(text).toBe('container,old_key\nshop,a\n');
  });
});

describe('helpers', () => {
  it('shows an old key that was not text in its quoted form', () => {
    expect(oldKeyOf(RENAMES[0])).toEqual({ text: 'logs//2026/a.txt', kind: 'text' });
    expect(oldKeyOf(RENAMES[1])).toEqual({ text: '"cfg\\x00/x"', kind: 'binary' });
  });

  it('builds the links other pages rely on, and a file name per container', () => {
    expect(keyRenamesPath()).toBe('/files/key-renames');
    expect(keyRenamesPath('my shop')).toBe('/files/key-renames?container=my%20shop');
    expect(csvFileName()).toBe('key-renames.csv');
    expect(csvFileName('shop')).toBe('key-renames-shop.csv');
  });

  it('names the container page in the browser tab', () => {
    expect(pageLabel(i18n.t.bind(i18n), '/data/containers/shop/key-renames')).toBe('Renamed keys in shop');
    expect(pageLabel(i18n.t.bind(i18n), '/files/key-renames')).toBe('Renamed keys');
  });

  it('labels every rule in every locale', () => {
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const rule of KEY_RENAME_RULES) expect(translation.keyRenames[`rule${rule}`], `${locale} ${rule}`).toBeTruthy();
    }
  });
});

describe('File sharing > Renamed keys', () => {
  it('lists every rename with its container, keys, and rule', async () => {
    renderAt('/files/key-renames', '/files/key-renames', <KeyRenamesView />);
    expect(await screen.findByText('logs//2026/a.txt')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Renamed keys' })).toBeInTheDocument();
    const table = screen.getByRole('table');
    expect(within(table).getByText('logs/_/2026/a.txt')).toBeInTheDocument();
    expect(within(table).getByText('Empty part')).toBeInTheDocument();
    expect(within(table).getByText('File and folder clash')).toBeInTheDocument();
    // The old key that held a NUL byte is shown escaped, with a (Binary) badge.
    const binaryRow = screen.getByText('"cfg\\x00/x"').closest('tr');
    expect(within(binaryRow).getByText('binary')).toBeInTheDocument();
    expect(within(binaryRow).getByRole('link', { name: 'shop' })).toHaveAttribute('href', '/data/containers/shop/key-renames');
    expect(screen.getByText('3 renamed keys')).toBeInTheDocument();
  });

  it('says that no keys needed renaming, as the good outcome', async () => {
    renderAt('/files/key-renames', '/files/key-renames', <KeyRenamesView />, routedFetch(() => page([])));
    expect(await screen.findByText('No keys needed renaming. Every key was already a valid path.')).toBeInTheDocument();
  });

  it('filters by rule, and says when nothing matches', async () => {
    const { fetchMock } = renderAt(
      '/files/key-renames',
      '/files/key-renames',
      <KeyRenamesView />,
      routedFetch((query) => page(query.rule ? [] : RENAMES)),
    );
    await screen.findByText('logs//2026/a.txt');
    fireEvent.change(screen.getByLabelText('Rule'), { target: { value: 'TargetTaken' } });
    expect(await screen.findByText('No renamed keys match these filters.')).toBeInTheDocument();
    expect(renameCalls(fetchMock).at(-1).path).toContain('rule=TargetTaken');
    expect(currentLocation).toBe('/files/key-renames?rule=TargetTaken');
  });

  it('takes the container filter from the link', async () => {
    const { fetchMock } = renderAt('/files/key-renames?container=media', '/files/key-renames', <KeyRenamesView />);
    await screen.findByText('a.file');
    expect(renameCalls(fetchMock)[0].path).toContain('container=media');
    expect(screen.getByLabelText('Container')).toHaveValue('media');
  });

  it('pages with continuation tokens, forward and back', async () => {
    const { fetchMock } = renderAt(
      '/files/key-renames',
      '/files/key-renames',
      <KeyRenamesView />,
      routedFetch((query) => (query.continuationToken === 'next1' ? page([RENAMES[2]], { total: 3 }) : page(RENAMES.slice(0, 2), { total: 3, token: 'next1' }))),
    );
    await screen.findByText('logs//2026/a.txt');
    const previous = screen.getByRole('button', { name: 'Previous' });
    expect(previous).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('a.file')).toBeInTheDocument();
    expect(renameCalls(fetchMock).at(-1).path).toContain('continuationToken=next1');
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Previous' }));
    expect(await screen.findByText('logs//2026/a.txt')).toBeInTheDocument();
    expect(renameCalls(fetchMock).at(-1).path).not.toContain('continuationToken');
  });

  it('downloads the filtered list as CSV', async () => {
    const createObjectURL = vi.fn(() => 'blob:csv');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() }));
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const { fetchMock } = renderAt('/files/key-renames?rule=NulByte', '/files/key-renames', <KeyRenamesView />);
    await screen.findByText('logs//2026/a.txt');
    fireEvent.click(screen.getByRole('button', { name: 'Download CSV' }));
    await waitFor(() => expect(click).toHaveBeenCalled());
    const csvCall = renameCalls(fetchMock).find((call) => call.init.headers?.Accept === 'text/csv');
    expect(csvCall.path).toBe('/v1.0/admin/key-renames?rule=NulByte');
    expect(createObjectURL).toHaveBeenCalled();
  });

  it('shows an error with Retry when the list cannot be read', async () => {
    const failing = vi.fn(async (url) => {
      const path = String(url).replace(ENDPOINT, '');
      if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.7.0', Mode: 'Durable' } });
      if (path.startsWith('/v1.0/admin/key-renames')) return response({ status: 403, json: { Error: 'Forbidden', Message: 'Not allowed through this proxy.' } });
      return response({ json: {} });
    });
    renderAt('/files/key-renames', '/files/key-renames', <KeyRenamesView />, failing);
    expect(await screen.findByText(/Not allowed through this proxy\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });
});

describe('a container\'s Renamed keys tab', () => {
  it('fixes the container and leaves out the container column and filter', async () => {
    const { fetchMock } = renderAt('/data/containers/shop/key-renames', '/data/containers/:container/key-renames', <KeyRenamesView />);
    await screen.findByText('logs//2026/a.txt');
    expect(screen.getByRole('heading', { level: 1, name: 'Renamed keys in shop' })).toBeInTheDocument();
    expect(renameCalls(fetchMock)[0].path).toContain('container=shop');
    expect(screen.queryByLabelText('Container')).toBeNull();
    const tabs = screen.getByRole('navigation', { name: /shop/ });
    expect(within(tabs).getByRole('link', { name: 'Renamed keys' })).toHaveAttribute('href', '/data/containers/shop/key-renames');
  });

  it('is offered among the container tabs only when the container has renames', async () => {
    renderAt('/data/containers/shop', '/data/containers/:container', <ContainerTabs container="shop" />, routedFetch((query) => page(query.container === 'shop' ? [RENAMES[0]] : [])));
    expect(await screen.findByRole('link', { name: 'Renamed keys' })).toHaveAttribute('href', '/data/containers/shop/key-renames');
    cleanup();
    clearKeyRenameCache();
    renderAt('/data/containers/empty', '/data/containers/:container', <ContainerTabs container="empty" />, routedFetch((query) => page(query.container === 'shop' ? [RENAMES[0]] : [])));
    await screen.findByRole('link', { name: 'Lineage' });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(screen.queryByRole('link', { name: 'Renamed keys' })).toBeNull();
  });

  it('is not asked for on a Memory controller', async () => {
    const fetchMock = routedFetch(undefined, { mode: 'Memory' });
    renderAt('/data/containers/shop', '/data/containers/:container', <ContainerTabs container="shop" />, fetchMock);
    await screen.findByRole('link', { name: 'Lineage' });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(renameCalls(fetchMock)).toHaveLength(0);
  });
});

describe('Home', () => {
  it('says how many keys in how many containers were renamed, until dismissed', async () => {
    renderAt('/', '/', <HomeView />);
    const line = await screen.findByText('The upgrade renamed 3 keys in 2 containers so they are valid paths.');
    const item = line.closest('li');
    expect(within(item).getByRole('link', { name: 'Review renamed keys' })).toHaveAttribute('href', '/files/key-renames');
    fireEvent.click(within(item).getByRole('button', { name: 'Dismiss the notice about renamed keys' }));
    await waitFor(() => expect(screen.queryByText(/The upgrade renamed/)).toBeNull());
    expect(dismissedCount(ENDPOINT)).toBe(3);

    // Remembered for this controller.
    cleanup();
    renderAt('/', '/', <HomeView />);
    await screen.findByText('Needs attention');
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(screen.queryByText(/The upgrade renamed/)).toBeNull();
  });

  it('names only the key count when the renames are more than it reads', async () => {
    renderAt('/', '/', <HomeView />, routedFetch(() => page(RENAMES, { total: 5000, token: 'more' })));
    expect(await screen.findByText('The upgrade renamed 5,000 keys so they are valid paths.')).toBeInTheDocument();
  });

  it('says nothing when no key was renamed', async () => {
    renderAt('/', '/', <HomeView />, routedFetch(() => page([])));
    expect(await screen.findByText('Nothing needs attention right now.')).toBeInTheDocument();
  });
});
