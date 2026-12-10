/**
 * Display helpers for Warden values (I18N.md, "Create a display-label layer for statuses, roles, effects, resource
 * types, operation types ..."). Wire values stay as they are; only their labels are translated.
 */

/** `AuthFailure` and `authFailure` both become `authFailure`, the catalog's key form. */
export function enumKey(value) {
  const text = String(value ?? '');
  return text ? text.charAt(0).toLowerCase() + text.slice(1) : text;
}

/**
 * Translate an enum value through `warden.enum.<family>.<value>`, falling back to the raw value so an enum member
 * added on the server still shows something readable.
 *
 * @param {Function} t i18next `t`.
 * @param {string} family `resourceType`, `operationType`, `principalType`, `auditEvent`, `protocol`, ...
 * @param {string} value Wire value, either case.
 */
export function enumLabel(t, family, value) {
  if (value === null || value === undefined || value === '') return t('warden.common.none');
  return t(`warden.enum.${family}.${enumKey(value)}`, { defaultValue: String(value) });
}

/** Join enum labels with the locale's list format. */
export function enumList(t, formatters, family, values) {
  const list = (values || []).map((value) => enumLabel(t, family, value));
  return list.length ? formatters.list(list) : t('warden.common.none');
}

/**
 * Whether a request history entry records a whole connection rather than one request: a RESP or MCP over TCP
 * connection (method `SESSION`) or an accepted WebSocket upgrade (status 101). Its `durationMs` is how long the
 * connection was open, and the server leaves it out of latency averages (`RequestHistoryEntry.IsConnection`).
 */
export function isConnectionEntry(entry) {
  return entry?.method === 'SESSION' || entry?.statusCode === 101;
}

/** A person's display name from first and last name, falling back to email. */
export function personName(record) {
  const name = [record?.firstName, record?.lastName].filter(Boolean).join(' ').trim();
  return name || record?.email || record?.id || '';
}

/** Copy a record for Duplicate: drop server-generated identity and timestamps. */
export function duplicateOf(record, uniqueFields = []) {
  const copy = { ...record };
  for (const field of ['id', 'guid', 'createdUtc', 'lastUpdateUtc', 'isProtected', 'isBuiltIn', 'lastUsedUtc', 'accessKey', ...uniqueFields]) {
    delete copy[field];
  }
  return copy;
}
