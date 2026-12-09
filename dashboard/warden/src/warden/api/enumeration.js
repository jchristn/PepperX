/**
 * Paging helpers for Warden's `EnumerationQuery` and `EnumerationResult<T>` (BACKEND_ARCHITECTURE.md, Retrieval and
 * Enumeration). Every table pages on the server through these two functions, so no view does its own arithmetic.
 */

/** Orderings Warden accepts (`EnumerationOrderEnum`). */
export const ORDERINGS = ['CreatedDescending', 'CreatedAscending', 'NameAscending', 'NameDescending'];

/** The server's page size ceiling. */
export const MAX_RESULTS = 1000;

/**
 * Turn table state into an `EnumerationQuery`.
 *
 * @param {object} state
 * @param {number} [state.page=1] One-based page number.
 * @param {number} [state.pageSize=25]
 * @param {string} [state.ordering]
 * @param {string} [state.search] Free-text search, where the route supports it.
 * @param {string} [state.createdAfterUtc]
 * @param {string} [state.createdBeforeUtc]
 * @param {string} [state.continuationToken] Used instead of `skip` when present.
 * @returns {{maxResults: number, skip: number, ordering?: string, search?: string, createdAfterUtc?: string, createdBeforeUtc?: string, continuationToken?: string}}
 */
export function toEnumerationQuery({ page = 1, pageSize = 25, ordering, search, createdAfterUtc, createdBeforeUtc, continuationToken } = {}) {
  const maxResults = Math.min(Math.max(1, Number(pageSize) || 25), MAX_RESULTS);
  const query = { maxResults, skip: continuationToken ? 0 : Math.max(0, (Math.max(1, Number(page) || 1) - 1) * maxResults) };
  if (ordering && ORDERINGS.includes(ordering)) query.ordering = ordering;
  if (search) query.search = search;
  if (createdAfterUtc) query.createdAfterUtc = createdAfterUtc;
  if (createdBeforeUtc) query.createdBeforeUtc = createdBeforeUtc;
  if (continuationToken) query.continuationToken = continuationToken;
  return query;
}

/**
 * Normalize an `EnumerationResult<T>` into the shape every table reads. Accepts camelCase (Warden's wire format)
 * and PascalCase (PepperX's) so the same table code serves both servers.
 *
 * @template T
 * @param {object|null} result
 * @returns {{items: T[], totalRecords: number, remaining: number, continuationToken: (string|null), endOfResults: boolean, maxResults: number, skip: number, totalMs: number}}
 */
export function toPage(result) {
  const pick = (camel, pascal, fallback) => result?.[camel] ?? result?.[pascal] ?? fallback;
  return {
    items: pick('objects', 'Objects', []) || [],
    totalRecords: Number(pick('totalRecords', 'TotalRecords', 0)) || 0,
    remaining: Number(pick('recordsRemaining', 'RecordsRemaining', 0)) || 0,
    continuationToken: pick('continuationToken', 'ContinuationToken', null),
    endOfResults: Boolean(pick('endOfResults', 'EndOfResults', true)),
    maxResults: Number(pick('maxResults', 'MaxResults', 0)) || 0,
    skip: Number(pick('skip', 'Skip', 0)) || 0,
    totalMs: Number(pick('totalMs', 'TotalMs', 0)) || 0,
  };
}

/** An empty page, for tables whose route is not available yet. */
export const EMPTY_PAGE = Object.freeze(toPage(null));

/** Most records `listAll` gathers, so a runaway collection cannot hang a picker. */
export const LIST_ALL_LIMIT = 50000;

/**
 * Every record of a collection, page by page, for pickers (the tenant switcher) rather than tables. Pages advance by
 * the number of records received, so a server that clamps the page size below the one asked for skips nothing.
 *
 * @template T
 * @param {(state: object, filters: object) => Promise<{items: T[], totalRecords: number, endOfResults: boolean}>} list
 *   A collection's `list` (see `WardenApi.collection`).
 * @param {object} [options]
 * @param {number} [options.pageSize=MAX_RESULTS]
 * @param {string} [options.ordering]
 * @param {number} [options.limit=LIST_ALL_LIMIT]
 * @returns {Promise<T[]>}
 */
export async function listAll(list, { pageSize = MAX_RESULTS, ordering, limit = LIST_ALL_LIMIT } = {}) {
  const items = [];
  for (;;) {
    const page = await list({ page: 1, pageSize, ordering }, { skip: items.length });
    items.push(...page.items);
    if (page.items.length === 0 || page.endOfResults || items.length >= page.totalRecords || items.length >= limit) break;
  }
  return items.slice(0, limit);
}
