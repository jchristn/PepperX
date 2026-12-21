/**
 * The Snapshots page (SN13), with a stub client in `AppContext` as the data plane provider would supply: the
 * Memory-mode refusal, the tenant-wide list with deleted containers' snapshots, one container's list with its space
 * and schedules, and the create, rollback, restore, clone, and schedule dialogs. The client's paths and bodies are
 * checked against a stubbed `fetch`.
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import WardenDataClient from '../api/dataPlaneClient.js';
import { NOT_SUPPORTED_IN_MODE, WardenSnapshotsView, probeSnapshots } from '../views/dataPlane/SnapshotsPage.jsx';
import { containerGone, keepSummary, parseKeys, snapshotTone } from '../views/dataPlane/SnapshotModals.jsx';
import { NAV_ITEMS } from '../navigation.js';
import { RESOURCE_TYPES, AUDIT_EVENTS } from '../views/admin/resources.jsx';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const t = (key, options) => i18n.t(key, options);

function notSupported() {
  const error = new Error('Snapshots need a metadata database.');
  error.status = 409;
  error.errorType = NOT_SUPPORTED_IN_MODE;
  return error;
}

const page = (items) => ({ items, totalCount: items.length, endOfResults: true, continuationToken: null });

const READY = { Id: 'snp_1', Name: 'nightly', ContainerName: 'media', State: 'Ready', Kind: 'Manual', ObjectCount: 3, VersionCount: 3, TotalBytes: 30, ExclusiveBytes: 10, AsOfUtc: '2026-12-19T00:00:00Z', CreatedUtc: '2026-12-19T00:00:00Z' };
const ORPHAN = { ...READY, Id: 'snp_2', Name: 'before-delete', ContainerName: 'old-logs' };

function stubClient(overrides = {}) {
  return {
    tenantScoped: true,
    listAllSnapshots: vi.fn(async () => page([READY, ORPHAN])),
    listSnapshots: vi.fn(async () => page([READY])),
    enumerateContainers: vi.fn(async () => ({ items: [{ Id: 'wct_1', Name: 'media' }, { Id: 'wct_2', Name: 'logs' }], totalCount: 2, endOfResults: true })),
    readSnapshotById: vi.fn(async (id) => (id === ORPHAN.Id ? ORPHAN : READY)),
    listSnapshotObjects: vi.fn(async () => page([{ Key: 'a.txt', ValueType: 'String', SizeBytes: 10, CreatedUtc: '2026-12-19T00:00:00Z' }])),
    readSnapshotObjectMetadata: vi.fn(async () => ({ Key: 'a.txt', ValueType: 'String', SizeBytes: 10, ContentType: 'text/plain', Sha256: 'abc', CreatedUtc: '2026-12-19T00:00:00Z' })),
    readSnapshotSpace: vi.fn(async () => ({ ContainerName: 'media', LiveBytes: 100, SnapshotExclusiveBytes: 10, SharedBytes: 20, SnapshotCount: 1 })),
    listSnapshotSchedules: vi.fn(async () => page([{ Name: 'hourly', Cron: '@hourly', KeepLast: 24, Enabled: true }])),
    createSnapshot: vi.fn(async () => ({ Id: 'snp_3', Name: 'manual', State: 'Ready' })),
    rollbackSnapshot: vi.fn(async () => ({ KeysRestored: 1, KeysDeleted: 2, KeysUnchanged: 3, SafetySnapshotName: 'safety-1' })),
    restoreSnapshot: vi.fn(async () => ({ TargetContainer: 'restored', KeysRestored: 3 })),
    cloneContainer: vi.fn(async () => ({ ContainerName: 'media-copy', SourceContainerName: 'media', State: 'Ready', TotalObjects: 3, CopiedObjects: 3 })),
    cloneSnapshot: vi.fn(async () => ({ ContainerName: 'logs-copy', SourceContainerName: 'old-logs', State: 'Ready', TotalObjects: 3, CopiedObjects: 3 })),
    putSnapshotSchedule: vi.fn(async () => ({})),
    deleteSnapshotSchedule: vi.fn(async () => null),
    deleteSnapshotById: vi.fn(async () => null),
    ...overrides,
  };
}

function renderPage(value, path = '/dashboard/data/snapshots') {
  i18n.changeLanguage('en');
  const notify = vi.fn();
  render(
    <MemoryRouter initialEntries={[path]}>
      <AppContext.Provider value={{ notify, mode: 'Durable', serverInfo: { Mode: 'Durable' }, ...value }}>
        <WardenSnapshotsView />
      </AppContext.Provider>
    </MemoryRouter>,
  );
  return { notify };
}

describe('Snapshots page', () => {
  it("shows a Memory-mode node's NotSupportedInMode answer, code and message", async () => {
    const client = { listAllSnapshots: vi.fn(async () => Promise.reject(notSupported())) };
    renderPage({ client, mode: 'Memory', serverInfo: { Mode: 'Memory' } });
    expect(await screen.findByText(t('warden.snapshots.notSupportedTitle'))).toBeInTheDocument();
    expect(screen.getByText('409 NotSupportedInMode')).toBeInTheDocument();
    expect(screen.getByText('Snapshots need a metadata database.')).toBeInTheDocument();
    expect(client.listAllSnapshots).toHaveBeenCalledWith({ maxResults: 1 });
  });

  it('shows the refusal when the list answers NotSupportedInMode on a node that did not say Memory', async () => {
    const client = stubClient({ listAllSnapshots: vi.fn(async () => Promise.reject(notSupported())) });
    renderPage({ client });
    expect(await screen.findByText(t('warden.snapshots.notSupportedTitle'))).toBeInTheDocument();
  });

  it('treats another failure as supported, so the page reports it', async () => {
    const denied = Object.assign(new Error('denied'), { status: 403, errorType: 'AuthorizationDenied' });
    expect(await probeSnapshots({ listAllSnapshots: async () => Promise.reject(denied) })).toEqual({ supported: true });
    expect(await probeSnapshots({ listAllSnapshots: async () => page([]) })).toEqual({ supported: true });
  });

  it("lists every snapshot the tenant may read, marking a deleted container's", async () => {
    const client = stubClient();
    renderPage({ client });
    expect(await screen.findByText('nightly')).toBeInTheDocument();
    expect(screen.getByText('before-delete')).toBeInTheDocument();
    expect(client.listAllSnapshots).toHaveBeenCalledWith({ maxResults: 25, continuationToken: undefined, kind: undefined });
    await waitFor(() => expect(screen.getAllByText(t('warden.snapshots.containerDeleted')).length).toBeGreaterThan(0));
    // No container chosen: nothing to take a snapshot of.
    expect(screen.queryByRole('button', { name: t('warden.snapshots.create') })).not.toBeInTheDocument();
  });

  it('narrows the list by kind and starts paging over', async () => {
    const client = stubClient();
    renderPage({ client });
    await screen.findByText('nightly');
    fireEvent.change(screen.getByLabelText(t('warden.snapshots.kindLabel')), { target: { value: 'Scheduled' } });
    await waitFor(() => expect(client.listAllSnapshots).toHaveBeenLastCalledWith({ maxResults: 25, continuationToken: undefined, kind: 'Scheduled' }));
  });

  it("offers the empty state when the tenant has no snapshots", async () => {
    renderPage({ client: stubClient({ listAllSnapshots: vi.fn(async () => page([])) }) });
    expect(await screen.findByText(t('warden.snapshots.allEmpty'))).toBeInTheDocument();
  });

  it("shows one container's snapshots with its space and schedules, and takes a snapshot", async () => {
    const client = stubClient();
    const { notify } = renderPage({ client }, '/dashboard/data/snapshots?container=media');
    expect(await screen.findByText('nightly')).toBeInTheDocument();
    expect(client.listSnapshots).toHaveBeenCalledWith('media', { maxResults: 25, continuationToken: undefined, kind: undefined });
    expect(await screen.findByText(t('warden.snapshots.spaceExclusive'))).toBeInTheDocument();
    expect(await screen.findByText('hourly')).toBeInTheDocument();
    expect(screen.getByText(keepSummary(t, { KeepLast: 24 }))).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.create') }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'manual' } });
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.expiry')), { target: { value: 'days' } });
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.retentionDays')), { target: { value: '7' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.create') }));
    await waitFor(() => expect(client.createSnapshot).toHaveBeenCalledWith('media', { name: 'manual', description: undefined, retentionDays: 7 }));
    expect(notify).toHaveBeenCalledWith(t('warden.snapshots.created', { name: 'manual' }), 'success');
  });

  it('refuses a snapshot name the node would refuse', async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.create') }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'has space' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.create') }));
    expect(await within(dialog).findByText(t('warden.snapshots.nameInvalid'))).toBeInTheDocument();
    expect(client.createSnapshot).not.toHaveBeenCalled();
  });

  it('rolls back only after the container name is typed, keeping a safety snapshot by default', async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    fireEvent.click(await screen.findByText('nightly'));
    const detail = await screen.findByRole('dialog');
    expect(await within(detail).findByText('a.txt')).toBeInTheDocument();
    fireEvent.click(within(detail).getByRole('button', { name: t('warden.snapshots.rollback') }));
    const dialogs = await screen.findAllByRole('dialog');
    const confirm = dialogs[dialogs.length - 1];
    expect(within(confirm).getByLabelText(t('warden.snapshots.preserveLabel'))).toBeChecked();
    const button = within(confirm).getByRole('button', { name: t('warden.snapshots.rollback') });
    expect(button).toBeDisabled();
    fireEvent.change(within(confirm).getByLabelText(t('warden.snapshots.rollbackType', { container: 'media' })), { target: { value: 'media' } });
    expect(button).not.toBeDisabled();
    fireEvent.click(button);
    await waitFor(() => expect(client.rollbackSnapshot).toHaveBeenCalledWith('media', 'snp_1', { preserveCurrent: true, safetySnapshotName: undefined }));
  });

  it("opens an object's record from the snapshot's object browser", async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    fireEvent.click(await screen.findByText('nightly'));
    const detail = await screen.findByRole('dialog');
    fireEvent.click(await within(detail).findByText('a.txt'));
    await waitFor(() => expect(client.readSnapshotObjectMetadata).toHaveBeenCalledWith('media', 'snp_1', 'a.txt', { versionId: undefined }));
    expect(await within(detail).findByText('text/plain')).toBeInTheDocument();
  });

  it("does not roll back a deleted container's snapshot, and restoring it needs a target", async () => {
    const client = stubClient();
    renderPage({ client });
    await waitFor(() => expect(client.enumerateContainers).toHaveBeenCalled());
    fireEvent.click(await screen.findByText('before-delete'));
    const detail = await screen.findByRole('dialog');
    await within(detail).findByText(t('warden.snapshots.goneDetail', { container: 'old-logs' }));
    expect(within(detail).getByRole('button', { name: t('warden.snapshots.rollback') })).toBeDisabled();
    fireEvent.click(within(detail).getByRole('button', { name: t('warden.snapshots.restore') }));
    const dialogs = await screen.findAllByRole('dialog');
    const restore = dialogs[dialogs.length - 1];
    const submit = within(restore).getByRole('button', { name: t('warden.snapshots.restore') });
    expect(submit).toBeDisabled();
    fireEvent.change(within(restore).getByLabelText(t('warden.snapshots.target')), { target: { value: 'restored' } });
    expect(submit).not.toBeDisabled();
    fireEvent.click(submit);
    await waitFor(() => expect(client.restoreSnapshot).toHaveBeenCalledWith('old-logs', 'snp_2', { keys: undefined, prefix: undefined, targetContainer: 'restored', overwrite: true }));
  });

  it('clones the container now and links to the new container', async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.cloneContainer') }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.cloneName')), { target: { value: 'media-copy' } });
    fireEvent.click(within(dialog).getByLabelText(t('warden.snapshots.keepSnapshotLabel')));
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.clone') }));
    await waitFor(() => expect(client.cloneContainer).toHaveBeenCalledWith('media', { name: 'media-copy', keepSnapshot: true, wait: false }));
    const link = await within(dialog).findByRole('link', { name: 'media-copy' });
    expect(link).toHaveAttribute('href', '/dashboard/data/containers/media-copy');
  });

  it('adds a schedule with cron and keep rules', async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    await screen.findByText('hourly');
    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.scheduleAdd') }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'daily' } });
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.cron')), { target: { value: '0 2 * * *' } });
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.keepDaily')), { target: { value: '30' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.scheduleSave') }));
    await waitFor(() =>
      expect(client.putSnapshotSchedule).toHaveBeenCalledWith('media', 'daily', expect.objectContaining({ cron: '0 2 * * *', keepDaily: '30', keepLast: '', enabled: true })),
    );
  });

  it('hides what the caller may not do', async () => {
    const client = stubClient();
    const mayDo = (resource, operation) => resource === 'Snapshot' && operation === 'Read';
    renderPage({ client, mayDo }, '/dashboard/data/snapshots?container=media');
    await screen.findByText('nightly');
    expect(screen.queryByRole('button', { name: t('warden.snapshots.create') })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: t('warden.snapshots.cloneContainer') })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: t('warden.snapshots.scheduleAdd') })).not.toBeInTheDocument();
  });
});

describe('snapshot helpers and tables', () => {
  it('reads states, keys, and deleted containers', () => {
    expect(snapshotTone('Ready')).toBe('success');
    expect(snapshotTone('Failed')).toBe('danger');
    expect(snapshotTone('Capturing')).toBe('info');
    expect(parseKeys(' a\n\nb\r\na \n')).toEqual(['a', 'b']);
    expect(containerGone({ ContainerName: 'x' }, new Set(['y']))).toBe(true);
    expect(containerGone({ ContainerName: 'x' }, null)).toBe(false);
  });

  it('routes the page under Data, gated on Snapshot:Read, and lists the resource type and audit events', () => {
    const item = NAV_ITEMS.find((entry) => entry.id === 'snapshots');
    expect(item.path).toBe('data/snapshots');
    expect(item.requires).toEqual({ resource: 'Snapshot', operation: 'Read' });
    expect(RESOURCE_TYPES).toContain('Snapshot');
    for (const event of ['snapshotCreated', 'snapshotDeleted', 'snapshotRolledBack', 'snapshotRestored', 'containerCloned']) expect(AUDIT_EVENTS).toContain(event);
  });
});

describe('WardenDataClient snapshot calls', () => {
  function reply(status, json) {
    const body = json === undefined ? '' : JSON.stringify(json);
    return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
  }

  it('sends the paths, queries, and bodies of the snapshot routes', async () => {
    const fetchMock = vi.fn(async () => reply(200, { Objects: [{ Id: 'snp_1' }], TotalRecords: 1, EndOfResults: false, ContinuationToken: 'next' }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new WardenDataClient('http://127.0.0.1:8000', { getToken: () => 'tok', getTenantId: () => 'ten_acme' });

    const listed = await client.listAllSnapshots({ maxResults: 10, containers: ['a', 'b'], kind: 'Manual' });
    expect(listed).toMatchObject({ items: [{ Id: 'snp_1' }], totalCount: 1, endOfResults: false, continuationToken: 'next' });
    expect(fetchMock.mock.calls[0][0]).toBe('http://127.0.0.1:8000/v1.0/snapshots?maxResults=10&kind=Manual&containers=a%2Cb');
    expect(fetchMock.mock.calls[0][1].headers['x-tenant-guid']).toBe('ten_acme');

    await client.listSnapshots('my box', { maxResults: 5, continuationToken: 'tok1' });
    expect(fetchMock.mock.calls[1][0]).toBe('http://127.0.0.1:8000/v1.0/containers/my%20box/snapshots?maxResults=5&continuationToken=tok1');

    await client.rollbackSnapshot('media', 'snp_1', {});
    expect(fetchMock.mock.calls[2][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/snapshots/snp_1/rollback');
    expect(JSON.parse(fetchMock.mock.calls[2][1].body)).toEqual({ PreserveCurrent: true });

    await client.restoreSnapshot('media', 'snp_1', { prefix: 'logs/', targetContainer: 'other', overwrite: false });
    expect(JSON.parse(fetchMock.mock.calls[3][1].body)).toEqual({ Overwrite: false, Prefix: 'logs/', TargetContainer: 'other' });

    await client.cloneContainer('media', { name: 'copy', keepSnapshot: true });
    expect(fetchMock.mock.calls[4][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/clone');
    expect(JSON.parse(fetchMock.mock.calls[4][1].body)).toEqual({ Name: 'copy', KeepSnapshot: true, Wait: false });

    await client.putSnapshotSchedule('media', 'nightly', { cron: '@daily', keepLast: '7', keepDaily: '' });
    expect(fetchMock.mock.calls[5][1].method).toBe('PUT');
    expect(JSON.parse(fetchMock.mock.calls[5][1].body)).toEqual({ Cron: '@daily', KeepLast: 7, KeepHourly: null, KeepDaily: null, KeepWeekly: null, Enabled: true });

    await client.readSnapshotObjectMetadata('media', 'snp_1', 'a/b.txt');
    expect(fetchMock.mock.calls[6][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/snapshots/snp_1/object/metadata?key=a%2Fb.txt');

    await client.createSnapshot('media', { name: 'n', expiresUtc: '2027-01-01T00:00:00.000Z' });
    expect(JSON.parse(fetchMock.mock.calls[7][1].body)).toEqual({ Name: 'n', ExpiresUtc: '2027-01-01T00:00:00.000Z' });
  });
});
