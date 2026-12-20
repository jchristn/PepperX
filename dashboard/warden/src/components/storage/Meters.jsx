/** Bars, badges, and dates that the Cluster and Storage pages share. */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import { FILL_DANGER, FILL_WARNING, TONES, jobState, jobStateText, wireText } from '@utils/storage.js';
import { MISSING_VALUE } from '../../i18n/formatters.js';

const HINTS = { nodeState: 'nodeStateHint', volumeHealth: 'volumeHealthHint' };

/** A state of the API as a badge. One that this dashboard does not know shows itself, in a neutral tone. */
export function StateBadge({ group, value }) {
  const { t } = useTranslation();
  if (!value) return null;
  const hint = HINTS[group] ? t(`storage.${HINTS[group]}.${value}`, { defaultValue: String(value) }) : '';
  const prefix = { jobState: 'storage.jobs.state', planState: 'storage.rebalance.state', moveState: 'storage.rebalance.moveState' }[group];
  return (
    <Badge tone={TONES[group]?.[value] ?? 'neutral'} title={hint || undefined}>
      {wireText(t, prefix ?? `storage.${group}`, value)}
    </Badge>
  );
}

export function JobStateBadge({ job }) {
  const { t } = useTranslation();
  return <Badge tone={TONES.jobState[jobState(job)] ?? 'neutral'}>{jobStateText(t, job)}</Badge>;
}

/** How full something is: a bar with its percentage, which warns from 85% and alarms from 95%. `percent` is 0 to 100. */
export function FillMeter({ name, percent, wide = false }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (percent === null || percent === undefined) return <span className="muted">{MISSING_VALUE}</span>;
  const tone = percent >= FILL_DANGER ? ' is-danger' : percent >= FILL_WARNING ? ' is-warning' : '';
  const text = formatters.percent(percent / 100, percent > 0 && percent < 10 ? 1 : 0);
  const isNearlyFull = percent >= FILL_WARNING;
  return (
    <span className={`meter${wide ? ' is-wide' : ''}`}>
      <span
        className={`meter-track${tone}`}
        role="meter"
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={Math.round(percent)}
        aria-label={t('cluster.fillLabel', { name, percent: text })}
      >
        <span style={{ width: `${Math.min(100, Math.max(0, percent))}%` }} />
      </span>
      <span className="meter-value">{text}</span>
      {isNearlyFull ? <span className="visually-hidden">{t('cluster.nearlyFull')}</span> : null}
    </span>
  );
}

/** How far some work is. `percent` is 0 to 100. */
export function WorkMeter({ name, percent = 0, isRunning = false, wide = false }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  // Rounded down, so that nothing reads 100% while a part is left.
  const shown = formatters.percent(Math.floor(percent) / 100, 0);
  return (
    <span className={`meter${wide ? ' is-wide' : ''}`}>
      <span
        className={`meter-track is-work${isRunning ? ' is-running' : ''}`}
        role="progressbar"
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={Math.floor(percent)}
        aria-label={t('storage.progressLabel', { name, percent: shown })}
      >
        <span style={{ width: `${Math.min(100, Math.max(0, percent))}%` }} />
      </span>
      <span className="meter-value">{shown}</span>
    </span>
  );
}

/** A date as "3 minutes ago", with the full date on hover. */
export function When({ value, missing = MISSING_VALUE }) {
  const formatters = useFormatters();
  if (!value) return <span className="muted">{missing}</span>;
  return <time dateTime={value} title={formatters.dateTime(value)}>{formatters.relative(value)}</time>;
}
