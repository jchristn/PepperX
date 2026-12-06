/**
 * The frame every Analytics chart sits in: a `<figure>` with a title, a legend, the chart, and a
 * `<figcaption>` holding a summary sentence built from the data; the loading, error, and empty states;
 * and a "Show data table" toggle that renders the same points in a `DataTable`, so color never carries
 * meaning alone and every value is reachable without the chart.
 *
 * Empty states tell apart: analytics disabled (link to Settings), no requests in this window, part of
 * the window older than retention (`Partial`), not applicable in this mode, and a node without the
 * analytics routes. Gaps (`SampleCount: 0`) are drawn by the charts themselves.
 */

import React, { useId, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import DataTable from '@components/DataTable.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import { InfoIcon } from '@components/Icons.jsx';
import { LegendSwatch } from './chartKit.jsx';

export function AnalyticsEmpty({ kind, message = null }) {
  const { t } = useTranslation();
  if (kind === 'disabled') {
    return (
      <EmptyState
        title={t('analytics.empty.disabledTitle')}
        message={t('analytics.empty.disabled')}
        action={<Link className="link-text" to="/settings#analytics-settings">{t('analytics.empty.openSettings')}</Link>}
      />
    );
  }
  if (kind === 'unavailable') {
    return <EmptyState title={t('analytics.empty.unavailableTitle')} message={t('analytics.empty.unavailable')} />;
  }
  if (kind === 'notApplicable') {
    return <EmptyState title={t('analytics.empty.notApplicableTitle')} message={message ?? t('analytics.empty.notApplicable')} />;
  }
  return <EmptyState title={t('analytics.empty.noDataTitle')} message={message ?? t('analytics.empty.noData')} />;
}

/** The note shown above a chart whose window is only partly covered. */
export function PartialNote() {
  const { t } = useTranslation();
  return (
    <p className="analytics-note" role="note">
      <InfoIcon size={14} /> {t('analytics.empty.partial')}
    </p>
  );
}

export default function ChartFrame({
  title,
  help = null,
  legend = [],
  summary = '',
  state = {},
  table = null,
  actions = null,
  emptyMessage = null,
  notApplicable = false,
  notApplicableMessage = null,
  className = '',
  children,
}) {
  const { t } = useTranslation();
  const [showTable, setShowTable] = useState(false);
  const tableId = useId();
  const titleId = useId();

  let body;
  if (notApplicable) body = <AnalyticsEmpty kind="notApplicable" message={notApplicableMessage} />;
  else if (state.unavailable) body = <AnalyticsEmpty kind="unavailable" />;
  else if (state.loading) body = <LoadingState />;
  else if (state.error) body = <ErrorBanner error={state.error} onRetry={state.onRetry} />;
  else if (state.disabled) body = <AnalyticsEmpty kind="disabled" />;
  else if (state.empty) body = <AnalyticsEmpty kind="empty" message={emptyMessage} />;
  else body = children;

  const showData = !notApplicable && !state.unavailable && !state.loading && !state.error && !state.empty && !state.disabled;

  return (
    <figure className={`card chart-frame${className ? ` ${className}` : ''}`} aria-labelledby={titleId}>
      <div className="chart-frame-header">
        <div>
          <h3 className="chart-frame-title" id={titleId}>
            {title}
          </h3>
          {help ? <p className="card-help">{help}</p> : null}
        </div>
        <div className="chart-frame-actions">
          {actions}
          {table && showData ? (
            <button
              type="button"
              className="button-secondary button-small"
              aria-expanded={showTable}
              aria-controls={tableId}
              onClick={() => setShowTable((value) => !value)}
            >
              {showTable ? t('analytics.chart.hideTable') : t('analytics.chart.showTable')}
            </button>
          ) : null}
        </div>
      </div>

      {showData && state.partial ? <PartialNote /> : null}

      {showData && legend.length > 0 ? (
        <ul className="chart-legend" aria-label={t('analytics.chart.legend')}>
          {legend.map((item) => (
            <li key={item.key} className="legend-item">
              <LegendSwatch color={item.color} dash={item.dash} area={item.area} />
              {item.label}
            </li>
          ))}
        </ul>
      ) : null}

      <div className="chart-frame-body">{body}</div>

      {showData && summary ? <figcaption className="chart-frame-caption">{summary}</figcaption> : null}

      {table && showData && showTable ? (
        <div id={tableId} className="chart-frame-table">
          <DataTable
            columns={table.columns}
            items={table.rows}
            rowId={table.rowId ?? ((item) => item.id)}
            emptyMessage={t('analytics.empty.noData')}
            attached
          />
        </div>
      ) : null}
    </figure>
  );
}
