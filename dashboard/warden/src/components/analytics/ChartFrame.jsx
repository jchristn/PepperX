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

import React, { useContext, useId, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import DataTable from '@components/DataTable.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import { InfoIcon } from '@components/Icons.jsx';
import { LegendSwatch } from './chartKit.jsx';
import ShareMenu from './ShareMenu.jsx';
import { AnalyticsContext } from './AnalyticsContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { chartLayout, csvBlob, downloadBlob, exportFileName, renderPng, resolveColor, tableCsv } from '@utils/chartExport.js';

/**
 * The tabular data behind a frame, for CSV: its `table` prop, or else the first `DataTable` (or a
 * component with a static `csvTable(props, t)`, such as `ShareBars`) among its children.
 */
export function findTableSource(children, t) {
  let found = null;
  const visit = (node) => {
    if (found || node === null || node === undefined || typeof node === 'boolean') return;
    if (Array.isArray(node)) {
      node.forEach(visit);
      return;
    }
    if (!React.isValidElement(node)) return;
    if (node.type === DataTable) {
      found = { columns: node.props.columns, rows: node.props.items ?? [] };
      return;
    }
    if (typeof node.type?.csvTable === 'function') {
      found = node.type.csvTable(node.props, t);
      return;
    }
    visit(node.props?.children);
  };
  visit(children);
  return found;
}

/** The first solid background color from an element up through its ancestors (the theme's surface). */
function solidBackground(element) {
  for (let node = element; node && node.nodeType === 1; node = node.parentElement) {
    const color = window.getComputedStyle(node).backgroundColor;
    if (color && color !== 'transparent' && !/rgba\([^)]*,\s*0\)$/.test(color)) return color;
  }
  return '#ffffff';
}

/** Whether the children hold a chart component (one marked `isSvgChart`), for the PNG download. */
export function containsChart(children) {
  let found = false;
  const visit = (node) => {
    if (found || node === null || node === undefined || typeof node === 'boolean') return;
    if (Array.isArray(node)) {
      node.forEach(visit);
      return;
    }
    if (!React.isValidElement(node)) return;
    if (node.type?.isSvgChart) {
      found = true;
      return;
    }
    visit(node.props?.children);
  };
  visit(children);
  return found;
}

/** "Last day; Protocol: REST, Container: media", for a downloaded chart's caption. */
function useCaption(context) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!context) return '';
  const { params } = context;
  const range = params.from && params.to
    ? `${formatters.dateTimeShort(params.from)} - ${formatters.dateTimeShort(params.to)}`
    : t(`range.${params.range}`);
  const filters = [
    params.protocol ? `${t('analytics.filters.protocol')}: ${params.protocol.split(',').map((value) => t(`analytics.protocols.${value}`, { defaultValue: value })).join(', ')}` : null,
    params.operation ? `${t('analytics.filters.operation')}: ${params.operation}` : null,
    params.container ? `${t('analytics.filters.container')}: ${params.container}` : null,
    params.node ? `${t('analytics.filters.node')}: ${params.node}` : null,
  ].filter(Boolean);
  return filters.length ? `${range}; ${filters.join(', ')}` : range;
}

/**
 * The share menu's items for a chart: "Download CSV" when there is a table, "Download PNG" when there
 * is an SVG chart. `bodyRef` holds the chart SVGs (`svgSelector`), `frameRef` the element whose
 * background and text colors the PNG takes, so it matches the current theme.
 */
export function useChartExport({ title, exportName = null, legend = [], table = null, png = false, frameRef, bodyRef, svgSelector = 'svg.analytics-chart' }) {
  const { t } = useTranslation();
  const context = useContext(AnalyticsContext);
  const caption = useCaption(context);
  const titleText = typeof title === 'string' ? title : '';
  const fileName = (extension) => exportFileName({
    view: context?.tab ?? 'analytics',
    chart: exportName ?? titleText,
    range: context?.params?.from ? 'custom' : context?.params?.range ?? 'custom',
    extension,
  });
  const downloadCsv = () => {
    const text = tableCsv(table, (unit) => t(`analytics.units.${unit}`, { defaultValue: unit }));
    downloadBlob(csvBlob(text), fileName('csv'));
  };
  const downloadPng = async () => {
    const frame = frameRef.current;
    const body = bodyRef.current;
    if (!frame || !body) return;
    const titleElement = frame.querySelector('.chart-frame-title') ?? frame.closest('.card')?.querySelector('.card-title') ?? frame;
    try {
      const blob = await renderPng(chartLayout(body, window, svgSelector), {
        title: titleText,
        subtitle: caption,
        legend: legend.map((item) => ({ label: item.label, color: resolveColor(item.color, frame) })),
        background: solidBackground(frame),
        text: window.getComputedStyle(titleElement).color,
        muted: window.getComputedStyle(body).color,
        scale: window.devicePixelRatio || 1,
      });
      downloadBlob(blob, fileName('png'));
    } catch {
      // Nothing to report beyond the missing file; the chart on screen is unaffected.
    }
  };
  return [
    table ? { key: 'csv', label: t('analytics.share.csv'), onSelect: downloadCsv } : null,
    png ? { key: 'png', label: t('analytics.share.png'), onSelect: downloadPng } : null,
  ];
}

export function AnalyticsEmpty({ kind, message = null }) {
  const { t } = useTranslation();
  if (kind === 'disabled') {
    return (
      <EmptyState
        title={t('analytics.empty.disabledTitle')}
        message={t('analytics.empty.disabled')}
        action={<Link className="link-text" to="/node/settings#analytics-settings">{t('analytics.empty.openSettings')}</Link>}
      />
    );
  }
  if (kind === 'unavailable') {
    return <EmptyState title={t('analytics.empty.unavailableTitle')} message={t('analytics.empty.unavailable')} />;
  }
  if (kind === 'refused') {
    return <EmptyState title={t('analytics.empty.refusedTitle')} message={t('analytics.empty.refused')} />;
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
  note = null,
  exportName = null,
  className = '',
  children,
}) {
  const { t } = useTranslation();
  const [showTable, setShowTable] = useState(false);
  const tableId = useId();
  const titleId = useId();
  const frameRef = useRef(null);
  const bodyRef = useRef(null);

  // Whether the frame draws an SVG chart, so the PNG item appears only where there is something to draw.
  const hasChart = containsChart(children);

  let body;
  if (notApplicable) body = <AnalyticsEmpty kind="notApplicable" message={notApplicableMessage} />;
  else if (state.unavailable) body = <AnalyticsEmpty kind="unavailable" />;
  else if (state.refused) body = <AnalyticsEmpty kind="refused" />;
  else if (state.loading) body = <LoadingState />;
  else if (state.error) body = <ErrorBanner error={state.error} onRetry={state.onRetry} />;
  else if (state.disabled) body = <AnalyticsEmpty kind="disabled" />;
  else if (state.empty) body = <AnalyticsEmpty kind="empty" message={emptyMessage} />;
  else body = children;

  const showData = !notApplicable && !state.unavailable && !state.refused && !state.loading && !state.error && !state.empty && !state.disabled;

  const tableSource = showData ? table ?? findTableSource(children, t) : null;
  const shareItems = useChartExport({
    title,
    exportName,
    legend,
    table: tableSource,
    png: showData && hasChart,
    frameRef,
    bodyRef,
  });

  return (
    <figure ref={frameRef} className={`card chart-frame${className ? ` ${className}` : ''}`} aria-labelledby={titleId}>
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
          <ShareMenu items={shareItems} />
        </div>
      </div>

      {showData && state.partial ? <PartialNote /> : null}
      {note && !notApplicable && !state.unavailable ? (
        <p className="analytics-note" role="note">
          <InfoIcon size={14} /> {note}
        </p>
      ) : null}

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

      <div ref={bodyRef} className="chart-frame-body">{body}</div>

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
