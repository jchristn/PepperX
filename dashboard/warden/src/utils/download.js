/**
 * Saving a stored object as a file. The dashboard and the controller are usually different origins, where browsers
 * ignore a link's `download` name and open text and JSON in a tab. So an object is fetched and saved from the page,
 * under its own name. One too large to hold is left to the browser's plain link,
 * unless the client signs its requests (Warden's), where a plain link would be refused.
 */

import { downloadBlob } from './chartExport.js';
import { formatKeyRef } from './keys.js';

/** The largest object that is fetched into the page. */
export const MAX_FETCHED_DOWNLOAD_BYTES = 256 * 1024 * 1024;

/** The file name for a key: its last path segment, without characters file systems refuse; an envelope is JSON. */
export function downloadName(key, { isEnvelope = false } = {}) {
  const shown = formatKeyRef(key);
  const segment = shown.kind === 'text' ? shown.text.split('/').filter(Boolean).pop() ?? '' : '';
  // eslint-disable-next-line no-control-regex
  const name = segment.replace(/[\u0000-\u001f\\:*?"<>|]/g, '_').replace(/^\.+$/, '') || 'object';
  return isEnvelope && !name.toLowerCase().endsWith('.json') ? `${name}.json` : name;
}

/** Fetch `url` and save it as `name`, or open it when it is too large (`sizeBytes`). Rejects with an `ApiError`. */
export async function saveObject(client, url, name, sizeBytes = 0) {
  if (sizeBytes > MAX_FETCHED_DOWNLOAD_BYTES && !client.signsRequests) {
    window.open(url, '_blank', 'noopener');
    return;
  }
  downloadBlob(await client.fetchBlob(url), name);
}

/**
 * Save files and folders of a container as the zip archive `name`. Where the browser can write to a file that the user
 * picks, the archive goes there as it arrives; elsewhere it is collected first. Answers false when no file was picked.
 * `onProgress` gets the bytes so far. A download that fails or is aborted by `signal` leaves no file and rejects.
 */
export async function saveZip(client, container, entries, name, { onProgress, signal } = {}) {
  let file = null;
  if (typeof window.showSaveFilePicker === 'function') {
    try {
      file = await window.showSaveFilePicker({ suggestedName: name });
    } catch (error) {
      if (error?.name === 'AbortError') return false;
      // Not allowed here (a frame, a policy): collect it.
    }
  }
  let bytes = 0;
  onProgress?.(bytes);
  const counting = new TransformStream({
    transform(chunk, controller) {
      bytes += chunk.byteLength;
      onProgress?.(bytes);
      controller.enqueue(chunk);
    },
  });
  try {
    const response = await client.openZip(container, entries, { signal });
    const body = response.body.pipeThrough(counting, { signal });
    // Closing the file is what makes it appear, so a broken archive never does.
    if (file) await body.pipeTo(await file.createWritable(), { signal });
    else downloadBlob(await new Response(body, { headers: { 'Content-Type': 'application/zip' } }).blob(), name);
    return true;
  } catch (error) {
    // The picker made an empty file.
    await file?.remove?.().catch(() => {});
    throw error;
  }
}
