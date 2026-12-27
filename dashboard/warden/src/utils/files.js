/**
 * The file browser's logic (archive/FILE_PROTOCOLS_PLAN.md FP15.2, design/files/UX.md "Files tab"): paths, name rules,
 * permission bits, upload plans, and the count and the batch calls of a folder. No React in here.
 *
 * A "path reference" is a string, or a `Uint8Array` when a part of it is not text (a Linux client can store any bytes).
 * Names are never trimmed or changed: ` a.txt` and `a.txt` are two files.
 */

import { decodeBase64, encodeBase64, isBytes, resolveKey, textToBytes } from './keys.js';
import { utf8OrNull } from './valueTypes.js';
import { containerPath } from './containerPaths.js';

/** The longest name, in bytes of UTF-8. */
export const MAX_NAME_BYTES = 255;

/** Entries read for one page of the browser. */
export const ENTRIES_PER_PAGE = 200;

/** Above this many entries, deleting asks for a typed confirmation. */
export const TYPED_DELETE_ABOVE = 1000;

/** Counting before a delete stops here: beyond it the exact number no longer helps the decision. */
export const COUNT_LIMIT = 100000;

/** Calls in flight at once while files are uploaded. */
export const FILE_CONCURRENCY = 4;

// ------------------------------------------------------------------ paths

/** Whether a path reference is the container's root. */
export function isRoot(path) {
  return !path || path.length === 0;
}

/** The name of an entry as a path reference: text, or bytes when it is not UTF-8. */
export function nameRef(entry) {
  return entry?.NameBase64 ? decodeBase64(entry.NameBase64) : entry?.Name ?? '';
}

/** `parent/name`, as text when both are, otherwise as bytes. */
export function joinPath(parent, name) {
  if (isRoot(parent)) return name;
  if (!isBytes(parent) && !isBytes(name)) return `${parent}/${name}`;
  const left = isBytes(parent) ? parent : textToBytes(parent);
  const right = isBytes(name) ? name : textToBytes(name);
  const joined = new Uint8Array(left.length + 1 + right.length);
  joined.set(left);
  joined[left.length] = 0x2f;
  joined.set(right, left.length + 1);
  return joined;
}

/** The parts of a path reference, each one a reference too. */
export function splitPath(path) {
  if (isRoot(path)) return [];
  if (!isBytes(path)) return path.split('/').filter(Boolean);
  const parts = [];
  let from = 0;
  for (let index = 0; index <= path.length; index += 1) {
    if (index < path.length && path[index] !== 0x2f) continue;
    if (index > from) {
      const part = path.slice(from, index);
      parts.push(utf8OrNull(part) ?? part);
    }
    from = index + 1;
  }
  return parts;
}

/** The path of the folder that holds `path`. */
export function parentPath(path) {
  return splitPath(path)
    .slice(0, -1)
    .reduce((parent, part) => joinPath(parent, part), '');
}

/** A name or path reference as text to show; bytes that are not UTF-8 show as the replacement character. */
export function shownPath(path) {
  return isBytes(path) ? new TextDecoder('utf-8').decode(path) : String(path ?? '');
}

/** A path as people read it, from the root: `/`, `/reports/2026`. */
export function rootedPath(path) {
  return `/${shownPath(path)}`;
}

/** The row ID of an entry: its name, because two names can be one file (hard links share the object ID). */
export function entryId(entry) {
  return entry.NameBase64 ? `b:${entry.NameBase64}` : `t:${entry.Name}`;
}

/** The query of the browser's URL for a folder: `path=`, or `pathBase64=` when the path is not text. */
export function pathParams(path) {
  if (isRoot(path)) return {};
  return isBytes(path) ? { pathBase64: encodeBase64(path) } : { path };
}

/** The folder a URL's query names. Slashes around a typed path are dropped, spaces are kept. */
export function pathFromParams(params) {
  const base64 = params.get('pathBase64');
  if (base64) {
    const bytes = decodeBase64(base64);
    if (bytes) return utf8OrNull(bytes) ?? bytes;
  }
  return (params.get('path') ?? '').split('/').filter(Boolean).join('/');
}

/** The browser's URL for a folder of a container. */
export function filesPath(container, path = '') {
  const query = new URLSearchParams(pathParams(path)).toString();
  return `${containerPath(container)}/files${query ? `?${query}` : ''}`;
}

/** An object's key as a path reference. */
export function fileRef(key) {
  const { text, base64 } = resolveKey(key) ?? { text: '' };
  return base64 ? decodeBase64(base64) : text;
}

// ------------------------------------------------------------------ names

/** Bytes of a name in UTF-8. */
export function nameBytes(name) {
  return textToBytes(name).length;
}

/** Why the server would refuse a name: `[key, params]` for `t()`, or null. */
export function nameProblem(name) {
  const text = String(name ?? '');
  if (text === '') return ['files.nameEmpty'];
  if (text === '.' || text === '..') return ['files.nameDot'];
  if (text.includes('/')) return ['files.nameSlash'];
  if (text.includes('\u0000')) return ['files.nameNul'];
  const bytes = nameBytes(text);
  return bytes > MAX_NAME_BYTES ? ['files.nameTooLong', { bytes: String(bytes) }] : null;
}

/** Whether a name begins or ends with white space, which is easy to miss. */
export function hasEdgeSpace(name) {
  return /^\s|\s$/.test(String(name ?? ''));
}

/** Whether a person can type the name to confirm a delete: it is text, on one line, without spaces at its ends. */
export function isTypeable(name) {
  // eslint-disable-next-line no-control-regex
  return !isBytes(name) && !hasEdgeSpace(name) && !/[\u0000-\u001f\u007f]/.test(name) && !/[\u200b-\u200f\u202a-\u202e\ufeff]/.test(name);
}

/** How many characters of a name to select for a rename: up to the extension, or all of it. */
export function stemLength(name) {
  const dot = name.lastIndexOf('.');
  return dot > 0 ? dot : name.length;
}

/** `q1 (1).csv` for `q1.csv`: the first free number, within the limit for names. `isTaken` answers whether a name exists. */
export async function freeName(name, isTaken) {
  const stem = name.slice(0, stemLength(name));
  const extension = name.slice(stemLength(name));
  for (let number = 1; number < 10000; number += 1) {
    const suffix = ` (${number})${extension}`;
    let kept = Array.from(stem);
    while (kept.length > 1 && nameBytes(kept.join('') + suffix) > MAX_NAME_BYTES) kept = kept.slice(0, -1);
    const candidate = kept.join('') + suffix;
    if (!(await isTaken(candidate))) return candidate;
  }
  throw new Error(name);
}

// ------------------------------------------------------------------ kinds

export function isFolder(entry) {
  return entry?.Kind === 'Directory';
}

export function isLink(entry) {
  return entry?.Kind === 'Symlink';
}

/** Whether an entry's bytes can be saved: a file, or a structured value (as its JSON envelope). */
export function isDownloadable(entry) {
  return entry?.Kind === 'File' || entry?.Kind === 'StructuredValue';
}

/** Folders first, each group in the order the server gave. */
export function foldersFirst(entries) {
  return [...entries.filter(isFolder), ...entries.filter((entry) => !isFolder(entry))];
}

// ------------------------------------------------------------------ permission bits

export const PERMISSION_CLASSES = ['owner', 'group', 'others'];
export const PERMISSION_RIGHTS = ['read', 'write', 'execute'];
export const SPECIAL_BITS = [
  { key: 'setuid', bit: 0o4000 },
  { key: 'setgid', bit: 0o2000 },
  { key: 'sticky', bit: 0o1000 },
];

/** The bit of one right of one class: `bitOf('group', 'write')` is 0o020. */
export function bitOf(who, right) {
  return (4 >> PERMISSION_RIGHTS.indexOf(right)) << ((2 - PERMISSION_CLASSES.indexOf(who)) * 3);
}

/** Permission bits from an octal string (`"0644"`), as the API writes them, or a number; null when they are neither. */
export function parseMode(value) {
  if (typeof value === 'number') return Number.isInteger(value) && value >= 0 && value <= 0o7777 ? value : null;
  const text = String(value ?? '').trim();
  return /^[0-7]{3,4}$/.test(text) ? parseInt(text, 8) : null;
}

/** `0644` for 420. */
export function octalMode(mode) {
  return (mode & 0o7777).toString(8).padStart(4, '0');
}

/** `rw-r--r--` for 0644, with `s`, `S`, `t`, and `T` for the special bits as `ls` writes them. */
export function symbolicMode(mode) {
  const letters = PERMISSION_CLASSES.flatMap((who) => PERMISSION_RIGHTS.map((right, index) => (mode & bitOf(who, right) ? 'rwx'[index] : '-')));
  if (mode & 0o4000) letters[2] = letters[2] === 'x' ? 's' : 'S';
  if (mode & 0o2000) letters[5] = letters[5] === 'x' ? 's' : 'S';
  if (mode & 0o1000) letters[8] = letters[8] === 'x' ? 't' : 'T';
  return letters.join('');
}

// ------------------------------------------------------------------ walks

/** Run `action` over `items`, a few at a time, and stop at the first failure: the error is thrown with `item` on it. */
export async function eachOf(items, action, concurrency = FILE_CONCURRENCY) {
  let next = 0;
  let failure = null;
  const worker = async () => {
    while (!failure && next < items.length) {
      const item = items[next];
      next += 1;
      try {
        await action(item);
      } catch (error) {
        failure ??= error;
      }
    }
  };
  await Promise.all(Array.from({ length: Math.min(concurrency, items.length) }, worker));
  if (failure) throw failure;
}

/** Every page of a folder, one at a time. */
async function* pagesOf(client, container, folderId, options) {
  let token;
  do {
    const page = await client.listFolderEntries(container, folderId, { ...options, continuationToken: token });
    yield page.items;
    token = page.endOfResults ? null : page.continuationToken;
  } while (token);
}

/**
 * Count what `entries` hold, themselves included: `{ files, folders, bytes, isMore }`. Reads folders a page at a time and
 * keeps only the numbers. `isMore` is set when it stopped at `limit`. `onProgress` gets the count so far.
 */
export async function countEntries(client, container, entries, { onProgress, signal, limit = COUNT_LIMIT } = {}) {
  const count = { files: 0, folders: 0, bytes: 0, isMore: false };
  const waiting = [];
  const add = (entry) => {
    if (isFolder(entry)) {
      count.folders += 1;
      waiting.push(entry.ObjectId);
    } else {
      count.files += 1;
      count.bytes += entry.Attributes?.SizeBytes ?? 0;
    }
  };
  entries.forEach(add);
  while (waiting.length > 0) {
    for await (const items of pagesOf(client, container, waiting.pop(), {})) {
      if (signal?.aborted) return count;
      items.forEach(add);
      onProgress?.({ ...count });
      if (count.files + count.folders >= limit) return { ...count, isMore: true };
    }
  }
  return count;
}

/** The most entries of one delete or zip call. */
export const BATCH_LIMIT = 1000;

/** Reads of a delete that may fail in a row before the page gives up on it. */
const READS_FAILED = 5;

/** `entries` of the folder `{ id, path }` as a batch call names them: exactly these names, and only while each is still what it was. */
export function batchEntries(folder, entries) {
  return entries.map((entry) => ({
    ParentId: folder.id,
    ...(entry.NameBase64 ? { NameBase64: entry.NameBase64 } : { Name: entry.Name }),
    ExpectKind: isFolder(entry) ? 'Directory' : 'File',
  }));
}

/** Whether a delete still goes on. */
function goesOn(status) {
  return status.State === 'Queued' || status.State === 'Running';
}

/** Read a delete until it has ended. `signal` stops the delete; a read that fails is tried again, as the server goes on. */
async function followDelete(client, container, first, { onProgress, signal, pauseMs }) {
  let status = first;
  let asked = false;
  let failed = 0;
  while (goesOn(status)) {
    onProgress?.(status);
    try {
      if (signal?.aborted && !asked) {
        status = await client.cancelFileDelete(container, status.JobId);
        asked = true;
      } else {
        await new Promise((resolve) => {
          const timer = setTimeout(resolve, pauseMs);
          if (!asked) signal?.addEventListener('abort', () => { clearTimeout(timer); resolve(); }, { once: true });
        });
        if (signal?.aborted && !asked) continue;
        status = await client.readFileDelete(container, status.JobId);
      }
      failed = 0;
    } catch (error) {
      failed += 1;
      if ((error.status > 0 && error.status < 500) || failed >= READS_FAILED) throw error;
      await new Promise((resolve) => setTimeout(resolve, pauseMs));
    }
  }
  return status;
}

/**
 * Delete `entries` of the folder `{ id, path }`, folders with everything in them: `{ deleted, failed, failures, isStopped,
 * error }`. The server does it, so it goes on when the page is closed; `signal` stops it. `failures` are the names it left
 * (the first ones, `failed` counts all); one that was already gone is none. `error` is what ended it early.
 */
export async function deleteFiles(client, container, folder, entries, { onProgress, signal, pauseMs = 1000 } = {}) {
  const result = { deleted: 0, failed: 0, failures: [], isStopped: false, error: null };
  for (let from = 0; from < entries.length && !result.isStopped && !result.error; from += BATCH_LIMIT) {
    if (signal?.aborted) {
      result.isStopped = true;
      break;
    }
    const before = result.deleted;
    const seen = (status) => {
      result.deleted = before + status.Deleted;
      onProgress?.(result.deleted);
    };
    try {
      const started = await client.deleteFiles(container, batchEntries(folder, entries.slice(from, from + BATCH_LIMIT)));
      const ended = await followDelete(client, container, started, { onProgress: seen, signal, pauseMs });
      seen(ended);
      const gone = ended.Failures.filter((failure) => failure.Error === 'NotFound').length;
      result.failed += ended.Failed - gone;
      result.failures.push(...ended.Failures.filter((failure) => failure.Error !== 'NotFound'));
      if (ended.State === 'Cancelled') result.isStopped = true;
      else if (ended.State !== 'Completed') result.error = new Error(ended.Error || ended.State);
    } catch (error) {
      result.error = error;
    }
  }
  return result;
}

// ------------------------------------------------------------------ uploads

/** The files a person chose, as `{ file, path }`: `path` is relative, with the folders of a folder upload. */
export function chosenFiles(fileList) {
  return Array.from(fileList ?? []).map((file) => ({ file, path: file.webkitRelativePath || file.name }));
}

/**
 * The files of a drop, folders included, as `{ file, path }`. Must be called during the drop event: the browser takes
 * the list back when the event ends.
 */
export function droppedFiles(dataTransfer) {
  const roots = Array.from(dataTransfer?.items ?? [])
    .map((item) => item.webkitGetAsEntry?.())
    .filter(Boolean);
  if (roots.length === 0) return Promise.resolve(chosenFiles(dataTransfer?.files));
  const readAll = async (reader) => {
    const all = [];
    for (;;) {
      const some = await new Promise((resolve, reject) => {
        reader.readEntries(resolve, reject);
      });
      if (some.length === 0) return all;
      all.push(...some);
    }
  };
  const filesOf = async (entry, prefix) => {
    const path = prefix + entry.name;
    if (entry.isFile) {
      const file = await new Promise((resolve, reject) => {
        entry.file(resolve, reject);
      });
      return [{ file, path }];
    }
    const found = [];
    for (const child of await readAll(entry.createReader())) found.push(...(await filesOf(child, `${path}/`)));
    return found;
  };
  return Promise.all(roots.map((entry) => filesOf(entry, ''))).then((lists) => lists.flat());
}

/**
 * Where one file of an upload goes, and what is there now: `{ path, existing }`. `path` uses the stored spelling of the
 * folders that exist, which a case-insensitive container needs. `absent` remembers folders found missing, so a new
 * folder with a thousand files costs one call. Throws the server's error when a file stands where a folder must be.
 */
export async function lookUpTarget(client, container, folder, path, absent = new Map()) {
  const parts = path.split('/');
  for (let length = 1; length < parts.length; length += 1) {
    const known = absent.get(parts.slice(0, length).join('/'));
    if (known !== undefined) return { path: joinPath(known, parts.slice(length - 1).join('/')), existing: null };
  }
  const wanted = joinPath(folder, path);
  try {
    const found = await client.resolveFilePath(container, wanted);
    return { path: isBytes(wanted) ? wanted : found.Path, existing: found.Object };
  } catch (error) {
    if (error?.errorType !== 'NotFound') throw error;
    const resolved = error.context?.ResolvedPath;
    if (resolved === undefined || isBytes(wanted)) return { path: wanted, existing: null };
    const inside = splitPath(resolved).length - splitPath(folder).length;
    // The folder itself went away: writing would bring it back under its old name.
    if (inside < 0) throw error;
    if (inside < parts.length - 1) absent.set(parts.slice(0, inside + 1).join('/'), resolved);
    return { path: joinPath(resolved, parts.slice(inside).join('/')), existing: null };
  }
}
