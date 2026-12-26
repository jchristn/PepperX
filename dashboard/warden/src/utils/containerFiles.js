/**
 * A container's file settings (design/files/UX.md "Container create: the Files section"): the piece size, whether names
 * differ by case, and what new files and folders get. All of them are fixed when the container is made.
 */

import { octalMode, parseMode, symbolicMode } from './files.js';

const MIB = 1024 * 1024;

/** The piece sizes the dialog offers: powers of two from 1 to 64 MiB. */
export const PIECE_SIZES = [1, 2, 4, 8, 16, 32, 64].map((size) => size * MIB);

export const NAME_CASES = ['Sensitive', 'Insensitive'];

/** The largest user or group ID the server takes. */
export const MAX_OWNER_ID = 4294967294;

/** What `Files` holds until the controller's own settings are known. */
const DEFAULTS = { PieceBytes: 4 * MIB, DefaultUid: 0, DefaultGid: 0, DefaultFileMode: 0o644, DefaultDirectoryMode: 0o755 };

/** The controller's defaults for a new container; `isKnown` is false when they could not be read (a tenant in Warden). */
export function fileDefaults(settings) {
  const files = settings?.Files;
  const known = Object.fromEntries(Object.entries(DEFAULTS).map(([name, value]) => [name, files?.[name] ?? value]));
  return { ...known, isKnown: Boolean(files) };
}

/** An empty draft: everything as the controller's settings say. `pieceBytes` is `''` for its default. */
export function filesDraft(settings = null) {
  const defaults = fileDefaults(settings);
  return {
    pieceBytes: '',
    nameCase: 'Sensitive',
    uid: String(defaults.DefaultUid),
    gid: String(defaults.DefaultGid),
    fileMode: defaults.DefaultFileMode,
    directoryMode: defaults.DefaultDirectoryMode,
    touched: false,
  };
}

export function isOwnerId(text) {
  return /^\d{1,10}$/.test(String(text).trim()) && Number(text) <= MAX_OWNER_ID;
}

export function isFilesDraftValid(draft) {
  return isOwnerId(draft.uid) && isOwnerId(draft.gid) && draft.fileMode !== null && draft.directoryMode !== null;
}

/** The create request's fields: only what was chosen, so the rest follows the controller's settings. */
export function filesRequest(draft) {
  const request = {};
  if (draft.pieceBytes) request.PieceBytes = Number(draft.pieceBytes);
  if (draft.nameCase !== 'Sensitive') request.NameCase = draft.nameCase;
  if (draft.touched) {
    request.DefaultUid = Number(draft.uid);
    request.DefaultGid = Number(draft.gid);
    request.DefaultFileMode = draft.fileMode;
    request.DefaultDirectoryMode = draft.directoryMode;
  }
  return request;
}

/** `rw-r--r-- (0644)` for the summary line of the defaults. */
export function modeText(mode) {
  const bits = parseMode(mode);
  return bits === null ? '?' : `${symbolicMode(bits)} (${octalMode(bits)})`;
}
