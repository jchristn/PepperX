/**
 * Cluster and Storage: the rules behind the pages, the dialogs that can lose data, and what the pages show when a
 * storage node is down, when the server does not answer, and in Memory mode.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import AppContext from '../../context/AppContext.jsx';
import { ApiError } from '../../utils/api.js';
import { distributedUpdate, toDistributedDraft, validateDistributedDraft } from '../../utils/distributedSettings.js';
import { storageShape } from '../../utils/storageShape.js';
import {
  JOB_KINDS,
  JOB_STATES,
  LEVELS,
  MOVE_STATES,
  NODE_STATES,
  PLAN_STATES,
  VOLUME_HEALTH,
  VOLUME_STATES,
  availableDomains,
  bytesToMove,
  draftPolicy,
  fillPercent,
  isReshaped,
  isWeaker,
  jobName,
  jobState,
  nodeActions,
  nodeLabels,
  policyDraft,
  policyRequest,
  reasonText,
  repairStatus,
  spaceFactor,
  timeLeft,
  validatePolicyDraft,
  verdictKey,
  volumeActions,
  writeLimits,
} from '../../utils/storage.js';
import DistributedStorageSettings from '../DistributedStorageSettings.jsx';
import ActionMenu from '../ActionMenu.jsx';
import { StorageBanner, homeBanner, storageAttention } from '../storage/HomeStorage.jsx';
import JobDialog from '../storage/JobDialog.jsx';
import PolicyDialog from '../storage/PolicyDialog.jsx';
import StorageActionDialog from '../storage/StorageActionDialog.jsx';
import UnknownFilesDialog from '../storage/UnknownFilesDialog.jsx';
import Verdict from '../storage/Verdict.jsx';
import ClusterView from '../../views/ClusterView.jsx';
import PoliciesView from '../../views/PoliciesView.jsx';
import StorageNodeView from '../../views/StorageNodeView.jsx';
import StorageJobsView from '../../views/StorageJobsView.jsx';
import StorageOverviewView from '../../views/StorageOverviewView.jsx';
import VolumesView from '../../views/VolumesView.jsx';

const t = (...args) => i18n.t(...args);

const node = (name, fields = {}) => ({
  Id: `stn_${name}`,
  Hostname: name,
  Address: `http://10.0.0.1:80${name.length}0`,
  IsInProcess: false,
  Backend: 'Disk',
  Version: '0.4.0',
  FailureDomain: { Zone: 'z', Rack: 'r', Host: name },
  State: 'Healthy',
  VolumeCount: 1,
  ShardCount: 10,
  TotalBytes: 1000,
  UsedBytes: 100,
  FreeBytes: 900,
  ErrorCount: 0,
  ...fields,
});

const health = (fields = {}) => ({
  Status: 'Healthy',
  StorageNodes: { Total: 3, Healthy: 3, Suspect: 0, Down: 0, Draining: 0 },
  Extents: { Total: 5, FullyProtected: 5, Degraded: 0, AtRisk: 0, Unavailable: 0, SingleCopy: 0, DegradedBytes: 0, AtRiskBytes: 0, UnavailableBytes: 0, PendingShardDeletes: 0, CorruptShards: 0 },
  Repair: { ActiveJobs: 0 },
  Scrub: { BytesVerified: 0, BytesTotal: 0, UnresolvedFindings: 0 },
  OrphanShards: 0,
  OrphanBytes: 0,
  Capacity: { RawTotalBytes: 3000, RawFreeBytes: 2700, UsableTotalBytes: 1000, UsableFreeBytes: 900 },
  ...fields,
});

const REPLICATED = { Id: 'pol_default', Name: 'default', IsDefault: true, Scheme: 'Replication', Copies: 3, FailureDomainLevel: 'Host', MinWriteShards: 2, ChunkBytes: 1048576, CanBeSatisfied: true, ContainerCount: 0, ExtentCount: 5, ExtentBytes: 500, OutdatedExtentCount: 0 };

const page = (items) => ({ items, totalCount: items.length });
const refusal = (errorType, context = null) => Object.assign(new ApiError(409, errorType, 'refused'), { context });

/** A client whose storage calls answer a healthy cluster of three, unless a test says otherwise. */
function fakeClient(overrides = {}) {
  const nodes = overrides.nodes ?? [node('a'), node('b'), node('c')];
  return {
    clusterMembers: vi.fn(async () => page([{ Id: 'nod_1', Role: 'Controller', Hostname: 'ctl', Version: '0.4.0', IsHealthy: true, Controller: { RunBackgroundJobs: true, Protocols: ['REST'], HeartbeatAgeSeconds: 1 } }])),
    storageNodes: vi.fn(async () => page(nodes)),
    storageVolumes: vi.fn(async () => page([])),
    storageHealth: vi.fn(async () => health()),
    storageJobs: vi.fn(async () => page([])),
    protectionPolicies: vi.fn(async () => page([REPLICATED])),
    statistics: vi.fn(async () => ({ ContainerCount: 2, Containers: [] })),
    distributedSettings: vi.fn(async () => ({ seeds: [], orphanGraceSeconds: 86400, rebalanceTolerancePercent: 10 })),
    drainStorage: vi.fn(async () => ({})),
    undrainStorage: vi.fn(async () => ({})),
    retireStorage: vi.fn(async () => ({})),
    orphanShards: vi.fn(async () => page([])),
    purgeOrphans: vi.fn(async () => ({})),
    createProtectionPolicy: vi.fn(async () => ({})),
    updateProtectionPolicy: vi.fn(async () => ({})),
    ...overrides,
  };
}

function renderWith(client, element, { mode = 'Durable', url = '/' } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode, endpoint: 'http://127.0.0.1:8000', serverInfo: { Name: 'PepperX', Mode: mode }, mayDelete: () => true }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path="*" element={element} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  window.localStorage.clear();
});

describe('names', () => {
  it('uses the host name, then the failure domain, then the address to tell storage nodes apart', () => {
    expect([...nodeLabels([node('a'), node('b')]).values()]).toEqual(['a', 'b']);
    const shared = (domain, address) => node(domain, { Hostname: 'box', Address: address, FailureDomain: { Host: domain } });
    expect([...nodeLabels([shared('a', 'http://x:1'), shared('b', 'http://x:2')]).values()]).toEqual(['a', 'b']);
    expect([...nodeLabels([shared('a', 'http://x:1'), { ...shared('a', 'http://x:2'), Id: 'stn_2' }]).values()]).toEqual(['box (x:1)', 'box (x:2)']);
  });

  it('does not count retired storage nodes, so a successor takes the name without renaming either', () => {
    const on = (id, fields) => node('host-c2', { Id: id, Hostname: 'box', Address: `http://x:${id}`, ...fields });
    const others = node('a', { Hostname: 'box' });
    expect(nodeLabels([others, on('1'), on('2', { State: 'Retired' })]).get('1')).toBe('host-c2');
    expect(nodeLabels([others, on('1'), on('2', { State: 'Retired' })]).get('2')).toBe('host-c2');
  });

  it('names a job by what it does and to what', () => {
    const labels = new Map([['stn_a', 'a']]);
    expect(jobName(t, { Kind: 'Repair', Reason: 'StorageNodeDown', StorageNodeId: 'stn_a' }, { labels })).toContain('a');
    expect(jobName(t, { Kind: 'Reprotect', ContainerName: 'photos' })).toBe('Re-protect container photos');
    expect(jobName(t, { Kind: 'Something' })).toBe('Something');
  });
});

describe('what may be done', () => {
  it('follows the state of a storage node', () => {
    const on = (record, options) => Object.entries(nodeActions(record, options)).filter(([, state]) => state === 'on').map(([action]) => action);
    expect(on(node('a'))).toEqual(['drain']);
    expect(on(node('a', { State: 'Draining' }))).toEqual(['cancelDrain']);
    expect(on(node('a', { State: 'Drained' }))).toEqual(['returnToService', 'retire']);
    expect(on(node('a', { State: 'Down' }))).toEqual(['retire']);
    expect(on(node('a', { State: 'Retired' }))).toEqual([]);
    expect(on(node('a'), { isOnly: true })).toEqual([]);
    expect(on(node('a'), { readOnly: true })).toEqual([]);
  });

  it('gives up a volume that failed instead of draining it', () => {
    const volume = { State: 'Active', Health: 'Healthy' };
    expect(volumeActions(volume).drain).toBe('on');
    expect(volumeActions({ ...volume, Health: 'Failed' })).toMatchObject({ drain: { off: expect.any(String) }, retire: 'on' });
    expect(volumeActions(volume, { node: node('a', { State: 'Down' }) }).retire).toBe('on');
  });
});

describe('policies', () => {
  const coded = { Scheme: 'ErasureCoding', DataShards: 4, ParityShards: 2, FailureDomainLevel: 'Host' };

  it('works out space, write limits, and what is weaker', () => {
    expect(spaceFactor(REPLICATED)).toBe(3);
    expect(spaceFactor(coded)).toBe(1.5);
    expect(writeLimits(REPLICATED)).toEqual({ min: 2, max: 3, fallback: 2 });
    expect(writeLimits(coded)).toEqual({ min: 5, max: 6, fallback: 5 });
    expect(isWeaker(REPLICATED, { ...REPLICATED, Copies: 2 })).toBe(true);
    expect(isWeaker(REPLICATED, coded)).toBe(false);
    expect(isWeaker({ ...REPLICATED, FailureDomainLevel: 'Zone' }, REPLICATED)).toBe(true);
    expect(isReshaped(REPLICATED, { ...REPLICATED, Name: 'other' })).toBe(false);
  });

  it('counts only places that take new data', () => {
    const nodes = [node('a'), node('b', { State: 'Down' }), node('c', { Backend: 'Memory' }), node('d', { FailureDomain: { Zone: 'y', Rack: 'r', Host: 'd' } })];
    expect(availableDomains(nodes, 'Host')).toBe(2);
    expect(availableDomains(nodes, 'Zone')).toBe(2);
    expect(availableDomains(nodes, 'Host', { withMemory: true })).toBe(3);
  });

  it('sends only what changed, and checks the form', () => {
    expect(policyRequest(REPLICATED, draftPolicy({ ...policyDraft(REPLICATED), Copies: 2 }))).toEqual({ Copies: 2 });
    expect(policyRequest(REPLICATED, draftPolicy(policyDraft(REPLICATED)))).toEqual({});
    expect(Object.keys(validatePolicyDraft(policyDraft()))).toEqual(['Name']);
    expect(Object.keys(validatePolicyDraft({ ...policyDraft(REPLICATED), MinWriteShards: '9' }))).toEqual(['MinWriteShards']);
  });
});

describe('reasons and health', () => {
  it('translates a refusal from its code and numbers, and falls back to the message of the server', () => {
    const context = { PolicyName: 'archive', FailureDomainLevel: 'Zone', RequiredDomains: 3, AvailableDomains: 2 };
    expect(reasonText(t, { code: 'PolicyUnsatisfiable', context }, { form: 'drain' })).toBe('Policy archive needs 3 zones, and 2 would be left.');
    expect(reasonText(t, { code: 'NewCode', message: 'From the server.' })).toBe('From the server.');
  });

  it('never calls data safe without an answer', () => {
    expect(verdictKey(null)).toBe('Unknown');
    renderWith(fakeClient(), <Verdict health={null} controllers={[]} />);
    expect(screen.getByRole('status')).toHaveTextContent('Cannot tell whether data is safe right now');
  });

  it('shows a status that it does not know as unknown', () => {
    renderWith(fakeClient(), <Verdict health={health({ Status: 'Odd' })} controllers={[]} />);
    expect(screen.getByRole('status')).toHaveTextContent('Cannot tell whether data is safe right now');
  });

  it('says why repair waits', () => {
    const extents = { ...health().Extents, Degraded: 2 };
    const now = Date.now();
    expect(repairStatus(health())).toBeNull();
    expect(repairStatus(health({ Repair: { ActiveJobs: 1 }, Extents: extents })).kind).toBe('running');
    expect(repairStatus(health({ Repair: { ActiveJobs: 0, StartsUtc: new Date(now + 60000).toISOString() }, Extents: extents }), [], now)).toEqual({ kind: 'starts', inMs: 60000 });
    expect(repairStatus(health({ Repair: { ActiveJobs: 1 }, Extents: extents }), [{ IsHealthy: true, Controller: { RunBackgroundJobs: false } }]).kind).toBe('noWorkers');
  });

  it('estimates the time left only once there is something to go by', () => {
    const now = Date.now();
    const work = { StartedUtc: new Date(now - 10000).toISOString(), TotalBytes: 1000, CompletedBytes: 500 };
    expect(timeLeft(work, now)).toBe(10000);
    expect(timeLeft({ ...work, CompletedBytes: 1 }, now)).toBeNull();
    expect(timeLeft({ ...work, ErrorCode: 'PolicyUnsatisfiable' }, now)).toBeNull();
    expect(jobState({ State: 'Running', ErrorCode: 'PolicyUnsatisfiable' })).toBe('Waiting');
  });

  it('tells Memory, a single node, and a cluster apart', () => {
    expect(storageShape('Memory', [])).toBe('Memory');
    expect(storageShape('Durable', [node('a', { IsInProcess: true })])).toBe('SingleNode');
    expect(storageShape('Durable', [node('a'), node('b')])).toBe('ScaleOut');
  });
});

describe('Home', () => {
  const glance = (fields = {}) => ({ nodes: [node('a'), node('b', { State: 'Down' })], controllers: [], health: health(), volumes: [], failedJobs: 0, jobs: [], ...fields });
  const formatters = { percent: (value) => `${value * 100}%` };

  it('shows the worst banner only', () => {
    expect(homeBanner(null)).toBeNull();
    expect(homeBanner(glance())).toBeNull();
    const degraded = health({ Status: 'Degraded', Extents: { ...health().Extents, Degraded: 1 } });
    expect(homeBanner(glance({ health: degraded }))).toBe('NodesDown');
    expect(homeBanner(glance({ health: health({ Status: 'Unavailable', Extents: { ...health().Extents, Unavailable: 1 } }) }))).toBe('Unavailable');
  });

  it('names the storage nodes that are down beside the verdict', () => {
    const lost = health({ Status: 'Unavailable', Extents: { ...health().Extents, Unavailable: 1 } });
    renderWith(fakeClient(), <StorageBanner glance={glance({ health: lost })} />);
    expect(screen.getByRole('alert')).toHaveTextContent('b is down.');
  });

  it('lists what needs attention with a link, without repeating the banner', () => {
    const degraded = health({ Status: 'Degraded', Extents: { ...health().Extents, Degraded: 1 } });
    expect(storageAttention(t, formatters, glance({ health: degraded, failedJobs: 2 })).map((item) => item.to)).toEqual(['/storage/jobs?state=Failed']);
    expect(storageAttention(t, formatters, glance())[0]).toMatchObject({ to: '/cluster/storage-nodes/stn_b' });
  });
});

describe('failed jobs under Needs attention', () => {
  const glance = (fields = {}) => ({ nodes: [], controllers: [], health: health(), volumes: [], failedJobs: 2, jobs: [], ...fields });

  it('counts failed jobs of every kind from the job summary and links to the Jobs page', () => {
    const items = storageAttention(t, {}, glance({ jobSummary: { Pending: 4, Failed: 3, LagSeconds: 0, Kinds: [] } }));
    expect(items).toEqual([{ key: 'storage-jobs', message: '3 background jobs failed.', to: '/jobs?state=Failed' }]);
    expect(storageAttention(t, {}, glance({ jobSummary: { Pending: 0, Failed: 0, LagSeconds: 0, Kinds: [] } }))).toEqual([]);
  });

  it('falls back to the failed storage jobs without the job summary', () => {
    expect(storageAttention(t, {}, glance())).toEqual([{ key: 'storage-jobs', message: '2 storage jobs failed.', to: '/storage/jobs?state=Failed' }]);
  });

  it('links the Storage jobs page to the Jobs page', async () => {
    renderWith(fakeClient(), <StorageJobsView />);
    expect(await screen.findByRole('link', { name: 'All jobs, including folder renames and expiry sweeps' })).toHaveAttribute('href', '/jobs');
  });
});

describe('ActionMenu', () => {
  it('is worked with the keyboard, and says why an entry is off', async () => {
    const run = vi.fn();
    render(<ActionMenu label="Actions for a" items={[{ key: 'x', label: 'Drain', onClick: run }, { key: 'y', label: 'Retire', disabled: true, reason: 'Drain it first.', onClick: run }]} />);
    const trigger = screen.getByRole('button', { name: 'Actions for a' });
    fireEvent.click(trigger);
    const menu = screen.getByRole('menu');
    const [drain, retire] = within(menu).getAllByRole('menuitem');
    expect(drain).toHaveFocus();
    fireEvent.keyDown(menu, { key: 'ArrowDown' });
    expect(retire).toHaveFocus();
    expect(retire).toHaveAttribute('aria-disabled', 'true');
    expect(retire).toHaveAccessibleDescription('Drain it first.');
    fireEvent.click(retire);
    expect(run).not.toHaveBeenCalled();
    fireEvent.keyDown(menu, { key: 'Escape' });
    expect(screen.queryByRole('menu')).toBeNull();
    expect(trigger).toHaveFocus();
  });

  it('gives the focus back to its button when a scroll closes it', () => {
    render(<ActionMenu label="Actions for b" items={[{ key: 'x', label: 'Drain', onClick: vi.fn() }]} />);
    const trigger = screen.getByRole('button', { name: 'Actions for b' });
    fireEvent.click(trigger);
    expect(screen.getByRole('menuitem', { name: 'Drain' })).toHaveFocus();
    fireEvent.scroll(window);
    expect(screen.queryByRole('menu')).toBeNull();
    expect(trigger).toHaveFocus();
  });
});

describe('drain and retire', () => {
  const dialog = (client, target) => {
    const onClose = vi.fn();
    const notify = renderWith(client, <StorageActionDialog target={target} hostOf={(record) => record.Hostname} onClose={onClose} onDone={vi.fn()} />);
    return { onClose, notify };
  };

  it('keeps a refused drain open and explains it in the language of the reader', async () => {
    const context = { PolicyName: 'default', FailureDomainLevel: 'Host', RequiredDomains: 3, AvailableDomains: 2 };
    const client = fakeClient({ drainStorage: vi.fn().mockRejectedValue(refusal('PolicyUnsatisfiable', context)) });
    const { onClose } = dialog(client, { action: 'drain', kind: 'nodes', record: node('a'), freeElsewhere: 1800 });
    const button = screen.getByRole('button', { name: 'Drain storage node' });
    fireEvent.click(button);
    expect(await screen.findByRole('alert')).toHaveTextContent('Policy default needs 3 hosts, and 2 would be left.');
    expect(button).toHaveAccessibleDescription(/could not finish/);
    expect(onClose).not.toHaveBeenCalled();
  });

  it('warns when the rest of the cluster has too little space', () => {
    dialog(fakeClient(), { action: 'drain', kind: 'nodes', record: node('a'), freeElsewhere: 50 });
    expect(screen.getByRole('dialog')).toHaveTextContent('less free space elsewhere');
  });

  it('asks twice before data is lost, with the numbers of the server', async () => {
    const retireStorage = vi.fn().mockRejectedValueOnce(refusal('DataLossConfirmationRequired', { LostExtents: 12, LostBytes: 2048 })).mockResolvedValueOnce({});
    const { onClose, notify } = dialog(fakeClient({ retireStorage }), { action: 'retire', kind: 'nodes', record: node('a', { State: 'Down' }) });
    const type = (value) => fireEvent.change(screen.getByRole('textbox'), { target: { value } });
    expect(screen.getByRole('button', { name: 'Retire storage node' })).toBeDisabled();
    type('a');
    fireEvent.click(screen.getByRole('button', { name: 'Retire storage node' }));

    const again = await screen.findByRole('button', { name: 'Retire and lose data' });
    expect(retireStorage).toHaveBeenLastCalledWith('nodes', 'stn_a', { confirmDataLoss: false });
    expect(screen.getByRole('alert')).toHaveTextContent('12 extents (2 KiB) exist only on a.');
    // The name typed for the first question does not answer the second.
    expect(screen.getByRole('textbox')).toHaveValue('');
    expect(again).toBeDisabled();
    expect(onClose).not.toHaveBeenCalled();

    type('a');
    fireEvent.click(again);
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(retireStorage).toHaveBeenLastCalledWith('nodes', 'stn_a', { confirmDataLoss: true });
    expect(notify).toHaveBeenCalledWith('a has been retired.', 'success');
  });

  it('says that repair starts now only while it has not started', () => {
    const down = (fields) => ({ action: 'retire', kind: 'nodes', toRepair: 18, record: node('a', { State: 'Down', ...fields }) });
    dialog(fakeClient(), down());
    expect(screen.getByRole('dialog')).toHaveTextContent('18 extents. Repair starts now instead of waiting.');
    cleanup();
    dialog(fakeClient(), down({ RepairStartedUtc: '2026-12-19T10:00:00Z' }));
    expect(screen.getByRole('dialog')).toHaveTextContent('18 extents. Repair has already started');
  });

  it('retires a drained storage node without typing', () => {
    dialog(fakeClient(), { action: 'retire', kind: 'nodes', record: node('a', { State: 'Drained' }) });
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.getByRole('button', { name: 'Retire storage node' })).toBeEnabled();
  });
});

describe('PolicyDialog', () => {
  const open = (client, props = {}) => renderWith(client, <PolicyDialog open policy={null} nodes={[node('a'), node('b'), node('c')]} freeBytes={10000} onClose={vi.fn()} onSaved={vi.fn()} {...props} />);

  it('does not offer to save what the cluster cannot meet', () => {
    open(fakeClient());
    fireEvent.change(screen.getByLabelText('Copies', { selector: 'select' }), { target: { value: '5' } });
    expect(screen.getByRole('dialog')).toHaveTextContent('Needs 5 hosts; 3 available.');
    expect(screen.getByRole('button', { name: 'Create' })).toBeDisabled();
  });

  it('asks before protection gets weaker, then sends the change and the re-protection', async () => {
    const client = fakeClient();
    open(client, { policy: REPLICATED });
    fireEvent.change(screen.getByLabelText('Copies', { selector: 'select' }), { target: { value: '2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(client.updateProtectionPolicy).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: 'Keep less protection' }));
    await waitFor(() => expect(client.updateProtectionPolicy).toHaveBeenCalledWith('pol_default', { Copies: 2, Reprotect: true }));
  });

  it('puts a name that is taken on the name field', async () => {
    open(fakeClient({ createProtectionPolicy: vi.fn().mockRejectedValue(refusal('Conflict')) }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'default' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByText('A policy with that name already exists.')).toBeInTheDocument();
  });
});

describe('files without a record', () => {
  it('warns about a restored database and deletes only after the word is typed', async () => {
    const purgeOrphans = vi.fn(async ({ confirm }) => {
      if (confirm) return { Id: 'job_1' };
      throw refusal('DataLossConfirmationRequired', { Files: 3, Bytes: 3072 });
    });
    const onStarted = vi.fn();
    renderWith(fakeClient({ purgeOrphans }), <UnknownFilesDialog open nodes={[node('a')]} volumes={new Map()} labelOf={(id) => id} onClose={vi.fn()} onStarted={onStarted} />);
    expect(screen.getByRole('dialog')).toHaveTextContent('Was the database restored from a backup?');
    expect(await screen.findByText(/3 files \(3 KiB\)/)).toBeInTheDocument();
    const button = screen.getByRole('button', { name: 'Delete files' });
    expect(button).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Type delete to confirm'), { target: { value: 'delete' } });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);
    await waitFor(() => expect(onStarted).toHaveBeenCalled());
    expect(purgeOrphans.mock.calls.filter(([request]) => request.confirm)).toEqual([[{ storageNodeId: '', olderThanHours: 48, confirm: true }]]);
  });
});

describe('files without a record, while they load', () => {
  const open = (overrides) => renderWith(fakeClient(overrides), <UnknownFilesDialog open nodes={[node('a')]} volumes={new Map()} labelOf={(id) => id} onClose={vi.fn()} onStarted={vi.fn()} />);

  it('says that it looks for files, and no number, until the first answer is there', async () => {
    let answer;
    open({ orphanShards: vi.fn(() => new Promise((resolve) => { answer = resolve; })), purgeOrphans: vi.fn().mockRejectedValue(refusal('DataLossConfirmationRequired', { Files: 3, Bytes: 3072 })) });
    expect(screen.getByText('Looking for files…')).toBeInTheDocument();
    expect(screen.queryByText(/files match/)).toBeNull();
    expect(screen.queryByText('None')).toBeNull();
    expect(screen.getByRole('button', { name: 'Delete files' })).toBeDisabled();
    await waitFor(() => expect(answer).toBeTruthy());
    answer(page([]));
    expect(await screen.findByText(/3 files \(3 KiB\)/)).toBeInTheDocument();
  });

  it('does not delete with another age than the one whose files are shown', async () => {
    const purgeOrphans = vi.fn().mockRejectedValue(refusal('DataLossConfirmationRequired', { Files: 3, Bytes: 3072 }));
    open({ purgeOrphans });
    fireEvent.change(await screen.findByLabelText('Type delete to confirm'), { target: { value: 'delete' } });
    const button = screen.getByRole('button', { name: 'Delete files' });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.change(screen.getByRole('spinbutton'), { target: { value: '72' } });
    expect(button).toBeDisabled();
    expect(screen.getByText('Looking for files…')).toBeInTheDocument();
    await waitFor(() => expect(button).toBeEnabled());
  });
});

describe('pages', () => {
  it('does not call a volume healthy while its storage node is down', async () => {
    const volume = { Id: 'vol_1', StorageNodeId: 'stn_a', Path: '/data', State: 'Active', Health: 'Healthy', TotalBytes: 1000, UsedBytes: 100, FreeBytes: 900, ErrorCount: 0 };
    renderWith(fakeClient({ nodes: [node('a', { State: 'Down' })], storageVolumes: vi.fn(async () => page([volume])) }), <VolumesView />);
    const row = (await screen.findByText('/data')).closest('tr');
    expect(within(row).getByText('Storage node down')).toBeInTheDocument();
    expect(within(row).queryByText('Healthy')).toBeNull();
  });

  it('counts what a drain has left from its job, and from the record until there is one', () => {
    const draining = node('a', { State: 'Draining', DrainJobId: 'job_1', UsedBytes: 400 });
    expect(bytesToMove(draining)).toBe(400);
    expect(bytesToMove(draining, [{ Id: 'job_1', Kind: 'Drain', State: 'Running', TotalBytes: 0 }])).toBe(400);
    expect(bytesToMove(draining, [{ Id: 'job_1', Kind: 'Drain', State: 'Running', TotalBytes: 300, CompletedBytes: 300 }])).toBe(0);
  });

  it('offers Retire first on a drained storage node', async () => {
    const drained = node('a', { State: 'Drained' });
    renderWith(fakeClient({ nodes: [drained, node('b')], storageNode: vi.fn(async () => drained) }), <StorageNodeView />);
    expect(await screen.findByRole('button', { name: 'Retire' })).toHaveClass('button-danger');
    expect(screen.queryByRole('button', { name: 'Return to service' })).toBeNull();
  });

  it('tells two controllers on one machine apart in a job', async () => {
    const job = { Id: 'job_1', Kind: 'OrphanPurge', State: 'Completed', NodeId: 'nod_2', Progress: 100, TotalExtents: 0, FailedExtents: 0, Attempts: 1 };
    renderWith(fakeClient({ storageJob: vi.fn(async () => job) }), <JobDialog id="job_1" names={{}} controllers={new Map([['nod_2', { Hostname: 'box' }]])} onClose={vi.fn()} onJson={vi.fn()} onChanged={vi.fn()} />);
    expect(await screen.findByText('nod_2')).toBeInTheDocument();
    expect(screen.getByText('box')).toBeInTheDocument();
  });

  it('shows a storage node that is down on the overview', async () => {
    const nodes = [node('a'), node('b'), node('c', { State: 'Down' })];
    const degraded = health({ Status: 'Degraded', StorageNodes: { Total: 3, Healthy: 2, Suspect: 0, Down: 1, Draining: 0 }, Extents: { ...health().Extents, Degraded: 5, DegradedBytes: 500 } });
    renderWith(fakeClient({ nodes, storageHealth: vi.fn(async () => degraded) }), <StorageOverviewView />);
    expect(await screen.findByText('c is down.', { exact: false })).toBeInTheDocument();
    expect(screen.getByText(/^5 extents \(500 B\) are degraded/)).toBeInTheDocument();
  });

  it('keeps the last answer and says how old it is when the controller stops answering', async () => {
    const storageNodes = vi.fn(async () => page([node('a'), node('b')]));
    renderWith(fakeClient({ storageNodes }), <ClusterView />);
    await screen.findByRole('link', { name: 'a' });
    storageNodes.mockRejectedValue(new ApiError(0, 'NetworkError', 'down'));
    fireEvent.click(screen.getByRole('button', { name: /Refresh/ }));
    expect(await screen.findByText(/The controller stopped answering/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'a' })).toBeInTheDocument();
  });

  it('explains a controller without the storage routes', async () => {
    const missing = vi.fn().mockRejectedValue(new ApiError(404, 'NotFound', 'No matching route.'));
    renderWith(fakeClient({ storageNodes: missing, storageHealth: missing }), <StorageOverviewView />);
    expect(await screen.findByText('Not available on this controller')).toBeInTheDocument();
  });

  it('shows everything and changes nothing in Memory mode', async () => {
    const nodes = [node('a', { IsInProcess: true, Backend: 'Memory' })];
    renderWith(fakeClient({ nodes }), <ClusterView />, { mode: 'Memory' });
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for storage node a' }));
    expect(screen.getByRole('menuitem', { name: /^Drain/ })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByRole('button', { name: 'Add storage nodes' })).toBeNull();
    cleanup();
    renderWith(fakeClient({ nodes }), <PoliciesView />, { mode: 'Memory' });
    expect(await screen.findByText('default', { exact: true })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New policy' })).toBeNull();
  });
});

describe('Settings, Storage nodes', () => {
  const distributed = {
    Seeds: ['s1', 's2'], ClusterKeySet: true, WriteTimeoutMs: 30000, HedgeAfterMs: 0, StorageNodeHealthIntervalSeconds: 5, StorageNodeSuspectAfterSeconds: 15, StorageNodeDownAfterSeconds: 60,
    RepairDelaySeconds: 600, RepairConcurrency: 4, RepairBytesPerSecond: 104857600, OrphanGraceSeconds: 86400, RebalanceTolerancePercent: 10, VolumeErrorLimit: 10, RunBackgroundJobs: true,
    InProcessVolumes: [], ScrubIntervalHours: 336, ScrubBytesPerSecond: 10485760,
  };

  it('shows sizes in the units of the form and sends what changed in those of the API', () => {
    const draft = toDistributedDraft(distributed);
    expect(draft).toMatchObject({ RepairBytesPerSecond: '100', OrphanGraceSeconds: '24', Seeds: 's1\ns2' });
    expect(distributedUpdate(distributed, draft)).toEqual({});
    expect(distributedUpdate(distributed, { ...draft, RepairBytesPerSecond: '50', OrphanGraceSeconds: '48', Seeds: 's1\n s3 \n', RunBackgroundJobs: false })).toEqual({
      DistributedRepairBytesPerSecond: 52428800,
      DistributedOrphanGraceSeconds: 172800,
      DistributedSeeds: ['s1', 's3'],
      DistributedRunBackgroundJobs: false,
    });
  });

  it('refuses no seeds, a wrong order, and numbers out of range', () => {
    const draft = toDistributedDraft(distributed);
    expect(validateDistributedDraft(distributed, draft)).toEqual({});
    expect(Object.keys(validateDistributedDraft(distributed, { ...draft, Seeds: ' ', StorageNodeDownAfterSeconds: '15', RepairConcurrency: '0' })).sort()).toEqual(['RepairConcurrency', 'Seeds', 'StorageNodeDownAfterSeconds']);
  });

  it('saves one change, never shows the key, and is left out in Memory mode', async () => {
    const updateServerSettings = vi.fn(async () => ({ Warnings: [] }));
    renderWith({ updateServerSettings }, <DistributedStorageSettings settings={{ NodeId: 'node_a', Distributed: distributed }} controllers={[
        { Id: 'node_a', Hostname: 'one', Controller: { StorageSettings: { RepairDelaySeconds: 1 } } },
        { Id: 'node_b', Hostname: 'one', Controller: { StorageSettings: { RepairDelaySeconds: distributed.RepairDelaySeconds + 1, RebalanceTolerancePercent: distributed.RebalanceTolerancePercent } } },
        { Id: 'node_c', Hostname: 'two', Controller: { StorageSettings: { RepairDelaySeconds: distributed.RepairDelaySeconds } } },
      ]} />);
    expect(screen.getByText(/those of controller one \(node_a\)/)).toBeInTheDocument();
    expect(screen.getAllByRole('listitem').map((item) => item.textContent)).toEqual([expect.stringMatching(/^one \(node_b\): [^,]+$/)]);
    expect(screen.queryByLabelText(/Cluster key/)).toBeNull();
    fireEvent.change(screen.getByLabelText(/Allowed spread/), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateServerSettings).toHaveBeenCalledWith({ DistributedRebalanceTolerancePercent: 5 }));
    cleanup();
    renderWith({}, <DistributedStorageSettings settings={{ Distributed: distributed }} />, { mode: 'Memory' });
    expect(screen.queryByText('Storage nodes')).toBeNull();
  });

  it('leaves out connection and failure detection when the controller keeps the data itself', () => {
    renderWith({}, <DistributedStorageSettings settings={{ Distributed: { ...distributed, Seeds: [] } }} />);
    expect(screen.queryByText('Failure detection')).toBeNull();
    expect(screen.getByLabelText(/Integrity check every/)).toHaveValue(336);
  });
});

describe('objects that cannot be read', () => {
  const lost = { ExtentId: 'ext_1', Kind: 'Object', Container: 'photos', Key: 'a.jpg', IsCurrent: true, SizeBytes: 10, IsLost: true, ReadableShards: 1, NeededShards: 4, CreatedUtc: '2026-12-01T10:00:00Z' };
  const backup = { ...lost, ExtentId: 'ext_2', Kind: 'BackupExport', Container: null, Key: null, Name: 'backups/bak_1', IsLost: false };

  it('names them from the verdict, and shows only the lost ones on request', async () => {
    const unreadableObjects = vi.fn(async ({ isLost }) => ({ items: isLost ? [lost] : [lost, backup], totalCount: isLost ? 1 : 2 }));
    renderWith(fakeClient({ unreadableObjects }), <Verdict health={health({ Status: 'Unavailable', Extents: { Unavailable: 2, UnavailableBytes: 20, Lost: 1, LostBytes: 10 } })} controllers={[]} />);
    fireEvent.click(screen.getByRole('button', { name: 'Show the objects' }));
    expect(await screen.findByText('a.jpg')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'photos' })).toHaveAttribute('href', '/data/containers/photos');
    expect(screen.getByText('backups/bak_1')).toBeInTheDocument();
    expect(screen.getAllByText('1 of 4 needed')).toHaveLength(2);
    fireEvent.change(screen.getByLabelText('Show'), { target: { value: 'true' } });
    await waitFor(() => expect(screen.queryByText('backups/bak_1')).toBeNull());
    expect(unreadableObjects).toHaveBeenLastCalledWith(expect.objectContaining({ isLost: 'true', skip: 0 }));
  });

  it('counts files of others when it says how full a storage node is', () => {
    expect(fillPercent({ TotalBytes: 100, UsedBytes: 10, FreeBytes: 20 })).toBe(80);
    expect(fillPercent({ TotalBytes: 0, UsedBytes: 0, FreeBytes: 0 })).toBeNull();
  });
});

describe('catalogs', () => {
  it('names every state, kind, and level of the API in every locale', () => {
    const groups = {
      'storage.nodeState': NODE_STATES,
      'storage.nodeStateHint': NODE_STATES,
      'storage.volumeState': VOLUME_STATES,
      'storage.volumeHealth': VOLUME_HEALTH,
      'storage.jobs.kind': JOB_KINDS,
      'storage.jobs.state': JOB_STATES,
      'storage.rebalance.state': PLAN_STATES,
      'storage.rebalance.stateText': PLAN_STATES,
      'storage.rebalance.moveState': MOVE_STATES,
      'storage.policies.levelName': LEVELS,
      'storage.verdict': ['Healthy', 'Degraded', 'AtRisk', 'Unavailable', 'Unknown', 'DegradedNodes', 'DegradedVolumes'],
    };
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const [path, names] of Object.entries(groups)) {
        const group = path.split('.').reduce((value, key) => value[key], translation);
        for (const name of names) expect(group[name], `${locale} ${path}.${name}`).toBeTruthy();
      }
    }
  });
});
