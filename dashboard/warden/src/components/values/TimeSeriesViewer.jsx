/**
 * Time series (M16-05): a chart of the samples with a range picker and an aggregation picker, the
 * labels, and the compaction rules. With no aggregation the chart shows the page of samples the
 * envelope carries; picking a range or an aggregation asks the server with TS.RANGE.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import DataTable from '../DataTable.jsx';
import KeyLabel from '../KeyLabel.jsx';
import LineChart from './LineChart.jsx';
import { MISSING_VALUE } from '../../i18n/formatters.js';

/** Every TS.RANGE aggregator of the pinned Redis (8.12.1). */
export const TS_AGGREGATORS = ['avg', 'sum', 'min', 'max', 'range', 'count', 'countNaN', 'countAll', 'first', 'last', 'std.p', 'std.s', 'var.p', 'var.s', 'twa'];

/** Build the TS.RANGE arguments for the picker state (pure, for testing). */
export function tsRangeArguments({ from, to, aggregation, bucketMs }) {
  const args = [from === '' || from === null || from === undefined ? '-' : String(from), to === '' || to === null || to === undefined ? '+' : String(to)];
  if (aggregation) args.push('AGGREGATION', aggregation, Math.max(1, Number(bucketMs) || 1));
  return args;
}

/** Turn a datetime-local input into milliseconds since the epoch, or '' when empty. */
function inputToMs(value) {
  if (!value) return '';
  const time = new Date(value).getTime();
  return Number.isFinite(time) ? time : '';
}

/**
 * A rule's destination as text (null when the server sent `DestinationKey: null` with
 * `DestinationKeyBase64` for a binary key, M24.6).
 */
function ruleDestination(rule) {
  if (rule.DestinationKeyBase64) return null;
  return rule.DestinationKey ?? rule.Destination ?? rule[0] ?? null;
}

export default function TimeSeriesViewer({ envelope, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();

  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [aggregation, setAggregation] = useState('');
  const [bucketMs, setBucketMs] = useState('60000');
  const [samples, setSamples] = useState(null);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);

  const shown = samples ?? envelope.Value ?? [];
  const points = shown.map(([timestamp, value]) => ({ x: Number(timestamp), y: Number(value) }));

  const apply = async () => {
    setBusy(true);
    setError(null);
    try {
      const args = tsRangeArguments({ from: inputToMs(from), to: inputToMs(to), aggregation, bucketMs });
      setSamples((await client.command(container, objectKey, 'TS.RANGE', args))?.Reply ?? []);
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  const labels = Object.entries(envelope.Labels ?? {});
  const rules = envelope.Rules ?? [];

  return (
    <>
      <dl className="detail-grid is-compact">
        <dt>{t('viewer.retention')}</dt>
        <dd>{envelope.Retention ? formatters.duration(envelope.Retention) : t('viewer.retentionNone')}</dd>
        <dt>{t('viewer.duplicatePolicy')}</dt>
        <dd>{envelope.DuplicatePolicy ?? t('viewer.defaultPolicy')}</dd>
        <dt>{t('viewer.labels')}</dt>
        <dd>
          {labels.length ? (
            <span className="chip-list">
              {labels.map(([name, value]) => (
                <span className="chip is-static" key={name}>
                  {name}={value}
                </span>
              ))}
            </span>
          ) : (
            t('common.none')
          )}
        </dd>
        {typeof envelope.SourceKey === 'string' || envelope.SourceKeyBase64 ? (
          <>
            <dt>{t('viewer.sourceKey')}</dt>
            <dd>
              <KeyLabel value={envelope.SourceKey ?? null} keyBase64={envelope.SourceKeyBase64 ?? null} />
            </dd>
          </>
        ) : null}
      </dl>

      <div className="viewer-subbar ts-controls">
        <label htmlFor="ts-from">
          <span>{t('viewer.from')}</span>
          <input id="ts-from" type="datetime-local" step="1" value={from} onChange={(event) => setFrom(event.target.value)} />
        </label>
        <label htmlFor="ts-to">
          <span>{t('viewer.to')}</span>
          <input id="ts-to" type="datetime-local" step="1" value={to} onChange={(event) => setTo(event.target.value)} />
        </label>
        <label htmlFor="ts-aggregation">
          <span>{t('viewer.aggregation')}</span>
          <select id="ts-aggregation" value={aggregation} onChange={(event) => setAggregation(event.target.value)}>
            <option value="">{t('viewer.aggregationNone')}</option>
            {TS_AGGREGATORS.map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </select>
        </label>
        {aggregation ? (
          <label htmlFor="ts-bucket">
            <span>{t('viewer.bucketMs')}</span>
            <input id="ts-bucket" type="number" min="1" value={bucketMs} onChange={(event) => setBucketMs(event.target.value)} />
          </label>
        ) : null}
        <button type="button" className="button-primary" onClick={() => void apply()} disabled={busy}>
          {t('common.apply')}
        </button>
        {samples ? (
          <button type="button" className="button-secondary" onClick={() => setSamples(null)}>
            {t('common.clear')}
          </button>
        ) : null}
      </div>
      {error ? <p className="field-error">{error}</p> : null}

      <LineChart
        points={points}
        label={t('valueTypes.TimeSeries')}
        formatX={(value) => formatters.dateTimeShort(value)}
        formatY={(value) => formatters.score(Number(value.toPrecision(6)))}
        emptyMessage={t('viewer.noSamples')}
      />

      <h3 className="detail-heading">{t('viewer.rules')}</h3>
      <DataTable
        columns={[
          { key: 'DestinationKey', label: t('viewer.destination'), render: (rule) => (
            <code>
              <KeyLabel value={ruleDestination(rule)} keyBase64={rule.DestinationKeyBase64 ?? null} className="" />
            </code>
          ) },
          { key: 'Aggregation', label: t('viewer.aggregation'), render: (rule) => rule.Aggregation ?? rule.Aggregator ?? rule[2] ?? MISSING_VALUE },
          {
            key: 'BucketDuration',
            label: t('viewer.bucketMs'),
            align: 'right',
            render: (rule) => formatters.number(rule.BucketDurationMs ?? rule.BucketDuration ?? rule[1] ?? null),
          },
        ]}
        items={rules}
        rowId={(rule) => (rule.DestinationKeyBase64 ? `b:${rule.DestinationKeyBase64}` : `t:${ruleDestination(rule)}`)}
        emptyMessage={t('viewer.noRules')}
      />

      <h3 className="detail-heading">{t('viewer.samples')}</h3>
      <DataTable
        columns={[
          { key: 'x', label: t('viewer.timestamp'), render: (row) => <span title={String(row.x)}>{formatters.dateTime(row.x)}</span> },
          { key: 'y', label: t('viewer.value'), align: 'right', render: (row) => <span className="mono">{formatters.score(row.y)}</span> },
        ]}
        items={points}
        rowId={(row) => String(row.x)}
        emptyMessage={t('viewer.noSamples')}
      />
    </>
  );
}
