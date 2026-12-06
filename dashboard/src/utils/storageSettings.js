/**
 * The v0.2.0 Storage settings (M16-08): the editable fields, how each maps onto the settings response
 * and the partial update, whether a change applies live or at the next start, and validation.
 *
 * The live-or-restart rule mirrors `SettingsUpdateService.Classify` on the server, so the form can label
 * each field before saving; after saving, the server's own `AppliedLive` and `RestartRequired` lists are
 * what the view reports.
 */

import { EVICTION_POLICIES, NOTIFY_PATTERN, composeNotifyFlags, parseNotifyFlags } from './valueTypes.js';

/**
 * Each field: the draft name, where its value lives in the settings response, the update property, its
 * kind, the mode it belongs to (`Memory`, `Durable`, or null for both), its bounds, and when it is live.
 */
export const STORAGE_FIELDS = [
  { name: 'MemoryMaxMemoryBytes', read: (s) => s?.Memory?.MaxMemoryBytes, kind: 'integer', min: 0, mode: 'Memory', live: 'memory' },
  { name: 'MemoryEvictionPolicy', read: (s) => s?.Memory?.EvictionPolicy, kind: 'policy', mode: 'Memory', live: 'memory' },
  { name: 'MemoryEvictionSampleSize', read: (s) => s?.Memory?.EvictionSampleSize, kind: 'integer', min: 1, max: 64, mode: 'Memory', live: 'memory' },
  { name: 'MemoryActiveExpiryIntervalMs', read: (s) => s?.Memory?.ActiveExpiryIntervalMs, kind: 'integer', min: 1, mode: 'Memory', live: 'memory' },
  { name: 'MemoryActiveExpirySampleSize', read: (s) => s?.Memory?.ActiveExpirySampleSize, kind: 'integer', min: 1, mode: 'Memory', live: 'memory' },
  { name: 'MemoryMaxObjectBytes', read: (s) => s?.Memory?.MaxObjectBytes, kind: 'integer', min: 1, mode: 'Memory', live: 'memory' },
  { name: 'MemoryLockStripes', read: (s) => s?.Memory?.LockStripes, kind: 'integer', min: 1, mode: 'Memory', live: 'never' },
  { name: 'StructuredSnapshotDelaySeconds', read: (s) => s?.StructuredValues?.StructuredSnapshotDelaySeconds, kind: 'integer', min: 0, mode: 'Durable', live: 'durable' },
  { name: 'MaxStructuredWriteBytes', read: (s) => s?.StructuredValues?.MaxStructuredWriteBytes, kind: 'integer', min: 1, mode: null, live: 'always' },
  { name: 'MaxRenderMembers', read: (s) => s?.StructuredValues?.MaxRenderMembers, kind: 'integer', min: 1, mode: null, live: 'always' },
  { name: 'MaxJsonDocumentBytes', read: (s) => s?.StructuredValues?.MaxJsonDocumentBytes, kind: 'integer', min: 1, mode: null, live: 'always' },
  { name: 'VectorExactScanThreshold', read: (s) => s?.StructuredValues?.VectorExactScanThreshold, kind: 'integer', min: 0, max: 1000000, mode: null, live: 'durable' },
  { name: 'RespNotifyKeyspaceEvents', read: (s) => s?.RespDataTypes?.NotifyKeyspaceEvents, kind: 'flags', mode: null, live: 'always' },
  { name: 'RespMaxTransactionCommands', read: (s) => s?.RespDataTypes?.MaxTransactionCommands, kind: 'integer', min: 1, mode: null, live: 'always' },
  { name: 'RespMaxSubscriptionsPerConnection', read: (s) => s?.RespDataTypes?.MaxSubscriptionsPerConnection, kind: 'integer', min: 1, mode: null, live: 'never' },
  { name: 'RespPubSubOutputBufferBytes', read: (s) => s?.RespDataTypes?.PubSubOutputBufferBytes, kind: 'integer', min: 1, mode: null, live: 'never' },
  { name: 'RespStreamNodeMaxEntries', read: (s) => s?.RespDataTypes?.StreamNodeMaxEntries, kind: 'integer', min: 0, max: 1000000, mode: null, live: 'always' },
];

/** Whether a change to `field` takes effect at once on a node running in `mode`. */
export function appliesLive(field, mode) {
  switch (field.live) {
    case 'always':
      return true;
    case 'memory':
      return mode === 'Memory';
    case 'durable':
      return mode === 'Durable';
    default:
      return false;
  }
}

/** Form state from a settings response: every field as text (numbers) or its string, plus the mode. */
export function toStorageDraft(settings) {
  const draft = { Mode: settings?.Mode ?? 'Durable' };
  for (const field of STORAGE_FIELDS) {
    const value = field.read(settings);
    draft[field.name] = value === undefined || value === null ? '' : String(value);
  }
  return draft;
}

/**
 * Validate the draft. Returns `{ [field]: { code, params } }` for each invalid field; empty when the
 * draft can be sent.
 */
export function validateStorageDraft(draft) {
  const errors = {};
  for (const field of STORAGE_FIELDS) {
    const text = String(draft[field.name] ?? '').trim();
    if (field.kind === 'policy') {
      if (text && !EVICTION_POLICIES.includes(text)) errors[field.name] = { code: 'settings.storageErrors.policy' };
      continue;
    }
    if (field.kind === 'flags') {
      if (!NOTIFY_PATTERN.test(text)) errors[field.name] = { code: 'settings.storageErrors.flags' };
      continue;
    }
    if (text === '') continue;
    const number = Number(text);
    if (!Number.isInteger(number)) {
      errors[field.name] = { code: 'settings.storageErrors.integer' };
    } else if (field.min !== undefined && number < field.min) {
      errors[field.name] = { code: 'settings.storageErrors.min', params: { min: field.min } };
    } else if (field.max !== undefined && number > field.max) {
      errors[field.name] = { code: 'settings.storageErrors.max', params: { max: field.max } };
    }
  }
  return errors;
}

/**
 * The partial update for what changed between the loaded settings and the draft: only changed fields
 * are sent, so the server's live and restart lists describe exactly this edit.
 */
export function storageUpdate(settings, draft) {
  const original = toStorageDraft(settings);
  const update = {};
  for (const field of STORAGE_FIELDS) {
    let before = String(original[field.name] ?? '').trim();
    let after = String(draft[field.name] ?? '').trim();
    // Flag strings compare by meaning: `Ex` and `xE` are the same setting.
    if (field.kind === 'flags') {
      before = composeNotifyFlags(parseNotifyFlags(before));
      after = composeNotifyFlags(parseNotifyFlags(after));
    }
    if (before === after) continue;
    if (field.kind === 'integer') {
      if (after === '') continue;
      update[field.name] = Number(after);
    } else {
      update[field.name] = after;
    }
  }
  if (draft.Mode && draft.Mode !== original.Mode) update.Mode = draft.Mode;
  return update;
}

/** The word an operator types to confirm switching to `mode` (`memory` or `durable`). */
export function modeConfirmWord(mode) {
  return String(mode || '').toLowerCase();
}
