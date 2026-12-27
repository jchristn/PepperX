/**
 * File sharing > Open files and locks (archive/FILE_PROTOCOLS_PLAN.md FP16.6): the client's routes, how a record is written, the
 * list with its filters, the release of one and of a client, the ID that is not a client's own, pending and failed
 * outcomes, refusals, and the translations.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import { AppProvider } from '../../context/AppContext.jsx';
import FileHoldsView from '../../views/FileHoldsView.jsx';
import { afterReleaseKey, fileLabel, hasOwnClientId, holdDetails, protocolName, toFileHold } from '../../utils/fileHolds.js';

const ENDPOINT = 'http://node:8000';
const LIST = '/v1.0/admin/files/holds';
const RELEASE = `${LIST}/release`;

const NFS3_LOCK = {
  Id: 'hold_1', Kind: 'Lock', Protocol: 'Nfs', ClientProtocol: 'nfs3', ClientId: 'nlm:build7', ClientName: 'build7', Container: 'shop', ObjectId: 12, Path: 'db/main.lock', Owner: '4711',
  Access: 'None', Deny: 'None', Ranges: [{ Offset: 0, Length: 100, Exclusive: true }, { Offset: 200, Length: 0, Exclusive: false }],
  InstanceId: 'node-a', NodeId: 'node-a', InstanceLive: true, SinceUtc: '2026-12-25T08:00:00Z', AgeSeconds: 7200, LastSeenUtc: null, ExpiresUtc: null, Detached: false,
};
const NFS4_OPEN = {
  ...NFS3_LOCK, Id: 'hold_2', Kind: 'Open', ClientProtocol: 'nfs4.1', ClientId: 'nfs41:77', ClientName: 'Linux NFSv4.1 web1', Path: null, Access: 'Both', Deny: 'Write', Ranges: [],
  NodeId: 'node-b', InstanceId: 'node-b', InstanceLive: false, LastSeenUtc: new Date(Date.now() - 120_000).toISOString(),
};
const SMB_OPEN = {
  ...NFS4_OPEN, Id: 'hold_3', Protocol: 'Smb', ClientProtocol: 'smb', ClientId: '0'.repeat(32), ClientName: 'alice (10.0.4.17)', Container: null, Access: 'Read', Deny: 'None',
  InstanceId: 'smb-node-a', InstanceLive: true, LastSeenUtc: null, Detached: true,
};

const pageOf = (objects) => ({ Objects: objects, TotalRecords: objects.length, EndOfResults: true });

/** `list(query)` and `release(body)` answer JSON, or `{ status, json }`. */
function serve({ list = () => pageOf([NFS3_LOCK, NFS4_OPEN, SMB_OPEN]), release = () => ({ Released: 1, Pending: 0, Failed: 0, Items: [{ Hold: NFS3_LOCK, Outcome: 'Released', Message: null }] }) } = {}) {
  const fetchMock = vi.fn(async (url, init = {}) => {
    const { pathname, searchParams } = new URL(url);
    let answer = {};
    if (pathname === LIST) answer = await list(Object.fromEntries(searchParams));
    if (pathname === RELEASE) answer = await release(JSON.parse(init.body));
    const { status = 200, json = answer } = answer;
    return { ok: status < 300, status, headers: { get: () => null }, text: async () => JSON.stringify(json) };
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const urls = (fetchMock, path) => fetchMock.mock.calls.map(([url]) => String(url).replace(ENDPOINT, '')).filter((url) => url.split('?')[0] === path);
const bodies = (fetchMock) => fetchMock.mock.calls.filter(([url]) => String(url).endsWith(RELEASE)).map(([, init]) => JSON.parse(init.body));

function open(path = '/files/open-files') {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        <FileHoldsView />
      </AppProvider>
    </MemoryRouter>,
  );
}

/** Open the menu of the row that holds `text` and choose an item. */
async function choose(text, item) {
  const row = (await screen.findByText(text)).closest('tr');
  fireEvent.click(within(row).getByRole('button', { name: /^Actions for/ }));
  fireEvent.click(await screen.findByRole('menuitem', { name: item }));
}

const releaseButton = () => within(screen.getByRole('dialog')).getByRole('button', { name: 'Release' });

beforeEach(async () => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
  window.localStorage.setItem('pepperx.setupDismissed', 'true');
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('a record in words', () => {
  const t = (key, values) => i18n.t(key, values);
  const formatters = { number: String };

  it('names files that have no path, no container, or are in a snapshot', () => {
    expect(fileLabel(t, NFS3_LOCK)).toBe('shop/db/main.lock');
    expect(fileLabel(t, NFS4_OPEN)).toBe('shop: deleted while open (object 12)');
    expect(fileLabel(t, SMB_OPEN)).toBe('Container gone (object 12)');
    expect(fileLabel(t, { ...SMB_OPEN, ObjectId: null })).toBe('A file in a snapshot');
  });

  it('writes ranges: to the end of the file for NFS, empty for SMB, and rounded numbers as such', () => {
    expect(holdDetails(t, formatters, NFS3_LOCK)).toEqual(['Bytes 0 to 99, exclusive', 'Byte 200 to the end of the file, shared']);
    expect(holdDetails(t, formatters, { ...NFS3_LOCK, Ranges: [{ Offset: 0, Length: 0, Exclusive: true }] })).toEqual(['The whole file, exclusive']);
    expect(holdDetails(t, formatters, { ...NFS3_LOCK, Protocol: 'Smb', Ranges: [{ Offset: 5, Length: 0, Exclusive: true }] })).toEqual(['Empty range at byte 5, exclusive']);
    expect(holdDetails(t, formatters, { ...NFS3_LOCK, Ranges: [{ Offset: 2 ** 62, Length: 1, Exclusive: true }] })[0]).toContain('≈');
    // What flock on Linux sends for the whole file.
    expect(holdDetails(t, formatters, { ...NFS3_LOCK, Ranges: [{ Offset: 0, Length: 2 ** 64, Exclusive: true }] })).toEqual(['The whole file, exclusive']);
    expect(holdDetails(t, formatters, NFS4_OPEN)).toEqual(['Read and write', 'Others may not write']);
  });

  it('knows an ID that is not a client\'s own, what each client notices, and camelCase records', () => {
    expect(hasOwnClientId(SMB_OPEN)).toBe(false);
    expect(hasOwnClientId(NFS3_LOCK)).toBe(true);
    expect([NFS3_LOCK, NFS4_OPEN, SMB_OPEN].map(protocolName)).toEqual(['NFSv3', 'NFSv4.1/4.2', 'SMB']);
    expect([NFS3_LOCK, NFS4_OPEN, SMB_OPEN, { ...NFS3_LOCK, ClientProtocol: 'mine' }].map((hold) => afterReleaseKey(hold))).toEqual(['fileHolds.afterNfs3', 'fileHolds.afterNfs4', 'fileHolds.afterSmb', null]);
    const smbLock = { ...SMB_OPEN, Kind: 'Lock' };
    expect([afterReleaseKey(smbLock), afterReleaseKey(smbLock, true)]).toEqual(['fileHolds.afterSmbLock', 'fileHolds.afterSmb']);
    expect(toFileHold({ kind: 'lock', protocol: 'nfs', ranges: [{ offset: 1, length: 2, exclusive: true }] })).toMatchObject({ Kind: 'Lock', Protocol: 'Nfs', Ranges: [{ Offset: 1, Length: 2, Exclusive: true }] });
  });
});

describe('the list', () => {
  it('shows who holds what, where, and since when, and what is not known', async () => {
    serve();
    open();
    const lock = (await screen.findByText('build7')).closest('tr');
    expect(within(lock).getByText('NFSv3')).toBeInTheDocument();
    expect(within(lock).getByText('shop/db/main.lock')).toBeInTheDocument();
    expect(within(lock).getByText('2 hours')).toBeInTheDocument();
    expect(within(lock).getByText('not known')).toBeInTheDocument();
    const nfs4 = screen.getByText('Linux NFSv4.1 web1').closest('tr');
    expect(within(nfs4).getByText('Server gone')).toBeInTheDocument();
    expect(within(nfs4).getByText('2 minutes ago')).toBeInTheDocument();
    const smb = screen.getByText('alice (10.0.4.17)').closest('tr');
    expect(within(smb).getByText('Connection lost')).toBeInTheDocument();
    expect(within(smb).getByText('No ID of its own')).toBeInTheDocument();
    expect(screen.getByText(/Nothing checks that it is/)).toBeInTheDocument();
  });

  it('filters by kind, protocol, and container, from the address too, and refreshes', async () => {
    const fetchMock = serve({ list: () => pageOf([]) });
    open('/files/open-files?protocol=Nfs');
    expect(await screen.findByText('No open files or locks match these filters.')).toBeInTheDocument();
    expect(urls(fetchMock, LIST)).toEqual([`${LIST}?protocol=Nfs&maxResults=25`]);
    fireEvent.change(screen.getByLabelText('Kind'), { target: { value: 'Lock' } });
    fireEvent.change(screen.getByLabelText('Protocol'), { target: { value: 'Smb' } });
    fireEvent.change(screen.getByLabelText('Container'), { target: { value: 'my shop' } });
    fireEvent.keyDown(screen.getByLabelText('Container'), { key: 'Enter' });
    const last = `${LIST}?kind=Lock&protocol=Smb&container=my+shop&maxResults=25`;
    await waitFor(() => expect(urls(fetchMock, LIST).at(-1)).toBe(last));
    const before = urls(fetchMock, LIST).length;
    await waitFor(() => expect(screen.getAllByRole('button', { name: 'Refresh' })[0]).toBeEnabled());
    fireEvent.click(screen.getAllByRole('button', { name: 'Refresh' })[0]);
    await waitFor(() => expect(urls(fetchMock, LIST)).toHaveLength(before + 1));
  });

  it('says that nothing is held, and shows a failure with a retry', async () => {
    let fails = true;
    serve({ list: () => (fails ? { status: 501, json: { Error: 'NotImplemented', Message: 'This controller keeps no file protocol state.' } } : pageOf([])) });
    open();
    expect(await screen.findByText('This controller keeps no file protocol state.')).toBeInTheDocument();
    expect(screen.getByText('Could not load the open files and locks.')).toBeInTheDocument();
    fails = false;
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('No NFS or SMB client has a file open or locked.')).toBeInTheDocument();
  });
});

describe('release', () => {
  it('releases one with a reason after a confirmation, and lists again', async () => {
    const fetchMock = serve();
    open();
    await choose('build7', 'Release');
    const dialog = screen.getByRole('dialog', { name: 'Release this lock?' });
    expect(within(dialog).getByText('shop/db/main.lock')).toBeInTheDocument();
    expect(within(dialog).getByText(/loses its open file or lock without being asked/)).toBeInTheDocument();
    expect(within(dialog).getByText(/An NFSv3 client notices nothing/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/An SMB client/)).not.toBeInTheDocument();
    expect(bodies(fetchMock)).toEqual([]);
    const reason = within(dialog).getByLabelText('Reason (optional)');
    expect(reason).toHaveAttribute('maxLength', '256');
    fireEvent.change(reason, { target: { value: ' build7 was scrapped ' } });
    const before = urls(fetchMock, LIST).length;
    fireEvent.click(releaseButton());
    expect(await within(dialog).findByText('Released: 1. Pending: 0. Failed: 0.')).toBeInTheDocument();
    expect(bodies(fetchMock)).toEqual([{ Id: 'hold_1', Reason: 'build7 was scrapped' }]);
    await waitFor(() => expect(urls(fetchMock, LIST)).toHaveLength(before + 1));
    fireEvent.click(within(dialog).getAllByRole('button', { name: 'Close' }).at(-1));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('releases a client after showing everything it holds, with pending and failed outcomes', async () => {
    const second = { ...NFS4_OPEN, Id: 'hold_9', Container: 'media', Path: 'film.mkv' };
    const fetchMock = serve({
      list: (query) => (query.clientId ? pageOf([NFS4_OPEN, second]) : pageOf([NFS4_OPEN])),
      release: () => ({
        Released: 0,
        Pending: 1,
        Failed: 1,
        Items: [
          { Hold: NFS4_OPEN, Outcome: 'Pending', Message: 'The server has not answered.' },
          { Hold: second, Outcome: 'Failed', Message: 'The state kept changing.' },
        ],
      }),
    });
    open('/files/open-files?container=shop');
    await choose('Linux NFSv4.1 web1', 'Release all of this client');
    const dialog = screen.getByRole('dialog', { name: 'Release everything this client holds?' });
    expect(await within(dialog).findByText('media/film.mkv')).toBeInTheDocument();
    expect(within(dialog).getByText('Open files and locks of this client: 2')).toBeInTheDocument();
    expect(within(dialog).getByText('Releasing an open file also releases its locks.')).toBeInTheDocument();
    // The page's container filter does not narrow what is released, so it does not narrow what is shown.
    expect(urls(fetchMock, LIST).at(-1)).toBe(`${LIST}?clientId=nfs41%3A77&maxResults=50`);
    fireEvent.click(releaseButton());
    expect(await within(dialog).findByText('Released: 0. Pending: 1. Failed: 1.')).toBeInTheDocument();
    expect(bodies(fetchMock)).toEqual([{ ClientId: 'nfs41:77' }]);
    expect(within(dialog).getByText(/has not answered within 10 seconds/)).toBeInTheDocument();
    expect(within(dialog).getAllByRole('listitem').map((entry) => entry.textContent)).toEqual([
      expect.stringMatching(/^Failed.*The state kept changing\.$/),
      expect.stringMatching(/^Pending.*The server has not answered\.$/),
    ]);
  });

  it('does not offer to release a client that sends no ID of its own', async () => {
    const fetchMock = serve();
    open();
    await choose('alice (10.0.4.17)', /Release all of this client/);
    expect(screen.getByRole('menuitem', { name: /Release all of this client/ })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByText(/Release its files and locks one by one/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Release' }));
    expect(within(screen.getByRole('dialog')).getByText(/What it had already written is kept/)).toBeInTheDocument();
    fireEvent.click(releaseButton());
    await waitFor(() => expect(bodies(fetchMock)).toEqual([{ Id: 'hold_3' }]));
  });

  it('cannot be closed while it waits', async () => {
    let answer;
    serve({ release: () => new Promise((resolve) => (answer = resolve)) });
    open();
    await choose('build7', 'Release');
    fireEvent.click(releaseButton());
    expect(await screen.findByText('This can take about 10 seconds.')).toBeInTheDocument();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' })).toBeDisabled();
    answer({ Released: 1, Pending: 0, Failed: 0, Items: [] });
    expect(await screen.findByText('Released: 1. Pending: 0. Failed: 0.')).toBeInTheDocument();
  });

  it('says that it is held no more (404), shows a refusal, and that a lost answer leaves the outcome open', async () => {
    let answer = { status: 400, json: { Error: 'BadRequest', Message: 'Not that one.' } };
    serve({
      release: () => {
        if (answer) return answer;
        throw new TypeError('Failed to fetch');
      },
    });
    open();
    await choose('build7', 'Release');
    fireEvent.click(releaseButton());
    expect(await screen.findByRole('alert')).toHaveTextContent('Not that one.');
    answer = null;
    fireEvent.click(releaseButton());
    expect(await screen.findByText(/It may have been released all the same/)).toBeInTheDocument();
    answer = { status: 404, json: { Error: 'NotFound', Message: 'No client holds that.' } };
    fireEvent.click(releaseButton());
    expect(await screen.findByText(/The client no longer holds this/)).toBeInTheDocument();
    expect(within(screen.getByRole('dialog')).queryByRole('button', { name: 'Release' })).not.toBeInTheDocument();
  });
});

describe('translations', () => {
  it('has every text in all six languages, with the same placeholders and no dash', () => {
    const flat = (object, prefix = '') => Object.entries(object).flatMap(([key, value]) => (typeof value === 'string' ? [[`${prefix}${key}`, value]] : flat(value, `${prefix}${key}.`)));
    const source = Object.fromEntries(flat(resources.en.translation.fileHolds));
    const placeholders = (value) => (value.match(/\{\{\w+\}\}/g) ?? []).sort();
    for (const [locale, { translation }] of Object.entries(resources)) {
      const entries = Object.fromEntries(flat(translation.fileHolds));
      expect(translation.nav.filesHolds, locale).toBeTruthy();
      expect(Object.keys(entries), locale).toEqual(Object.keys(source));
      for (const [key, text] of Object.entries(entries)) {
        expect(text, `${locale} ${key}`).not.toMatch(/[\u2013\u2014]/);
        expect(placeholders(text), `${locale} ${key}`).toEqual(placeholders(source[key]));
      }
    }
  });
});
