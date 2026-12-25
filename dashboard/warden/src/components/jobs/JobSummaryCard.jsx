/**
 * Jobs at a glance: pending and failed jobs and the lag in total, then the same per kind with the units each kind
 * gets through per second. A kind's name filters the list below to it.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import { CardFailed } from '@components/storage/StoragePage.jsx';
import { wireText } from '@utils/storage.js';
import { MS_PER_SECOND, summaryTotals } from '@utils/jobs.js';

/** Row ID of the totals row, which no kind can have. */
const TOTAL = ' total';

export default function JobSummaryCard({ summary, error = null, onRetry, onKind }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const lag = (seconds) => (seconds > 0 ? formatters.approximate(seconds * MS_PER_SECOND) : t('jobs.summary.noLag'));
  const rate = (value) => formatters.number(value ?? 0, { maximumFractionDigits: 1 });

  if (error) {
    return (
      <Card title={t('jobs.summary.title')}>
        <CardFailed onRetry={onRetry} />
      </Card>
    );
  }
  if (!summary) return null;
  const totals = summaryTotals(summary);
  const kinds = summary.Kinds ?? [];
  const rows = kinds.length > 0 ? [...kinds, { ...totals, Kind: TOTAL }] : [];
  const isTotal = (row) => row.Kind === TOTAL;
  const strong = (row, text) => (isTotal(row) ? <strong>{text}</strong> : text);

  return (
    <Card title={t('jobs.summary.title')}>
      <div className="metric-grid card-padded">
        <Metric label={t('jobs.summary.pending')} value={formatters.number(summary.Pending ?? 0)} note={t('jobs.summary.pendingNote')} tone={summary.Pending > 0 ? 'warning' : null} />
        <Metric
          label={t('jobs.summary.failed')}
          value={formatters.number(summary.Failed ?? 0)}
          note={summary.Failed > 0 ? t('jobs.summary.failedNote') : null}
          tone={summary.Failed > 0 ? 'danger' : null}
        />
        <Metric label={t('jobs.summary.lag')} value={lag(summary.LagSeconds ?? 0)} note={t('jobs.summary.lagNote')} />
      </div>
      <DataTable
        attached
        columnsKey="jobs.summary"
        items={rows}
        rowId={(row) => row.Kind}
        emptyMessage={t('jobs.summary.empty')}
        columns={[
          {
            key: 'kind',
            label: t('jobs.list.kind'),
            required: true,
            render: (row) =>
              isTotal(row) ? (
                <strong>{t('jobs.summary.total')}</strong>
              ) : (
                <button type="button" className="link-button" onClick={() => onKind(row.Kind)}>
                  {wireText(t, 'jobs.kind', row.Kind)}
                </button>
              ),
          },
          { key: 'queued', label: t('jobs.summary.queued'), align: 'right', render: (row) => strong(row, formatters.number(row.Queued ?? 0)) },
          { key: 'running', label: t('jobs.summary.running'), align: 'right', render: (row) => strong(row, formatters.number(row.Running ?? 0)) },
          {
            key: 'failed',
            label: t('jobs.summary.failed'),
            align: 'right',
            render: (row) => <span className={row.Failed > 0 ? 'text-danger' : undefined}>{strong(row, formatters.number(row.Failed ?? 0))}</span>,
          },
          { key: 'lag', label: t('jobs.summary.lag'), align: 'right', render: (row) => strong(row, lag(row.LagSeconds ?? 0)) },
          { key: 'rate', label: t('jobs.summary.unitsPerSecond'), align: 'right', render: (row) => strong(row, rate(row.UnitsPerSecond)) },
        ]}
      />
    </Card>
  );
}
