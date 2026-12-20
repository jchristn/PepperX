/**
 * Locale-aware formatting helpers.
 *
 * Every helper takes an explicit locale. Relying on the browser default would make output drift from
 * the language the operator actually chose, so nothing here calls `toLocaleString` without one.
 */

import { DEFAULT_LOCALE, normalizeLocale } from './localeRegistry.js';

/** What a formatter shows for a missing value: the dash every table and tile uses. */
export const MISSING_VALUE = '\u2014';

const numberCache = new Map();
const dateCache = new Map();

function numberFormatter(locale, options) {
  const key = `${locale}|${JSON.stringify(options)}`;
  if (!numberCache.has(key)) numberCache.set(key, new Intl.NumberFormat(locale, options));
  return numberCache.get(key);
}

function dateFormatter(locale, options) {
  const key = `${locale}|${JSON.stringify(options)}`;
  if (!dateCache.has(key)) dateCache.set(key, new Intl.DateTimeFormat(locale, options));
  return dateCache.get(key);
}

function toDate(value) {
  if (value instanceof Date) return value;
  if (typeof value === 'string' || typeof value === 'number') {
    const parsed = new Date(value);
    return Number.isNaN(parsed.getTime()) ? null : parsed;
  }
  return null;
}

/** Format an integer or decimal. */
export function formatNumber(value, locale = DEFAULT_LOCALE, options = {}) {
  if (value === null || value === undefined) return '—';
  return numberFormatter(normalizeLocale(locale), options).format(value);
}

/** Format a date only. */
export function formatDate(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { dateStyle: 'medium' }).format(date);
}

/** Format a time only. */
export function formatTime(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { timeStyle: 'medium' }).format(date);
}

/** Format a time to the minute, for dense axis labels where seconds are noise. */
export function formatTimeShort(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { hour: 'numeric', minute: '2-digit' }).format(date);
}

/** Format a month and day only, for axis labels spanning more than a day. */
export function formatMonthDay(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { month: 'short', day: 'numeric' }).format(date);
}

/** Format a date and time together. */
export function formatDateTime(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { dateStyle: 'medium', timeStyle: 'medium' }).format(date);
}

/** Format a short date and time, for dense table cells. */
export function formatDateTimeShort(value, locale = DEFAULT_LOCALE) {
  const date = toDate(value);
  if (!date) return '—';
  return dateFormatter(normalizeLocale(locale), { dateStyle: 'short', timeStyle: 'medium' }).format(date);
}

/** Format a time relative to now, for example "5 minutes ago". */
export function formatRelativeTime(value, locale = DEFAULT_LOCALE, now = Date.now()) {
  const date = toDate(value);
  if (!date) return '—';

  const seconds = Math.round((date.getTime() - now) / 1000);
  const formatter = new Intl.RelativeTimeFormat(normalizeLocale(locale), { numeric: 'auto' });
  const thresholds = [
    ['year', 31536000],
    ['month', 2592000],
    ['day', 86400],
    ['hour', 3600],
    ['minute', 60],
  ];

  for (const [unit, size] of thresholds) {
    if (Math.abs(seconds) >= size) return formatter.format(Math.round(seconds / size), unit);
  }
  return formatter.format(seconds, 'second');
}

/** Format a duration given in milliseconds. */
export function formatDuration(milliseconds, locale = DEFAULT_LOCALE) {
  if (milliseconds === null || milliseconds === undefined) return '—';
  if (milliseconds < 1000) return `${formatNumber(Math.round(milliseconds), locale)} ms`;

  const seconds = milliseconds / 1000;
  if (seconds < 60) return `${formatNumber(seconds, locale, { maximumFractionDigits: 1 })} s`;

  const minutes = Math.floor(seconds / 60);
  const remainder = Math.round(seconds % 60);
  return `${formatNumber(minutes, locale)}m ${formatNumber(remainder, locale)}s`;
}

/** Format a byte count using binary units. */
export function formatBytes(bytes, locale = DEFAULT_LOCALE) {
  if (bytes === null || bytes === undefined) return '—';
  if (bytes < 1024) return `${formatNumber(bytes, locale)} B`;

  const units = ['KiB', 'MiB', 'GiB', 'TiB', 'PiB'];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  return `${formatNumber(value, locale, { maximumFractionDigits: 1 })} ${units[unit]}`;
}

/** Format a ratio in the range 0..1 as a percentage. */
export function formatPercent(ratio, locale = DEFAULT_LOCALE, fractionDigits = 1) {
  if (ratio === null || ratio === undefined) return '—';
  return numberFormatter(normalizeLocale(locale), {
    style: 'percent',
    maximumFractionDigits: fractionDigits,
  }).format(ratio);
}

/** Join a list the way the locale does, rather than always with commas. */
export function formatList(items, locale = DEFAULT_LOCALE, type = 'conjunction') {
  if (!items?.length) return '';
  return new Intl.ListFormat(normalizeLocale(locale), { style: 'long', type }).format(items.map(String));
}

/** Whole-unit sizes, largest first, used to express a TTL in the biggest unit that divides it evenly. */
const TTL_UNITS = [
  ['day', 86400],
  ['hour', 3600],
  ['minute', 60],
  ['second', 1],
];

/**
 * Format a TTL given in seconds, for example "1 hour" or "90 seconds". Returns null for a missing or
 * non-numeric value so the caller can choose its own "none" wording.
 */
export function formatTtl(seconds, locale = DEFAULT_LOCALE) {
  if (seconds === null || seconds === undefined || seconds === '') return null;
  const value = Number(seconds);
  if (!Number.isFinite(value) || value < 0) return null;
  const whole = Math.round(value);
  const [unit, size] = TTL_UNITS.find(([, unitSize]) => whole >= unitSize && whole % unitSize === 0) ?? ['second', 1];
  return numberFormatter(normalizeLocale(locale), { style: 'unit', unit, unitDisplay: 'long' }).format(whole / size);
}

/**
 * Format a count compactly for tiles ("12K", "3.4M" in English). Counts below 10,000 are written in full.
 */
export function formatCount(value, locale = DEFAULT_LOCALE) {
  if (value === null || value === undefined || value === '') return MISSING_VALUE;
  const number = Number(value);
  if (!Number.isFinite(number)) return MISSING_VALUE;
  if (Math.abs(number) < 10000) return formatNumber(number, locale);
  return numberFormatter(normalizeLocale(locale), { notation: 'compact', maximumFractionDigits: 1 }).format(number);
}

/**
 * Format a sorted-set score or a sample value. Redis scores are doubles: up to 17 significant digits
 * are kept so two different scores never print the same, and `inf`, `-inf`, and `nan` (the server's
 * spelling) are written as Redis writes them.
 */
export function formatScore(value, locale = DEFAULT_LOCALE) {
  if (value === null || value === undefined || value === '') return MISSING_VALUE;
  if (value === 'inf' || value === '+inf' || value === Infinity) return 'inf';
  if (value === '-inf' || value === -Infinity) return '-inf';
  const number = Number(value);
  if (Number.isNaN(number)) return 'nan';
  return numberFormatter(normalizeLocale(locale), { maximumSignificantDigits: 17, useGrouping: false }).format(number);
}

/**
 * Format a stream entry id. The id itself is never localized (it is what a client types back), so this
 * returns `{ id, time }`: the id verbatim and its millisecond part as a localized date and time.
 */
export function formatStreamId(id, locale = DEFAULT_LOCALE) {
  const match = /^(\d+)-(\d+)$/.exec(String(id ?? ''));
  if (!match) return { id: id === null || id === undefined ? MISSING_VALUE : String(id), time: null };
  return { id: String(id), time: formatDateTime(Number(match[1]), locale) };
}

/**
 * Classify an object's expiry: 'never' when it has none, 'expired' when it is already in the past
 * (the server hides such objects, but a stale view can still hold one), otherwise 'active'.
 */
export function expiryStatus(expiresUtc, now = Date.now()) {
  const date = toDate(expiresUtc);
  if (!date) return 'never';
  return date.getTime() <= now ? 'expired' : 'active';
}

/**
 * Format a latency given in milliseconds with an automatic unit (M25.10): microseconds under 1 ms,
 * milliseconds under 1 s, seconds above. Percentiles such as p99.9 are often fractions of a
 * millisecond on a Memory node and seconds on a slow disk, so one fixed unit would lose either end.
 */
export function formatLatency(milliseconds, locale = DEFAULT_LOCALE) {
  if (milliseconds === null || milliseconds === undefined || milliseconds === '') return MISSING_VALUE;
  const value = Number(milliseconds);
  if (!Number.isFinite(value)) return MISSING_VALUE;
  const absolute = Math.abs(value);
  if (absolute === 0) return `${formatNumber(0, locale)} ms`;
  if (absolute < 1) return `${formatNumber(Math.round(value * 1000), locale)} µs`;
  if (absolute < 1000) {
    const digits = absolute < 10 ? 2 : absolute < 100 ? 1 : 0;
    return `${formatNumber(value, locale, { maximumFractionDigits: digits })} ms`;
  }
  return `${formatNumber(value / 1000, locale, { maximumFractionDigits: 2 })} s`;
}

/** Format a rate per second ("1,240/s"); values under 10 keep one decimal. */
export function formatRate(value, locale = DEFAULT_LOCALE) {
  if (value === null || value === undefined || value === '') return MISSING_VALUE;
  const number = Number(value);
  if (!Number.isFinite(number)) return MISSING_VALUE;
  const digits = Math.abs(number) < 10 ? 1 : 0;
  return `${formatNumber(number, locale, { maximumFractionDigits: digits })}/s`;
}

/** Format a byte rate per second, with the binary units `formatBytes` uses. */
export function formatByteRate(value, locale = DEFAULT_LOCALE) {
  if (value === null || value === undefined || value === '') return MISSING_VALUE;
  const number = Number(value);
  if (!Number.isFinite(number)) return MISSING_VALUE;
  return `${formatBytes(Math.round(number), locale)}/s`;
}

/**
 * Format a percentage with exactly one decimal ("12.5%", "0.0%"). Takes a ratio (0..1) by default,
 * or a value already in percent with `{ percent: true }` (the server's `SharePercent`).
 */
export function formatPercentOne(value, locale = DEFAULT_LOCALE, { percent = false } = {}) {
  if (value === null || value === undefined || value === '') return MISSING_VALUE;
  const number = Number(value);
  if (!Number.isFinite(number)) return MISSING_VALUE;
  return numberFormatter(normalizeLocale(locale), {
    style: 'percent',
    minimumFractionDigits: 1,
    maximumFractionDigits: 1,
  }).format(percent ? number / 100 : number);
}

/**
 * Format a duration given in milliseconds as one rounded whole unit in words ("7 minutes", "2 hours"), for estimates
 * and ages where seconds would claim more than is known.
 */
export function formatApproximateDuration(milliseconds, locale = DEFAULT_LOCALE) {
  if (milliseconds === null || milliseconds === undefined || !Number.isFinite(milliseconds)) return MISSING_VALUE;
  const seconds = Math.max(1, Math.round(milliseconds / 1000));
  const [unit, size] = TTL_UNITS.find(([, unitSize]) => seconds >= unitSize) ?? ['second', 1];
  return numberFormatter(normalizeLocale(locale), { style: 'unit', unit, unitDisplay: 'long' }).format(Math.round(seconds / size));
}
