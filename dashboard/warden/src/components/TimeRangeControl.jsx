/**
 * The last hour / day / week / month control, shared by Home's activity chart and the Analytics
 * toolbar. A picker offers `ranges`: the four presets by default, and a longer one where the data it
 * reads is kept that long (`ANALYTICS_RANGES`: the analytics 6-hour tier keeps 90 days;
 * `LONG_HISTORY_RANGES`: a request history kept 60 days, such as Warden's).
 *
 * It is a group of toggle buttons (`aria-pressed`) inside `role="group"`, not a tablist: picking a range
 * changes what every chart shows, it does not switch between panels.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

/** Selectable windows, with the bucket width each one asks the server for. */
export const TIME_RANGES = [
  { value: 'hour', labelKey: 'range.hour', hours: 1, stepMs: 60_000, bucketMinutes: 1 },
  { value: 'day', labelKey: 'range.day', hours: 24, stepMs: 900_000, bucketMinutes: 15 },
  { value: 'week', labelKey: 'range.week', hours: 168, stepMs: 3_600_000, bucketMinutes: 60 },
  { value: 'month', labelKey: 'range.month', hours: 720, stepMs: 21_600_000, bucketMinutes: 360 },
  // Six-hour buckets: 240 for 60 days and 360 for 90, on the analytics tier that keeps 90 days.
  { value: 'sixtyDays', labelKey: 'range.sixtyDays', hours: 1440, stepMs: 21_600_000, bucketMinutes: 360 },
  { value: 'ninetyDays', labelKey: 'range.ninetyDays', hours: 2160, stepMs: 21_600_000, bucketMinutes: 360 },
];

/** The presets every picker offers, and the `range` values a PepperX node's analytics routes accept. */
export const BASE_RANGES = ['hour', 'day', 'week', 'month'];

/** Analytics: the node keeps hourly buckets for 35 days and 6-hour buckets for 90 days. */
export const ANALYTICS_RANGES = [...BASE_RANGES, 'ninetyDays'];

/** A request history kept 60 days (Warden's `RequestHistory.RetentionDays` in the Docker stack). */
export const LONG_HISTORY_RANGES = [...BASE_RANGES, 'sixtyDays'];

export function getTimeRange(value) {
  return TIME_RANGES.find((range) => range.value === value) ?? TIME_RANGES[1];
}

/** Start and end of a range, relative to now. */
export function rangeWindow(rangeId, now = Date.now()) {
  const range = getTimeRange(rangeId);
  return { from: new Date(now - range.hours * 3_600_000), to: new Date(now), range };
}

/**
 * @param {string|null} value The active range, or null when a custom window overrides it (no button
 *   is then pressed).
 */
export default function TimeRangeControl({ value, onChange, label, disabled = false, ranges = BASE_RANGES }) {
  const { t } = useTranslation();
  return (
    <div className="segmented" role="group" aria-label={label}>
      {TIME_RANGES.filter((option) => ranges.includes(option.value)).map((option) => (
        <button
          key={option.value}
          type="button"
          className={option.value === value ? 'is-active' : undefined}
          onClick={() => onChange?.(option.value)}
          aria-pressed={option.value === value}
          disabled={disabled}
        >
          {t(option.labelKey)}
        </button>
      ))}
    </div>
  );
}
