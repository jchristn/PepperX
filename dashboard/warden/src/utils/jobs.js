/**
 * The rules behind the Jobs page: every kind of background job in one queue (`/v1.0/admin/jobs`), the schedules that
 * enqueue them, and the loops that drive them.
 */

/** Kinds the controller knows today. The page asks the server for its list and falls back to this one. */
export const ALL_JOB_KINDS = [
  'Rename',
  'FileDelete',
  'DeferredDelete',
  'ExpirySweep',
  'Backup',
  'Restore',
  'BackupDelete',
  'Clone',
  'SnapshotRollback',
  'SnapshotRestore',
  'SnapshotDelete',
  'ContainerDelete',
  'TombstoneSweep',
  'ShardDelete',
  'Compaction',
  'StorageHealth',
  'ClusterCleanup',
  'HistoryPrune',
  'MultipartExpiry',
  'ExtentCleanup',
  'UnreferencedFiles',
  'BackupRetention',
  'SnapshotSchedule',
  'SnapshotMaintenance',
  'SnapshotManifests',
  'VersionRetention',
  'ManifestPass',
  'StructuredSnapshotPickup',
  'AnalyticsRetention',
  'Repair',
  'Drain',
  'Reprotect',
  'Rebalance',
  'OrphanPurge',
];

/** Data protection kinds: they also have their own page, Storage jobs, with the extents that failed. */
export const STORAGE_JOB_KINDS = ['Repair', 'Drain', 'Reprotect', 'Rebalance', 'OrphanPurge'];

export const LIVENESS_STATES = ['Healthy', 'Degraded', 'Stalled', 'Stopped'];

export const LIVENESS_TONES = { Healthy: 'success', Degraded: 'warning', Stalled: 'danger', Stopped: 'neutral' };

/** The range of `IntervalSeconds` that the server takes: 1 second to 30 days. */
export const INTERVAL_LIMITS = { min: 1, max: 2592000 };

/** Milliseconds in a second, to show durations that the API counts in seconds. */
export const MS_PER_SECOND = 1000;

/** The Cancel and Retry buttons of a job: Cancel only when the server says it can be cancelled, Retry only when it failed. */
export function jobButtons(job) {
  return { cancel: job?.Cancellable === true, retry: job?.State === 'Failed' };
}

/** Whether a job is a data protection job, by its kind or by the kind list of the server. */
export function isStorageJob(job, kinds = []) {
  const info = kinds.find((kind) => kind.Kind === job?.Kind);
  return info ? info.Storage === true : STORAGE_JOB_KINDS.includes(job?.Kind);
}

/** Jobs that wait for a controller or that one holds, by kind summed up. */
export function openJobCount(summary) {
  return (summary?.Kinds ?? []).reduce((sum, kind) => sum + (kind.Queued ?? 0) + (kind.Running ?? 0), 0);
}

/** The totals row of the summary per kind: counts and units per second summed, the largest lag. */
export function summaryTotals(summary) {
  const kinds = summary?.Kinds ?? [];
  const sum = (field) => kinds.reduce((total, kind) => total + (kind[field] ?? 0), 0);
  return {
    Queued: sum('Queued'),
    Running: sum('Running'),
    Failed: sum('Failed'),
    LagSeconds: Math.max(summary?.LagSeconds ?? 0, ...kinds.map((kind) => kind.LagSeconds ?? 0)),
    UnitsPerSecond: sum('UnitsPerSecond'),
  };
}

/** The kind names for the filter: the server's list when it has one, else the known kinds. */
export function kindNames(kinds) {
  return kinds?.length ? kinds.map((kind) => kind.Kind) : ALL_JOB_KINDS;
}

/** The form of a schedule's timing, from the schedule. */
export function scheduleDraft(schedule) {
  const isCron = Boolean(schedule?.Cron);
  return {
    mode: isCron ? 'cron' : 'interval',
    interval: schedule?.IntervalSeconds ? String(schedule.IntervalSeconds) : '',
    cron: schedule?.Cron ?? '',
  };
}

/**
 * The body of the PUT for a timing form, or `{ error }` with the field and the key of its message. A schedule has an
 * interval or a cron expression, never both.
 */
export function scheduleTimingRequest(draft) {
  if (draft.mode === 'cron') {
    const cron = draft.cron.trim();
    if (!cron) return { error: { field: 'cron', key: 'jobs.schedules.cronInvalid' } };
    return { body: { Cron: cron } };
  }
  const text = String(draft.interval).trim();
  const seconds = Number(text);
  if (!/^\d+$/.test(text) || seconds < INTERVAL_LIMITS.min || seconds > INTERVAL_LIMITS.max) {
    return { error: { field: 'interval', key: 'jobs.schedules.intervalInvalid' } };
  }
  return { body: { IntervalSeconds: seconds } };
}

/** A job's progress in percent: `Progress` is a fraction from 0 to 1 (0 while the total is unknown). */
export function jobPercent(job) {
  const fraction = Number(job?.Progress ?? 0);
  return Number.isFinite(fraction) ? Math.min(100, Math.max(0, fraction * 100)) : 0;
}
