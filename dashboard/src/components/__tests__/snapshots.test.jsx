/**
 * Snapshots, clones, schedules, and lineage (SNAPSHOTS_AND_CLONES_PLAN.md SN12): the helpers, the client's routes and
 * bodies, and the pages: a container's Snapshots tab, one snapshot, the Lineage tab, and Data > Snapshots. Every server
 * call goes through a routed fetch mock, as in the Backups tests.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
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
  validKeep,
  validateSnapshotName,
} from '../../utils/snapshots.js';
import ContainerSnapshotsView from '../../views/ContainerSnapshotsView.jsx';
import SnapshotDetailView from '../../views/SnapshotDetailView.jsx';
import ContainerLineageView from '../../views/ContainerLineageView.jsx';
import SnapshotsView from '../../views/SnapshotsView.jsx';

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
      [
        'POST /v1.0/containers/demo/snapshots/snp_1/rollback',
        () =>
          response({
            json: { ContainerName: 'demo', SnapshotId: 'snp_1', SafetySnapshotId: 'snp_9', SafetySnapshotName: 'pre-rollback-1', KeysRestored: 2, KeysDeleted: 1, KeysUnchanged: 5, ExpiredSkipped: 0, Failed: 0, Warnings: [], DurationMs: 12 },
          }),
      ],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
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
    expect(bodyOf(calls(fetchMock, 'POST', '/rollback')[0])).toEqual({ PreserveCurrent: true });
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
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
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
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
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
    fireEvent.change(within(dialog).getByLabelText('Weekly'), { target: { value: '4' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/snapshot-schedules/nightly')).toHaveLength(1));
    expect(bodyOf(calls(fetchMock, 'PUT', '/snapshot-schedules/nightly')[0])).toEqual({ Cron: '@daily', Enabled: true, KeepDaily: 7, KeepWeekly: 4 });

    const row = (await screen.findByText('nightly')).closest('tr');
    fireEvent.click(within(row).getByRole('button', { name: 'Actions' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('dialog');
    expect(confirm).toHaveTextContent('Delete schedule nightly?');
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/snapshot-schedules/nightly')).toHaveLength(1));
  });

  it('deletes a snapshot after confirmation', async () => {
    const { fetchMock } = renderAt(at, route, <ContainerSnapshotsView />, [
      ['DELETE /v1.0/containers/demo/snapshots/snp_1', () => response({ status: 204 })],
      ...base,
    ]);
    await screen.findByText('before-migration');
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Delete snapshot before-migration of demo?');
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
    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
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
