/**
 * The Jobs page (FP3.10): the summary per kind, the jobs with their filters, one job's detail with Cancel and Retry
 * (enabled by `Cancellable` and by a Failed state), the schedules, and the liveness loops; and the API calls behind it.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import ApiClient, { ApiError } from '../../utils/api.js';
import resources from '../../i18n/resources.js';
import { ALL_JOB_KINDS, jobButtons, jobPercent, openJobCount, scheduleDraft, scheduleTimingRequest, summaryTotals } from '../../utils/jobs.js';
import JobsView from '../../views/JobsView.jsx';

const page = (items) => ({ items, totalCount: items.length });

const job = (fields = {}) => ({
  Id: 'job_1',
  Kind: 'Rename',
  State: 'Running',
  Priority: 0,
  ContainerName: 'photos',
  Unit: 'keys',
  UnitsDone: 1500,
  UnitsTotal: 3000,
  BytesDone: 0,
  BytesTotal: 0,
  Progress: 0.5,
  OwnerNodeId: 'nod_owner',
  LeaseExpiresUtc: '2026-12-25T10:05:00Z',
  LeaseEpoch: 7,
  Attempts: 1,
  NextAttemptUtc: '2026-12-25T10:00:00Z',
  Error: null,
  ErrorCode: null,
  CancelRequested: false,
  Cancellable: false,
  Payload: { OldPrefix: 'a/', NewPrefix: 'b/' },
  CreatedUtc: '2026-12-25T10:00:00Z',
  StartedUtc: '2026-12-25T10:00:01Z',
  LastUpdateUtc: '2026-12-25T10:01:00Z',
  ...fields,
});

const SWEEP = job({ Id: 'job_2', Kind: 'ExpirySweep', State: 'Running', Unit: 'objects', Cancellable: true, ContainerName: null, Payload: null });
const FAILED = job({ Id: 'job_3', Kind: 'Rename', State: 'Failed', Cancellable: true, Error: 'disk full', ErrorCode: 'StorageFull', OwnerNodeId: null });

const SUMMARY = {
  Pending: 4,
  Failed: 1,
  LagSeconds: 90,
  Kinds: [
    { Kind: 'Rename', Queued: 1, Running: 1, Failed: 1, LagSeconds: 90, UnitsPerSecond: 120.5 },
    { Kind: 'ExpirySweep', Queued: 0, Running: 1, Failed: 0, LagSeconds: 10, UnitsPerSecond: 30 },
  ],
  TimestampUtc: '2026-12-25T10:02:00Z',
};

const KINDS = [
  { Kind: 'Rename', Unit: 'keys', Cancellable: false, Retryable: true, Concurrency: 1, Storage: false },
  { Kind: 'ExpirySweep', Unit: 'objects', Cancellable: true, Retryable: true, Concurrency: 1, Storage: false },
  { Kind: 'Repair', Unit: 'extents', Cancellable: false, Retryable: true, Concurrency: 1, Storage: true },
];

const schedule = (fields = {}) => ({
  Id: 'jsc_1',
  Name: 'expiry-sweep',
  Kind: 'ExpirySweep',
  Enabled: true,
  IntervalSeconds: 300,
  Cron: null,
  Overridden: false,
  NextRunUtc: '2026-12-25T10:05:00Z',
  LastRunUtc: '2026-12-25T10:00:00Z',
  LastJobId: 'job_2',
  LastResult: 'Completed',
  LastError: null,
  Runs: 12,
  Failures: 0,
  Skipped: 0,
  ...fields,
});

const LOOPS = [
  { Name: 'jobs.scheduler', State: 'Healthy', ExpectedIntervalMs: 1000, LastTickUtc: '2026-12-25T10:01:59Z', SecondsSinceTick: 1, Ticks: 500, Failures: 0, LastError: null },
  { Name: 'files.handle-lease', State: 'Stalled', ExpectedIntervalMs: 5000, LastTickUtc: '2026-12-25T09:00:00Z', SecondsSinceTick: 3720, Ticks: 20, Failures: 3, LastError: 'lease table locked' },
  { Name: 'events.listener', State: 'Healthy', ExpectedIntervalMs: 0, LastTickUtc: null, SecondsSinceTick: 90, Ticks: 0, Failures: 0, LastError: null },
];

function fakeClient(overrides = {}) {
  return {
    jobs: vi.fn(async () => page([job(), SWEEP, FAILED])),
    jobSummary: vi.fn(async () => SUMMARY),
    jobKinds: vi.fn(async () => KINDS),
    job: vi.fn(async (id) => [job(), SWEEP, FAILED].find((item) => item.Id === id)),
    cancelJob: vi.fn(async (id) => ({ ...SWEEP, Id: id, CancelRequested: true })),
    retryJob: vi.fn(async (id) => ({ ...FAILED, Id: id, State: 'Queued' })),
    jobSchedules: vi.fn(async () => [schedule(), schedule({ Id: 'jsc_2', Name: 'deferred-delete', Kind: 'DeferredDelete', IntervalSeconds: null, Cron: '*/5 * * * *', Overridden: true, Enabled: false })]),
    updateJobSchedule: vi.fn(async (id, request) => ({ ...schedule(), ...request })),
    runJobSchedule: vi.fn(async () => job({ Id: 'job_9', ScheduleId: 'jsc_1' })),
    livenessLoops: vi.fn(async () => LOOPS),
    ...overrides,
  };
}

function renderWith(client, { url = '/jobs' } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode: 'Durable', endpoint: 'http://127.0.0.1:8000', serverInfo: { Name: 'PepperX', Mode: 'Durable' }, mayDelete: () => true }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path="*" element={<JobsView />} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  window.localStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe('job rules', () => {
  it('enables Cancel only for a cancellable job and Retry only for a failed one', () => {
    expect(jobButtons(job({ Cancellable: true }))).toEqual({ cancel: true, retry: false });
    expect(jobButtons(job({ State: 'Failed', Cancellable: false }))).toEqual({ cancel: false, retry: true });
    expect(jobButtons(job({ State: 'Completed' }))).toEqual({ cancel: false, retry: false });
    expect(jobButtons(null)).toEqual({ cancel: false, retry: false });
  });

  it('reads progress as a fraction', () => {
    expect(jobPercent(job({ Progress: 0.25 }))).toBe(25);
    expect(jobPercent(job({ Progress: 0 }))).toBe(0);
    expect(jobPercent({})).toBe(0);
  });

  it('sums the kinds and keeps the largest lag', () => {
    expect(summaryTotals(SUMMARY)).toEqual({ Queued: 1, Running: 2, Failed: 1, LagSeconds: 90, UnitsPerSecond: 150.5 });
    expect(openJobCount(SUMMARY)).toBe(3);
    expect(openJobCount(null)).toBe(0);
  });

  it('builds a timing request with an interval or a cron expression, never both', () => {
    expect(scheduleDraft(schedule())).toEqual({ mode: 'interval', interval: '300', cron: '' });
    expect(scheduleDraft(schedule({ IntervalSeconds: null, Cron: '0 * * * *' }))).toEqual({ mode: 'cron', interval: '', cron: '0 * * * *' });
    expect(scheduleTimingRequest({ mode: 'interval', interval: '600', cron: 'x' })).toEqual({ body: { IntervalSeconds: 600 } });
    expect(scheduleTimingRequest({ mode: 'cron', interval: '600', cron: ' 0 * * * * ' })).toEqual({ body: { Cron: '0 * * * *' } });
    expect(scheduleTimingRequest({ mode: 'interval', interval: '0', cron: '' }).error.field).toBe('interval');
    expect(scheduleTimingRequest({ mode: 'interval', interval: '2592001', cron: '' }).error.field).toBe('interval');
    expect(scheduleTimingRequest({ mode: 'interval', interval: '1.5', cron: '' }).error.field).toBe('interval');
    expect(scheduleTimingRequest({ mode: 'cron', interval: '', cron: '  ' }).error.field).toBe('cron');
  });
});

describe('Jobs page', () => {
  it('lists jobs of every kind with their progress, and the summary with totals', async () => {
    renderWith(fakeClient());
    const table = await screen.findByRole('button', { name: 'Actions for job job_1' });
    const row = table.closest('tr');
    expect(within(row).getByText('Folder rename')).toBeInTheDocument();
    expect(within(row).getByText('1,500 of 3,000 keys')).toBeInTheDocument();
    expect(within(row).getByText('photos')).toBeInTheDocument();
    expect(within(screen.getByRole('button', { name: 'Actions for job job_3' }).closest('tr')).getByText('disk full')).toBeInTheDocument();
    expect(screen.getByText('Pending').closest('article')).toHaveTextContent('4');
    const total = screen.getByText('Total').closest('tr');
    expect(within(total).getByText('150.5')).toBeInTheDocument();
    expect(within(total).getByText('2')).toBeInTheDocument();
  });

  it('filters by kind, state, and container, and a kind in the summary filters too', async () => {
    const client = fakeClient();
    renderWith(client);
    await screen.findByRole('button', { name: 'Actions for job job_1' });
    expect(within(screen.getByLabelText('Kind')).getByRole('option', { name: 'Expiry sweep' })).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Kind'), { target: { value: 'ExpirySweep' } });
    fireEvent.change(screen.getByLabelText('State'), { target: { value: 'Failed' } });
    fireEvent.change(screen.getByLabelText('Container'), { target: { value: 'photos' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => expect(client.jobs).toHaveBeenLastCalledWith(expect.objectContaining({ kind: 'ExpirySweep', state: 'Failed', container: 'photos', skip: 0 })));
    // The summary comes first: its kind names filter the list.
    fireEvent.click(screen.getAllByRole('button', { name: 'Folder rename' })[0]);
    await waitFor(() => expect(client.jobs).toHaveBeenLastCalledWith(expect.objectContaining({ kind: 'Rename', state: '', container: '' })));
  });

  it('opens a running job that cannot be cancelled: Cancel and Retry are both off', async () => {
    renderWith(fakeClient(), { url: '/jobs?job=job_1' });
    const dialog = await screen.findByRole('dialog');
    await within(dialog).findByText('nod_owner');
    expect(within(dialog).getByRole('button', { name: 'Cancel job' })).toBeDisabled();
    expect(within(dialog).getByRole('button', { name: 'Retry' })).toBeDisabled();
    expect(within(dialog).getByText('1,500 of 3,000 keys')).toBeInTheDocument();
    expect(within(dialog).getByText('Lease epoch').nextElementSibling).toHaveTextContent('7');
    expect(within(dialog).getByText(/NewPrefix/)).toBeInTheDocument();
  });

  it('cancels a cancellable job after asking', async () => {
    const client = fakeClient();
    const notify = renderWith(client, { url: '/jobs?job=job_2' });
    const dialog = await screen.findByRole('dialog');
    const cancel = await within(dialog).findByRole('button', { name: 'Cancel job' });
    await waitFor(() => expect(cancel).toBeEnabled());
    expect(within(dialog).getByRole('button', { name: 'Retry' })).toBeDisabled();
    fireEvent.click(cancel);
    const confirm = await screen.findByText('Cancel this job?');
    fireEvent.click(within(confirm.closest('[role="dialog"]')).getByRole('button', { name: 'Cancel job' }));
    await waitFor(() => expect(client.cancelJob).toHaveBeenCalledWith('job_2'));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('The job will stop.', 'success'));
  });

  it('retries a failed job, and says why the server refused', async () => {
    const client = fakeClient();
    const notify = renderWith(client, { url: '/jobs?job=job_3' });
    const dialog = await screen.findByRole('dialog');
    const retry = await within(dialog).findByRole('button', { name: 'Retry' });
    await waitFor(() => expect(retry).toBeEnabled());
    expect(within(dialog).getByText('StorageFull')).toBeInTheDocument();
    fireEvent.click(retry);
    await waitFor(() => expect(client.retryJob).toHaveBeenCalledWith('job_3'));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('The job is queued again.', 'success'));
    cleanup();
    const refused = fakeClient({ retryJob: vi.fn().mockRejectedValue(new ApiError(409, 'Conflict', 'not failed')) });
    const told = renderWith(refused, { url: '/jobs?job=job_3' });
    const again = await within(await screen.findByRole('dialog')).findByRole('button', { name: 'Retry' });
    await waitFor(() => expect(again).toBeEnabled());
    fireEvent.click(again);
    await waitFor(() => expect(told).toHaveBeenCalledWith('The job changed in the meantime. Refresh the page and try again.', 'danger'));
  });

  it('offers Cancel and Retry in the row menu by the same rules', async () => {
    renderWith(fakeClient());
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for job job_1' }));
    expect(screen.getByRole('menuitem', { name: /^Retry/ })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('menuitem', { name: /^Cancel job/ })).toHaveAttribute('aria-disabled', 'true');
  });

  it('turns a schedule off, runs it now, and resets a changed one', async () => {
    const client = fakeClient();
    const notify = renderWith(client);
    const toggle = await screen.findByRole('checkbox', { name: 'Enable expiry-sweep' });
    expect(toggle).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Enable deferred-delete' })).not.toBeChecked();
    expect(screen.getByText('Every 5 minutes')).toBeInTheDocument();
    expect(screen.getByText('*/5 * * * *')).toBeInTheDocument();
    fireEvent.click(toggle);
    await waitFor(() => expect(client.updateJobSchedule).toHaveBeenCalledWith('jsc_1', { Enabled: false }));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('expiry-sweep is off.', 'success'));

    fireEvent.click(screen.getByRole('button', { name: 'Actions for schedule expiry-sweep' }));
    expect(screen.getByRole('menuitem', { name: /^Reset to defaults/ })).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(screen.getByRole('menuitem', { name: 'Run now' }));
    await waitFor(() => expect(client.runJobSchedule).toHaveBeenCalledWith('jsc_1'));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('expiry-sweep queued job job_9.', 'success'));

    fireEvent.click(screen.getByRole('button', { name: 'Actions for schedule deferred-delete' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Reset to defaults' }));
    const confirm = await screen.findByText('Reset deferred-delete?');
    fireEvent.click(within(confirm.closest('[role="dialog"]')).getByRole('button', { name: 'Reset' }));
    await waitFor(() => expect(client.updateJobSchedule).toHaveBeenCalledWith('jsc_2', { Reset: true }));
  });

  it('edits the timing: checks the interval, then saves it or a cron expression', async () => {
    const client = fakeClient();
    renderWith(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for schedule expiry-sweep' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Edit timing' }));
    const interval = await screen.findByLabelText('Interval in seconds');
    expect(interval).toHaveValue(300);
    fireEvent.change(interval, { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Enter a whole number from 1 to 2,592,000.')).toBeInTheDocument();
    expect(client.updateJobSchedule).not.toHaveBeenCalled();
    fireEvent.change(interval, { target: { value: '600' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateJobSchedule).toHaveBeenCalledWith('jsc_1', { IntervalSeconds: 600 }));

    fireEvent.click(screen.getByRole('button', { name: 'Actions for schedule expiry-sweep' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Edit timing' }));
    fireEvent.click(await screen.findByLabelText('Cron expression'));
    fireEvent.change(screen.getByRole('textbox', { name: /Cron expression/ }), { target: { value: '0 3 * * *' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateJobSchedule).toHaveBeenCalledWith('jsc_1', { Cron: '0 3 * * *' }));
  });

  it('shows the liveness loops: state, ticks, failures, and the last error', async () => {
    renderWith(fakeClient());
    const waiting = (await screen.findByText('events.listener')).closest('tr');
    expect(within(waiting).getByText('Waits for events')).toBeInTheDocument();
    const stalled = (await screen.findByText('files.handle-lease')).closest('tr');
    expect(within(stalled).getByText('Stalled')).toBeInTheDocument();
    expect(within(stalled).getByText('lease table locked')).toBeInTheDocument();
    expect(within(stalled).getByText('3')).toBeInTheDocument();
    expect(within(screen.getByText('jobs.scheduler').closest('tr')).getByText('Healthy')).toBeInTheDocument();
  });

  it('keeps the jobs when one card fails, and links to the Storage jobs page', async () => {
    renderWith(fakeClient({ livenessLoops: vi.fn().mockRejectedValue(new ApiError(500, 'InternalError', 'boom')) }));
    await screen.findByRole('button', { name: 'Actions for job job_1' });
    expect(screen.getByText('This part could not be loaded.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Storage jobs' })).toHaveAttribute('href', '/storage/jobs');
  });

  it('says when the controller has no jobs routes', async () => {
    renderWith(fakeClient({ jobs: vi.fn().mockRejectedValue(new ApiError(404, 'NotFound', 'No matching route.')) }));
    expect(await screen.findByText(/does not answer the jobs routes/)).toBeInTheDocument();
  });
});

describe('job catalogs', () => {
  it('names every kind and unit of the API in every locale', () => {
    const units = ['keys', 'objects', 'extents', 'backups', 'files', 'reads', 'records', 'shards', 'snapshots', 'uploads', 'values', 'versions'];
    expect(ALL_JOB_KINDS).toHaveLength(33);
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const kind of ALL_JOB_KINDS) expect(translation.jobs.kind[kind], `${locale} jobs.kind.${kind}`).toBeTruthy();
      for (const unit of units) expect(translation.jobs.unit[unit], `${locale} jobs.unit.${unit}`).toBeTruthy();
      expect(translation.jobs.liveness.waits, `${locale} jobs.liveness.waits`).toBeTruthy();
    }
  });
});

describe('jobs API', () => {
  const okJson = (payload, status = 200) => ({ ok: true, status, text: async () => JSON.stringify(payload) });

  it('calls every route of /v1.0/admin/jobs', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Objects: [], TotalRecords: 0 }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient('http://node:8000');
    await client.jobs({ kind: 'Rename', state: 'Failed', pageSize: 10, skip: 20 });
    await client.enumerateJobs({ kind: 'Rename', container: '', scheduleId: 'jsc_1', pageSize: 5 });
    await client.jobSummary();
    await client.jobKinds();
    await client.job('job_1');
    await client.cancelJob('job_1');
    await client.retryJob('job_1');
    await client.jobSchedules();
    await client.jobSchedule('expiry-sweep');
    await client.updateJobSchedule('expiry-sweep', { Reset: true });
    await client.runJobSchedule('jsc_1');
    await client.livenessLoops();
    const calls = fetchMock.mock.calls.map(([url, init]) => `${init.method} ${url.replace('http://node:8000', '')}`);
    expect(calls).toEqual([
      'GET /v1.0/admin/jobs?maxResults=10&skip=20&kind=Rename&state=Failed',
      'POST /v1.0/admin/jobs/enumerate',
      'GET /v1.0/admin/jobs/summary',
      'GET /v1.0/admin/jobs/kinds',
      'GET /v1.0/admin/jobs/job_1',
      'POST /v1.0/admin/jobs/job_1/cancel',
      'POST /v1.0/admin/jobs/job_1/retry',
      'GET /v1.0/admin/jobs/schedules',
      'GET /v1.0/admin/jobs/schedules/expiry-sweep',
      'PUT /v1.0/admin/jobs/schedules/expiry-sweep',
      'POST /v1.0/admin/jobs/schedules/jsc_1/run',
      'GET /v1.0/admin/jobs/liveness',
    ]);
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Kind: 'Rename', ScheduleId: 'jsc_1', MaxResults: 5, Skip: 0 });
    expect(JSON.parse(fetchMock.mock.calls[9][1].body)).toEqual({ Reset: true });
  });
});
