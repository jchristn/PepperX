/**
 * The Snapshots page (SN13), with a stub client in `AppContext` as the data plane provider would supply: the
 * Memory-mode refusal, the tenant-wide list with deleted containers' snapshots, one container's list with its space
 * and schedules, and the create, rollback, restore, clone, and schedule dialogs; then what the UX review found
 * (`design/snapshots/UX.md`), by finding. The client's paths and bodies are checked against a stubbed `fetch`.
 */

import React from 'react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import WardenDataClient from '../api/dataPlaneClient.js';
import { NOT_SUPPORTED_IN_MODE, WardenSnapshotsView, probeSnapshots } from '../views/dataPlane/SnapshotsPage.jsx';
import ContainersView from '../../views/ContainersView.jsx';
import { containerGone, keepSummary, parseKeys, scheduleProblem, snapshotTone } from '../views/dataPlane/SnapshotModals.jsx';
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
    readSnapshotValue: vi.fn(async () => ({ kind: 'string', bytes: Uint8Array.from('<b>hello</b>', (character) => character.charCodeAt(0)), contentType: 'text/html', valueType: 'String', totalBytes: 12, truncated: false, version: 1 })),
    downloadSnapshotObject: vi.fn(async () => 'a.txt'),
    previewRollback: vi.fn(async () => ({
      DryRun: true,
      KeysRestored: 2,
      KeysDeleted: 1,
      KeysUnchanged: 58,
      Changes: [
        { Key: 'orders/1', Change: 'Restore' },
        { Key: 'orders/9', Change: 'Delete' },
      ],
      ChangesTruncated: false,
    })),
    previewSnapshotSchedule: vi.fn(async () => ({ Kept: 9, Deleted: 1, FreedBytes: 2048, Snapshots: [{ Id: 'snp_old', Name: 'daily-old', AsOfUtc: '2026-12-01T00:00:00Z' }] })),
    readLineage: vi.fn(async () => ({ ContainerName: 'media', ClonedFrom: null, Clones: [] })),
    rollbackSnapshot: vi.fn(async () => ({ Succeeded: true, KeysRestored: 1, KeysDeleted: 2, KeysUnchanged: 3, Failed: 0, SafetySnapshotId: 'snp_safe', SafetySnapshotName: 'safety-1' })),
    restoreSnapshot: vi.fn(async () => ({ TargetContainer: 'restored', KeysRestored: 3 })),
    cloneContainer: vi.fn(async () => ({ ContainerName: 'media-copy', SourceContainerName: 'media', State: 'Ready', TotalObjects: 3, CopiedObjects: 3 })),
    cloneSnapshot: vi.fn(async () => ({ ContainerName: 'logs-copy', SourceContainerName: 'old-logs', State: 'Ready', TotalObjects: 3, CopiedObjects: 3 })),
    putSnapshotSchedule: vi.fn(async () => ({})),
    deleteSnapshotSchedule: vi.fn(async () => null),
    deleteSnapshotById: vi.fn(async () => null),
    ...overrides,
  };
}

/** The dialog on top. */
function topDialog() {
  const dialogs = screen.getAllByRole('dialog');
  return dialogs[dialogs.length - 1];
}

/** Open a row's menu and choose an item. */
async function chooseAction(name, label) {
  fireEvent.click(await screen.findByRole('button', { name: t('warden.table.actionsFor', { name }) }));
  fireEvent.click(await screen.findByRole('menuitem', { name: label }));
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

  it('rolls back with a safety snapshot by default, without asking for the name (UX-22)', async () => {
    const client = stubClient();
    renderPage({ client }, '/dashboard/data/snapshots?container=media');
    fireEvent.click(await screen.findByText('nightly'));
    const detail = await screen.findByRole('dialog');
    expect(await within(detail).findByText('a.txt')).toBeInTheDocument();
    fireEvent.click(within(detail).getByRole('button', { name: t('warden.snapshots.rollback') }));
    const confirm = topDialog();
    expect(within(confirm).getByLabelText(t('warden.snapshots.preserveLabel'))).toBeChecked();
    fireEvent.click(within(confirm).getByRole('button', { name: t('warden.snapshots.rollback') }));
    await waitFor(() => expect(client.rollbackSnapshot).toHaveBeenCalledWith('media', 'snp_1', { preserveCurrent: true, safetySnapshotName: undefined }));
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
    await waitFor(() => expect(client.restoreSnapshot).toHaveBeenCalledWith('old-logs', 'snp_2', { keys: undefined, prefix: undefined, all: true, targetContainer: 'restored', overwrite: true }));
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
      expect(client.putSnapshotSchedule).toHaveBeenCalledWith('media', 'daily', expect.objectContaining({ cron: '0 2 * * *', keepDaily: '30', keepLast: '', enabled: true, createOnly: true })),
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

const MEDIA = '/dashboard/data/snapshots?container=media';

describe('UX review: restore, browse, compare, and roll back', () => {
  it('UX-01: restores every object by saying so, and names no selector otherwise', async () => {
    const client = stubClient();
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.restore'));
    fireEvent.click(within(topDialog()).getByRole('button', { name: t('warden.snapshots.restore') }));
    await waitFor(() => expect(client.restoreSnapshot).toHaveBeenCalledWith('media', 'snp_1', { keys: undefined, prefix: undefined, all: true, targetContainer: undefined, overwrite: true }));
  });

  it("UX-02, UX-11: opens an object's value from the keyboard, as text, with its record and a download", async () => {
    const client = stubClient();
    renderPage({ client }, MEDIA);
    fireEvent.click(await screen.findByText('nightly'));
    const detail = await screen.findByRole('dialog');
    fireEvent.click(await within(detail).findByRole('button', { name: 'a.txt' }));
    // Tenant content is shown as text, never rendered.
    expect(await screen.findByText('<b>hello</b>')).toBeInTheDocument();
    expect(client.readSnapshotValue).toHaveBeenCalledWith('media', 'snp_1', 'a.txt', expect.objectContaining({ valueType: 'String', versionId: undefined }));
    const viewer = topDialog();
    fireEvent.click(within(viewer).getByRole('button', { name: t('objects.downloadPayload') }));
    await waitFor(() => expect(client.downloadSnapshotObject).toHaveBeenCalledWith('media', 'snp_1', 'a.txt', { versionId: undefined }));
    fireEvent.keyDown(within(viewer).getByRole('tab', { name: t('viewer.tab.value') }), { key: 'ArrowRight' });
    expect(within(viewer).getByRole('tab', { name: t('viewer.tab.details') })).toHaveFocus();
    expect(await within(viewer).findByText('text/plain')).toBeInTheDocument();
  });

  it('UX-02: downloads from the row menu, asks for a noncurrent version by its ID, and offers nothing for a delete marker', async () => {
    const rows = [
      { Key: 'old.json', ValueType: 'Hash', SizeBytes: 5, VersionId: 'v1', NoncurrentSinceUtc: '2026-12-18T00:00:00Z', CreatedUtc: '2026-12-17T00:00:00Z' },
      { Key: 'gone.txt', IsDeleteMarker: true, VersionId: 'v2', CreatedUtc: '2026-12-17T00:00:00Z' },
    ];
    const client = stubClient({ listSnapshotObjects: vi.fn(async () => page(rows)) });
    renderPage({ client }, MEDIA);
    fireEvent.click(await screen.findByText('nightly'));
    await chooseAction('old.json', t('viewer.downloadEnvelope'));
    await waitFor(() => expect(client.downloadSnapshotObject).toHaveBeenCalledWith('media', 'snp_1', 'old.json', { versionId: 'v1' }));
    expect(screen.queryByRole('button', { name: 'gone.txt' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: t('warden.table.actionsFor', { name: 'gone.txt' }) }));
    expect(await screen.findByRole('menuitem', { name: t('common.view') })).toBeDisabled();
  });

  it('UX-04: says what a rollback would change before it runs, and lists the keys', async () => {
    const client = stubClient();
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    const dialog = topDialog();
    expect(await within(dialog).findByText('58')).toBeInTheDocument();
    expect(client.previewRollback).toHaveBeenCalledWith('media', 'snp_1', { signal: expect.any(AbortSignal) });
    expect(within(dialog).getByText(t('warden.snapshots.changesEstimate'))).toBeInTheDocument();
    expect(within(dialog).queryByText('orders/9')).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.showKeys') }));
    expect(within(dialog).getByText('orders/9')).toBeInTheDocument();
    expect(client.rollbackSnapshot).not.toHaveBeenCalled();
  });

  it('UX-04: compares with the live container, and says when the key list is cut', async () => {
    const answer = { DryRun: true, KeysRestored: 1500, KeysDeleted: 0, KeysUnchanged: 0, Changes: [{ Key: 'k1', Change: 'Restore' }], ChangesTruncated: true };
    const client = stubClient({ previewRollback: vi.fn(async () => answer) });
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.compare'));
    const dialog = topDialog();
    expect(await within(dialog).findByText('k1')).toBeInTheDocument();
    expect(within(dialog).getByText(t('warden.snapshots.changesTruncated', { count: 1 }))).toBeInTheDocument();
    expect(within(dialog).getByText(t('warden.snapshots.compareEstimate'))).toBeInTheDocument();
    expect(client.rollbackSnapshot).not.toHaveBeenCalled();
  });

  it('UX-04: still offers the rollback when the preview fails, and says so when a controller ran it instead', async () => {
    const client = stubClient({ previewRollback: vi.fn(async () => Promise.reject(new Error('busy'))) });
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    expect(await within(topDialog()).findByText(t('warden.snapshots.changesFailed', { error: 'busy' }))).toBeInTheDocument();
    expect(within(topDialog()).getByRole('button', { name: t('warden.snapshots.rollback') })).toBeEnabled();
    cleanup();

    renderPage({ client: stubClient({ previewRollback: vi.fn(async () => ({ KeysRestored: 1, SafetySnapshotName: 'pre-x' })) }) }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    const alert = await within(topDialog()).findByRole('alert');
    expect(alert).toHaveTextContent(t('warden.snapshots.previewRan', { container: 'media', name: 'nightly' }));
    expect(alert).toHaveTextContent('pre-x');
  });

  it('UX-06, UX-23, UX-37: keeps a partial result open with what failed, focuses it, and offers Undo', async () => {
    const outcome = { Succeeded: false, KeysRestored: 3, KeysDeleted: 1, KeysUnchanged: 5, Failed: 6, SafetySnapshotId: 'snp_safe', SafetySnapshotName: 'pre-1', Warnings: ['orders/3: no space'] };
    const client = stubClient({ rollbackSnapshot: vi.fn(async () => outcome) });
    const { notify } = renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    fireEvent.click(within(topDialog()).getByRole('button', { name: t('warden.snapshots.rollback') }));
    const heading = await screen.findByRole('heading', { name: t('warden.snapshots.rollbackResultPart') });
    expect(heading).toHaveFocus();
    expect(screen.getByRole('alert')).toHaveTextContent(t('warden.snapshots.rolledBackPart', { container: 'media', failed: 6, safety: 'pre-1' }));
    expect(screen.getByText('orders/3: no space')).toBeInTheDocument();
    expect(notify).toHaveBeenCalledWith(t('warden.snapshots.rolledBackFailed', { container: 'media', restored: 3, deleted: 1, unchanged: 5, failed: 6 }), 'warning');

    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.undo') }));
    expect(await screen.findByRole('dialog', { name: t('warden.snapshots.rollbackTitle', { name: 'pre-1' }) })).toBeInTheDocument();
    await waitFor(() => expect(client.previewRollback).toHaveBeenLastCalledWith('media', 'snp_safe', expect.anything()));
  });

  it('UX-07: warns that a rollback without a safety snapshot is final, and then asks for the name', async () => {
    const client = stubClient();
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    const dialog = topDialog();
    expect(within(dialog).queryByText(t('warden.snapshots.safetyOffWarning'))).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByLabelText(t('warden.snapshots.preserveLabel')));
    expect(within(dialog).getByText(t('warden.snapshots.safetyOffWarning'))).toBeInTheDocument();
    const button = within(dialog).getByRole('button', { name: t('warden.snapshots.rollback') });
    expect(button).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.rollbackType', { container: 'media' })), { target: { value: 'media' } });
    fireEvent.click(button);
    await waitFor(() => expect(client.rollbackSnapshot).toHaveBeenCalledWith('media', 'snp_1', { preserveCurrent: false, safetySnapshotName: undefined }));
  });

  it('UX-16: Escape, the backdrop, and the close button do nothing while a rollback runs', async () => {
    let finish;
    const client = stubClient({ rollbackSnapshot: vi.fn(() => new Promise((resolve) => (finish = resolve))) });
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.rollback'));
    fireEvent.click(within(topDialog()).getByRole('button', { name: t('warden.snapshots.rollback') }));
    await screen.findByText(t('warden.snapshots.rollingBack'));
    fireEvent.keyDown(window, { key: 'Escape' });
    fireEvent.click(document.querySelector('.modal-backdrop'));
    expect(within(topDialog()).getByRole('button', { name: t('common.close') })).toBeDisabled();
    finish({ Succeeded: true, KeysRestored: 1 });
    expect(await screen.findByRole('heading', { name: t('warden.snapshots.rollbackResult') })).toBeInTheDocument();
    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('UX review: lineage and clones', () => {
  it('UX-08: shows what the container was cloned from and its clones, with the progress of a copy', async () => {
    const client = stubClient({
      readLineage: vi.fn(async () => ({
        ClonedFrom: { ContainerName: 'media', SourceContainerName: 'old-logs', SourceSnapshotName: 'before', State: 'Ready', TotalObjects: 4, CopiedObjects: 4 },
        Clones: [{ ContainerId: 'c1', ContainerName: 'logs', SourceSnapshotName: 'nightly', State: 'Copying', TotalObjects: 10, CopiedObjects: 6, CreatedUtc: '2026-12-19T00:00:00Z' }],
      })),
    });
    renderPage({ client }, MEDIA);
    expect(await screen.findByRole('heading', { name: t('warden.snapshots.lineageTitle') })).toBeInTheDocument();
    expect(client.readLineage).toHaveBeenCalledWith('media');
    // The source is gone, so its name is not a link; the clone is.
    expect(await screen.findByText('before')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('link', { name: 'old-logs' })).not.toBeInTheDocument());
    expect(screen.getByRole('link', { name: 'logs' })).toHaveAttribute('href', '/dashboard/data/snapshots?container=logs');
    // One bar: a finished copy has none.
    expect(screen.getByRole('progressbar', { name: t('warden.snapshots.cloneProgress') })).toHaveAttribute('aria-valuenow', '60');
    expect(screen.getByText(t('warden.snapshots.cloneAnnounce', { percent: '50%' }))).toHaveAttribute('role', 'status');
  });

  it('UX-08: leaves lineage out for a caller who may not read containers', async () => {
    const client = stubClient();
    renderPage({ client, mayDo: (resource) => resource === 'Snapshot' }, MEDIA);
    await screen.findByText('nightly');
    expect(client.readLineage).not.toHaveBeenCalled();
  });

  it('UX-25, UX-28: checks the new name in the form, ties the error to the field, and says what a clone costs', async () => {
    const client = stubClient();
    renderPage({ client }, MEDIA);
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.cloneContainer') }));
    const dialog = topDialog();
    expect(await within(dialog).findByText(t('warden.snapshots.cloneCost', { size: '100 B' }))).toBeInTheDocument();
    const input = within(dialog).getByLabelText(t('warden.snapshots.cloneName'));
    fireEvent.change(input, { target: { value: 'Media Copy' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.clone') }));
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAccessibleDescription(t('warden.snapshots.cloneNameInvalid'));
    expect(input).toHaveFocus();
    expect(client.cloneContainer).not.toHaveBeenCalled();
  });

  it('UX-26: shows a failed copy that was waited for, and deletes the partial copy', async () => {
    const refusal = Object.assign(new Error('The clone failed.'), { status: 409, errorType: 'CloneFailed', context: { Clone: { ContainerName: 'wx-backend' } } });
    const client = stubClient({
      cloneSnapshot: vi.fn(async () => Promise.reject(refusal)),
      readClone: vi.fn(async (name) => ({ ContainerName: name, State: 'Failed', Error: 'no space', FailedObjects: 2, CopiedObjects: 1, TotalObjects: 3 })),
      deleteContainer: vi.fn(async () => null),
    });
    renderPage({ client }, MEDIA);
    await chooseAction('nightly', t('warden.snapshots.clone'));
    const dialog = topDialog();
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.cloneName')), { target: { value: 'media-copy' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.clone') }));
    expect(await within(dialog).findByText('no space')).toBeInTheDocument();
    expect(client.readClone).toHaveBeenCalledWith('media-copy');
    expect(within(dialog).getByRole('link', { name: t('warden.snapshots.openContainer') })).toHaveAttribute('href', '/dashboard/data/containers/media-copy');
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.deletePartial') }));
    fireEvent.click(within(topDialog()).getByRole('button', { name: t('common.delete') }));
    await waitFor(() => expect(client.deleteContainer).toHaveBeenCalledWith('media-copy', true));
    await waitFor(() => expect(screen.getByLabelText(t('warden.snapshots.cloneName'))).toHaveFocus());
  });
});

describe('UX review: schedules', () => {
  async function openAdd(client) {
    renderPage({ client }, MEDIA);
    await screen.findByText('hourly');
    fireEvent.click(screen.getByRole('button', { name: t('warden.snapshots.scheduleAdd') }));
    return topDialog();
  }

  it('UX-03: refuses to add a name the list holds, and offers to edit that schedule', async () => {
    const client = stubClient();
    const dialog = await openAdd(client);
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'hourly' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.scheduleSave') }));
    expect(within(dialog).getByRole('alert')).toHaveTextContent(t('warden.snapshots.scheduleTaken', { name: 'hourly' }));
    expect(client.putSnapshotSchedule).not.toHaveBeenCalled();

    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.scheduleEditExisting', { name: 'hourly' }) }));
    const edit = await screen.findByRole('dialog', { name: t('warden.snapshots.scheduleEditTitle', { name: 'hourly' }) });
    expect(within(edit).getByLabelText(t('warden.snapshots.keepLast'))).toHaveValue(24);
    fireEvent.click(within(edit).getByRole('button', { name: t('warden.snapshots.scheduleSave') }));
    await waitFor(() => expect(client.putSnapshotSchedule).toHaveBeenCalledWith('media', 'hourly', expect.objectContaining({ createOnly: false })));
  });

  it("UX-03: offers Edit for the node's 409 too, reading a schedule the page does not hold", async () => {
    const taken = Object.assign(new Error('exists'), { status: 409, errorType: 'Conflict' });
    const client = stubClient({
      putSnapshotSchedule: vi.fn(async () => Promise.reject(taken)),
      readSnapshotSchedule: vi.fn(async (container, name) => ({ Name: name, Cron: '@weekly', KeepWeekly: 52, Enabled: true })),
    });
    const dialog = await openAdd(client);
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'yearly' } });
    fireEvent.click(within(dialog).getByRole('button', { name: t('warden.snapshots.scheduleSave') }));
    fireEvent.click(await within(dialog).findByRole('button', { name: t('warden.snapshots.scheduleEditExisting', { name: 'yearly' }) }));
    const edit = await screen.findByRole('dialog', { name: t('warden.snapshots.scheduleEditTitle', { name: 'yearly' }) });
    expect(within(edit).getByLabelText(t('warden.snapshots.keepWeekly'))).toHaveValue(52);
  });

  it('UX-09: explains the keep rules and says what the next run would delete', async () => {
    const client = stubClient();
    const dialog = await openAdd(client);
    expect(within(dialog).getByText(t('warden.snapshots.keepHint'))).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText(t('common.name')), { target: { value: 'daily' } });
    fireEvent.change(within(dialog).getByLabelText(t('warden.snapshots.keepDaily')), { target: { value: '9' } });
    expect(await within(dialog).findByText(t('warden.snapshots.schedulePreviewResult', { kept: 9, deleted: 1, bytes: '2 KiB' }), {}, { timeout: 3000 })).toBeInTheDocument();
    expect(within(dialog).getByText('daily-old')).toBeInTheDocument();
    // The form rested once: one request, for its last state, and nothing saved.
    expect(client.previewSnapshotSchedule).toHaveBeenCalledTimes(1);
    expect(client.previewSnapshotSchedule).toHaveBeenCalledWith('media', 'daily', expect.objectContaining({ cron: '@daily', keepDaily: '9' }), { signal: expect.any(AbortSignal) });
    expect(client.putSnapshotSchedule).not.toHaveBeenCalled();
  });

  it("UX-15: shows a failed run and its reason in the Last run cell", async () => {
    const failing = { Name: 'hourly', Cron: '@hourly', Enabled: true, LastRunUtc: '2026-12-19T00:00:00Z', LastError: 'CaptureTimeout' };
    renderPage({ client: stubClient({ listSnapshotSchedules: vi.fn(async () => page([failing])) }) }, MEDIA);
    expect(await screen.findByText(t('warden.snapshots.lastRunFailed'))).toBeInTheDocument();
    expect(screen.getByText('CaptureTimeout')).toBeInTheDocument();
  });

  it("UX-21: checks a schedule's name and keep rules as the node does", () => {
    const form = { name: 'a', cron: '@daily', keepLast: '', keepHourly: '', keepDaily: '', keepWeekly: '' };
    expect(scheduleProblem(form)).toBeNull();
    expect(scheduleProblem({ ...form, name: '-a' })?.field).toBe('schedule-name');
    expect(scheduleProblem({ ...form, name: 'a'.repeat(65) })?.field).toBe('schedule-name');
    expect(scheduleProblem({ ...form, keepDaily: '0' })?.field).toBe('schedule-keepDaily');
    expect(scheduleProblem({ ...form, keepWeekly: '10001' })?.field).toBe('schedule-keepWeekly');
  });
});

describe('UX review: finding and deleting', () => {
  it('UX-30: says how much deleting a snapshot frees', async () => {
    renderPage({ client: stubClient() }, MEDIA);
    await chooseAction('nightly', t('common.delete'));
    expect(within(topDialog()).getByText(t('warden.snapshots.deleteFrees', { bytes: '10 B' }), { exact: false })).toBeInTheDocument();
  });

  it('UX-32: lists deleted containers that have snapshots, reloads the picker, and says why Roll back is off', async () => {
    const client = stubClient();
    renderPage({ client });
    expect(await screen.findByRole('option', { name: t('warden.snapshots.deletedOption', { container: 'old-logs' }) })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: t('warden.table.actionsFor', { name: 'before-delete' }) }));
    expect(await screen.findByRole('menuitem', { name: new RegExp(`^${t('warden.snapshots.rollback')}`) })).toHaveAccessibleDescription(t('warden.snapshots.goneReason'));
    const calls = client.enumerateContainers.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: t('common.refresh') }));
    await waitFor(() => expect(client.enumerateContainers.mock.calls.length).toBe(calls + 1));
  });

  it("UX-31: the container row menu leads to the container's snapshots, for a caller who may read them", async () => {
    const client = { enumerateContainers: vi.fn(async () => page([{ Id: 'wct_1', Name: 'my box' }])), statistics: vi.fn(async () => null) };
    const Where = () => {
      const location = useLocation();
      return <output>{`${location.pathname}${location.search}`}</output>;
    };
    const show = (mayDo) =>
      render(
        <MemoryRouter initialEntries={['/dashboard/data/containers']}>
          <AppContext.Provider value={{ client, notify: vi.fn(), mode: 'Durable', mayDo }}>
            <ContainersView />
            <Where />
          </AppContext.Provider>
        </MemoryRouter>,
      );
    show((resource) => resource !== 'Snapshot');
    fireEvent.click(await screen.findByRole('button', { name: t('containers.actionsFor', { name: 'my box' }) }));
    expect(screen.queryByRole('menuitem', { name: t('warden.nav.snapshots') })).not.toBeInTheDocument();
    cleanup();
    show(() => true);
    fireEvent.click(await screen.findByRole('button', { name: t('containers.actionsFor', { name: 'my box' }) }));
    fireEvent.click(await screen.findByRole('menuitem', { name: t('warden.nav.snapshots') }));
    expect(await screen.findByText('/data/snapshots?container=my%20box')).toBeInTheDocument();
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

    // UX-01: everything is asked for outright.
    await client.restoreSnapshot('media', 'snp_1', { all: true, targetContainer: 'other' });
    expect(JSON.parse(fetchMock.mock.calls[8][1].body)).toEqual({ Overwrite: true, All: true, TargetContainer: 'other' });

    // UX-04: a dry run says only that.
    await client.previewRollback('media', 'snp_1');
    expect(fetchMock.mock.calls[9][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/snapshots/snp_1/rollback');
    expect(JSON.parse(fetchMock.mock.calls[9][1].body)).toEqual({ DryRun: true });

    // UX-03 and UX-09.
    await client.putSnapshotSchedule('media', 'nightly', { cron: '@daily', createOnly: true });
    expect(JSON.parse(fetchMock.mock.calls[10][1].body)).toMatchObject({ Cron: '@daily', CreateOnly: true });
    await client.previewSnapshotSchedule('media', 'nightly', { cron: '@daily', keepLast: 3 });
    expect(fetchMock.mock.calls[11][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/snapshot-schedules/nightly/preview');
    expect(fetchMock.mock.calls[11][1].method).toBe('POST');
    expect(JSON.parse(fetchMock.mock.calls[11][1].body)).toEqual({ Cron: '@daily', KeepLast: 3, KeepHourly: null, KeepDaily: null, KeepWeekly: null, Enabled: true });
  });

  it("UX-02: reads and downloads a snapshot object's value with the session headers", async () => {
    const answer = { ok: true, status: 200, headers: { get: (name) => (name === 'Content-Type' ? 'text/plain' : null) }, arrayBuffer: async () => new TextEncoder().encode('hello').buffer, blob: async () => new Blob(['hello']) };
    const fetchMock = vi.fn(async () => answer);
    vi.stubGlobal('fetch', fetchMock);
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    const client = new WardenDataClient('http://127.0.0.1:8000', { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    const value = await client.readSnapshotValue('media', 'snp_1', 'a/b.txt', { valueType: 'String', versionId: 'v1', previewBytes: 3 });
    expect(fetchMock.mock.calls[0][0]).toBe('http://127.0.0.1:8000/v1.0/containers/media/snapshots/snp_1/object?key=a%2Fb.txt&versionId=v1');
    // The route may ignore Range; the preview is cut here and says so.
    expect(value).toMatchObject({ kind: 'string', totalBytes: 5, truncated: true });
    expect(value.bytes).toHaveLength(3);
    expect(await client.downloadSnapshotObject('media', 'snp_1', 'a/b.txt')).toBe('b.txt');
    expect(fetchMock.mock.calls[1][1].headers).toMatchObject({ Authorization: 'Bearer tok', 'x-tenant-guid': 'ten_acme' });
  });
});
