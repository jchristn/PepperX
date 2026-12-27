/**
 * Object versioning (S3_VERSIONING_PLAN.md V14): the client routes of the REST contract, the retention form rules,
 * the container's versioning section (Enable with its warning, Suspend, retention), the Objects page's version
 * listing and per-object history (restore, undelete, permanent delete), the backup option, and the gating a Warden
 * data plane applies through `mayDo`.
 */

import React from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import ApiClient, { isDeleteMarkerError, isVersioned, versionIdOf, versionQuery } from '../../utils/api.js';
import { retentionToDraft, retentionToRequest, validateRetentionDraft } from '../Versioning.jsx';
import BackupsView from '../../views/BackupsView.jsx';
import ContainersView from '../../views/ContainersView.jsx';
import ObjectsView from '../../views/ObjectsView.jsx';

const t = (key, options) => `${key}${options ? JSON.stringify(options) : ''}`;

function answer(status, body = null, headers = {}) {
  const text = body === null ? '' : JSON.stringify(body);
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: new Headers(headers),
    text: async () => text,
  };
}

function stubFetch(...answers) {
  const fetchMock = vi.fn();
  for (const next of answers) fetchMock.mockResolvedValueOnce(next);
  fetchMock.mockResolvedValue(answer(200, {}));
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const call = (fetchMock, index = 0) => {
  const [url, init] = fetchMock.mock.calls[index];
  return { url, method: init.method, body: init.body ? JSON.parse(init.body) : undefined };
};

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('versioning client', () => {
  const client = new ApiClient('http://127.0.0.1:8000/');

  it('reads and sets the versioning state', async () => {
    const fetchMock = stubFetch(answer(200, { State: 'Suspended' }), answer(200, { State: 'Enabled' }));
    expect(await client.getVersioning('logs')).toEqual({ State: 'Suspended' });
    expect(await client.setVersioning('logs', 'Enabled')).toEqual({ State: 'Enabled' });
    expect(call(fetchMock, 0)).toEqual({ url: 'http://127.0.0.1:8000/v1.0/containers/logs/versioning', method: 'GET', body: undefined });
    expect(call(fetchMock, 1)).toEqual({ url: 'http://127.0.0.1:8000/v1.0/containers/logs/versioning', method: 'PUT', body: { State: 'Enabled' } });
  });

  it('reads and replaces retention, sending null for a cleared value', async () => {
    const stored = { NoncurrentVersionExpirationDays: 30, NewerNoncurrentVersions: null, ExpiredObjectDeleteMarkerCleanup: true };
    const fetchMock = stubFetch(answer(200, stored), answer(200, stored));
    expect(await client.getRetention('logs')).toEqual(stored);
    await client.setRetention('logs', { NoncurrentVersionExpirationDays: 30, ExpiredObjectDeleteMarkerCleanup: 1 });
    expect(call(fetchMock, 0).url).toBe('http://127.0.0.1:8000/v1.0/containers/logs/retention');
    expect(call(fetchMock, 1)).toEqual({ url: 'http://127.0.0.1:8000/v1.0/containers/logs/retention', method: 'PUT', body: stored });
  });

  it('lists versions by markers and normalizes the page', async () => {
    const payload = {
      Prefix: 'a/', NextKeyMarker: 'a/b', NextVersionIdMarker: 'v2', MaxResults: 2, IsTruncated: true, CommonPrefixes: ['a/c/'],
      Versions: [{ Key: 'a/a', VersionId: 'v1', IsLatest: true }],
    };
    const fetchMock = stubFetch(answer(200, payload), answer(200, { Versions: [] }));
    const page = await client.listVersions('logs', { prefix: 'a/', keyMarker: 'a/a', versionIdMarker: 'v0', maxResults: 2 });
    expect(call(fetchMock).url).toBe('http://127.0.0.1:8000/v1.0/containers/logs/versions?prefix=a%2F&keyMarker=a%2Fa&versionIdMarker=v0&maxResults=2');
    expect(page).toEqual({
      items: payload.Versions, commonPrefixes: ['a/c/'], isTruncated: true, nextKeyMarker: 'a/b', nextVersionIdMarker: 'v2', maxResults: 2,
    });

    await client.enumerateVersions('logs', { prefix: 'a/', delimiter: '/', maxResults: 10 });
    expect(call(fetchMock, 1)).toEqual({
      url: 'http://127.0.0.1:8000/v1.0/containers/logs/versions/enumerate', method: 'POST', body: { Prefix: 'a/', Delimiter: '/', MaxResults: 10 },
    });
  });

  it('addresses one version on reads, metadata, deletes, and restores', async () => {
    const fetchMock = stubFetch(
      answer(200, {}),
      answer(200, { VersionId: 'v1' }),
      answer(204),
      answer(200, { Key: 'a b', SourceVersionId: 'v1', VersionId: 'v3' }),
      answer(204),
    );
    await client.readObject('logs', 'a b', { versionId: 'v1' });
    await client.readMetadata('logs', 'a b', { versionId: 'v1' });
    await client.deleteObject('logs', 'a b', { versionId: 'null' });
    expect(await client.restoreVersion('logs', 'a b', 'v1')).toEqual({ Key: 'a b', SourceVersionId: 'v1', VersionId: 'v3' });
    await client.deleteObject('logs', 'a b');

    expect(call(fetchMock, 0)).toMatchObject({ method: 'GET', url: 'http://127.0.0.1:8000/v1.0/containers/logs/object?key=a%20b&versionId=v1' });
    expect(call(fetchMock, 1).url).toBe('http://127.0.0.1:8000/v1.0/containers/logs/object/metadata?key=a%20b&versionId=v1');
    expect(call(fetchMock, 2)).toMatchObject({ method: 'DELETE', url: 'http://127.0.0.1:8000/v1.0/containers/logs/object?key=a%20b&versionId=null' });
    expect(call(fetchMock, 3)).toMatchObject({ method: 'POST', url: 'http://127.0.0.1:8000/v1.0/containers/logs/object/restore?key=a%20b&versionId=v1' });
    expect(call(fetchMock, 4).url).toBe('http://127.0.0.1:8000/v1.0/containers/logs/object?key=a%20b');
    expect(client.objectUrl('logs', 'k', 'v9')).toBe('http://127.0.0.1:8000/v1.0/containers/logs/object?key=k&versionId=v9');
    expect(client.objectUrl('logs', 'k')).toBe('http://127.0.0.1:8000/v1.0/containers/logs/object?key=k');
  });

  it('marks a 405 delete marker answer', async () => {
    stubFetch(answer(405, { Error: 'MethodNotAllowed', Message: 'The version is a delete marker.' }, { 'x-pepperx-delete-marker': 'true' }));
    const error = await client.readObject('logs', 'k', { versionId: 'm1' }).catch((caught) => caught);
    expect(error.status).toBe(405);
    expect(error.deleteMarker).toBe(true);
    expect(isDeleteMarkerError(error)).toBe(true);
    expect(isDeleteMarkerError({ status: 404 })).toBe(false);
  });

  it('asks for every version in a backup only when told to', async () => {
    const fetchMock = stubFetch(answer(200, { Id: 'b1', State: 'Completed' }), answer(200, { Id: 'b2', State: 'Completed' }));
    await client.createBackup({ name: 'nightly', container: 'logs', includeVersions: true });
    await client.createBackup({ name: 'nightly', container: 'logs' });
    expect(call(fetchMock, 0).body).toEqual({ Name: 'nightly', Container: 'logs', IncludeVersions: true });
    expect(call(fetchMock, 1).body).toEqual({ Name: 'nightly', Container: 'logs' });
  });

  it('knows a null version and a versioned container', () => {
    expect(versionQuery(undefined)).toBe('');
    expect(versionQuery(null)).toBe('&versionId=null');
    expect(versionIdOf({ VersionId: null })).toBe('null');
    expect(versionIdOf({ VersionId: 'abc' })).toBe('abc');
    expect(isVersioned({ VersioningState: 'Suspended' })).toBe(true);
    expect(isVersioned({ VersioningState: 'Unversioned' })).toBe(false);
    expect(isVersioned(null)).toBe(false);
  });
});

describe('retention form rules', () => {
  it('treats an empty field as not set and checks each range', () => {
    expect(retentionToDraft({ NoncurrentVersionExpirationDays: 30, NewerNoncurrentVersions: null })).toEqual({ days: '30', newer: '', cleanup: false });
    expect(retentionToRequest({ days: '', newer: '5', cleanup: true })).toEqual({
      NoncurrentVersionExpirationDays: null, NewerNoncurrentVersions: 5, ExpiredObjectDeleteMarkerCleanup: true,
    });
    expect(validateRetentionDraft({ days: '', newer: '' }, t)).toBeNull();
    expect(validateRetentionDraft({ days: '36500', newer: '100' }, t)).toBeNull();
    expect(validateRetentionDraft({ days: '0', newer: '' }, t).days).toContain('versioning.retentionRange');
    expect(validateRetentionDraft({ days: '1.5', newer: '101' }, t)).toEqual({
      days: 'versioning.retentionRange{"min":1,"max":36500}',
      newer: 'versioning.retentionRange{"min":1,"max":100}',
    });
  });
});

function renderWith(client, element, { path = '/', url = '/', extra = {} } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode: 'Memory', serverInfo: { Name: 'PepperX' }, ...extra }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path={path} element={element} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

const containerRecord = (overrides = {}) => ({
  Id: 'id-logs',
  Name: 'logs',
  ObjectCount: 2,
  TotalBytes: 10,
  Tags: {},
  CreatedUtc: '2026-12-01T00:00:00Z',
  VersioningState: 'Unversioned',
  NoncurrentVersionExpirationDays: null,
  NewerNoncurrentVersions: null,
  ExpiredObjectDeleteMarkerCleanup: false,
  NoncurrentVersionCount: 7,
  NoncurrentBytes: 2048,
  DeleteMarkerCount: 3,
  ...overrides,
});

function containersClient(record) {
  return {
    enumerateContainers: vi.fn(async () => ({ items: [record], totalCount: 1 })),
    statistics: vi.fn(async () => ({ ContainerCount: 1, ObjectCount: 2, TotalBytes: 10, Containers: [] })),
    serverSettings: vi.fn(async () => ({})),
    listNfsExports: vi.fn(async () => ({ items: [], totalCount: 0 })),
    listSmbShares: vi.fn(async () => ({ items: [], totalCount: 0 })),
    listSmbAccounts: vi.fn(async () => ({ items: [], totalCount: 0 })),
    containerCache: vi.fn(async () => ({ Applicable: false })),
    containerMultipartUploads: vi.fn(async () => ({ Uploads: [] })),
    setVersioning: vi.fn(async (name, state) => ({ State: state })),
    setRetention: vi.fn(async (name, body) => body),
  };
}

describe('container versioning section', () => {
  it('shows the state and counters, and enables versioning after the irreversible warning', async () => {
    const client = containersClient(containerRecord());
    const notify = renderWith(client, <ContainersView />);

    fireEvent.click(await screen.findByText('logs'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('tab', { name: 'Versioning' }));
    expect(within(dialog).getAllByText('Unversioned').length).toBeGreaterThan(0);
    expect(within(dialog).getByText('Noncurrent versions').nextElementSibling).toHaveTextContent('7');
    expect(within(dialog).getByText('Delete markers').nextElementSibling).toHaveTextContent('3');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Enable versioning' }));
    const confirm = screen.getAllByRole('dialog').pop();
    expect(within(confirm).getByText(/can be suspended but never returned to unversioned/)).toBeInTheDocument();
    fireEvent.click(within(confirm).getByRole('button', { name: 'Enable versioning' }));

    await waitFor(() => expect(client.setVersioning).toHaveBeenCalledWith('logs', 'Enabled'));
    expect(notify).toHaveBeenCalledWith('Versioning enabled on logs.', 'success');
    expect(await within(dialog).findByRole('button', { name: 'Suspend versioning' })).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Enable versioning' })).not.toBeInTheDocument();
  });

  it('checks the retention ranges and saves empty fields as null', async () => {
    const client = containersClient(containerRecord({ VersioningState: 'Enabled' }));
    renderWith(client, <ContainersView />);

    fireEvent.click(await screen.findByText('logs'));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('tab', { name: 'Versioning' }));
    fireEvent.change(within(dialog).getByLabelText('Delete noncurrent versions after (days)'), { target: { value: '40000' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save retention' }));
    expect(within(dialog).getByText('Enter a whole number from 1 to 36500, or leave it empty.')).toBeInTheDocument();
    expect(client.setRetention).not.toHaveBeenCalled();

    fireEvent.change(within(dialog).getByLabelText('Delete noncurrent versions after (days)'), { target: { value: '30' } });
    fireEvent.click(within(dialog).getByLabelText('Remove expired delete markers'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save retention' }));
    await waitFor(() =>
      expect(client.setRetention).toHaveBeenCalledWith('logs', {
        NoncurrentVersionExpirationDays: 30,
        NewerNoncurrentVersions: null,
        ExpiredObjectDeleteMarkerCleanup: true,
      }),
    );
  });

  it('offers no versioning changes to a caller without Container:Update, and hides the section on an older node', async () => {
    const client = containersClient(containerRecord());
    renderWith(client, <ContainersView />, { extra: { mayDo: (type, operation) => !(type === 'Container' && operation === 'Update') } });
    fireEvent.click(await screen.findByText('logs'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Version retention')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Enable versioning' })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Save retention' })).not.toBeInTheDocument();
  });

  it('leaves the section out when the container record has no versioning fields', async () => {
    const { VersioningState, ...older } = containerRecord();
    expect(VersioningState).toBe('Unversioned');
    renderWith(containersClient(older), <ContainersView />);
    fireEvent.click(await screen.findByText('logs'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).queryByText('Version retention')).not.toBeInTheDocument();
  });
});

const versions = [
  { Key: 'gone.txt', VersionId: 'm2', IsLatest: true, IsDeleteMarker: true, SizeBytes: 0, CreatedUtc: '2026-12-10T00:00:00Z' },
  { Key: 'gone.txt', VersionId: 'v1', IsLatest: false, IsDeleteMarker: false, SizeBytes: 5, Etag: 'abc', CreatedUtc: '2026-12-09T00:00:00Z' },
  { Key: 'kept.txt', VersionId: 'v4', IsLatest: true, IsDeleteMarker: false, SizeBytes: 9, Etag: 'def', CreatedUtc: '2026-12-10T00:00:00Z' },
  { Key: 'kept.txt', VersionId: null, IsLatest: false, IsDeleteMarker: false, SizeBytes: 3, Etag: 'ghi', CreatedUtc: '2026-12-08T00:00:00Z' },
];

function objectsClient(state = 'Enabled') {
  return {
    readContainer: vi.fn(async () => containerRecord({ VersioningState: state })),
    enumerateObjects: vi.fn(async () => ({ items: [{ Key: 'kept.txt', SizeBytes: 9, CreatedUtc: '2026-12-10T00:00:00Z' }], totalCount: 1 })),
    statistics: vi.fn(async () => ({ ContainerCount: 1, ObjectCount: 1, TotalBytes: 9, Containers: [] })),
    listVersions: vi.fn(async (container, { prefix } = {}) => ({
      items: versions.filter((entry) => !prefix || entry.Key.startsWith(prefix)),
      commonPrefixes: [],
      isTruncated: false,
      nextKeyMarker: null,
      nextVersionIdMarker: null,
    })),
    deleteObject: vi.fn(async () => null),
    restoreVersion: vi.fn(async () => ({ Key: 'kept.txt', SourceVersionId: 'null', VersionId: 'v5' })),
    objectUrl: vi.fn(() => 'http://127.0.0.1:8000/x'),
  };
}

function rowOf(text) {
  return screen.getAllByText(text)[0].closest('tr');
}

function openMenu(row) {
  fireEvent.click(within(row).getByRole('button', { name: 'Actions' }));
  return screen.getByRole('menu');
}

describe('objects page versions', () => {
  const renderObjects = (client, extra = {}) =>
    renderWith(client, <ObjectsView />, { path: '/containers/:container', url: '/containers/logs', extra });

  it('offers no version controls for an unversioned container', async () => {
    const client = objectsClient('Unversioned');
    renderObjects(client);
    await screen.findByText('kept.txt');
    await waitFor(() => expect(client.readContainer).toHaveBeenCalledWith('logs'));
    expect(screen.queryByLabelText('Show versions')).not.toBeInTheDocument();
  });

  it('lists every version, undeletes a key whose latest version is a marker, and restores an older version', async () => {
    const client = objectsClient('Suspended');
    const notify = renderObjects(client);
    fireEvent.click(await screen.findByLabelText('Show versions'));
    await waitFor(() => expect(client.listVersions).toHaveBeenCalledWith('logs', expect.objectContaining({ maxResults: 100 })));

    const markerRow = (await screen.findByText('m2')).closest('tr');
    expect(within(markerRow).getByText('Delete marker')).toBeInTheDocument();
    let menu = openMenu(markerRow);
    expect(within(menu).queryByRole('menuitem', { name: 'Download payload' })).not.toBeInTheDocument();
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Undelete' }));
    await waitFor(() => expect(client.deleteObject).toHaveBeenCalledWith('logs', 'gone.txt', { versionId: 'm2' }));
    expect(notify).toHaveBeenCalledWith('gone.txt is back: its delete marker was removed.', 'success');

    menu = openMenu(rowOf('null'));
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Restore as current' }));
    await waitFor(() => expect(client.restoreVersion).toHaveBeenCalledWith('logs', 'kept.txt', 'null'));
  });

  it('deletes a version permanently only after a warning', async () => {
    const client = objectsClient();
    renderObjects(client);
    fireEvent.click(await screen.findByLabelText('Show versions'));
    const menu = openMenu((await screen.findByText('v1')).closest('tr'));
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Delete permanently' }));

    const confirm = screen.getByRole('dialog');
    expect(within(confirm).getByText('Permanently delete version v1 of gone.txt?')).toBeInTheDocument();
    expect(within(confirm).getByText(/This cannot be undone/)).toBeInTheDocument();
    expect(client.deleteObject).not.toHaveBeenCalled();
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete permanently' }));
    await waitFor(() => expect(client.deleteObject).toHaveBeenCalledWith('logs', 'gone.txt', { versionId: 'v1' }));
  });

  it("opens one object's history from its row", async () => {
    const client = objectsClient();
    renderObjects(client);
    const menu = openMenu((await screen.findByText('kept.txt')).closest('tr'));
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Versions' }));

    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(client.listVersions).toHaveBeenCalledWith('logs', expect.objectContaining({ prefix: 'kept.txt' })));
    expect(await within(dialog).findByText('v4')).toBeInTheDocument();
    expect(within(dialog).getByText('Latest')).toBeInTheDocument();
    expect(within(dialog).queryByText('m2')).not.toBeInTheDocument();
  });

  it('hides permanent deletes and restores from a caller without ObjectVersion:Delete or Object:Update', async () => {
    const client = objectsClient();
    renderObjects(client, { mayDo: (type, operation) => type === 'Object' && operation === 'Read' });
    fireEvent.click(await screen.findByLabelText('Show versions'));
    const menu = openMenu((await screen.findByText('v1')).closest('tr'));
    expect(within(menu).getByRole('menuitem', { name: 'Download payload' })).toBeInTheDocument();
    expect(within(menu).queryByRole('menuitem', { name: 'Delete permanently' })).not.toBeInTheDocument();
    expect(within(menu).queryByRole('menuitem', { name: 'Restore as current' })).not.toBeInTheDocument();
  });

  it("views and downloads a structured version's envelope", async () => {
    const client = objectsClient();
    const envelope = { Type: 'Hash', Encoding: 'Utf8', Count: 1, Value: { name: 'Ada' } };
    client.listVersions = vi.fn(async () => ({
      items: [
        { Key: 'user:42', VersionId: 'h2', IsLatest: true, IsDeleteMarker: false, ValueType: 'Hash', SizeBytes: 60, CreatedUtc: '2026-12-10T00:00:00Z' },
        { Key: 'user:42', VersionId: 'h1', IsLatest: false, IsDeleteMarker: false, ValueType: 'Hash', SizeBytes: 50, CreatedUtc: '2026-12-09T00:00:00Z' },
      ],
      commonPrefixes: [],
      isTruncated: false,
      nextKeyMarker: null,
      nextVersionIdMarker: null,
    }));
    client.readObject = vi.fn(async () => ({
      headers: new Headers({ 'Content-Type': 'application/vnd.pepperx.value+json' }),
      text: async () => JSON.stringify(envelope),
    }));
    const open = vi.fn();
    vi.stubGlobal('open', open);
    renderObjects(client);
    fireEvent.click(await screen.findByLabelText('Show versions'));

    let menu = openMenu((await screen.findByText('h1')).closest('tr'));
    expect(within(menu).queryByRole('menuitem', { name: 'Download payload' })).not.toBeInTheDocument();
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'View' }));
    await waitFor(() => expect(client.readObject).toHaveBeenCalledWith('logs', 'user:42', { versionId: 'h1' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Version h1')).toBeInTheDocument();
    expect(await within(dialog).findByTestId('version-envelope')).toHaveTextContent('"name": "Ada"');
    fireEvent.click(within(dialog).getAllByRole('button', { name: 'Close' }).pop());

    menu = openMenu(screen.getByText('h1').closest('tr'));
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Download envelope' }));
    expect(client.objectUrl).toHaveBeenCalledWith('logs', 'user:42', 'h1');
  });

  it('offers no versions to a caller without Object:Read', async () => {
    const client = objectsClient();
    renderObjects(client, { mayDo: () => false });
    await screen.findByText('kept.txt');
    await waitFor(() => expect(client.readContainer).toHaveBeenCalledWith('logs'));
    expect(screen.queryByLabelText('Show versions')).not.toBeInTheDocument();
  });
});

describe('backups include versions', () => {
  it('sends IncludeVersions when the box is ticked', async () => {
    const client = {
      listBackups: vi.fn(async () => ({ items: [], totalCount: 0, endOfResults: true })),
      enumerateContainers: vi.fn(async () => ({ items: [containerRecord()], totalCount: 1 })),
      statistics: vi.fn(async () => ({ ContainerCount: 1, ObjectCount: 0, TotalBytes: 0, Containers: [] })),
      createBackup: vi.fn(async () => ({ Id: 'b1', Name: 'nightly', State: 'Completed' })),
    };
    renderWith(client, <BackupsView />, { extra: { mode: 'Durable' } });
    fireEvent.click((await screen.findAllByRole('button', { name: 'Create backup' }))[0]);
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByLabelText('Include all versions'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create backup' }));
    await waitFor(() => expect(client.createBackup).toHaveBeenCalledWith(expect.objectContaining({ includeVersions: true }), expect.anything()));
  });
});
