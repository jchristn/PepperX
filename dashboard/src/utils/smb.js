/**
 * SMB shares and accounts on this controller (archive/FILE_PROTOCOLS_PLAN.md FP8, F9; design/files/UX.md "SMB shares" and "SMB
 * accounts"): the values the server takes, the links other pages rely on, form drafts, validation that matches the
 * server's (which checks again), and the request bodies.
 *
 * Links that must not change: `/files/shares?container=` and `/node/clients?share=#smb`.
 */

import { publicPortOf } from './objectUrls.js';

/** `SmbGuestAccessEnum`: what guest sessions may do on a share. */
export const SMB_GUEST_ACCESS = ['None', 'ReadOnly', 'ReadWrite'];

/** `SmbEncryptionEnum`: the encryption a share asks for. */
export const SMB_ENCRYPTION = ['Preferred', 'Required', 'Off'];

/** `SmbAccountSourceEnum`: made here (`Api`, shown as Dashboard) or in `Smb.Accounts` (`Settings`, read-only). */
export const SMB_ACCOUNT_SOURCES = ['Api', 'Settings'];

/** `Smb.MinDialect` and `Smb.MaxDialect` choices, lowest first. */
export const SMB_DIALECTS = ['2.0.2', '2.1', '3.0', '3.0.2', '3.1.1'];

/** SMB 2 dialects cannot encrypt; they sign only. */
export const SMB_UNENCRYPTED_DIALECTS = ['2.0.2', '2.1'];

export const SHARE_NAME_MAX = 80;
export const ACCOUNT_NAME_MAX = 32;
export const MAX_CLIENT_NETWORKS = 64;
export const MAX_ACCOUNT_GROUPS = 32;
export const MAX_POSIX_ID = 4294967294;
export const NOBODY_ID = 65534;
export const DEFAULT_SMB_PORT = 445;
export const DEFAULT_MIN_PASSWORD_LENGTH = 12;

// ---------------------------------------------------------------------------------------------------- links

/** File sharing > SMB shares, optionally filtered to one container. */
export function sharesPath(container = null) {
  return container ? `/files/shares?container=${encodeURIComponent(container)}` : '/files/shares';
}

/** File sharing > SMB accounts. */
export function accountsPath() {
  return '/files/accounts';
}

/** Controller > Connect with the SMB card showing `share`. */
export function connectSharePath(share = null) {
  return share ? `/node/clients?share=${encodeURIComponent(share)}#smb` : '/node/clients#smb';
}

/** Controller > Settings at the SMB card. */
export const SMB_SETTINGS_PATH = '/node/settings#smb-settings';

// ---------------------------------------------------------------------------------------------------- settings

/** Whether `Smb.Enabled` is on: true, false, or null when the settings could not be read (or are from an older build). */
export function smbEnabled(settings) {
  if (!settings?.Smb) return null;
  return Boolean(settings.Smb.Enabled);
}

/** Whether SMB is on but waits for the restart that starts its listener. */
export function smbRestartPending(settings) {
  return Boolean(smbEnabled(settings)) && settings.Protocols?.find((entry) => entry.Name === 'SMB')?.Running === false;
}

/** Whether guests are accepted (`Smb.AllowGuest`), or null when not known. */
export function guestAllowed(settings) {
  if (!settings?.Smb) return null;
  return Boolean(settings.Smb.AllowGuest);
}

/** `Smb.MinAccountPasswordLength`, or the default when not known. */
export function minPasswordLength(settings) {
  const value = Number(settings?.Smb?.MinAccountPasswordLength);
  return Number.isInteger(value) && value > 0 ? value : DEFAULT_MIN_PASSWORD_LENGTH;
}

// ---------------------------------------------------------------------------------------------------- validation

// The characters Windows refuses in a share name, and control characters.
// eslint-disable-next-line no-control-regex
const SHARE_NAME_FORBIDDEN = /[\\/:*?"<>|\u0000-\u001f\u007f]/;

/** Why a share name is refused, as `[key, params]`, or null when it is fine. */
export function shareNameError(name) {
  const value = String(name ?? '');
  if (value.length === 0 || value.length > SHARE_NAME_MAX || SHARE_NAME_FORBIDDEN.test(value) || value.endsWith('.') || value.endsWith(' ')) {
    return ['shares.nameRules'];
  }
  if (value.endsWith('$')) return ['shares.nameReserved'];
  return null;
}

/** Whether an account name is 1 to 32 of letters, digits, `.`, `_`, and `-`. */
export function isValidAccountName(name) {
  return /^[A-Za-z0-9._-]{1,32}$/.test(String(name ?? ''));
}

function isIpv4(text) {
  const parts = text.split('.');
  return parts.length === 4 && parts.every((part) => /^\d{1,3}$/.test(part) && Number(part) <= 255);
}

function isIpv6(text) {
  if (!/^[0-9A-Fa-f:.]+$/.test(text) || !text.includes(':')) return false;
  const halves = text.split('::');
  if (halves.length > 2) return false;
  const groups = (half) => (half === '' ? [] : half.split(':'));
  const all = [...groups(halves[0]), ...(halves.length === 2 ? groups(halves[1]) : [])];
  let count = 0;
  for (const [index, group] of all.entries()) {
    // An IPv4 tail (::ffff:10.0.0.1) counts as two groups.
    if (index === all.length - 1 && group.includes('.')) {
      if (!isIpv4(group)) return false;
      count += 2;
    } else if (/^[0-9A-Fa-f]{1,4}$/.test(group)) {
      count += 1;
    } else {
      return false;
    }
  }
  return halves.length === 2 ? count < 8 : count === 8;
}

/** Whether `text` is a CIDR range: an IPv4 or IPv6 address, `/`, and a prefix length in range. */
export function isCidr(text) {
  const value = String(text ?? '').trim();
  const slash = value.lastIndexOf('/');
  if (slash <= 0) return false;
  const address = value.slice(0, slash);
  const bits = value.slice(slash + 1);
  if (!/^\d{1,3}$/.test(bits)) return false;
  if (isIpv4(address)) return Number(bits) <= 32;
  if (isIpv6(address)) return Number(bits) <= 128;
  return false;
}

/** A range that lets any address connect. */
export function isAnyAddress(network) {
  const value = String(network ?? '').trim();
  return value === '0.0.0.0/0' || value === '::/0';
}

/** The client networks text (one per line, or comma separated) as a list, blanks dropped. */
export function parseNetworks(text) {
  return String(text ?? '')
    .split(/[\n,]/)
    .map((entry) => entry.trim())
    .filter(Boolean);
}

/** A user or group ID typed as text: the number, or NaN when it is not a whole number from 0 to 4294967294. */
export function parsePosixId(text) {
  const value = String(text ?? '').trim();
  if (!/^\d+$/.test(value)) return Number.NaN;
  const number = Number(value);
  return number <= MAX_POSIX_ID ? number : Number.NaN;
}

/** The groups text (comma or space separated) as `{ groups, bad }`; `bad` is the first entry that is not an ID. */
export function parseGroups(text) {
  const groups = [];
  let bad = null;
  for (const entry of String(text ?? '').split(/[\s,]+/).filter(Boolean)) {
    const id = parsePosixId(entry);
    if (Number.isNaN(id)) bad ??= entry;
    else if (!groups.includes(id)) groups.push(id);
  }
  return { groups, bad };
}

/** The field a server refusal names (`Context.Field`), or null. */
export function fieldOfError(error) {
  const field = error?.context?.Field;
  return typeof field === 'string' && field ? field : null;
}

// ---------------------------------------------------------------------------------------------------- shares

/**
 * Form state for a share. `share` is the record to edit or duplicate (null for a new one); `container` fills in a new
 * share's container and name.
 */
export function shareDraft(share = null, { container = '', duplicate = false } = {}) {
  if (!share) {
    return {
      Name: container,
      ContainerName: container,
      Path: '',
      ClientNetworks: '',
      ReadOnly: false,
      AccountsMode: 'all',
      Accounts: [],
      GuestAccess: 'ReadWrite',
      Encryption: 'Preferred',
      WriteThroughAlways: false,
      nameTouched: false,
    };
  }
  return {
    Name: duplicate ? '' : share.Name ?? '',
    ContainerName: share.ContainerName ?? '',
    Path: share.Path ?? '',
    ClientNetworks: (share.ClientNetworks ?? []).join('\n'),
    ReadOnly: Boolean(share.ReadOnly),
    AccountsMode: Array.isArray(share.Accounts) ? 'only' : 'all',
    Accounts: Array.isArray(share.Accounts) ? [...share.Accounts] : [],
    GuestAccess: SMB_GUEST_ACCESS.includes(share.GuestAccess) ? share.GuestAccess : 'None',
    Encryption: SMB_ENCRYPTION.includes(share.Encryption) ? share.Encryption : 'Preferred',
    WriteThroughAlways: Boolean(share.WriteThroughAlways),
    nameTouched: true,
  };
}

/** Validate a share draft: `{ [field]: [key, params] }` for each field the server would refuse. */
export function validateShareDraft(draft) {
  const errors = {};
  if (!String(draft.ContainerName ?? '').trim()) errors.ContainerName = ['shares.containerRequired'];
  const nameError = shareNameError(draft.Name);
  if (nameError) errors.Name = nameError;
  const networks = parseNetworks(draft.ClientNetworks);
  const bad = networks.find((network) => !isCidr(network));
  if (networks.length === 0) errors.ClientNetworks = ['shares.clientNetworksEmpty'];
  else if (bad) errors.ClientNetworks = ['shares.clientNetworkInvalid', { value: bad }];
  else if (networks.length > MAX_CLIENT_NETWORKS) errors.ClientNetworks = ['shares.clientNetworksTooMany', { max: MAX_CLIENT_NETWORKS }];
  if (draft.AccountsMode === 'only' && (draft.Accounts ?? []).length === 0) errors.Accounts = ['shares.accountsNone'];
  return errors;
}

/** The `SmbShareRequest` for a draft. `Accounts` is null for every account. */
export function shareRequest(draft) {
  return {
    Name: String(draft.Name ?? ''),
    ContainerName: String(draft.ContainerName ?? '').trim(),
    Path: String(draft.Path ?? '').trim().replace(/^\/+|\/+$/g, ''),
    ClientNetworks: parseNetworks(draft.ClientNetworks),
    ReadOnly: Boolean(draft.ReadOnly),
    Accounts: draft.AccountsMode === 'only' ? [...(draft.Accounts ?? [])] : null,
    GuestAccess: draft.GuestAccess,
    Encryption: draft.Encryption,
    WriteThroughAlways: Boolean(draft.WriteThroughAlways),
  };
}

/** The folder of a share as the list shows it: `/` for the container's root. */
export function folderOf(share) {
  const path = String(share?.Path ?? '').replace(/^\/+/, '');
  return `/${path}`;
}

/** The address clients connect to: `\\host\share`, or `smb://host:port/share` on another port, which a UNC path cannot name. */
export function uncPath(host, name, port = DEFAULT_SMB_PORT) {
  if (Number(port) !== DEFAULT_SMB_PORT) return `smb://${host}:${port}/${encodeURIComponent(name)}`;
  return `\\\\${host}\\${name}`;
}

/** Shares on this page that want guests while guests are off on the controller. */
export function guestRefusedCount(shares, settings) {
  if (guestAllowed(settings) !== false) return 0;
  return (shares ?? []).filter((share) => share.GuestAccess && share.GuestAccess !== 'None').length;
}

// ---------------------------------------------------------------------------------------------------- accounts

/** Form state for an account: `account` to edit or duplicate, or null for a new one. */
export function accountDraft(account = null, { duplicate = false } = {}) {
  return {
    Name: account && !duplicate ? account.Name ?? '' : '',
    Uid: account ? String(account.Uid ?? '') : String(NOBODY_ID),
    Gid: account ? String(account.Gid ?? '') : String(NOBODY_ID),
    Groups: account ? (account.Groups ?? []).join(', ') : '',
    Password: '',
    Confirm: '',
    Generate: false,
  };
}

/** Validate the two password fields: `{ Password?, Confirm? }` as `[key, params]`. */
export function validatePassword(password, confirm, minLength) {
  const errors = {};
  if (String(password ?? '').length < minLength) errors.Password = ['smbAccounts.passwordTooShort', { min: minLength }];
  else if (password !== confirm) errors.Confirm = ['smbAccounts.passwordMismatch'];
  return errors;
}

/**
 * Validate an account draft. `mode` is `create` (name and, unless generating, a password are needed) or `edit` (IDs
 * only).
 */
export function validateAccountDraft(draft, { mode = 'create', minLength = DEFAULT_MIN_PASSWORD_LENGTH } = {}) {
  const errors = {};
  if (mode === 'create' && !isValidAccountName(draft.Name)) errors.Name = ['smbAccounts.nameRules'];
  if (Number.isNaN(parsePosixId(draft.Uid))) errors.Uid = ['smbAccounts.idInvalid', { max: MAX_POSIX_ID }];
  if (Number.isNaN(parsePosixId(draft.Gid))) errors.Gid = ['smbAccounts.idInvalid', { max: MAX_POSIX_ID }];
  const { groups, bad } = parseGroups(draft.Groups);
  if (bad) errors.Groups = ['smbAccounts.groupInvalid', { value: bad }];
  else if (groups.length > MAX_ACCOUNT_GROUPS) errors.Groups = ['smbAccounts.groupsTooMany', { max: MAX_ACCOUNT_GROUPS }];
  if (mode === 'create' && !draft.Generate) Object.assign(errors, validatePassword(draft.Password, draft.Confirm, minLength));
  return errors;
}

/** The `SmbAccountRequest` for a draft. A generated password is asked for after the account is made. */
export function accountRequest(draft, { mode = 'create' } = {}) {
  const body = { Uid: parsePosixId(draft.Uid), Gid: parsePosixId(draft.Gid), Groups: parseGroups(draft.Groups).groups };
  if (mode === 'create') {
    body.Name = String(draft.Name ?? '');
    if (!draft.Generate) body.Password = draft.Password;
  }
  return body;
}

/** Whether an account is defined in settings and so cannot be changed here. */
export function isSettingsAccount(account) {
  return account?.Source === 'Settings';
}

// ---------------------------------------------------------------------------------------------------- listener

function hostOfEndpoint(endpoint) {
  try {
    return new URL(endpoint).hostname || 'localhost';
  } catch {
    return 'localhost';
  }
}

/**
 * The SMB listener as a client reaches it: `{ host, port, enabled }`, from the `SMB` entry of `Protocols` (or the `Smb`
 * block). A wildcard bind address means "the host the dashboard reached".
 */
export function smbListener(settings, endpoint) {
  const protocol = settings?.Protocols?.find((entry) => entry.Name === 'SMB');
  const hostname = protocol?.Hostname ?? settings?.Smb?.Hostname ?? '*';
  const wildcard = !hostname || hostname === '*' || hostname === '+' || hostname === '0.0.0.0' || hostname === '::';
  return {
    host: wildcard ? hostOfEndpoint(endpoint) : hostname,
    port: publicPortOf(protocol) || Number(settings?.Smb?.Port ?? DEFAULT_SMB_PORT),
    enabled: protocol ? Boolean(protocol.Enabled) : smbEnabled(settings),
  };
}
