/**
 * The last hour / day / week / month control, shared by Home's activity chart and the Analytics
 * toolbar.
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
];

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
export default function TimeRangeControl({ value, onChange, label, disabled = false }) {
  const { t } = useTranslation();
  return (
    <div className="segmented" role="group" aria-label={label}>
      {TIME_RANGES.map((option) => (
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
