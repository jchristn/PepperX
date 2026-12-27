/**
 * The Settings Files fields (design/files/UX.md, "Settings"): how each maps onto the settings response's `Files` block
 * and the partial update with its flat name, whether it applies live, and bounds that match the server's.
 * `EnforceModeBits`, `MaxLinkCount`, and `MaxSymlinkDepth` are on the NFS card (`utils/nfsSettings.js`).
 */

import { octalMode, parseMode } from './files.js';

const field = (name, min, max, { live = true, kind = 'integer', unit = null } = {}) => ({
  name,
  update: `Files${name}`,
  setting: `Files.${name}`,
  min,
  max,
  live,
  kind,
  unit,
});

/** Each group is one part of the card, in order. A `mode` is typed and shown in octal. */
export const FILES_GROUPS = [
  {
    key: 'data',
    fields: [
      field('PieceBytes', 1048576, 67108864, { unit: 'bytes' }),
      field('InlineMaxBytes', 0, 65536, { unit: 'bytes' }),
      field('ManifestCheckpointEvery', 1, 4096),
      field('CompactionMaxBytesPerSecond', 0, 4294967296, { unit: 'bytes' }),
    ],
  },
  {
    key: 'defaults',
    fields: [field('DefaultUid', 0, 4294967294), field('DefaultGid', 0, 4294967294), field('DefaultFileMode', 0, 4095, { kind: 'mode' }), field('DefaultDirectoryMode', 0, 4095, { kind: 'mode' })],
  },
  {
    key: 'writes',
    fields: [field('WriteBackMaxBytes', 16777216, 17179869184, { unit: 'bytes' }), field('WriteBackMaxAgeMs', 100, 60000), field('LockLeaseSeconds', 15, 600), field('RecallTimeoutSeconds', 1, 90)],
  },
  {
    key: 'work',
    fields: [
      field('RenameBatchKeys', 10, 100000),
      field('RenameWorkers', 0, 16, { live: false }),
      field('DeferredDeleteIntervalSeconds', 1, 3600),
      field('DeferredDeleteBatchSize', 1, 10000),
      field('DeferredDeleteWorkers', 0, 16, { live: false }),
      field('EntryCacheEntries', 0, 10000000),
      field('FeatureCheckIntervalSeconds', 1, 3600),
    ],
  },
];

export const FILES_FIELDS = FILES_GROUPS.flatMap((group) => group.fields);
export const FILES_FIELD = Object.fromEntries(FILES_FIELDS.map((entry) => [entry.name, entry]));

/** Whether this controller reports the setting; an older one leaves the newer ones out. */
export function hasFilesField(settings, entry) {
  return Number.isInteger(settings?.Files?.[entry.name]);
}

/** Form state from a settings response; null when the controller reports no `Files` block. */
export function toFilesDraft(settings) {
  if (!settings?.Files) return null;
  return Object.fromEntries(
    FILES_FIELDS.map((entry) => {
      const value = settings.Files[entry.name];
      if (!Number.isInteger(value)) return [entry.name, ''];
      return [entry.name, entry.kind === 'mode' ? octalMode(value) : String(value)];
    }),
  );
}

/** The number a field's text stands for, or null when it is not one. */
export function filesValue(entry, text) {
  const value = String(text ?? '').trim();
  if (entry.kind === 'mode') return /^[0-7]{1,4}$/.test(value) ? parseMode(parseInt(value, 8)) : null;
  return /^\d+$/.test(value) ? Number(value) : null;
}

/** `{ [field]: { code, params } }` for each invalid field. */
export function validateFilesDraft(draft, settings) {
  const errors = {};
  for (const entry of FILES_FIELDS) {
    if (!hasFilesField(settings, entry)) continue;
    const value = filesValue(entry, draft?.[entry.name]);
    if (value === null) errors[entry.name] = { code: entry.kind === 'mode' ? 'permissions.invalidOctal' : 'settings.storageErrors.integer' };
    else if (value < entry.min) errors[entry.name] = { code: 'settings.storageErrors.min', params: { min: entry.min } };
    else if (value > entry.max) errors[entry.name] = { code: 'settings.storageErrors.max', params: { max: entry.max } };
  }
  return errors;
}

/** The partial update for what changed, with the flat names. Text that is no number counts as a change, for `validate`. */
export function filesUpdate(settings, draft) {
  const update = {};
  if (!settings?.Files || !draft) return update;
  for (const entry of FILES_FIELDS) {
    if (!hasFilesField(settings, entry)) continue;
    const value = filesValue(entry, draft[entry.name]);
    if (value !== settings.Files[entry.name]) update[entry.update] = value;
  }
  return update;
}
