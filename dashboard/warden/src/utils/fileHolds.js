/**
 * Open files and locks (archive/FILE_PROTOCOLS_PLAN.md FP16.6): what NFS and SMB clients hold, as the page shows it, and the
 * request that releases it. Warden's management API answers in camelCase; `toFileHold` and `toReleaseResult` turn either
 * form into the node's.
 */

export const HOLD_KINDS = ['Open', 'Lock'];
export const HOLD_PROTOCOLS = ['Nfs', 'Smb'];

/** `FileHoldReleaseRequest.Reason`: the most characters the server takes. */
export const REASON_MAX = 256;

/** How the protocols are written. The server says `nfs4.1` for 4.2 as well. */
const PROTOCOL_NAMES = { nfs3: 'NFSv3', 'nfs4.0': 'NFSv4.0', 'nfs4.1': 'NFSv4.1/4.2', smb: 'SMB' };

const upperFirst = (text) => text.charAt(0).toUpperCase() + text.slice(1);

function pascalKeys(value) {
  if (Array.isArray(value)) return value.map(pascalKeys);
  if (!value || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([key, entry]) => [upperFirst(key), pascalKeys(entry)]));
}

/** A `FileHold` in the node's form. */
export function toFileHold(value) {
  const hold = pascalKeys(value ?? {});
  for (const name of ['Kind', 'Protocol', 'Access', 'Deny']) hold[name] = upperFirst(String(hold[name] ?? ''));
  hold.Ranges = hold.Ranges ?? [];
  return hold;
}

/** A `FileHoldReleaseResult` in the node's form, what needs attention first. */
export function toReleaseResult(value) {
  const result = pascalKeys(value ?? {});
  const order = ['Failed', 'Pending', 'Released'];
  const items = (result.Items ?? []).map((item) => ({ ...item, Outcome: upperFirst(String(item.Outcome ?? '')), Hold: toFileHold(item.Hold) }));
  items.sort((a, b) => order.indexOf(a.Outcome) - order.indexOf(b.Outcome));
  return { Released: result.Released ?? 0, Pending: result.Pending ?? 0, Failed: result.Failed ?? 0, Items: items };
}

/**
 * Whether a client can be released by its ID. SMB clients before 2.1 have none, and all of them are listed with zeros,
 * so the server refuses that ID.
 */
export function hasOwnClientId(hold) {
  return /[^0-]/.test(hold?.ClientId ?? '');
}

/** The protocol as the client speaks it; a client of the state routes gave a name of its own. */
export function protocolName(hold) {
  return PROTOCOL_NAMES[hold.ClientProtocol] ?? (hold.ClientProtocol || hold.Protocol.toUpperCase());
}

/**
 * The key of what the client notices after a release, or null for a client of the state routes. Releasing one SMB lock
 * leaves the file open; releasing a whole client does not.
 */
export function afterReleaseKey(hold, wholeClient = false) {
  if (hold.Protocol === 'Smb') return hold.Kind === 'Lock' && !wholeClient ? 'fileHolds.afterSmbLock' : 'fileHolds.afterSmb';
  if (hold.ClientProtocol === 'nfs3') return 'fileHolds.afterNfs3';
  return String(hold.ClientProtocol).startsWith('nfs4') ? 'fileHolds.afterNfs4' : null;
}

/** What the client calls itself, else its ID. */
export function clientLabel(hold) {
  return hold.ClientName || hold.ClientId;
}

/** Where the file is, in words. A file in a snapshot has no object ID, and one deleted while open has no path. */
export function fileLabel(t, hold) {
  if (hold.ObjectId === null || hold.ObjectId === undefined) return t('fileHolds.inSnapshot');
  const object = t('fileHolds.objectId', { id: String(hold.ObjectId) });
  if (!hold.Container) return `${t('fileHolds.containerGone')} (${object})`;
  if (hold.Path === null || hold.Path === undefined) return `${hold.Container}: ${t('fileHolds.deletedWhileOpen')} (${object})`;
  return `${hold.Container}/${hold.Path.replace(/^\/+/, '')}`;
}

/** What an open does and denies others, or the ranges of a lock, one line each. */
export function holdDetails(t, formatters, hold) {
  if (hold.Kind === 'Open') {
    const lines = [t(`fileHolds.access.${hold.Access || 'None'}`)];
    if (hold.Deny && hold.Deny !== 'None') lines.push(t(`fileHolds.deny.${hold.Deny}`));
    return lines;
  }
  // JSON numbers above 2^53 arrive rounded.
  const number = (value) => (Number.isSafeInteger(value) ? formatters.number(value) : `≈ ${formatters.number(value)}`);
  return hold.Ranges.map(({ Offset, Length, Exclusive }) => {
    const mode = t(Exclusive ? 'fileHolds.exclusive' : 'fileHolds.shared');
    // No file reaches 2^62 bytes: clients lock up to the largest number they have when they mean the end of the file.
    const isToEnd = Offset + Length > 2 ** 62;
    if (Length > 0 && !isToEnd) return t('fileHolds.range', { from: number(Offset), to: number(Offset + Length - 1), mode });
    // Only NFS means "to the end" by a length of 0; an SMB lock can really be empty.
    if (hold.Protocol === 'Smb' && Length === 0) return t('fileHolds.rangeEmpty', { from: number(Offset), mode });
    return Offset > 0 ? t('fileHolds.rangeToEnd', { from: number(Offset), mode }) : t('fileHolds.rangeWhole', { mode });
  });
}
