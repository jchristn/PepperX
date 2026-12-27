/**
 * NFS exports (design/files/UX.md, "NFS exports" and "NFS export: add, edit, duplicate"): the rules the dialog checks as
 * the operator types, the request it sends, what a refusal of the server means for which field, and whether NFS is on.
 *
 * The server checks everything again (`/v1.0/admin/nfs/exports`, design/files/DX.md); the checks here only say it
 * sooner, in the reader's language.
 *
 * Links that other surfaces rely on, which must not change: `/files/exports?container=` and
 * `/node/clients?export=&share=#nfs`.
 */

/** `NfsSquashEnum`, in the order the dialog offers them. */
export const NFS_SQUASH = ['Root', 'All', 'None'];

/** The default anonymous user and group (`nobody` on most systems). */
export const DEFAULT_ANONYMOUS_ID = 65534;

/** The largest anonymous user or group ID the server takes (2^32 - 2; 2^32 - 1 means "no ID" to NFS). */
export const MAX_ANONYMOUS_ID = 4294967294;

/** Client networks an export may list. */
export const MAX_CLIENT_NETWORKS = 64;

/** Longest export name. */
export const MAX_EXPORT_NAME = 64;

const NAME_PART = '[A-Za-z0-9._-]+';
const NAME_PATTERN = new RegExp(`^${NAME_PART}(/${NAME_PART})*$`);

/** The node-wide list, optionally filtered to one container. */
export function nfsExportsPath(container = null) {
  return container ? `/files/exports?container=${encodeURIComponent(container)}` : '/files/exports';
}

/** The Connect page with this export chosen in its NFS card. */
export function nfsConnectPath(name) {
  return `/node/clients?export=${encodeURIComponent(name)}#nfs`;
}

/** The anchor of the NFS card on the settings page. */
export const NFS_SETTINGS_ID = 'nfs-settings';

/** The settings page, scrolled to the NFS card. */
export const NFS_SETTINGS_PATH = `/node/settings#${NFS_SETTINGS_ID}`;

/** Whether `name` is a valid export name: 1 to 64 of letters, digits, `.`, `_`, `-`, with single `/` between parts. */
export function isValidExportName(name) {
  const value = String(name ?? '');
  return value.length > 0 && value.length <= MAX_EXPORT_NAME && NAME_PATTERN.test(value);
}

/** A container name as an export name: characters an export name cannot hold become `-`, cut to the longest name. */
export function suggestExportName(container) {
  return String(container ?? '')
    .replace(/[^A-Za-z0-9._-]+/g, '-')
    .slice(0, MAX_EXPORT_NAME);
}

function isIpv4(text) {
  const parts = text.split('.');
  return parts.length === 4 && parts.every((part) => /^\d{1,3}$/.test(part) && Number(part) <= 255);
}

function isIpv6(text) {
  if (!text.includes(':') || /[^0-9A-Fa-f:.]/.test(text)) return false;
  let rest = text;
  let groupsForTail = 0;
  // An IPv4 address may end an IPv6 one (`::ffff:10.0.0.1`); it counts as two groups.
  const lastColon = rest.lastIndexOf(':');
  const tail = rest.slice(lastColon + 1);
  if (tail.includes('.')) {
    if (!isIpv4(tail)) return false;
    rest = `${rest.slice(0, lastColon + 1)}0`;
    groupsForTail = 1;
  }
  const halves = rest.split('::');
  if (halves.length > 2) return false;
  const groupsOf = (half) => (half === '' ? [] : half.split(':'));
  const groups = halves.flatMap(groupsOf);
  if (!groups.every((group) => /^[0-9A-Fa-f]{1,4}$/.test(group))) return false;
  const count = groups.length + groupsForTail;
  return halves.length === 2 ? count <= 7 : count === 8;
}

/**
 * The family of a client network written as CIDR (`10.0.4.0/24`, `fd00::/64`) or a bare address (which means /32 or
 * /128): `'IPv4'`, `'IPv6'`, or null when it is neither.
 */
export function cidrFamily(value) {
  const text = String(value ?? '').trim();
  if (!text) return null;
  const [address, prefix, extra] = text.split('/');
  if (extra !== undefined) return null;
  const family = isIpv4(address) ? 'IPv4' : isIpv6(address) ? 'IPv6' : null;
  if (!family) return null;
  if (prefix === undefined) return family;
  if (!/^\d{1,3}$/.test(prefix)) return null;
  return Number(prefix) <= (family === 'IPv4' ? 32 : 128) ? family : null;
}

/** Whether `value` is a client network the server takes. */
export function isValidCidr(value) {
  return cidrFamily(value) !== null;
}

/** The family that a network open to every address opens, or null: `0.0.0.0/0` is IPv4, `::/0` is IPv6. */
export function anyAddressFamily(value) {
  const text = String(value ?? '').trim();
  const prefix = text.split('/')[1];
  if (prefix === undefined || !/^\d+$/.test(prefix) || Number(prefix) !== 0) return null;
  return cidrFamily(text);
}

/** The families (`IPv4`, `IPv6`) that a list of networks opens to every address, in that order. */
export function anyAddressFamilies(networks = []) {
  const found = new Set((networks ?? []).map(anyAddressFamily).filter(Boolean));
  return ['IPv4', 'IPv6'].filter((family) => found.has(family));
}

/** The dialog's client network text (one per line, or separated by commas or spaces) as a list, blanks and repeats dropped. */
export function parseClientNetworks(text) {
  const result = [];
  for (const entry of String(text ?? '').split(/[\s,]+/)) {
    const value = entry.trim();
    if (value && !result.includes(value)) result.push(value);
  }
  return result;
}

/** The folder as the dialog shows it: `/` for the container root, `/films` for a folder. */
export function folderLabel(path) {
  const trimmed = String(path ?? '').replace(/^\/+|\/+$/g, '');
  return `/${trimmed}`;
}

/** The folder as the server takes it: `""` for the root, `films/2026` for a folder, without leading or trailing `/`. */
export function folderPath(text) {
  return String(text ?? '')
    .trim()
    .replace(/\/{2,}/g, '/')
    .replace(/^\/+|\/+$/g, '');
}

/**
 * Form state for the dialog. `mode` is `add`, `edit`, or `duplicate`. Adding takes `container` (the list's filter)
 * as the container and, until the operator types a name, as the name too.
 */
export function toExportDraft(record = null, { mode = 'add', container = '' } = {}) {
  if (!record || mode === 'add') {
    return {
      Name: container ? suggestExportName(container) : '',
      ContainerName: container ?? '',
      Path: '/',
      ClientNetworks: '',
      ReadOnly: false,
      Squash: 'Root',
      AnonymousUid: String(DEFAULT_ANONYMOUS_ID),
      AnonymousGid: String(DEFAULT_ANONYMOUS_ID),
      RequireTls: false,
    };
  }
  return {
    Name: mode === 'duplicate' ? `${record.Name}-copy`.slice(0, MAX_EXPORT_NAME) : record.Name ?? '',
    ContainerName: record.ContainerName ?? '',
    Path: folderLabel(record.Path),
    ClientNetworks: (record.ClientNetworks ?? []).join('\n'),
    ReadOnly: Boolean(record.ReadOnly),
    Squash: NFS_SQUASH.includes(record.Squash) ? record.Squash : 'Root',
    AnonymousUid: String(record.AnonymousUid ?? DEFAULT_ANONYMOUS_ID),
    AnonymousGid: String(record.AnonymousGid ?? DEFAULT_ANONYMOUS_ID),
    RequireTls: Boolean(record.RequireTls),
  };
}

function isAnonymousId(text) {
  const value = String(text ?? '').trim();
  return /^\d+$/.test(value) && Number(value) <= MAX_ANONYMOUS_ID;
}

/** Validate the draft: `{ [field]: [i18nKey, params] }` for each invalid field. */
export function validateExportDraft(draft) {
  const errors = {};
  if (!isValidExportName(draft.Name)) errors.Name = ['exports.nameRules'];
  if (!String(draft.ContainerName ?? '').trim()) errors.ContainerName = ['exports.containerRequired'];
  const networks = parseClientNetworks(draft.ClientNetworks);
  const invalid = networks.find((network) => !isValidCidr(network));
  if (networks.length === 0) errors.ClientNetworks = ['exports.clientNetworksEmpty'];
  else if (invalid) errors.ClientNetworks = ['exports.clientNetworkInvalid', { value: invalid }];
  else if (networks.length > MAX_CLIENT_NETWORKS) errors.ClientNetworks = ['exports.clientNetworksTooMany', { max: MAX_CLIENT_NETWORKS }];
  if (!isAnonymousId(draft.AnonymousUid)) errors.AnonymousUid = ['exports.anonymousIdInvalid', { max: String(MAX_ANONYMOUS_ID) }];
  if (!isAnonymousId(draft.AnonymousGid)) errors.AnonymousGid = ['exports.anonymousIdInvalid', { max: String(MAX_ANONYMOUS_ID) }];
  return errors;
}

/** The `NfsExportRequest` for a valid draft. */
export function toExportRequest(draft) {
  return {
    Name: String(draft.Name).trim(),
    ContainerName: String(draft.ContainerName).trim(),
    Path: folderPath(draft.Path),
    ClientNetworks: parseClientNetworks(draft.ClientNetworks),
    ReadOnly: Boolean(draft.ReadOnly),
    Squash: draft.Squash,
    AnonymousUid: Number(String(draft.AnonymousUid).trim()),
    AnonymousGid: Number(String(draft.AnonymousGid).trim()),
    RequireTls: Boolean(draft.RequireTls),
  };
}

const FIELDS = ['Name', 'ContainerName', 'Path', 'ClientNetworks', 'ReadOnly', 'Squash', 'AnonymousUid', 'AnonymousGid', 'RequireTls'];

/** A field the server named in `Context.Field` (`ClientNetworks`, `clientNetworks[2]`, `Container`), as a draft field. */
function fieldOf(name) {
  if (!name) return null;
  const base = String(name).replace(/\[.*$/, '').replace(/^.*\./, '').toLowerCase();
  if (base === 'container') return 'ContainerName';
  if (base === 'folder') return 'Path';
  return FIELDS.find((field) => field.toLowerCase() === base) ?? null;
}

/**
 * Where a refusal of the server belongs: `{ field, message }` with `field` a draft field, or null for the summary at
 * the top of the dialog. `message` is `[i18nKey, params]` or the server's own text.
 */
export function exportErrorField(error, draft = null) {
  const context = error?.context ?? {};
  const named = fieldOf(context.Field ?? context.field);
  const text = error?.message ?? '';
  switch (error?.errorType) {
    case 'Conflict': {
      const field = named ?? (/tls|certificate/i.test(text) ? 'RequireTls' : 'Name');
      if (field === 'Name') return { field, message: ['exports.nameTaken', { name: draft?.Name ?? context.Name ?? '' }] };
      if (field === 'RequireTls') return { field, message: ['exports.requireTlsUnavailable'] };
      return { field, message: text };
    }
    case 'NotADirectory':
      return { field: 'Path', message: ['exports.notADirectory', { folder: folderLabel(draft?.Path) }] };
    case 'NotFound': {
      const field = named ?? (/folder|path|directory/i.test(text) ? 'Path' : 'ContainerName');
      if (field === 'ContainerName') return { field, message: ['exports.containerNotFound', { container: draft?.ContainerName ?? '' }] };
      if (field === 'Path') return { field, message: ['exports.folderNotFound', { folder: folderLabel(draft?.Path) }] };
      return { field, message: text };
    }
    case 'BadRequest':
      return named ? { field: named, message: text } : null;
    default:
      return null;
  }
}

/**
 * Whether NFS is on, from `GET /v1.0/admin/settings`: `on`; `off` (`Nfs.Enabled` false); `pending` (turned on, but the
 * listener the answer reports is not running yet, so the controller has not restarted); or `unknown` (the settings
 * could not be read, or name no NFS section).
 */
export function nfsState(settings) {
  const nfs = settings?.Nfs;
  if (!nfs || typeof nfs.Enabled !== 'boolean') return 'unknown';
  if (!nfs.Enabled) return 'off';
  const protocols = settings?.Protocols;
  if (Array.isArray(protocols) && protocols.length > 0 && !protocols.some((protocol) => protocol?.Name === 'NFS' && protocol.Enabled !== false && protocol.Running !== false)) return 'pending';
  return 'on';
}

/** Whether the controller has a certificate for RPC-with-TLS; null when the settings do not say. */
export function hasNfsCertificate(settings) {
  const tls = settings?.Nfs?.Tls;
  if (!tls) return null;
  return Boolean(tls.PemCertificateFile && tls.PemPrivateKeyFile);
}
