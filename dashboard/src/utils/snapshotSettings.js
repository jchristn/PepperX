/**
 * The Settings page's Snapshots section (`Snapshots` of `GET /v1.0/admin/settings`, `Snapshots<Name>` in the PUT). The
 * snapshot service reads them on every operation, so each applies at once. The server clamps a number to these bounds.
 */

export const SNAPSHOT_FIELDS = [
  { name: 'Enabled', kind: 'bool' },
  { name: 'MaxPerContainer', kind: 'integer', min: 1, max: 10000 },
  { name: 'MaxCaptureStallMs', kind: 'integer', min: 10, max: 10000 },
  { name: 'CaptureAttempts', kind: 'integer', min: 1, max: 10 },
  { name: 'CloneCopyBatchSize', kind: 'integer', min: 10, max: 10000 },
  { name: 'ExclusiveBytesIntervalSeconds', kind: 'integer', min: 60, max: 86400 },
  { name: 'StaleJobSeconds', kind: 'integer', min: 60, max: 86400 },
];

/** Form state from a settings response; null when the node reports no `Snapshots` block (an older build). */
export function toSnapshotDraft(settings) {
  const block = settings?.Snapshots;
  if (!block) return null;
  return Object.fromEntries(SNAPSHOT_FIELDS.map((field) => [field.name, field.kind === 'bool' ? Boolean(block[field.name]) : String(block[field.name] ?? '')]));
}

/** Validate the draft: `{ [field]: { code, params } }` for each invalid field. */
export function validateSnapshotDraft(draft) {
  const errors = {};
  for (const field of SNAPSHOT_FIELDS) {
    if (field.kind === 'bool') continue;
    const text = String(draft?.[field.name] ?? '').trim();
    const number = Number(text);
    if (text === '' || !Number.isInteger(number)) errors[field.name] = { code: 'settings.storageErrors.integer' };
    else if (number < field.min) errors[field.name] = { code: 'settings.storageErrors.min', params: { min: field.min } };
    else if (number > field.max) errors[field.name] = { code: 'settings.storageErrors.max', params: { max: field.max } };
  }
  return errors;
}

/** The partial update for what changed. */
export function snapshotSettingsUpdate(settings, draft) {
  const original = toSnapshotDraft(settings);
  const update = {};
  if (!original || !draft) return update;
  for (const field of SNAPSHOT_FIELDS) {
    const value = field.kind === 'bool' ? draft[field.name] : String(draft[field.name]).trim();
    if (value !== original[field.name]) update[`Snapshots${field.name}`] = field.kind === 'bool' ? value : Number(value);
  }
  return update;
}
