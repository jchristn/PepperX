/**
 * The Settings NFS fields (design/files/UX.md, "Settings"): how each maps onto the settings response's `Nfs` block (and
 * `Files.EnforceModeBits`) and the partial update with its flat name, whether it applies live, and validation that
 * matches the server's.
 *
 * Most of `Nfs` needs a restart: the listener reads its ports, versions, TLS, and limits when it starts.
 * `Files.EnforceModeBits`, `Nfs.GracePeriodSeconds`, `Nfs.SnapshotDirectory`, and `Nfs.ServerHostnames` are read on every use.
 */

import { isValidCidr } from './nfsExports.js';

/**
 * Each editable field: the draft name, the update property, the setting's name in the file (shown in the help), its
 * kind, bounds, what an empty text means (`empty`), whether it applies live, and how to read it from the settings response.
 * The file handle secret is not among them: the settings API neither reports nor takes it.
 */
export const NFS_FIELDS = [
  { name: 'Enabled', update: 'NfsEnabled', setting: 'Nfs.Enabled', kind: 'bool', live: false, read: (s) => s?.Nfs?.Enabled },
  { name: 'Hostname', update: 'NfsHostname', setting: 'Nfs.Hostname', kind: 'text', empty: '*', live: false, read: (s) => s?.Nfs?.Hostname },
  { name: 'Port', update: 'NfsPort', setting: 'Nfs.Port', kind: 'integer', min: 1, max: 65535, live: false, read: (s) => s?.Nfs?.Port },
  { name: 'MountPort', update: 'NfsMountPort', setting: 'Nfs.MountPort', kind: 'integer', min: 1, max: 65535, live: false, read: (s) => s?.Nfs?.MountPort },
  { name: 'LockManagerPort', update: 'NfsLockManagerPort', setting: 'Nfs.LockManagerPort', kind: 'integer', min: 1, max: 65535, live: false, read: (s) => s?.Nfs?.LockManagerPort },
  { name: 'RpcBindPort', update: 'NfsRpcBindPort', setting: 'Nfs.RpcBindPort', kind: 'integer', min: 0, max: 65535, live: false, read: (s) => s?.Nfs?.RpcBindPort },
  { name: 'NsmPort', update: 'NfsNsmPort', setting: 'Nfs.NsmPort', kind: 'integer', min: 0, max: 65535, live: false, read: (s) => s?.Nfs?.NsmPort },
  { name: 'EnableNsmUdp', update: 'NfsEnableNsmUdp', setting: 'Nfs.EnableNsmUdp', kind: 'bool', live: false, read: (s) => s?.Nfs?.EnableNsmUdp },
  { name: 'ServerHostnames', update: 'NfsServerHostnames', setting: 'Nfs.ServerHostnames', kind: 'names', live: true, read: (s) => s?.Nfs?.ServerHostnames },
  { name: 'EnableV3', update: 'NfsEnableV3', setting: 'Nfs.EnableV3', kind: 'bool', live: false, read: (s) => s?.Nfs?.EnableV3 },
  { name: 'EnableV40', update: 'NfsEnableV40', setting: 'Nfs.EnableV40', kind: 'bool', live: false, read: (s) => s?.Nfs?.EnableV40 },
  { name: 'EnableV41', update: 'NfsEnableV41', setting: 'Nfs.EnableV41', kind: 'bool', live: false, read: (s) => s?.Nfs?.EnableV41 },
  { name: 'EnableV42', update: 'NfsEnableV42', setting: 'Nfs.EnableV42', kind: 'bool', live: false, read: (s) => s?.Nfs?.EnableV42 },
  { name: 'GracePeriodSeconds', update: 'NfsGracePeriodSeconds', setting: 'Nfs.GracePeriodSeconds', kind: 'integer', min: 15, max: 600, live: true, read: (s) => s?.Nfs?.GracePeriodSeconds },
  { name: 'SnapshotDirectory', update: 'NfsSnapshotDirectory', setting: 'Nfs.SnapshotDirectory', kind: 'bool', live: true, read: (s) => s?.Nfs?.SnapshotDirectory },
  { name: 'TlsPemCertificateFile', update: 'NfsTlsPemCertificateFile', setting: 'Nfs.Tls.PemCertificateFile', kind: 'text', live: false, read: (s) => s?.Nfs?.Tls?.PemCertificateFile },
  { name: 'TlsPemPrivateKeyFile', update: 'NfsTlsPemPrivateKeyFile', setting: 'Nfs.Tls.PemPrivateKeyFile', kind: 'text', live: false, read: (s) => s?.Nfs?.Tls?.PemPrivateKeyFile },
  { name: 'TlsRequired', update: 'NfsTlsRequired', setting: 'Nfs.Tls.Required', kind: 'bool', live: false, read: (s) => s?.Nfs?.Tls?.Required },
  { name: 'ProxyProtocolEnabled', update: 'NfsProxyProtocolEnabled', setting: 'Nfs.ProxyProtocol.Enabled', kind: 'bool', live: false, read: (s) => s?.Nfs?.ProxyProtocol?.Enabled },
  { name: 'TrustedProxies', update: 'NfsTrustedProxies', setting: 'Nfs.ProxyProtocol.TrustedProxies', kind: 'networks', live: false, read: (s) => s?.Nfs?.ProxyProtocol?.TrustedProxies },
  { name: 'ProxyHeaderTimeoutMs', update: 'NfsProxyProtocolHeaderTimeoutMs', setting: 'Nfs.ProxyProtocol.HeaderTimeoutMs', kind: 'integer', min: 100, max: 60000, live: false, read: (s) => s?.Nfs?.ProxyProtocol?.HeaderTimeoutMs },
  { name: 'MaxConnections', update: 'NfsMaxConnections', setting: 'Nfs.MaxConnections', kind: 'integer', min: 1, max: 65536, live: false, read: (s) => s?.Nfs?.MaxConnections },
  { name: 'MaxIoBytes', update: 'NfsMaxIoBytes', setting: 'Nfs.MaxIoBytes', kind: 'integer', min: 65536, max: 4194304, live: false, read: (s) => s?.Nfs?.MaxIoBytes },
  { name: 'EnforceModeBits', update: 'FilesEnforceModeBits', setting: 'Files.EnforceModeBits', kind: 'bool', live: true, read: (s) => s?.Files?.EnforceModeBits },
  { name: 'MaxLinkCount', update: 'FilesMaxLinkCount', setting: 'Files.MaxLinkCount', kind: 'integer', min: 2, max: 4294967294, live: true, read: (s) => s?.Files?.MaxLinkCount },
  { name: 'MaxSymlinkDepth', update: 'FilesMaxSymlinkDepth', setting: 'Files.MaxSymlinkDepth', kind: 'integer', min: 1, max: 255, live: true, read: (s) => s?.Files?.MaxSymlinkDepth },
];

export const NFS_FIELD = Object.fromEntries(NFS_FIELDS.map((field) => [field.name, field]));

/** The NFS versions, in the order of the check boxes, with the label each shows. */
export const NFS_VERSIONS = [
  { name: 'EnableV3', label: 'NFSv3' },
  { name: 'EnableV40', label: 'NFSv4.0' },
  { name: 'EnableV41', label: 'NFSv4.1' },
  { name: 'EnableV42', label: 'NFSv4.2' },
];

/** A list of networks as the textarea shows it, one per line. */
function listText(value) {
  return Array.isArray(value) ? value.join('\n') : String(value ?? '');
}

/** A host name, or an IPv4 or IPv6 address. The server checks further. */
const HOST_NAME = /^(?:[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?|[0-9A-Fa-f:.]+)$/;

/** The fields that hold a list, one entry per line. */
const isList = (field) => field.kind === 'networks' || field.kind === 'names';

/** The textarea's networks or names as a list, blanks and repeats dropped. */
export function parseNetworks(text) {
  const result = [];
  for (const entry of String(text ?? '').split(/[\s,]+/)) {
    const value = entry.trim();
    if (value && !result.includes(value)) result.push(value);
  }
  return result;
}

/** Whether the field is in this response (an older controller lacks the newer ones). */
export function hasField(settings, field) {
  if (field.name === 'EnforceModeBits') return typeof settings?.Files?.EnforceModeBits === 'boolean';
  if (field.name === 'NsmPort' || field.name === 'EnableNsmUdp' || field.name === 'ServerHostnames') return settings?.Nfs?.[field.name] !== undefined;
  if (field.name === 'MaxLinkCount' || field.name === 'MaxSymlinkDepth') return Number.isInteger(settings?.Files?.[field.name]);
  return Boolean(settings?.Nfs);
}

/** Form state from a settings response; null when the node reports no `Nfs` block (an older build). */
export function toNfsDraft(settings) {
  if (!settings?.Nfs) return null;
  const draft = {};
  for (const field of NFS_FIELDS) {
    const value = field.read(settings);
    if (field.kind === 'bool') draft[field.name] = Boolean(value);
    else if (field.kind === 'integer') draft[field.name] = value === undefined || value === null ? '' : String(value);
    else if (isList(field)) draft[field.name] = listText(value);
    else draft[field.name] = value || field.empty || '';
  }
  return draft;
}

/** Validate the draft: `{ [field]: { code, params } }` for each invalid field. */
export function validateNfsDraft(draft, settings = null) {
  const errors = {};
  if (!draft) return errors;
  for (const field of NFS_FIELDS) {
    if (settings && !hasField(settings, field)) continue;
    if (field.kind === 'integer') {
      const text = String(draft[field.name] ?? '').trim();
      const number = Number(text);
      if (text === '' || !Number.isInteger(number)) errors[field.name] = { code: 'settings.storageErrors.integer' };
      else if (number < field.min) errors[field.name] = { code: 'settings.storageErrors.min', params: { min: field.min } };
      else if (number > field.max) errors[field.name] = { code: 'settings.storageErrors.max', params: { max: field.max } };
    } else if (field.kind === 'networks') {
      const bad = parseNetworks(draft[field.name]).find((network) => !isValidCidr(network));
      if (bad) errors[field.name] = { code: 'exports.clientNetworkInvalid', params: { value: bad } };
    } else if (field.kind === 'names') {
      const bad = parseNetworks(draft[field.name]).find((name) => !HOST_NAME.test(name));
      if (bad) errors[field.name] = { code: 'fileSettings.serverHostnameInvalid', params: { value: bad } };
    }
  }
  return errors;
}

/** The partial update for what changed, with the flat names, so the live and restart lists describe exactly this edit. */
export function nfsUpdate(settings, draft) {
  const original = toNfsDraft(settings);
  const update = {};
  if (!original || !draft) return update;
  for (const field of NFS_FIELDS) {
    if (!hasField(settings, field)) continue;
    const before = original[field.name];
    const after = draft[field.name];
    if (field.kind === 'bool') {
      if (after !== before) update[field.update] = after;
    } else if (field.kind === 'integer') {
      if (String(after).trim() !== before) update[field.update] = Number(after);
    } else if (isList(field)) {
      const list = parseNetworks(after);
      if (list.join('\n') !== parseNetworks(before).join('\n')) update[field.update] = list;
    } else {
      const text = String(after).trim() || field.empty || '';
      if (text !== String(before)) update[field.update] = text;
    }
  }
  return update;
}
