/**
 * Settings for all controllers: which way a change goes, what cannot be edited, what became of a change, and release.
 */

import React from 'react';
import '@testing-library/jest-dom/vitest';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import AppContext from '../../context/AppContext.jsx';
import SettingsView from '../../views/SettingsView.jsx';
import { ApiError } from '../../utils/api.js';
import { changedOnly, clusterOutcome, settingLabel, settingValue, settingsToShare, withSavedWhere, withUsefulRestarts } from '../../utils/clusterSettings.js';
import { distributedUpdate, fieldsOf, toDistributedDraft, validateDistributedDraft, withStorageNodeValues } from '../../utils/distributedSettings.js';

const DISTRIBUTED = {
  Seeds: ['s1'], ClusterKeySet: true, WriteTimeoutMs: 30000, HedgeAfterMs: 0, StorageNodeHealthIntervalSeconds: 5, StorageNodeSuspectAfterSeconds: 15, StorageNodeDownAfterSeconds: 60,
  RepairDelaySeconds: 600, RepairConcurrency: 4, RepairBytesPerSecond: 104857600, OrphanGraceSeconds: 86400, RebalanceTolerancePercent: 10, VolumeErrorLimit: 10, RunBackgroundJobs: true,
  InProcessVolumes: [], ScrubIntervalHours: 336, ScrubBytesPerSecond: 10485760,
};

const ANALYTICS = {
  Enabled: true, CaptureKeys: true, CaptureClients: true, FlushIntervalSeconds: 10, SampleIntervalSeconds: 60, MinuteRetentionHours: 48, QuarterHourRetentionDays: 14, HourRetentionDays: 90,
  SixHourRetentionDays: 400, MemoryMaxBytes: 67108864, SlowRequestThresholdMs: 1000, SlowRequestMaxPerMinute: 60, SlowRequestRetentionDays: 7, KeySampleRate: 1, TopKeysPerContainer: 128,
};

const SETTINGS = {
  NodeId: 'node_1', Mode: 'Durable', Protocols: [], SetForCluster: [], Distributed: DISTRIBUTED, Analytics: ANALYTICS, LogMinimumSeverity: 'Info', DeleteCoordinationMode: 'Cluster',
  VerifyChecksumOnRead: true, RequestHistoryEnabled: true, RequestHistoryRetentionDays: 30, RequestHistoryMaxRequestBodyBytes: 1000, RequestHistoryMaxResponseBodyBytes: 1000,
};

const controller = (number, State = 'Applied', fields = {}) => ({ NodeId: `node_${number}`, Hostname: `c${number}`, State, RestartRequired: [], Error: null, ...fields });

const clusterOf = (fields = {}) => ({ Revision: 1, Settings: {}, Controllers: [controller(1), controller(2)], StorageNodes: [], ...fields });

function fakeClient({ cluster = clusterOf(), ...overrides } = {}) {
  return {
    serverSettings: vi.fn(async () => SETTINGS),
    rawServerSettings: vi.fn(async () => ({})),
    clusterMembers: vi.fn(async () => ({ items: [] })),
    analyticsSettings: vi.fn(async () => ANALYTICS),
    functionLibraries: vi.fn(async () => ({ Enabled: false, Libraries: [] })),
    clusterSettings: vi.fn(async () => cluster),
    updateServerSettings: vi.fn(async () => ({ ...SETTINGS, Cluster: cluster })),
    updateAnalyticsSettings: vi.fn(async () => ({ ...SETTINGS, Cluster: cluster })),
    releaseClusterSetting: vi.fn(async () => cluster),
    ...overrides,
  };
}

async function renderPage(client, { mode = 'Durable' } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode, endpoint: 'http://127.0.0.1:8000', serverInfo: { Name: 'PepperX', Mode: mode }, locales: {}, locale: 'en', theme: 'light', setTheme: vi.fn(), setLocale: vi.fn(), dismissSetup: vi.fn() }}>
      <MemoryRouter>
        <SettingsView />
      </MemoryRouter>
    </AppContext.Provider>,
  );
  await waitFor(() => expect(screen.getByLabelText(/^Log level/)).toHaveValue('Info'));
  await screen.findByLabelText(/^Flush interval/);
  return notify;
}

const card = (title) => screen.getByRole('heading', { name: title, level: 2 }).closest('section');
const all = () => screen.getByRole('radio', { name: 'All controllers' });
const one = () => screen.getByRole('radio', { name: 'This controller' });
/** A pending controller makes the page look again after a moment. */
const lookAgain = () => act(async () => vi.advanceTimersByTimeAsync(3000));
const saveForAll = (title) => fireEvent.click(within(card(title)).getByRole('button', { name: 'Save for all controllers' }));

beforeEach(async () => {
  await i18n.changeLanguage('en');
  window.localStorage.setItem('pepperx.autoRefresh.settings', '0');
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  window.localStorage.clear();
});

describe('where changes go', () => {
  it('is every controller when more than one is live, and sends only what was edited', async () => {
    const client = fakeClient();
    await renderPage(client);
    expect(await screen.findByRole('radio', { name: 'All controllers' })).toBeChecked();
    fireEvent.change(screen.getByLabelText(/^Log level/), { target: { value: 'Warn' } });
    saveForAll('Edit settings');
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ LogMinimumSeverity: 'Warn' }, { scope: 'cluster' }));
    fireEvent.change(screen.getByLabelText(/^Flush interval/), { target: { value: '20' } });
    saveForAll('Analytics');
    await waitFor(() => expect(client.updateAnalyticsSettings).toHaveBeenCalledWith({ FlushIntervalSeconds: 20 }, { scope: 'cluster' }));
  });

  it('is this controller when the others are offline, and the choice can be changed', async () => {
    const client = fakeClient({ cluster: clusterOf({ Controllers: [controller(1), controller(2, 'Offline')] }) });
    await renderPage(client);
    expect(await screen.findByRole('radio', { name: 'This controller' })).toBeChecked();
    fireEvent.change(screen.getByLabelText(/^Repairs at once/), { target: { value: '8' } });
    fireEvent.click(within(card('Storage nodes')).getByRole('button', { name: 'Save for this controller' }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ DistributedRepairConcurrency: 8 }));
    fireEvent.click(all());
    expect(within(card('Storage nodes')).getByRole('button', { name: 'Save for all controllers' })).toBeInTheDocument();
  });

  it('keeps the choice when another controller comes up later', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const client = fakeClient();
    client.clusterSettings.mockResolvedValueOnce(clusterOf({ Controllers: [controller(1, 'Pending')] }));
    await renderPage(client);
    expect(await screen.findByRole('radio', { name: 'This controller' })).toBeChecked();
    await lookAgain();
    expect(client.clusterSettings).toHaveBeenCalledTimes(2);
    expect(one()).toBeChecked();
  });

  it('is no question in Memory mode or on a controller without the route', async () => {
    const memory = fakeClient();
    await renderPage(memory, { mode: 'Memory' });
    expect(memory.clusterSettings).not.toHaveBeenCalled();
    expect(screen.queryByText('Where changes go')).toBeNull();
    cleanup();
    await renderPage(fakeClient({ clusterSettings: vi.fn(async () => Promise.reject(new ApiError(404, 'NotFound', 'no route'))) }));
    await waitFor(() => expect(screen.queryByText('Where changes go')).toBeNull());
    expect(within(card('Edit settings')).getByRole('button', { name: 'Save' })).toBeInTheDocument();
  });

  it('is this controller, with the reason, when the cluster settings cannot be loaded', async () => {
    const client = fakeClient({ clusterSettings: vi.fn(async () => Promise.reject(new ApiError(500, 'InternalError', 'database is away'))) });
    await renderPage(client);
    expect(await screen.findByText(/could not be loaded: database is away/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/^Log level/), { target: { value: 'Warn' } });
    fireEvent.click(within(card('Edit settings')).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ LogMinimumSeverity: 'Warn' }));
  });
});

describe('settings that are set for all controllers', () => {
  const cluster = clusterOf({ Settings: { DistributedRepairConcurrency: 4, AnalyticsEnabled: true } });

  it('cannot be edited for one controller, with the reason, and can for all', async () => {
    await renderPage(fakeClient({ cluster }));
    const field = () => screen.getByLabelText(/^Repairs at once/);
    await screen.findByRole('radio', { name: 'All controllers' });
    expect(field()).toBeEnabled();
    expect(field().closest('.form-field')).toHaveTextContent('All controllers');
    // What was typed for all controllers does not stay behind in a field that is off.
    fireEvent.change(field(), { target: { value: '9' } });
    fireEvent.click(one());
    expect(field()).toBeDisabled();
    expect(field()).toHaveValue(4);
    expect(field()).toHaveAccessibleDescription(/^Set for all controllers\. To change it/);
    expect(screen.getByRole('checkbox', { name: /Record analytics/ })).toBeDisabled();
    expect(screen.getByLabelText(/^Drain a volume after/)).toBeEnabled();
    expect(within(card('Storage nodes')).getByRole('button', { name: 'Save for this controller' })).toBeDisabled();
    expect(screen.getByLabelText(/^Mode/)).toBeEnabled();
    fireEvent.click(all());
    expect(screen.getByLabelText(/^Mode/)).toBeDisabled();
    expect(screen.getByLabelText(/^Mode/)).toHaveAccessibleDescription(/one controller at a time/);
  });

  it('are looked up again when the server refuses a change for one controller', async () => {
    const client = fakeClient({ cluster: clusterOf({ Controllers: [controller(1)] }), updateServerSettings: vi.fn(async () => Promise.reject(new ApiError(409, 'Conflict', 'LogMinimumSeverity is set for the whole cluster.'))) });
    const notify = await renderPage(client);
    await screen.findByRole('radio', { name: 'This controller' });
    client.clusterSettings.mockResolvedValue(clusterOf({ Revision: 2, Settings: { LogMinimumSeverity: 'Info' }, Controllers: [controller(1)] }));
    fireEvent.change(screen.getByLabelText(/^Log level/), { target: { value: 'Warn' } });
    fireEvent.click(within(card('Edit settings')).getByRole('button', { name: 'Save for this controller' }));
    await waitFor(() => expect(screen.getByLabelText(/^Log level/)).toBeDisabled());
    expect(notify).toHaveBeenCalledWith('LogMinimumSeverity is set for the whole cluster.', 'danger');
  });

  it('are listed with their value and released after a confirmation that says what happens', async () => {
    const client = fakeClient({ cluster, releaseClusterSetting: vi.fn(async () => clusterOf({ Revision: 2, Settings: { AnalyticsEnabled: true } })) });
    await renderPage(client);
    const row = (await screen.findByText('DistributedRepairConcurrency')).closest('tr');
    expect(row).toHaveTextContent('Repairs at once');
    expect(row).toHaveTextContent('4');
    fireEvent.click(within(row).getByRole('button', { name: 'Release Repairs at once' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Each controller keeps the value that it has now.');
    expect(client.releaseClusterSetting).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    await waitFor(() => expect(screen.queryByText('DistributedRepairConcurrency')).toBeNull());
    expect(client.releaseClusterSetting).toHaveBeenCalledWith('DistributedRepairConcurrency');
    expect(screen.getByRole('heading', { name: 'Where changes go' })).toHaveFocus();
  });

  it('can take a value that is already right on this controller', async () => {
    const client = fakeClient({ cluster });
    await renderPage(client);
    const select = await screen.findByLabelText(/^Give a value of this controller to all/);
    expect(within(select).queryByRole('option', { name: /^Repairs at once/ })).toBeNull();
    fireEvent.change(select, { target: { value: 'DistributedRepairBytesPerSecond' } });
    expect(within(select).getByRole('option', { name: 'Repair speed limit (MiB per second): 100' }).selected).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Set for all controllers' }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ DistributedRepairBytesPerSecond: 104857600 }, { scope: 'cluster' }));
  });
});

describe('what became of a change', () => {
  const saveWith = async (Controllers, fields = {}) => {
    const cluster = clusterOf({ Revision: 2, Settings: { LogMinimumSeverity: 'Warn' }, Controllers });
    const client = fakeClient({ updateServerSettings: vi.fn(async () => ({ ...SETTINGS, RestartRequired: ['RequestHistory.RetentionDays'], Cluster: cluster })), ...fields });
    const notify = await renderPage(client);
    await screen.findByRole('radio', { name: 'All controllers' });
    fireEvent.change(screen.getByLabelText(/^Log level/), { target: { value: 'Warn' } });
    saveForAll('Edit settings');
    await waitFor(() => expect(notify).toHaveBeenCalled());
    const report = within(card('Edit settings')).getAllByRole('status').find((element) => element.textContent);
    return { client, notify, report };
  };

  it('says that all use it', async () => {
    const { notify, report } = await saveWith([controller(1), controller(2)]);
    expect(report).toHaveTextContent('All 2 controllers use the new values.');
    expect(notify).toHaveBeenCalledWith('Saved for all controllers.', 'success');
  });

  it('names those that do not, with state and reason, and those that wait for a restart', async () => {
    const { notify, report } = await saveWith([controller(1, 'Applied', { RestartRequired: ['RequestHistory.RetentionDays', 'Storage.VerifyChecksumOnRead'] }), controller(2, 'Failed', { Error: 'Upgrade it.' }), controller(3, 'Offline')]);
    expect(within(report).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      'c2 (node_2): Failed. It keeps its own values and tries again every 10 seconds. Upgrade it.',
      'c3 (node_3): Offline. It gets the values when it starts.',
      'c1 (node_1): Up to date. Waiting for a restart: RequestHistory.RetentionDays.',
    ]);
    expect(notify).toHaveBeenCalledWith('Saved. Not all use it yet.', 'warning');
  });

  it('follows a slow controller until it uses them', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const { client, report } = await saveWith([controller(1), controller(2, 'Pending')]);
    expect(report).toHaveTextContent('c2 (node_2): Not yet.');
    client.clusterSettings.mockResolvedValue(clusterOf({ Revision: 2, Settings: { LogMinimumSeverity: 'Warn' } }));
    await lookAgain();
    expect(report).toHaveTextContent('All 2 controllers use the new values.');
  });

  it('does not go back to an older answer that arrives late', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    let answerLate;
    const client = fakeClient({ cluster: clusterOf({ Controllers: [controller(1), controller(2, 'Pending')] }) });
    await renderPage(client);
    await screen.findByRole('radio', { name: 'All controllers' });
    client.clusterSettings.mockReturnValueOnce(new Promise((resolve) => { answerLate = resolve; }));
    await lookAgain();
    expect(answerLate).toBeTypeOf('function');
    client.updateServerSettings.mockResolvedValue({ ...SETTINGS, Cluster: clusterOf({ Revision: 5, Settings: { LogMinimumSeverity: 'Warn' } }) });
    fireEvent.change(screen.getByLabelText(/^Log level/), { target: { value: 'Warn' } });
    saveForAll('Edit settings');
    expect(await screen.findByText('LogMinimumSeverity')).toBeInTheDocument();
    await act(async () => answerLate(clusterOf()));
    expect(screen.getByText('LogMinimumSeverity')).toBeInTheDocument();
  });
});

describe('the integrity check of separate storage nodes', () => {
  it('shows only for all controllers, without a value that this controller does not know', async () => {
    const client = fakeClient();
    await renderPage(client);
    await screen.findByRole('radio', { name: 'All controllers' });
    const field = screen.getByLabelText(/^Integrity check every/);
    expect(field).toHaveValue(null);
    expect(field).toHaveAttribute('placeholder', 'Each has its own');
    fireEvent.change(field, { target: { value: '24' } });
    saveForAll('Storage nodes');
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ DistributedScrubIntervalHours: 24 }, { scope: 'cluster' }));
    fireEvent.click(one());
    expect(screen.queryByLabelText(/^Integrity check every/)).toBeNull();
  });

  it('takes the value that is set for all, and refuses to empty it', () => {
    const known = withStorageNodeValues(DISTRIBUTED, { DistributedScrubIntervalHours: 24 });
    const draft = toDistributedDraft(known);
    const forAll = { isForAll: true };
    expect(draft).toMatchObject({ ScrubIntervalHours: '24', ScrubBytesPerSecond: '' });
    expect(validateDistributedDraft(known, draft, forAll)).toEqual({});
    expect(distributedUpdate(known, draft, forAll)).toEqual({});
    expect(validateDistributedDraft(known, { ...draft, ScrubIntervalHours: '' }, forAll)).toHaveProperty('ScrubIntervalHours');
    expect(fieldsOf(DISTRIBUTED).some((field) => field.isForStorageNodes)).toBe(false);
    const inProcess = { ...DISTRIBUTED, Seeds: [] };
    expect(withStorageNodeValues(inProcess)).toBe(inProcess);
    expect(fieldsOf(inProcess).some((field) => field.isForStorageNodes)).toBe(true);
  });

  it('asks for no restart of controllers, which check no data themselves', () => {
    const waits = controller(1, 'Applied', { RestartRequired: ['RequestHistory.RetentionDays', 'Storage.Distributed.InProcessStorageNode.Scrub.IntervalHours'] });
    expect(withUsefulRestarts(clusterOf({ Controllers: [waits] })).Controllers[0].RestartRequired).toEqual(['RequestHistory.RetentionDays']);
  });

  it('counts storage nodes in the outcome only for these settings', () => {
    const cluster = clusterOf({ StorageNodes: [{ StorageNodeId: 'stn_1', Hostname: 's1', State: 'Failed', Error: 'old' }] });
    expect(clusterOutcome(cluster, { names: ['LogMinimumSeverity'] }).behind).toEqual([]);
    expect(clusterOutcome(cluster, { names: ['DistributedScrubIntervalHours'] }).behind).toHaveLength(1);
  });
});

describe('names and values', () => {
  const t = (...args) => i18n.t(...args);
  const formatters = { number: String };

  it('reads as in the forms, in their units, and an unknown setting by its name', () => {
    expect(settingLabel(t, 'DistributedRepairBytesPerSecond')).toBe('Repair speed limit (MiB per second)');
    expect(settingValue(t, formatters, 'DistributedRepairBytesPerSecond', 104857600)).toBe('100');
    expect(settingLabel(t, 'SomethingNew')).toBe('SomethingNew');
    expect(settingValue(t, formatters, 'ScriptingEnabled', false)).toBe('No');
    expect(settingValue(t, formatters, 'S3BaseDomains', [])).toBe('None');
    expect(settingValue(t, formatters, 'RespNotifyKeyspaceEvents', '')).toBe('None');
  });

  it('has a label for every setting of the forms in every locale', () => {
    const everything = { ...SETTINGS, S3: { BaseDomains: [], DefaultChecksumAlgorithm: 'None', VerifyChunkSignatures: true, AttestEncryptionAtRest: false, MaxUserMetadataBytes: 1 }, Scripting: { Enabled: true } };
    const keys = settingsToShare(everything, null).flatMap((group) => [group.titleKey, ...group.settings.map((setting) => setting.labelKey)]);
    expect(keys.length).toBeGreaterThan(40);
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const key of keys) expect(key.split('.').reduce((value, name) => value?.[name], translation), `${locale} ${key}`).toBeTruthy();
      for (const state of ['Applied', 'Pending', 'Failed', 'Offline']) expect(translation.settings.scope.state[state], `${locale} ${state}`).toBeTruthy();
    }
  });

  it('keeps saved values where a field is locked, and finds what differs', () => {
    expect(withSavedWhere((name) => name === 'A', { A: 2, B: 2 }, { A: 1, B: 1 })).toEqual({ A: 1, B: 2 });
    expect(changedOnly({ A: 1, B: 1 }, { A: 1, B: 2 })).toEqual({ B: 2 });
  });
});
