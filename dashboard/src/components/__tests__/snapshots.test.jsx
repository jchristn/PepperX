/**
 * Snapshots, clones, schedules, and lineage (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): the helpers, the client's routes and
 * bodies, and the pages: a container's Snapshots tab, one snapshot, the Lineage tab, and Data > Snapshots. Every server
 * call goes through a routed fetch mock, as in the Backups tests.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import ApiClient from '../../utils/api.js';
import {
  cloneProgress,
  isSnapshotsUnavailable,
  looksLikeCron,
  parseKeyList,
  snapshotExpiryFields,
  snapshotTone,
  containerStateOf,
  validKeep,
  validateScheduleName,
  validateSnapshotName,
} from '../../utils/snapshots.js';
import { downloadName } from '../../utils/download.js';
import { pageLabel } from '../../utils/pageTitle.js';
import SnapshotSettings from '../SnapshotSettings.jsx';
import ContainerSnapshotsView from '../../views/ContainerSnapshotsView.jsx';
import SnapshotDetailView from '../../views/SnapshotDetailView.jsx';
import ContainerLineageView from '../../views/ContainerLineageView.jsx';
import SnapshotsView from '../../views/SnapshotsView.jsx';
import ContainersView from '../../views/ContainersView.jsx';

const ENDPOINT = 'http://node:8000';

function response({ status = 200, json, text, headers = {} }) {
  const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
  const body = json !== undefined ? JSON.stringify(json) : text ?? '';
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name) => lower[name.toLowerCase()] ?? null },
    text: async () => body,
    arrayBuffer: async () => new TextEncoder().encode(body).buffer,
  };
}

function routedFetch(routes = []) {
  return vi.fn(async (url, init = {}) => {
    const method = init.method || 'GET';
    const path = String(url).replace(ENDPOINT, '');
    for (const [pattern, handler] of routes) {
      const [routeMethod, routePath] = pattern.split(' ');
      if (routeMethod === method && new RegExp(routePath).test(path)) {
        return handler({ path, init, body: typeof init.body === 'string' ? JSON.parse(init.body) : init.body });
      }
    }
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.6.0', Mode: 'Durable' } });
    if (path.startsWith('/v1.0/containers/enumerate')) return response({ json: { Objects: [{ Id: 'c1', Name: 'demo' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

function renderAt(path, routePath, element, routes = []) {
  const fetchMock = routedFetch(routes);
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

const calls = (fetchMock, method, fragment) =>
  fetchMock.mock.calls.filter(([url, init = {}]) => (init.method || 'GET') === method && String(url).includes(fragment));
const bodyOf = (call) => JSON.parse(call[1].body);

const snapshot = {
  Id: 'snp_1',
  ContainerName: 'demo',
  Name: 'before-migration',
  State: 'Ready',
  Kind: 'Manual',
  AsOfUtc: '2026-12-01T10:00:00Z',
  ObjectCount: 3,
  VersionCount: 3,
  TotalBytes: 300,
  ExclusiveBytes: 100,
  ExpiresUtc: null,
  CaptureStallMs: 4,
  CreatedUtc: '2026-12-01T10:00:00Z',
};
const list = (items) => response({ json: { Objects: items, TotalRecords: items.length, EndOfResults: true } });
const space = { ContainerName: 'demo', LiveBytes: 2048, SnapshotExclusiveBytes: 512, SharedBytes: 1024, SnapshotCount: 1 };

const rolledBack = {
  ContainerName: 'demo', SnapshotId: 'snp_1', SafetySnapshotId: 'snp_9', SafetySnapshotName: 'pre-rollback-1',
  KeysRestored: 2, KeysDeleted: 1, KeysUnchanged: 5, ExpiredSkipped: 0, Failed: 0, Succeeded: true, Warnings: [], DurationMs: 12,
};
const dryRun = {
  ...rolledBack, SafetySnapshotId: null, SafetySnapshotName: null, DryRun: true, ChangesTruncated: false,
  Changes: [{ Key: 'a', Change: 'Restore' }, { Key: 'new', Change: 'Delete' }, { Key: 'b', Change: 'Restore' }],
};
const previewed = ['POST /v1.0/containers/demo/snapshots/snp_1/rollback/preview', () => response({ json: dryRun })];
const realRollbacks = (fetchMock) => calls(fetchMock, 'POST', '/rollback').filter(([url]) => !String(url).endsWith('/preview')).map(bodyOf);
const notFound = () => response({ status: 404, json: { Error: 'NotFound', Message: "Container 'demo' was not found." } });

/** An answer that comes when the test says so. */
function held(answer) {
  let release;
  const gate = new Promise((resolve) => {
    release = () => resolve(answer);
  });
  return { handler: () => gate, release };
}

beforeEach(() => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('snapshot helpers', () => {
  it('maps states to tones and clone records to progress', () => {
    expect(snapshotTone('Ready')).toBe('success');
    expect(snapshotTone('Failed')).toBe('danger');
    expect(snapshotTone('Deleting')).toBe('warning');
    expect(snapshotTone('Capturing')).toBe('info');
    expect(cloneProgress({ State: 'Copying', PercentComplete: 40 })).toBe(0.4);
    expect(cloneProgress({ State: 'Copying', TotalObjects: 4, CopiedObjects: 1 })).toBe(0.25);
    expect(cloneProgress({ State: 'Ready' })).toBe(1);
  });

  it('checks names, cron, and keep rules as the server does', () => {
    expect(validateSnapshotName('', { optional: true })).toBeNull();
    expect(validateSnapshotName('')).toBe('snapshots.nameRequired');
    expect(validateSnapshotName('nightly-1.a_b')).toBeNull();
    expect(validateSnapshotName('-bad')).toBe('snapshots.nameInvalid');
    expect(validateSnapshotName('a'.repeat(129))).toBe('snapshots.nameInvalid');
    expect(looksLikeCron('@daily')).toBe(true);
    expect(looksLikeCron('0 */6 * * *')).toBe(true);
    expect(looksLikeCron('0 6 * *')).toBe(false);
    expect(validKeep('')).toBe(true);
    expect(validKeep('10000')).toBe(true);
    expect(validKeep('-1')).toBe(false);
    expect(validKeep('1.5')).toBe(false);
    expect(validKeep('0')).toBe(false);
    expect(validateScheduleName('a'.repeat(64))).toBeNull();
    expect(validateScheduleName('a'.repeat(65))).toBe('snapshots.scheduleNameInvalid');
    expect(validateScheduleName('')).toBe('snapshots.nameRequired');
  });

  it('turns the expiry choice into request fields', () => {
    const now = Date.parse('2026-12-20T00:00:00Z');
    expect(snapshotExpiryFields('never')).toEqual({ fields: {} });
    expect(snapshotExpiryFields('days', { retentionDays: '7' })).toEqual({ fields: { retentionDays: 7 } });
    expect(snapshotExpiryFields('days', { retentionDays: '0' }).error).toBe('snapshots.retentionInvalid');
    expect(snapshotExpiryFields('at', { expiresAt: '2026-12-19T00:00', now }).error).toBe('snapshots.expiresInvalid');
    expect(snapshotExpiryFields('at', { expiresAt: '2027-01-01T00:00:00Z', now })).toEqual({ fields: { expiresUtc: '2027-01-01T00:00:00.000Z' } });
  });

  it('splits a key list and recognizes a node without snapshots', () => {
    expect(parseKeyList('a\n\nb\r\na\n  \n c')).toEqual(['a', 'b', ' c']);
    expect(isSnapshotsUnavailable({ status: 409, errorType: 'NotSupportedInMode' })).toBe(true);
    expect(isSnapshotsUnavailable({ status: 409, errorType: 'SnapshotsDisabled' })).toBe(true);
    expect(isSnapshotsUnavailable({ status: 409, errorType: 'Conflict' })).toBe(false);
  });
});

describe('containerStateOf', () => {
  it('tells a live container from a deleted one and from another one with the same name', () => {
    const item = { ContainerId: 'c1' };
    expect(containerStateOf(item, undefined)).toBe('live');
    expect(containerStateOf(item, { exists: true, id: 'c1' })).toBe('live');
    expect(containerStateOf(item, { exists: true, id: 'c2' })).toBe('earlier');
    expect(containerStateOf(item, { exists: false })).toBe('deleted');
  });
});

describe('downloads', () => {
  it('names the file after the key', () => {
    expect(downloadName('orders/2026/001.json')).toBe('001.json');
    expect(downloadName('users:1')).toBe('users_1');
    expect(downloadName('h:1', { isEnvelope: true })).toBe('h_1.json');
    expect(downloadName({ Key: null, KeyBase64: '/w==' })).toBe('object');
  });
});

describe('ApiClient snapshot routes', () => {
  const client = () => new ApiClient(ENDPOINT);

  it('sends each route with its query and body', async () => {
    const fetchMock = routedFetch([['(GET|POST|PUT|DELETE) .*', () => response({ json: { Objects: [] } })]]);
    fetchMock.mockImplementation(async () => response({ json: { Objects: [] } }));
    vi.stubGlobal('fetch', fetchMock);
    const api = client();
    await api.listSnapshots('my c', { maxResults: 10, kind: 'Safety' });
    await api.listAllSnapshots({ container: 'demo', continuationToken: 'tok' });
    await api.createSnapshot('demo', { name: 'n', description: '', retentionDays: 3 });
    await api.rollbackSnapshot('demo', 'snp_1', { preserveCurrent: false, safetySnapshotName: 'ignored' });
    await api.restoreSnapshot('demo', 'snp_1', { keys: ['a', 'b'], targetContainer: 'other', overwrite: false });
    await api.restoreSnapshot('demo', 'snp_1', { all: true });
    await api.cloneContainer('demo', { name: 'copy', keepSnapshot: true });
    await api.putSnapshotSchedule('demo', 'nightly', { cron: '@daily', keepDaily: '7', keepLast: '', enabled: true });
    await api.previewRollback('demo', 'snp_1');
    await api.putSnapshotSchedule('demo', 'nightly', { cron: '@daily', createOnly: true });
    await api.previewSnapshotSchedule('demo', 'nightly', { cron: '@daily', keepLast: '3', enabled: true });
    await api.listSnapshotObjects('demo', 'snp_1', { prefix: 'user:', includeVersions: true });
    const urls = fetchMock.mock.calls.map(([url, init]) => `${init.method} ${String(url).replace(ENDPOINT, '')}`);
    expect(urls).toEqual([
      'GET /v1.0/containers/my%20c/snapshots?maxResults=10&kind=Safety',
      'GET /v1.0/snapshots?maxResults=100&continuationToken=tok&container=demo',
      'POST /v1.0/containers/demo/snapshots',
      'POST /v1.0/containers/demo/snapshots/snp_1/rollback',
      'POST /v1.0/containers/demo/snapshots/snp_1/restore',
      'POST /v1.0/containers/demo/snapshots/snp_1/restore',
      'POST /v1.0/containers/demo/clone',
      'PUT /v1.0/containers/demo/snapshot-schedules/nightly',
      'POST /v1.0/containers/demo/snapshots/snp_1/rollback/preview',
      'PUT /v1.0/containers/demo/snapshot-schedules/nightly',
      'POST /v1.0/containers/demo/snapshot-schedules/nightly/preview',
      'GET /v1.0/containers/demo/snapshots/snp_1/objects?maxResults=100&prefix=user%3A&includeVersions=true',
    ]);
    const bodies = fetchMock.mock.calls.filter(([, init]) => init.body).map((call) => bodyOf(call));
    expect(bodies).toEqual([
      { Name: 'n', RetentionDays: 3 },
      { PreserveCurrent: false },
      { Overwrite: false, Keys: ['a', 'b'], TargetContainer: 'other' },
      { Overwrite: true, All: true },
      { Name: 'copy', KeepSnapshot: true, Wait: false },
      { Cron: '@daily', Enabled: true, KeepDaily: 7 },
      { Cron: '@daily', Enabled: true, CreateOnly: true },
      { Cron: '@daily', Enabled: true, KeepLast: 3 },
    ]);
  });

  it('reads a snapshot object through the snapshot route, cutting a string to the preview', async () => {
    const payload = 'x'.repeat(10);
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response({ text: payload, headers: { 'Content-Type': 'text/plain', 'x-pepperx-value-type': 'String' } })),
    );
    const value = await client().readSnapshotValue('demo', 'snp_1', 'k', { valueType: 'String', previewBytes: 4 });
    expect(String(fetch.mock.calls[0][0])).toBe(`${ENDPOINT}/v1.0/containers/demo/snapshots/snp_1/object?key=k`);
    expect(value).toMatchObject({ kind: 'string', totalBytes: 10, truncated: true });
    expect(value.bytes).toHaveLength(4);
  });
});

describe('ContainerSnapshotsView', () => {
  const at = '/data/containers/demo/snapshots';
  const route = '/data/containers/:container/snapshots';
  const base = [
    ['GET /v1.0/containers/demo/snapshots\\?', () => list([snapshot])],
    ['GET /v1.0/containers/demo/snapshot-space', () => response({ json: space })],
    ['GET /v1.0/containers/demo/snapshot-schedules', () => list([])],
  ];

  it('shows the space split, the snapshots with their columns, and the container tabs', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, base);
    expect(await screen.findByText('before-migration')).toBeInTheDocument();
    expect(screen.getByText('Held only by snapshots')).toBeInTheDocument();
    expect(screen.getByText('512 B')).toBeInTheDocument();
    expect(screen.getByText('Shared with live data')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: /Exclusive bytes/ })).toBeInTheDocument();
    expect(screen.getByText('No schedules. Add one to take snapshots automatically.')).toBeInTheDocument();
    const tabs = screen.getByRole('navigation', { name: 'Pages of container demo' });
    expect(within(tabs).getByRole('link', { name: 'Snapshots' })).toHaveClass('is-active');
    expect(within(tabs).getByRole('link', { name: 'Objects' })).not.toHaveClass('is-active');
  });

  it('explains a node without snapshots instead of failing', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo/snapshots\\?', () => response({ status: 409, json: { Error: 'NotSupportedInMode', Message: 'no database' } })],
    ]);
    expect(await screen.findByText('Snapshots are not available on this controller')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Take snapshot' })).toBeNull();
  });

  it('takes a snapshot with a retention in days', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['POST /v1.0/containers/demo/snapshots', () => response({ status: 201, json: { ...snapshot, Id: 'snp_2', Name: 'pre' } })],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Take snapshot' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'pre' } });
    fireEvent.click(within(dialog).getByLabelText('After days'));
    fireEvent.change(within(dialog).getByLabelText('Retention (days)'), { target: { value: '0' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Take snapshot' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('from 1 to 36500');
    fireEvent.change(within(dialog).getByLabelText('Retention (days)'), { target: { value: '14' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Take snapshot' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/snapshots')).toHaveLength(1));
    expect(bodyOf(calls(fetchMock, 'POST', '/snapshots')[0])).toEqual({ Name: 'pre', RetentionDays: 14 });
    expect(await screen.findByText('Snapshot pre of demo taken.')).toBeInTheDocument();
  });

  it('rolls back with a safety snapshot by default, and asks for the name without one', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      previewed,
      ['POST /v1.0/containers/demo/snapshots/snp_1/rollback$', () => response({ json: rolledBack })],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for snapshot before-migration' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Roll back' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('A safety snapshot of the container as it is now is taken first');
    const safety = within(dialog).getByLabelText('Take a safety snapshot of the container first');
    expect(safety).toBeChecked();
    const button = within(dialog).getByRole('button', { name: 'Roll back' });

    fireEvent.click(safety);
    expect(dialog).toHaveTextContent('cannot be undone');
    expect(button).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Type demo to confirm'), { target: { value: 'demo' } });
    expect(button).toBeEnabled();
    fireEvent.click(safety);
    expect(button).toBeEnabled();

    fireEvent.click(button);
    expect(await within(dialog).findByText('Rollback result')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'pre-rollback-1' })).toHaveAttribute('href', '/data/containers/demo/snapshots/snp_9');
    expect(realRollbacks(fetchMock)).toEqual([{ PreserveCurrent: true }]);
  });

  it('restores everything with All set, as the server requires', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      [
        'POST /v1.0/containers/demo/snapshots/snp_1/restore',
        () => response({ json: { SnapshotId: 'snp_1', TargetContainer: 'demo', KeysRestored: 3, BytesRestored: 30, NotFound: 0, Skipped: 0, ExpiredSkipped: 0, Failed: 0, Succeeded: true, Warnings: [], DurationMs: 5 } }),
      ],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for snapshot before-migration' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Restore' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    expect(await within(dialog).findByText('Restore result')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/restore')[0])).toEqual({ Overwrite: true, All: true });
  });

  it('restores a prefix into another container without overwriting', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      [
        'POST /v1.0/containers/demo/snapshots/snp_1/restore',
        () => response({ json: { SnapshotId: 'snp_1', TargetContainer: 'copy', KeysRestored: 2, BytesRestored: 20, NotFound: 0, Skipped: 1, ExpiredSkipped: 0, Failed: 0, Warnings: [], DurationMs: 5 } }),
      ],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for snapshot before-migration' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Restore' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('button', { name: 'Restore' })).toHaveClass('button-danger');
    fireEvent.click(within(dialog).getByLabelText('Prefix'));
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Prefix' }), { target: { value: 'user:' } });
    fireEvent.change(within(dialog).getByLabelText('Target container'), { target: { value: 'copy' } });
    fireEvent.click(within(dialog).getByLabelText('Overwrite keys that exist in the target'));
    expect(within(dialog).getByRole('button', { name: 'Restore' })).toHaveClass('button-primary');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    expect(await within(dialog).findByText('Restore result')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/restore')[0])).toEqual({ Overwrite: false, Prefix: 'user:', TargetContainer: 'copy' });
  });

  it('clones the live container and follows the copy until it is ready', async () => {
    let reads = 0;
    const clone = { ContainerName: 'demo-copy', SourceContainerName: 'demo', SourceSnapshotId: 'snp_i', State: 'Copying', TotalObjects: 4, CopiedObjects: 0, CopiedBytes: 0, FailedObjects: 0 };
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['POST /v1.0/containers/demo/clone', () => response({ status: 202, json: clone })],
      [
        'GET /v1.0/containers/demo-copy/clone',
        () => {
          reads += 1;
          return response({ json: { ...clone, State: 'Ready', CopiedObjects: 4, CopiedBytes: 40, PercentComplete: 100 } });
        },
      ],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Clone container' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Clone' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Enter a name for the new container.');
    fireEvent.change(within(dialog).getByLabelText('New container name'), { target: { value: 'demo-copy' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Clone' }));
    expect(await within(dialog).findByRole('progressbar', { name: 'Copy progress' })).toBeInTheDocument();
    await waitFor(() => expect(reads).toBeGreaterThan(0), { timeout: 3000 });
    expect(await screen.findByText('Clone demo-copy is ready.')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/clone')[0])).toEqual({ Name: 'demo-copy', KeepSnapshot: false, Wait: false });
  });

  it('adds a schedule with cron and keep rules, and deletes one after confirmation', async () => {
    const schedule = { Id: 'sch_1', Name: 'nightly', Cron: '@daily', KeepDaily: 7, Enabled: true, NextRunUtc: '2026-12-21T00:00:00Z' };
    let schedules = [];
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      [
        'PUT /v1.0/containers/demo/snapshot-schedules/nightly',
        () => {
          schedules = [schedule];
          return response({ json: schedule });
        },
      ],
      ['DELETE /v1.0/containers/demo/snapshot-schedules/nightly', () => response({ status: 204 })],
      ['GET /v1.0/containers/demo/snapshot-schedules', () => list(schedules)],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Add schedule' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'nightly' } });
    fireEvent.change(within(dialog).getByLabelText('Cron'), { target: { value: 'not cron' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Enter five cron fields');
    fireEvent.change(within(dialog).getByLabelText('Cron'), { target: { value: '@daily' } });
    fireEvent.change(within(dialog).getByLabelText('One per week (weeks)'), { target: { value: '4' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/snapshot-schedules/nightly')).toHaveLength(1));
    expect(bodyOf(calls(fetchMock, 'PUT', '/snapshot-schedules/nightly')[0])).toEqual({ Cron: '@daily', Enabled: true, KeepDaily: 7, KeepWeekly: 4, CreateOnly: true });

    const row = (await screen.findByText('nightly')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions for schedule nightly' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('dialog');
    expect(confirm).toHaveTextContent('Delete schedule nightly?');
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/snapshot-schedules/nightly')).toHaveLength(1));
    // UXV-32: the row that had the focus is gone.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Schedules', level: 2 })).toHaveFocus());
  });

  it('deletes a snapshot after confirmation', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['DELETE /v1.0/containers/demo/snapshots/snp_1', () => response({ status: 204 })],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for snapshot before-migration' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent(/Delete snapshot before-migration of demo, taken .+\?/);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/snapshots/snp_1')).toHaveLength(1));
  });
});

describe('SnapshotDetailView', () => {
  const at = '/data/containers/demo/snapshots/snp_1';
  const route = '/data/containers/:container/snapshots/:snapshot';
  const records = [
    { Key: 'user:1', ValueType: 'String', SizeBytes: 5, CreatedUtc: '2026-12-01T09:00:00Z', VersionId: 'null' },
    { Key: 'h:1', ValueType: 'Hash', SizeBytes: 12, CreatedUtc: '2026-12-01T09:00:00Z', VersionId: 'null', MemberCount: 1 },
  ];

  it('lists the objects, opens one through the snapshot route, and restores the selected keys', async () => {
    const { fetchMock } = renderAt(at, route, <SnapshotDetailView />, [
      ['GET /v1.0/containers/demo/snapshots/snp_1/objects', () => list(records)],
      ['GET /v1.0/containers/demo/snapshots/snp_1/object\\?', () => response({ text: 'hello', headers: { 'Content-Type': 'text/plain', 'x-pepperx-value-type': 'String' } })],
      ['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ json: snapshot })],
      [
        'POST /v1.0/containers/demo/snapshots/snp_1/restore',
        () => response({ json: { SnapshotId: 'snp_1', TargetContainer: 'demo', KeysRestored: 1, BytesRestored: 5, NotFound: 0, Skipped: 0, ExpiredSkipped: 0, Failed: 0, Warnings: [], DurationMs: 3 } }),
      ],
    ]);
    expect(await screen.findByRole('heading', { name: 'Snapshot before-migration' })).toBeInTheDocument();
    expect(await screen.findByText('user:1')).toBeInTheDocument();

    fireEvent.click(screen.getByText('user:1'));
    const viewer = await screen.findByRole('dialog');
    expect(await within(viewer).findByText('hello')).toBeInTheDocument();
    expect(calls(fetchMock, 'GET', '/snapshots/snp_1/object?key=user%3A1').length).toBeGreaterThan(0);
    expect(calls(fetchMock, 'GET', '/v1.0/containers/demo/object?')).toHaveLength(0);
    fireEvent.keyDown(viewer, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    const row = screen.getByText('user:1').closest('tr');
    fireEvent.click(within(row).getByRole('checkbox'));
    fireEvent.click(await screen.findByRole('button', { name: 'Restore 1 key' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('textbox', { name: 'Keys' })).toHaveValue('user:1');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    expect(await within(dialog).findByText('Restore result')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/restore')[0])).toEqual({ Overwrite: true, Keys: ['user:1'] });
  });

  it('says so when the snapshot does not exist', async () => {
    renderAt(at, route, <SnapshotDetailView />, [
      ['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ status: 404, json: { Error: 'SnapshotNotFound', Message: 'gone' } })],
    ]);
    expect(await screen.findByText('Snapshot not found')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to snapshots' })).toHaveAttribute('href', '/data/containers/demo/snapshots');
  });
});

describe('ContainerLineageView', () => {
  it('shows what the container was cloned from and the clones made from it', async () => {
    renderAt('/data/containers/demo/lineage', '/data/containers/:container/lineage', <ContainerLineageView />, [
      [
        'GET /v1.0/containers/demo/lineage',
        () =>
          response({
            json: {
              ContainerName: 'demo',
              ClonedFrom: { ContainerName: 'demo', SourceContainerName: 'prod', SourceSnapshotId: 'snp_p', SourceSnapshotName: 'weekly', State: 'Ready', TotalObjects: 2, CopiedObjects: 2, CopiedBytes: 20, FailedObjects: 0, CreatedUtc: '2026-12-01T00:00:00Z' },
              Clones: [{ ContainerName: 'demo-test', SourceContainerName: 'demo', SourceSnapshotId: 'snp_i', SourceSnapshotName: 'implicit', ImplicitSnapshot: true, State: 'Ready', TotalObjects: 3, CopiedObjects: 3, CopiedBytes: 30, CreatedUtc: '2026-12-02T00:00:00Z' }],
            },
          }),
      ],
    ]);
    expect(await screen.findByRole('link', { name: 'prod' })).toHaveAttribute('href', '/data/containers/prod');
    expect(screen.getByRole('link', { name: 'weekly' })).toHaveAttribute('href', '/data/containers/prod/snapshots/snp_p');
    expect(screen.getByText('demo-test')).toBeInTheDocument();
    expect(screen.getByText('The live container')).toBeInTheDocument();
  });

  it('says a container made directly is not a clone', async () => {
    renderAt('/data/containers/demo/lineage', '/data/containers/:container/lineage', <ContainerLineageView />, [
      ['GET /v1.0/containers/demo/lineage', () => response({ json: { ContainerName: 'demo', ClonedFrom: null, Clones: [] } })],
    ]);
    expect(await screen.findByText('Not a clone')).toBeInTheDocument();
    expect(screen.getByText('No clones have been made from this container.')).toBeInTheDocument();
  });
});

describe('SnapshotsView', () => {
  it('shows the ContainerSnapshots statistics and deletes a snapshot by its identifier', async () => {
    const { fetchMock } = renderAt('/data/snapshots', '/data/snapshots', <SnapshotsView />, [
      ['GET /v1.0/snapshots\\?', () => list([snapshot])],
      ['DELETE /v1.0/snapshots/snp_1', () => response({ status: 204 })],
      [
        'GET /v1.0/admin/stats',
        () => response({ json: { ContainerSnapshots: { Applicable: true, SnapshotCount: 5, ReadySnapshots: 4, ExclusiveBytes: 1024, ReferencedExtents: 9, ClonesCopying: 1, EnabledSchedules: 2 } } }),
      ],
    ]);
    expect(await screen.findByText('before-migration')).toBeInTheDocument();
    expect(await screen.findByText('4 ready')).toBeInTheDocument();
    expect(screen.getByText('2 schedules enabled')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'demo' })).toHaveAttribute('href', '/data/containers/demo/snapshots');
    fireEvent.click(screen.getByRole('button', { name: 'Actions for snapshot before-migration' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/v1.0/snapshots/snp_1')).toHaveLength(1));
  });

  it('hides the statistics where snapshots do not apply', async () => {
    renderAt('/data/snapshots', '/data/snapshots', <SnapshotsView />, [
      ['GET /v1.0/snapshots\\?', () => list([])],
      ['GET /v1.0/admin/stats', () => response({ json: { ContainerSnapshots: { Applicable: false } } })],
    ]);
    expect(await screen.findByText('No snapshots yet. Take one from here or from a container\'s Snapshots tab.')).toBeInTheDocument();
    expect(screen.queryByText('Clones copying')).toBeNull();
  });
});

/** The UX review of the snapshot pages (`design/snapshots/UX.md`); each test names its finding. */
describe('snapshot UX findings', () => {
  const at = '/data/containers/demo/snapshots';
  const route = '/data/containers/:container/snapshots';
  const detailAt = '/data/containers/demo/snapshots/snp_1';
  const detailRoute = '/data/containers/:container/snapshots/:snapshot';
  const nightly = { Id: 'sch_1', Name: 'nightly', Cron: '0 2 * * *', KeepDaily: 365, Enabled: true, NextRunUtc: '2026-12-21T02:00:00Z' };
  const base = [
    ['GET /v1.0/containers/demo/snapshots\\?', () => list([snapshot])],
    ['GET /v1.0/containers/demo/snapshot-space', () => response({ json: space })],
    ['GET /v1.0/containers/demo/snapshot-schedules', () => list([nightly])],
  ];

  const openMenu = async (item, action) => {
    fireEvent.click(await screen.findByRole('button', { name: `Actions for ${item}` }));
    if (action) fireEvent.click(screen.getByRole('menuitem', { name: action }));
  };
  const openRollback = async () => {
    await openMenu('snapshot before-migration', 'Roll back');
    return screen.findByRole('dialog');
  };
  const openAddSchedule = async () => {
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: 'Add schedule' }));
    return screen.findByRole('dialog');
  };

  it('UX-03: refuses to add a schedule whose name is in the list, and offers to edit it', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, base);
    const dialog = await openAddSchedule();
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'nightly' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('There is already a schedule named nightly.');
    expect(within(dialog).getByLabelText('Name')).toHaveAttribute('aria-invalid', 'true');
    expect(within(dialog).getByLabelText('Name')).toHaveFocus();
    expect(calls(fetchMock, 'PUT', '/snapshot-schedules')).toHaveLength(0);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Edit nightly' }));
    expect(await within(dialog).findByText('Edit schedule nightly')).toBeInTheDocument();
    expect(within(dialog).getByLabelText('One per day (days)')).toHaveValue(365);
  });

  it('UX-03: adds with CreateOnly, so a schedule the list does not know is not replaced either', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['PUT /v1.0/containers/demo/snapshot-schedules/hourly', () => response({ status: 409, json: { Error: 'Conflict', Message: 'exists' } })],
      ['GET /v1.0/containers/demo/snapshot-schedules/hourly', () => response({ json: { ...nightly, Name: 'hourly', KeepDaily: null, KeepHourly: 48 } })],
      ...base,
    ]);
    const dialog = await openAddSchedule();
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'hourly' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Edit hourly' }));
    expect(bodyOf(calls(fetchMock, 'PUT', '/snapshot-schedules/hourly')[0]).CreateOnly).toBe(true);
    await waitFor(() => expect(within(dialog).getByLabelText('One per hour (hours)')).toHaveValue(48));

    // Editing may replace: that is what it is for.
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/snapshot-schedules/hourly')).toHaveLength(2));
    expect(bodyOf(calls(fetchMock, 'PUT', '/snapshot-schedules/hourly')[1])).not.toHaveProperty('CreateOnly');
  });

  it('UX-04: says what a rollback would change before it is confirmed', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['POST /v1.0/containers/demo/snapshots/snp_1/rollback/preview', () => response({ json: { ...dryRun, ChangesTruncated: true } })],
      ...base,
    ]);
    const dialog = await openRollback();
    expect(await within(dialog).findByText("2 keys get the snapshot's value")).toBeInTheDocument();
    expect(within(dialog).getByText('1 key is deleted')).toBeInTheDocument();
    expect(within(dialog).getByText('5 keys do not change')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('An estimate');
    expect(dialog).toHaveTextContent('Only the first 3 keys are listed.');
    // Deletions come first.
    expect(within(dialog).getAllByRole('row', { hidden: true })[1]).toHaveTextContent('newDeleted');
    expect(realRollbacks(fetchMock)).toHaveLength(0);
    expect(calls(fetchMock, 'POST', '/rollback')).toHaveLength(1);
  });

  it('UX-04: lets a rollback go on when the forecast fails, and says so', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['POST /v1.0/containers/demo/snapshots/snp_1/rollback', () => response({ status: 500, json: { Error: 'InternalError', Message: 'boom' } })],
      ...base,
    ]);
    const dialog = await openRollback();
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('What would change could not be worked out: boom');
    expect(within(dialog).getByRole('button', { name: 'Roll back' })).toBeEnabled();
  });

  it('UX-04: compares a snapshot with the live container', async () => {
    const { fetchMock } = renderAt(detailAt, detailRoute, <SnapshotDetailView />, [
      ['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ json: snapshot })],
      previewed,
    ]);
    fireEvent.click(await screen.findByRole('button', { name: 'Compare with live' }));
    const dialog = await screen.findByRole('dialog', { name: 'before-migration compared with demo' });
    expect(await within(dialog).findByText('2 keys differ or are missing in the live container')).toBeInTheDocument();
    expect(within(dialog).getByText('1 key is only in the live container')).toBeInTheDocument();
    expect(within(dialog).getByText('new').closest('tr')).toHaveTextContent('Only in live');
    expect(calls(fetchMock, 'POST', '/rollback/preview')).toHaveLength(1);
    expect(realRollbacks(fetchMock)).toHaveLength(0);
  });

  it('UX-05: shows the name to type in its own letter case', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, base);
    const dialog = await openRollback();
    fireEvent.click(within(dialog).getByLabelText('Take a safety snapshot of the container first'));
    expect(within(dialog).getByText('Type demo to confirm')).toHaveClass('as-typed');
  });

  it('UX-06, UX-23: says that a rollback worked only in part, and undoes it from the result', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      previewed,
      ['POST /v1.0/containers/demo/snapshots/snp_9/rollback/preview', () => response({ json: dryRun })],
      [
        'POST /v1.0/containers/demo/snapshots/snp_1/rollback$',
        () => response({ json: { ...rolledBack, Failed: 6, Succeeded: false, Warnings: ["key 'x' failed"] } }),
      ],
      ['POST /v1.0/containers/demo/snapshots/snp_9/rollback$', () => response({ json: { ...rolledBack, SnapshotId: 'snp_9' } })],
      ['GET /v1.0/containers/demo/snapshots/snp_9$', () => response({ json: { ...snapshot, Id: 'snp_9', Name: 'pre-rollback-1', Kind: 'Safety' } })],
      ...base,
    ]);
    const dialog = await openRollback();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Roll back' }));
    const heading = await within(dialog).findByRole('heading', { name: 'Rolled back in part' });
    expect(heading).toHaveFocus();
    expect(within(dialog).getByRole('alert')).toHaveTextContent('demo was only partly rolled back: 6 keys failed.');
    expect(screen.queryByText('demo rolled back to before-migration.')).toBeNull();
    expect(within(dialog).getByRole('button', { name: 'Roll back again' })).toBeInTheDocument();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo this rollback' }));
    expect(await within(dialog).findByText('Roll back to pre-rollback-1')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByLabelText('Take a safety snapshot of the container first')).toHaveFocus());
    fireEvent.click(within(dialog).getByRole('button', { name: 'Roll back' }));
    expect(await screen.findByText('demo rolled back to pre-rollback-1.')).toBeInTheDocument();
    expect(realRollbacks(fetchMock)).toHaveLength(2);
  });

  it('UX-09: says what the next run of a schedule keeps, deletes, and frees', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      [
        'POST /v1.0/containers/demo/snapshot-schedules/nightly/preview',
        ({ body }) => response({ json: body.KeepDaily === 9 ? { Kept: 9, Deleted: 3, FreedBytes: 2048, Snapshots: [{ ...snapshot, Id: 'snp_o', Name: 'nightly-old' }] } : { Kept: 12, Deleted: 0, FreedBytes: 0, Snapshots: [] } }),
      ],
      ...base,
    ]);
    await openMenu('schedule nightly', 'Edit');
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText(/Keeps 12 and deletes none/)).toBeInTheDocument();
    expect(dialog).toHaveTextContent('A snapshot that any rule keeps is kept');
    fireEvent.change(within(dialog).getByLabelText('One per day (days)'), { target: { value: '9' } });
    expect(await within(dialog).findByText(/Keeps 9 and deletes 3, which frees at least 2 KiB/)).toBeInTheDocument();
    expect(within(dialog).getByText('nightly-old')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/preview')[0])).toEqual({ Cron: '0 2 * * *', Enabled: true, KeepDaily: 365 });
    expect(calls(fetchMock, 'PUT', '/snapshot-schedules')).toHaveLength(0);
  });

  it('UX-10: refuses 0 in a keep rule, at the field', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, base);
    const dialog = await openAddSchedule();
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'weekly' } });
    const field = within(dialog).getByLabelText('Newest (snapshots)');
    expect(field).toHaveAttribute('min', '1');
    fireEvent.change(field, { target: { value: '0' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    const alert = await within(dialog).findByRole('alert');
    expect(alert).toHaveTextContent('Use a whole number from 1 to 10000, or leave the field empty.');
    expect(field).toHaveAttribute('aria-describedby', alert.id);
    expect(calls(fetchMock, 'PUT', '/snapshot-schedules')).toHaveLength(0);
  });

  it('UX-13: offers only what a deleted container still allows', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo$', notFound],
      ['GET /v1.0/containers/demo/snapshots\\?', () => list([snapshot])],
      ['GET /v1.0/containers/demo/snapshot-(space|schedules)', notFound],
      ['POST /v1.0/containers/demo/snapshots/snp_1/restore', () => response({ json: { TargetContainer: 'other', KeysRestored: 3, Failed: 0, Succeeded: true, Warnings: [] } })],
    ]);
    expect(await screen.findByText('Deleted')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Take snapshot' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Clone container' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Add schedule' })).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();

    await openMenu('snapshot before-migration');
    const rollback = screen.getByRole('menuitem', { name: /Roll back/ });
    expect(rollback).toHaveAttribute('aria-disabled', 'true');
    expect(rollback).toHaveAccessibleDescription(/demo has been deleted/);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Restore' }));

    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Enter the container to restore into.');
    fireEvent.change(within(dialog).getByLabelText('Target container'), { target: { value: 'other' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    expect(await within(dialog).findByText('Restore result')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'POST', '/restore')[0])).toEqual({ Overwrite: true, All: true, TargetContainer: 'other' });
  });

  it('UX-13: marks deleted containers in the list of all snapshots, and turns Roll back off on the snapshot page', async () => {
    const { unmount } = renderAt('/data/snapshots', '/data/snapshots', <SnapshotsView />, [
      ['GET /v1.0/containers/demo$', notFound],
      ['GET /v1.0/snapshots\\?', () => list([snapshot])],
    ]);
    expect((await screen.findByText('Deleted')).closest('td')).toHaveTextContent('demo');
    unmount();

    renderAt(detailAt, detailRoute, <SnapshotDetailView />, [
      ['GET /v1.0/containers/demo$', () => response({ json: { Id: 'c2', Name: 'demo' } })],
      ['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ json: { ...snapshot, ContainerId: 'c1' } })],
    ]);
    expect(await screen.findByText('Earlier container')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Roll back' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Compare with live' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Restore' })).toBeEnabled();
  });

  it('UX-14: has the snapshot settings on the Settings page, and leads there when snapshots are off', async () => {
    const block = { Enabled: false, MaxPerContainer: 256, MaxCaptureStallMs: 200, CaptureAttempts: 3, CloneCopyBatchSize: 500, ExclusiveBytesIntervalSeconds: 3600, StaleJobSeconds: 900 };
    const { fetchMock, unmount } = renderAt('/s', '/s', <SnapshotSettings settings={{ Snapshots: block }} />, [
      ['PUT /v1.0/admin/settings', () => response({ json: { AppliedLive: ['Snapshots.Enabled', 'Snapshots.MaxPerContainer'], RestartRequired: [] } })],
    ]);
    const enabled = await screen.findByRole('checkbox', { name: 'Allow snapshots' });
    expect(enabled).not.toBeChecked();
    fireEvent.click(enabled);
    fireEvent.change(screen.getByRole('spinbutton', { name: /Snapshots per container/ }), { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Must be at least 1.')).toBeInTheDocument();
    fireEvent.change(screen.getByRole('spinbutton', { name: /Snapshots per container/ }), { target: { value: '50' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/admin/settings')).toHaveLength(1));
    expect(bodyOf(calls(fetchMock, 'PUT', '/admin/settings')[0])).toEqual({ SnapshotsEnabled: true, SnapshotsMaxPerContainer: 50 });
    unmount();

    renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo/snapshots\\?', () => response({ status: 409, json: { Error: 'SnapshotsDisabled', Message: 'off' } })],
    ]);
    expect(await screen.findByRole('link', { name: 'Open settings' })).toHaveAttribute('href', '/node/settings');
  });

  it('UX-15: says in the row that the last run of a schedule failed, and why', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo/snapshot-schedules', () => list([{ ...nightly, LastRunUtc: '2026-12-20T02:00:00Z', LastError: 'The limit of 256 snapshots is reached.' }])],
      ...base,
    ]);
    expect(await screen.findByText('Last run failed: The limit of 256 snapshots is reached.')).toBeVisible();
  });

  it('UX-16: cannot be closed while a rollback runs', async () => {
    const answer = held(response({ json: rolledBack }));
    renderAt(at, route, <ContainerSnapshotsView />, [
      previewed,
      ['POST /v1.0/containers/demo/snapshots/snp_1/rollback$', () => answer.handler()],
      ...base,
    ]);
    const dialog = await openRollback();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Roll back' }));
    expect(await within(dialog).findByRole('button', { name: 'Rolling back' })).toBeInTheDocument();
    fireEvent.keyDown(dialog, { key: 'Escape' });
    fireEvent.click(document.querySelector('.modal-backdrop'));
    expect(within(dialog).getByRole('button', { name: 'Close' })).toBeDisabled();
    expect(screen.getByRole('dialog')).toBe(dialog);
    answer.release();
    expect(await within(dialog).findByRole('link', { name: 'pre-rollback-1' })).toBeInTheDocument();
    fireEvent.keyDown(dialog, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('UX-17: finds a container on the server, and takes a name the list does not hold', async () => {
    const { fetchMock } = renderAt('/data/snapshots', '/data/snapshots', <SnapshotsView />, [
      [
        'POST /v1.0/containers/enumerate',
        ({ body }) => response({ json: body.Prefix ? { Objects: [{ Id: 'c9', Name: 'orders-900' }], TotalRecords: 1 } : { Objects: [{ Id: 'c1', Name: 'demo' }], TotalRecords: 900 } }),
      ],
      ['GET /v1.0/snapshots\\?', () => list([snapshot])],
      ['POST /v1.0/containers/orders-900/snapshots', () => response({ status: 201, json: { ...snapshot, Name: 'n', ContainerName: 'orders-900' } })],
    ]);
    expect(await screen.findByText('The list shows the first 1 of 900. Type more of the name to narrow it.')).toBeInTheDocument();
    const filter = screen.getByRole('combobox', { name: 'Container' });
    fireEvent.change(filter, { target: { value: 'gone' } });
    expect(calls(fetchMock, 'GET', 'container=gone')).toHaveLength(0);
    fireEvent.keyDown(filter, { key: 'Enter' });
    await waitFor(() => expect(calls(fetchMock, 'GET', 'container=gone')).toHaveLength(1));

    fireEvent.click(screen.getByRole('button', { name: 'Take snapshot' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Container'), { target: { value: 'orders-9' } });
    await waitFor(() => expect(dialog.querySelector('datalist option[value="orders-900"]')).not.toBeNull());
    expect(calls(fetchMock, 'POST', '/containers/enumerate').map(bodyOf).some((body) => body.Prefix === 'orders-9')).toBe(true);
    fireEvent.change(within(dialog).getByLabelText('Container'), { target: { value: 'orders-900' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Take snapshot' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/containers/orders-900/snapshots')).toHaveLength(1));
  });

  it('UX-19: does not say that there are none when they could not be loaded', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo/snapshots\\?', () => response({ status: 403, json: { Error: 'AccessDenied', Message: 'no' } })],
      ...base,
    ]);
    expect(await screen.findByText('Snapshots could not be loaded.')).toBeInTheDocument();
    expect(screen.queryByText(/No snapshots of this container yet/)).toBeNull();
  });

  it('UX-25, UX-26, UX-28: checks the name, says what a clone costs, and cleans up after a failed copy', async () => {
    const failed = { ContainerName: 'demo-copy', SourceContainerName: 'demo', State: 'Failed', TotalObjects: 4, CopiedObjects: 1, CopiedBytes: 10, FailedObjects: 3, Error: 'disk full' };
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo$', () => response({ json: { Id: 'c1', Name: 'demo', TotalBytes: 4096 } })],
      ['POST /v1.0/containers/demo/clone', () => response({ status: 409, json: { Error: 'CloneFailed', Message: 'failed', Context: { Clone: failed } } })],
      ['DELETE /v1.0/containers/demo-copy', () => response({ status: 204 })],
      ...base,
    ]);
    await screen.findByText('before-migration');
    const cloneButton = screen.getByRole('button', { name: 'Clone container' });
    cloneButton.focus();
    fireEvent.click(cloneButton);
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText(/at least as much space again: 4 KiB/)).toBeInTheDocument();
    const name = within(dialog).getByLabelText('New container name');
    fireEvent.change(name, { target: { value: 'Demo_Copy' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Clone' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('lowercase letters');
    expect(calls(fetchMock, 'POST', '/clone')).toHaveLength(0);

    fireEvent.change(name, { target: { value: 'demo-copy' } });
    fireEvent.click(within(dialog).getByLabelText('Wait for the copy to finish'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Clone' }));
    expect(await within(dialog).findByRole('heading', { name: 'The copy failed' })).toHaveFocus();
    expect(within(dialog).getByRole('link', { name: 'Open container' })).toHaveAttribute('href', '/data/containers/demo-copy');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete partial copy' }));
    const confirm = await screen.findByRole('dialog', { name: 'Delete partial copy' });
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('Partial copy demo-copy deleted.')).toBeInTheDocument();
    expect(calls(fetchMock, 'DELETE', '/containers/demo-copy?force=true')).toHaveLength(1);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    // UXV-19: back where the dialog was opened.
    expect(cloneButton).toHaveFocus();

    // UXV-29: opened again after a result, the form has the focus and gives it back.
    fireEvent.click(cloneButton);
    const again = await screen.findByRole('dialog');
    expect(within(again).getByLabelText('New container name')).toHaveFocus();
    fireEvent.keyDown(again, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(cloneButton).toHaveFocus();
  });

  it('UX-27: shows a finished clone without a progress bar, and a source that is gone without a link', async () => {
    renderAt('/data/containers/demo/lineage', '/data/containers/:container/lineage', <ContainerLineageView />, [
      ['GET /v1.0/containers/prod(/|$)', notFound],
      [
        'GET /v1.0/containers/demo/lineage',
        () =>
          response({
            json: { ContainerName: 'demo', ClonedFrom: { ContainerName: 'demo', SourceContainerName: 'prod', SourceSnapshotId: 'snp_p', SourceSnapshotName: 'weekly', State: 'Ready', TotalObjects: 2, CopiedObjects: 2, CopiedBytes: 20 }, Clones: [] },
          }),
      ],
    ]);
    await waitFor(() => expect(screen.getAllByText('Deleted')).toHaveLength(2));
    expect(screen.queryByRole('link', { name: 'prod' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'weekly' })).toBeNull();
    expect(screen.queryByRole('progressbar')).toBeNull();
  });

  it('takes a snapshot of a container and clones it from the menu of the containers list', async () => {
    const { fetchMock } = renderAt('/data/containers', '/data/containers', <ContainersView />, [
      ['POST /v1.0/containers/demo/snapshots$', () => response({ status: 201, json: { ...snapshot, Name: 'from-menu' } })],
      ['POST /v1.0/containers/demo/clone$', () => response({ status: 201, json: { ContainerName: 'demo-copy', SourceContainerName: 'demo', State: 'Ready', TotalObjects: 1, CopiedObjects: 1, CopiedBytes: 1 } })],
      ['GET /v1.0/containers/demo$', () => response({ json: { Id: 'c1', Name: 'demo', TotalBytes: 4096 } })],
      ['POST /v1.0/containers/enumerate', () => list([{ Id: 'c1', Name: 'demo', ObjectCount: 1, TotalBytes: 4096 }])],
      ['GET /v1.0/containers(\\?|$)', () => list([{ Id: 'c1', Name: 'demo', ObjectCount: 1, TotalBytes: 4096 }])],
    ]);
    const choose = async (action) => {
      fireEvent.click(await screen.findByRole('button', { name: i18n.t('containers.actionsFor', { name: 'demo' }) }));
      fireEvent.click(screen.getByRole('menuitem', { name: action }));
      return screen.findByRole('dialog');
    };
    const take = await choose('Create snapshot');
    fireEvent.change(within(take).getByLabelText('Name'), { target: { value: 'from-menu' } });
    fireEvent.click(within(take).getByRole('button', { name: 'Take snapshot' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/containers/demo/snapshots')).toHaveLength(1));
    expect(bodyOf(calls(fetchMock, 'POST', '/containers/demo/snapshots')[0])).toMatchObject({ Name: 'from-menu' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    const clone = await choose('Create clone');
    fireEvent.change(within(clone).getByLabelText('New container name'), { target: { value: 'demo-copy' } });
    fireEvent.click(within(clone).getByRole('button', { name: 'Clone' }));
    await waitFor(() => expect(bodyOf(calls(fetchMock, 'POST', '/containers/demo/clone')[0])).toMatchObject({ Name: 'demo-copy' }));
  });

  it('UX-29: turns a schedule off with the rest of it unchanged', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['PUT /v1.0/containers/demo/snapshot-schedules/nightly', () => response({ json: { ...nightly, Enabled: false } })],
      ['GET /v1.0/containers/demo/snapshot-schedules/nightly', () => response({ json: { ...nightly, KeepWeekly: 8 } })],
      ...base,
    ]);
    await openMenu('schedule nightly', 'Turn off');
    expect(await screen.findByText('Schedule nightly is off.')).toBeInTheDocument();
    expect(bodyOf(calls(fetchMock, 'PUT', '/snapshot-schedules/nightly')[0])).toEqual({ Cron: '0 2 * * *', Enabled: false, KeepDaily: 365, KeepWeekly: 8 });
  });

  it('UX-30: says how much a delete frees', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, base);
    await openMenu('snapshot before-migration', 'Delete');
    expect(await screen.findByRole('dialog')).toHaveTextContent('Frees about 100 B.');
  });

  it('UX-24, UX-36: names the object in its menu and checkbox, and saves it under its key', async () => {
    const saved = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click() {
      saved.push(this.download);
    });
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    renderAt(detailAt, detailRoute, <SnapshotDetailView />, [
      ['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ json: snapshot })],
      ['GET /v1.0/containers/demo/snapshots/snp_1/objects', () => list([{ Key: 'orders/1.json', ValueType: 'String', SizeBytes: 5 }])],
      ['GET /v1.0/containers/demo/snapshots/snp_1/object\\?', () => ({ ...response({ text: '{}' }), blob: async () => new Blob(['{}']) })],
    ]);
    expect(await screen.findByRole('checkbox', { name: 'Select orders/1.json' })).toBeInTheDocument();
    await openMenu('object orders/1.json', 'Download payload');
    await waitFor(() => expect(saved).toEqual(['1.json']));
    vi.restoreAllMocks();
  });

  it('UXV-19: keeps the focus in Compare when it opens, and on Refresh while it loads', async () => {
    renderAt(at, route, <ContainerSnapshotsView />, [previewed, ...base]);
    await openMenu('snapshot before-migration', 'Compare with live');
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toContainElement(document.activeElement);
    await within(dialog).findByText('2 keys differ or are missing in the live container');
    const refresh = within(dialog).getByRole('button', { name: 'Refresh' });
    refresh.focus();
    fireEvent.click(refresh);
    expect(refresh).toHaveAttribute('aria-disabled', 'true');
    expect(refresh).toBeEnabled();
    expect(refresh).toHaveFocus();
    await within(dialog).findByText('2 keys differ or are missing in the live container');
    expect(refresh).toHaveFocus();
  });

  it('UXV-20: puts the focus on the list when the row that had it is deleted, and in the dialog while a rollback runs', async () => {
    let items = [snapshot];
    const answer = held(response({ json: rolledBack }));
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['DELETE /v1.0/containers/demo/snapshots/snp_1', () => {
        items = [];
        return response({ status: 204 });
      }],
      ['GET /v1.0/containers/demo/snapshots\\?', () => list(items)],
      previewed,
      ['POST /v1.0/containers/demo/snapshots/snp_1/rollback$', () => answer.handler()],
      ...base,
    ]);
    const rollback = await openRollback();
    document.activeElement.blur();
    fireEvent.click(within(rollback).getByRole('button', { name: 'Roll back' }));
    await within(rollback).findByRole('button', { name: 'Rolling back' });
    expect(rollback).toHaveFocus();
    answer.release();
    expect(await within(rollback).findByRole('heading', { name: 'Rollback result' })).toHaveFocus();
    fireEvent.keyDown(rollback, { key: 'Escape' });

    await openMenu('snapshot before-migration', 'Delete');
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(screen.queryByText('before-migration')).toBeNull());
    expect(screen.getByRole('heading', { name: 'Snapshots', level: 2 })).toHaveFocus();
  });

  it('UXV-23, UXV-25: shows that a copy at 0% is running, and calls equal keys unchanged when overwriting', async () => {
    const copying = { ContainerName: 'copy', SourceContainerName: 'demo', State: 'Copying', TotalObjects: 2500, CopiedObjects: 0, CopiedBytes: 0, FailedObjects: 0 };
    renderAt(at, route, <ContainerSnapshotsView />, [
      ['POST /v1.0/containers/demo/snapshots/snp_1/clone', () => response({ status: 202, json: copying })],
      ['POST /v1.0/containers/demo/snapshots/snp_1/restore', () => response({ json: { TargetContainer: 'demo', KeysRestored: 1, Skipped: 57, Failed: 0, Succeeded: true, Warnings: [] } })],
      ...base,
    ]);
    await openMenu('snapshot before-migration', 'Clone');
    fireEvent.change(await screen.findByLabelText('New container name'), { target: { value: 'copy' } });
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Clone' }));
    expect(await screen.findByRole('progressbar')).toHaveClass('is-working');
    fireEvent.click(screen.getByRole('button', { name: 'Running in the background' }));

    const restore = async (overwrite) => {
      await openMenu('snapshot before-migration', 'Restore');
      if (!overwrite) fireEvent.click(await screen.findByLabelText('Overwrite keys that exist in the target'));
      fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Restore' }));
      const label = await screen.findByText(overwrite ? 'Keys unchanged' : 'Skipped (exist)');
      expect(label.nextSibling).toHaveTextContent('57');
      fireEvent.keyDown(label, { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    };
    await restore(true);
    await restore(false);
  });

  it('UXV-27: does not call a container deleted that never was, and explains the Lineage tab of one that is gone', async () => {
    const { unmount } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['GET /v1.0/containers/demo$', notFound],
      ['GET /v1.0/containers/demo/snapshots\\?', () => list([])],
      ['GET /v1.0/containers/demo/snapshot-(space|schedules)', notFound],
    ]);
    expect(await screen.findByText('There is no container named demo, and there are no snapshots of one.')).toBeInTheDocument();
    expect(screen.queryByText('Deleted')).toBeNull();
    expect(screen.queryByText(/demo has been deleted/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Take snapshot' })).toBeNull();
    unmount();

    renderAt('/data/containers/demo/lineage', '/data/containers/:container/lineage', <ContainerLineageView />, [['GET /v1.0/containers/demo/lineage', notFound]]);
    expect(await screen.findByText('There is no container named demo')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open snapshots' })).toHaveAttribute('href', at);
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Retry' })).toBeNull();
  });

  it('UX-39: names the container and the snapshot in the page title', async () => {
    const t = i18n.getFixedT('en');
    expect(pageLabel(t, '/data/containers/ux18-shop/snapshots')).toBe('Snapshots of ux18-shop');
    expect(pageLabel(t, '/data/containers/ux18-shop/lineage')).toBe('Lineage of ux18-shop');
    expect(pageLabel(t, '/data/containers')).toBe('Containers');
    renderAt(detailAt, detailRoute, <SnapshotDetailView />, [['GET /v1.0/containers/demo/snapshots/snp_1$', () => response({ json: snapshot })]]);
    await waitFor(() => expect(document.title).toBe('PepperX | Snapshot before-migration of demo'));
  });
});
