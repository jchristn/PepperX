/**
 * Renamed keys (F20, design/files/UX.md U13): the keys the 0.7.0 upgrade renamed so every key is also a valid file
 * path. They are shown in three places: a Home "Needs attention" line until dismissed, a tab on each container that has
 * any, and File sharing > Renamed keys.
 *
 * Routes that other surfaces link to, which must not change: `/files/key-renames?container=` and
 * `/data/containers/:container/key-renames`.
 */

import { decodeBase64, formatKey, quoteBytes } from './keys.js';
import { containerTabPath } from './snapshots.js';

/** The node-wide list, optionally filtered to one container. */
export function keyRenamesPath(container = null) {
  return container ? `/files/key-renames?container=${encodeURIComponent(container)}` : '/files/key-renames';
}

/** A container's own Renamed keys tab. */
export function containerKeyRenamesPath(container) {
  return containerTabPath(container, 'key-renames');
}

/**
 * The old key as the operator reads it: text as is, and a key that was not text in redis-cli's quoted form with kind
 * `binary`. The server sends `OldKeyBase64` for a key that is not UTF-8 and also for one that holds a NUL byte, which
 * `formatKey` alone would show as text with an invisible character.
 */
export function oldKeyOf(item) {
  if (typeof item?.OldKey === 'string') return formatKey(item.OldKey);
  const bytes = decodeBase64(item?.OldKeyBase64 ?? null);
  if (bytes && bytes.length > 0 && bytes.includes(0)) return { text: quoteBytes(bytes), kind: 'binary' };
  return formatKey(null, item?.OldKeyBase64 ?? null);
}

/** The i18n key of a rule's label; an unknown rule (a newer server) is shown as the server names it. */
export function ruleLabel(t, rule) {
  return rule ? t(`keyRenames.rule${rule}`, { defaultValue: rule }) : '';
}

/** The CSV file name for a download. */
export function csvFileName(container = null) {
  return container ? `key-renames-${container.replace(/[\\/:*?"<>|]/g, '_')}.csv` : 'key-renames.csv';
}

// ------------------------------------------------------------------ Home line, dismissed per controller

const DISMISS_PREFIX = 'pepperx.keyRenamesDismissed:';

/**
 * How many renames the operator had seen when the Home line was dismissed on this controller, or null. A larger count
 * later (another upgrade renamed more) brings the line back.
 */
export function dismissedCount(endpoint) {
  try {
    const stored = window.localStorage.getItem(DISMISS_PREFIX + (endpoint ?? ''));
    if (stored === null) return null;
    const count = Number(stored);
    return Number.isFinite(count) ? count : null;
  } catch {
    return null;
  }
}

/** Remember that the Home line was dismissed at `count` renames on this controller. */
export function dismissKeyRenames(endpoint, count) {
  try {
    window.localStorage.setItem(DISMISS_PREFIX + (endpoint ?? ''), String(count));
  } catch {
    // Storage refused (private mode, quota): the line comes back next time, which is harmless.
  }
}

/** The rows the Home line reads to count containers; past this it names only the key count. */
export const HOME_SAMPLE_SIZE = 1000;

/**
 * What the Home line says: `{ count, containers }`, where `containers` is null when the renames are more than one page
 * and the number of containers is not known. Null when nothing was renamed.
 */
export async function loadKeyRenameSummary(client) {
  const page = await client.listKeyRenames({ maxResults: HOME_SAMPLE_SIZE });
  if (!page.totalCount) return null;
  const complete = page.endOfResults || page.items.length >= page.totalCount;
  const containers = complete ? new Set(page.items.map((item) => item.ContainerId || item.ContainerName)).size : null;
  return { count: page.totalCount, containers };
}

// ------------------------------------------------------------------ per-container tab

/** Whether each container has renames, per controller, so moving between a container's tabs asks once. */
const containerCache = new Map();

function cacheKey(client, container) {
  return `${client?.baseUrl ?? ''}\u0000${container}`;
}

/** Resolves to whether `container` has any renamed keys; a failed read counts as none (the tab stays hidden). */
export function containerHasKeyRenames(client, container) {
  if (!client || !container) return Promise.resolve(false);
  const key = cacheKey(client, container);
  if (!containerCache.has(key)) {
    containerCache.set(
      key,
      client
        .listKeyRenames({ container, maxResults: 1 })
        .then((page) => page.totalCount > 0 || page.items.length > 0)
        .catch(() => {
          containerCache.delete(key);
          return false;
        }),
    );
  }
  return containerCache.get(key);
}

/** For tests: forget what was read. */
export function clearKeyRenameCache() {
  containerCache.clear();
}
