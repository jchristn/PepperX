/**
 * Object expiry (TTL) helpers shared by the container settings, the upload form, and the object
 * detail view.
 *
 * Everything here is pure: drafts are the raw strings held in form state, and the functions turn them
 * into the request shapes the server expects, or into a validation message.
 */

/** The server clamps a container's default TTL to ten years; the form says so up front. */
export const MAX_DEFAULT_TTL_SECONDS = 315360000;

/** The server's UpdateExpiryRequest conditions, in the order the form offers them. */
export const EXPIRY_CONDITIONS = ['Always', 'IfNoExpiry', 'IfHasExpiry', 'IfGreater', 'IfLess'];

function isBlank(value) {
  return String(value ?? '').trim() === '';
}

/** Turn a container's DefaultTtlSeconds into editable input state (null becomes an empty string). */
export function defaultTtlToDraft(seconds) {
  return seconds === undefined || seconds === null ? '' : String(seconds);
}

/** Normalize a default-TTL draft: blank means "none" (null), otherwise the number of seconds. */
export function defaultTtlToRequest(value) {
  if (isBlank(value)) return null;
  return Number(String(value).trim());
}

/** Validate a default-TTL draft: blank clears it, otherwise a whole number 0..MAX_DEFAULT_TTL_SECONDS. */
export function validateDefaultTtlDraft(value, t) {
  if (isBlank(value)) return null;
  const parsed = Number(String(value).trim());
  if (!Number.isInteger(parsed) || parsed < 0 || parsed > MAX_DEFAULT_TTL_SECONDS) return t('defaultTtl.range');
  return null;
}

/** Parse a positive whole number of seconds, or return null when the draft is not one. */
export function parseTtlSeconds(value) {
  if (isBlank(value)) return null;
  const parsed = Number(String(value).trim());
  return Number.isInteger(parsed) && parsed > 0 ? parsed : null;
}

/**
 * Translate the upload form's expiry choice into writeObject options.
 *
 * `mode` is 'default' (send nothing, so the container default applies), 'ttl', or 'never'. Returns
 * `{ options }` on success or `{ error }` naming the translation key to show.
 */
export function writeExpiryOptions(mode, ttlDraft) {
  if (mode === 'never') return { options: { noExpiry: true } };
  if (mode === 'ttl') {
    const seconds = parseTtlSeconds(ttlDraft);
    if (seconds === null) return { error: 'expiry.ttlInvalid' };
    return { options: { ttlSeconds: seconds } };
  }
  return { options: {} };
}

/**
 * Build the body for PUT /object/expiry from the detail form.
 *
 * `mode` is 'ttl' (seconds from now), 'at' (a `datetime-local` string in the operator's own time
 * zone), or 'never' (clear the expiry). `Condition` is omitted when it is the server default, Always.
 * Returns `{ body }` or `{ error }` with the translation key to show. A past date is refused here,
 * since the server would expire the object on the spot.
 */
export function buildExpiryRequest({ mode, ttlSeconds, expiresAt, condition = 'Always', now = Date.now() }) {
  const body = {};
  if (mode === 'ttl') {
    const seconds = parseTtlSeconds(ttlSeconds);
    if (seconds === null) return { error: 'expiry.ttlInvalid' };
    body.TtlSeconds = seconds;
  } else if (mode === 'at') {
    const date = isBlank(expiresAt) ? null : new Date(expiresAt);
    if (!date || Number.isNaN(date.getTime()) || date.getTime() <= now) return { error: 'expiry.dateInvalid' };
    body.ExpiresUtc = date.toISOString();
  }
  if (condition && condition !== 'Always') body.Condition = condition;
  return { body };
}

/**
 * Format an instant as the value a `datetime-local` input expects (local time, minute precision), so
 * the form can start from the object's current expiry. Returns '' for a missing or invalid value.
 */
export function toDateTimeLocal(value) {
  if (!value) return '';
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  const pad = (number) => String(number).padStart(2, '0');
  return (
    `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}` +
    `T${pad(date.getHours())}:${pad(date.getMinutes())}`
  );
}
