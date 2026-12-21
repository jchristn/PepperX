/**
 * Container snapshots, clones, and schedules (SNAPSHOTS_AND_CLONES_PLAN.md SN12): the pure helpers the views share.
 *
 * Route inventory (SN12.1): which dashboard view calls which REST route, through which `ApiClient` method.
 *
 * | View | Route | ApiClient |
 * |---|---|---|
 * | Container Snapshots tab (`/data/containers/:c/snapshots`) | `GET /v1.0/containers/{c}/snapshots` | `listSnapshots` |
 * | | `POST /v1.0/containers/{c}/snapshots` | `createSnapshot` |
 * | | `DELETE /v1.0/containers/{c}/snapshots/{s}` | `deleteSnapshot` |
 * | | `POST /v1.0/containers/{c}/snapshots/{s}/rollback` | `rollbackSnapshot` |
 * | | `POST /v1.0/containers/{c}/snapshots/{s}/restore` | `restoreSnapshot` |
 * | | `POST /v1.0/containers/{c}/snapshots/{s}/clone` | `cloneSnapshot` |
 * | | `POST /v1.0/containers/{c}/clone` | `cloneContainer` |
 * | | `GET /v1.0/containers/{c}/clone` (progress of a clone, polled) | `readClone` |
 * | | `GET /v1.0/containers/{c}/snapshot-space` | `snapshotSpace` |
 * | | `GET /v1.0/containers/{c}/snapshot-schedules` | `listSnapshotSchedules` |
 * | | `PUT /v1.0/containers/{c}/snapshot-schedules/{name}` | `putSnapshotSchedule` |
 * | | `DELETE /v1.0/containers/{c}/snapshot-schedules/{name}` | `deleteSnapshotSchedule` |
 * | Snapshot page (`/data/containers/:c/snapshots/:s`) | `GET /v1.0/containers/{c}/snapshots/{s}` | `readSnapshot` |
 * | | `GET /v1.0/containers/{c}/snapshots/{s}/objects` | `listSnapshotObjects` |
 * | | `GET /v1.0/containers/{c}/snapshots/{s}/object` (value, download) | `readSnapshotValue`, `snapshotObjectUrl` |
 * | | `GET /v1.0/containers/{c}/snapshots/{s}/object/metadata` | `readSnapshotObjectMetadata` |
 * | | rollback, restore, clone, delete, `GET .../clone` as on the tab | as above |
 * | Lineage tab (`/data/containers/:c/lineage`) | `GET /v1.0/containers/{c}/lineage` | `containerLineage` |
 * | | `GET /v1.0/containers/{c}/clone` (while the container is still copying) | `readClone` |
 * | Data > Snapshots (`/data/snapshots`) | `GET /v1.0/snapshots` | `listAllSnapshots` |
 * | | `DELETE /v1.0/snapshots/{id}` | `deleteSnapshotById` |
 * | | `POST /v1.0/containers/{c}/snapshots` | `createSnapshot` |
 * | | `GET /v1.0/admin/stats` (`ContainerSnapshots` section) | `statistics` |
 * | Containers (row menu) | none: links to the Snapshots and Lineage tabs | |
 *
 * `GET /v1.0/snapshots/{id}` (`readSnapshotById`) and `GET .../snapshot-schedules/{name}` (`readSnapshotSchedule`) are
 * in the client for completeness; the pages read the lists instead.
 */

/** Snapshot kinds, in the order the filter offers them. */
export const SNAPSHOT_KINDS = ['Manual', 'Scheduled', 'Implicit', 'Safety'];

/** Snapshot and schedule names: 1 to 128 letters, digits, '.', '_', or '-', starting with a letter or digit (as the server checks). */
export const SNAPSHOT_NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/;

/** RetentionDays bounds the server enforces. */
export const SNAPSHOT_RETENTION_LIMITS = { min: 1, max: 36500 };

/** Keep-rule bounds the server enforces. */
export const KEEP_LIMITS = { min: 0, max: 10000 };

/** Keys one restore call takes at most. */
export const MAX_RESTORE_KEYS = 1000;

/** Cron shortcuts the server accepts besides five UTC fields. */
export const CRON_PRESETS = ['@hourly', '@daily', '@weekly', '@monthly'];

/** The keep rules of a schedule, as `[field, translation key]`. */
export const KEEP_RULES = [
  ['KeepLast', 'snapshots.keepLast'],
  ['KeepHourly', 'snapshots.keepHourly'],
  ['KeepDaily', 'snapshots.keepDaily'],
  ['KeepWeekly', 'snapshots.keepWeekly'],
];

/** Badge tone for a snapshot state. */
export function snapshotTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  if (state === 'Deleting') return 'warning';
  return 'info';
}

/** Badge tone for a clone state. */
export function cloneTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  return 'info';
}

/** A clone's copy as a 0..1 ratio. */
export function cloneProgress(clone) {
  if (!clone) return 0;
  if (clone.State === 'Ready') return 1;
  if (Number.isFinite(clone.PercentComplete)) return Math.max(0, Math.min(1, clone.PercentComplete / 100));
  if (clone.TotalObjects > 0) return Math.min(1, clone.CopiedObjects / clone.TotalObjects);
  return 0;
}

/** Whether a snapshot is still changing on the server (so a list keeps re-reading it). */
export function isSnapshotBusy(snapshot) {
  return snapshot?.State === 'Capturing' || snapshot?.State === 'Deleting';
}

/**
 * Whether an error means this node has no snapshots at all: no metadata database (`NotSupportedInMode`) or
 * `Snapshots.Enabled` off (`SnapshotsDisabled`). The views then explain instead of showing an error banner.
 */
export function isSnapshotsUnavailable(error) {
  return Boolean(error && error.status === 409 && (error.errorType === 'NotSupportedInMode' || error.errorType === 'SnapshotsDisabled'));
}

/** Validate a snapshot or schedule name; blank is allowed only when `optional`. Answers a translation key or null. */
export function validateSnapshotName(value, { optional = false } = {}) {
  const name = String(value ?? '').trim();
  if (!name) return optional ? null : 'snapshots.nameRequired';
  return SNAPSHOT_NAME_PATTERN.test(name) ? null : 'snapshots.nameInvalid';
}

/**
 * The create form's expiry as request fields. `mode` is 'never', 'days' (RetentionDays), or 'at' (a `datetime-local`
 * string in the operator's time zone). Answers `{ fields }` or `{ error }` (a translation key).
 */
export function snapshotExpiryFields(mode, { retentionDays, expiresAt, now = Date.now() } = {}) {
  if (mode === 'days') {
    const days = Number(String(retentionDays ?? '').trim());
    if (String(retentionDays ?? '').trim() === '' || !Number.isInteger(days) || days < SNAPSHOT_RETENTION_LIMITS.min || days > SNAPSHOT_RETENTION_LIMITS.max) {
      return { error: 'snapshots.retentionInvalid' };
    }
    return { fields: { retentionDays: days } };
  }
  if (mode === 'at') {
    const date = String(expiresAt ?? '').trim() ? new Date(expiresAt) : null;
    if (!date || Number.isNaN(date.getTime()) || date.getTime() <= now) return { error: 'snapshots.expiresInvalid' };
    return { fields: { expiresUtc: date.toISOString() } };
  }
  return { fields: {} };
}

/** Split the restore form's key list: one key per line, blank lines dropped, duplicates removed, order kept. */
export function parseKeyList(text) {
  const seen = new Set();
  const keys = [];
  for (const line of String(text ?? '').split(/\r?\n/)) {
    if (line === '' || line.trim() === '' || seen.has(line)) continue;
    seen.add(line);
    keys.push(line);
  }
  return keys;
}

/** Validate a keep-rule draft: blank (not set) or a whole number in KEEP_LIMITS. */
export function validKeep(value) {
  const text = String(value ?? '').trim();
  if (text === '') return true;
  const number = Number(text);
  return Number.isInteger(number) && number >= KEEP_LIMITS.min && number <= KEEP_LIMITS.max;
}

/**
 * A light check of a cron draft before the server sees it: a preset, or five whitespace-separated fields. The
 * server parses it fully and answers 400 with what is wrong.
 */
export function looksLikeCron(value) {
  const text = String(value ?? '').trim();
  if (!text) return false;
  if (CRON_PRESETS.includes(text.toLowerCase())) return true;
  return text.split(/\s+/).length === 5;
}

/** The URL of a container's Snapshots tab, Lineage tab, or one snapshot's page. */
export function containerTabPath(container, tab = null) {
  const base = `/data/containers/${encodeURIComponent(container)}`;
  return tab ? `${base}/${tab}` : base;
}

export function snapshotPath(container, snapshot) {
  return `${containerTabPath(container, 'snapshots')}/${encodeURIComponent(snapshot)}`;
}
