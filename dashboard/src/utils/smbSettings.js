/**
 * The Settings SMB fields (archive/FILE_PROTOCOLS_PLAN.md FP8.4, design/files/UX.md "Settings"): how each maps onto the settings
 * response's `Smb` block and the partial update, whether it applies live, and validation that matches the server's.
 *
 * Live or restart mirrors `SettingsUpdateService.Classify`: the listener reads its port, dialects, server name, and
 * connection limit when it starts; guest access, the guest IDs, credits, and the password length apply to the next connection or
 * change.
 */

import { MAX_POSIX_ID, SMB_DIALECTS } from './smb.js';

export const SMB_PASSWORD_LENGTH = { min: 8, max: 128 };
export const SMB_MAX_CONNECTIONS = { min: 1, max: 1000000 };
export const SMB_MAX_CREDITS = { min: 1, max: 65535 };

/** Each editable field: the draft name, the update property, its kind, and whether it applies live. */
export const SMB_FIELDS = [
  { name: 'Enabled', update: 'SmbEnabled', kind: 'bool', live: false },
  { name: 'Port', update: 'SmbPort', kind: 'integer', min: 1, max: 65535, live: false },
  { name: 'MinDialect', update: 'SmbMinDialect', kind: 'dialect', live: false },
  { name: 'MaxDialect', update: 'SmbMaxDialect', kind: 'dialect', live: false },
  { name: 'ServerName', update: 'SmbServerName', kind: 'serverName', live: false },
  { name: 'AllowGuest', update: 'SmbAllowGuest', kind: 'bool', live: true },
  { name: 'PreviousVersions', update: 'SmbPreviousVersions', kind: 'bool', live: true },
  { name: 'GuestUid', update: 'SmbGuestUid', kind: 'integer', min: 0, max: MAX_POSIX_ID, live: true },
  { name: 'GuestGid', update: 'SmbGuestGid', kind: 'integer', min: 0, max: MAX_POSIX_ID, live: true },
  { name: 'MinAccountPasswordLength', update: 'SmbMinAccountPasswordLength', kind: 'integer', ...SMB_PASSWORD_LENGTH, live: true },
  { name: 'MaxConnections', update: 'SmbMaxConnections', kind: 'integer', ...SMB_MAX_CONNECTIONS, live: false },
  { name: 'MaxCredits', update: 'SmbMaxCredits', kind: 'integer', ...SMB_MAX_CREDITS, live: true },
];

const BY_NAME = Object.fromEntries(SMB_FIELDS.map((field) => [field.name, field]));

/** Form state from a settings response; null when the node reports no `Smb` block (an older build). */
export function toSmbDraft(settings) {
  const smb = settings?.Smb;
  if (!smb) return null;
  const text = (value) => (value === undefined || value === null ? '' : String(value));
  return {
    Enabled: Boolean(smb.Enabled),
    Port: text(smb.Port),
    MinDialect: smb.MinDialect || '2.0.2',
    MaxDialect: smb.MaxDialect || '3.1.1',
    ServerName: smb.ServerName ?? '',
    AllowGuest: Boolean(smb.AllowGuest),
    PreviousVersions: Boolean(smb.PreviousVersions),
    GuestUid: text(smb.GuestUid),
    GuestGid: text(smb.GuestGid),
    MinAccountPasswordLength: text(smb.MinAccountPasswordLength),
    MaxConnections: text(smb.MaxConnections),
    MaxCredits: text(smb.MaxCredits ?? 8192),
  };
}

/** Validate the draft: `{ [field]: { code, params } }` for each invalid field. */
export function validateSmbDraft(draft) {
  const errors = {};
  if (!draft) return errors;
  for (const field of SMB_FIELDS) {
    if (field.kind !== 'integer') continue;
    const text = String(draft[field.name] ?? '').trim();
    const number = Number(text);
    if (text === '' || !/^\d+$/.test(text)) errors[field.name] = { code: 'settings.storageErrors.integer' };
    else if (number < field.min) errors[field.name] = { code: 'settings.storageErrors.min', params: { min: field.min } };
    else if (number > field.max) errors[field.name] = { code: 'settings.storageErrors.max', params: { max: field.max } };
  }
  if (!SMB_DIALECTS.includes(draft.MinDialect)) errors.MinDialect = { code: 'fileSettings.dialectInvalid' };
  if (!SMB_DIALECTS.includes(draft.MaxDialect)) errors.MaxDialect = { code: 'fileSettings.dialectInvalid' };
  else if (SMB_DIALECTS.indexOf(draft.MaxDialect) < SMB_DIALECTS.indexOf(draft.MinDialect)) errors.MaxDialect = { code: 'fileSettings.dialectOrder' };
  const serverName = String(draft.ServerName ?? '').trim();
  if (serverName && !/^[A-Za-z0-9-]{1,15}$/.test(serverName)) errors.ServerName = { code: 'fileSettings.serverNameInvalid' };
  return errors;
}

/** The partial update for what changed, so the server's live and restart lists describe exactly this edit. */
export function smbUpdate(settings, draft) {
  const original = toSmbDraft(settings);
  const update = {};
  if (!original || !draft) return update;
  for (const field of SMB_FIELDS) {
    const before = original[field.name];
    const after = draft[field.name];
    if (field.kind === 'integer') {
      if (String(after).trim() !== String(before)) update[field.update] = Number(String(after).trim());
    } else if (field.kind === 'serverName') {
      if (String(after).trim() !== String(before)) update[field.update] = String(after).trim();
    } else if (after !== before) {
      update[field.update] = after;
    }
  }
  return update;
}

/** Whether a field applies live. */
export function isLive(name) {
  return Boolean(BY_NAME[name]?.live);
}
