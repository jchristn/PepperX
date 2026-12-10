/**
 * Run one asynchronous action over many records, a few at a time, and report each outcome.
 *
 * The multi-delete on every table uses this when the server has no bulk route: one request per row, at most
 * `concurrency` in flight, so a page of a hundred rows neither waits on a hundred round trips in a row nor floods
 * the server. A failure never stops the others; the caller gets every row's outcome back.
 */

export const BULK_CONCURRENCY = 4;

/**
 * @template T
 * @param {T[]} items
 * @param {(item: T) => Promise<unknown>} action
 * @param {object} [options]
 * @param {number} [options.concurrency]
 * @param {(done: number, total: number) => void} [options.onProgress]
 * @returns {Promise<{ succeeded: T[], failed: { item: T, error: unknown }[] }>} In input order.
 */
export async function runBulk(items, action, { concurrency = BULK_CONCURRENCY, onProgress } = {}) {
  const outcomes = new Array(items.length);
  let next = 0;
  let done = 0;

  const worker = async () => {
    while (next < items.length) {
      const index = next;
      next += 1;
      try {
        await action(items[index]);
        outcomes[index] = { ok: true };
      } catch (error) {
        outcomes[index] = { ok: false, error };
      }
      done += 1;
      onProgress?.(done, items.length);
    }
  };

  const workers = Array.from({ length: Math.max(1, Math.min(concurrency, items.length)) }, worker);
  await Promise.all(workers);

  const succeeded = [];
  const failed = [];
  outcomes.forEach((outcome, index) => {
    if (outcome.ok) succeeded.push(items[index]);
    else failed.push({ item: items[index], error: outcome.error });
  });
  return { succeeded, failed };
}

/** A readable reason for a failed row: the server's message, else its status, else the error's text. */
export function failureMessage(error) {
  if (!error) return '';
  if (typeof error === 'string') return error;
  return error.message || (error.status ? `HTTP ${error.status}` : String(error));
}
