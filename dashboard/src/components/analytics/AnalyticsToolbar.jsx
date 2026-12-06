/**
 * The Analytics toolbar: the shared range control, the custom window chip, the filters filled from
 * `/catalog`, the TTFB/Total switch on the Latency tab, auto refresh, and a refresh button. It sits
 * between the tab list and the panel, outside every chart, and every chart on the tab reads from it.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import AutoRefresh from '@components/AutoRefresh.jsx';
import TimeRangeControl from '@components/TimeRangeControl.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { PROTOCOLS } from '@utils/analytics.js';

function FilterSelect({ id, label, value, options, onChange, anyLabel, disabled = false, title = undefined }) {
  const known = options.some((option) => option.value === value);
  return (
    <label className="analytics-filter" htmlFor={id} title={title}>
      <span className="analytics-filter-label">{label}</span>
      <select id={id} value={value} onChange={(event) => onChange(event.target.value)} disabled={disabled}>
        <option value="">{anyLabel}</option>
        {value && !known ? <option value={value}>{value}</option> : null}
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </label>
  );
}

/** Names from a catalog list that may hold strings or objects (`{ Name }`, `{ NodeId }`). */
function names(list, field) {
  return (list ?? [])
    .map((entry) => (typeof entry === 'string' ? entry : entry?.[field] ?? entry?.Name ?? null))
    .filter(Boolean);
}

export default function AnalyticsToolbar({
  tab,
  params,
  catalog,
  mode,
  busy,
  onRange,
  onClearWindow,
  onFilter,
  onRefresh,
}) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const restOnly = tab === 'requests';
  const restOnlyTitle = restOnly ? t('analytics.filters.restOnly') : undefined;

  const protocols = (catalog?.Protocols?.length ? names(catalog.Protocols, 'Protocol') : PROTOCOLS).map((value) => ({
    value,
    label: t(`analytics.protocols.${value}`, { defaultValue: value }),
  }));
  const operations = (catalog?.Operations ?? [])
    .filter((entry) => !params.protocol || params.protocol.split(',').includes(entry.Protocol))
    .map((entry) => ({ value: entry.Operation, label: params.protocol ? entry.Operation : `${entry.Operation} (${t(`analytics.protocols.${entry.Protocol}`, { defaultValue: entry.Protocol })})` }))
    .filter((entry, index, all) => all.findIndex((other) => other.value === entry.value) === index);
  const containers = names(catalog?.Containers, 'ContainerName').map((value) => ({ value, label: value }));
  const nodes = names(catalog?.Nodes, 'NodeId').map((value) => ({ value, label: value }));

  return (
    <div className="analytics-toolbar" role="toolbar" aria-label={t('analytics.filters.toolbar')}>
      <div className="analytics-toolbar-row">
        <TimeRangeControl
          value={params.from ? null : params.range}
          onChange={onRange}
          label={t('analytics.filters.range')}
        />
        {params.from && params.to ? (
          <span className="chip analytics-window-chip">
            <span>
              {t('analytics.filters.window', {
                from: formatters.dateTimeShort(params.from),
                to: formatters.dateTimeShort(params.to),
              })}
            </span>
            <button type="button" onClick={onClearWindow} aria-label={t('analytics.filters.clearWindow')} title={t('analytics.filters.clearWindow')}>
              ×
            </button>
          </span>
        ) : null}
        {tab === 'latency' ? (
          <div className="segmented" role="group" aria-label={t('analytics.filters.latency')}>
            {['ttfb', 'total'].map((measure) => (
              <button
                key={measure}
                type="button"
                className={params.latency === measure ? 'is-active' : undefined}
                aria-pressed={params.latency === measure}
                onClick={() => onFilter('latency', measure)}
                title={t(`analytics.metrics.${measure}Hint`)}
              >
                {t(`analytics.metrics.${measure}`)}
              </button>
            ))}
          </div>
        ) : null}
        <span className="analytics-toolbar-spacer" />
        <AutoRefresh onRefresh={onRefresh} storageKey="analytics" busy={busy} />
        <button
          type="button"
          className="button-icon"
          onClick={onRefresh}
          disabled={busy}
          title={t('common.refresh')}
          aria-label={t('common.refresh')}
        >
          <RefreshIcon size={16} />
        </button>
      </div>
      <div className="analytics-toolbar-row analytics-filters">
        <FilterSelect
          id="analytics-protocol"
          label={t('analytics.filters.protocol')}
          value={restOnly ? '' : params.protocol}
          options={protocols}
          onChange={(value) => onFilter('protocol', value)}
          anyLabel={t('analytics.filters.anyProtocol')}
          disabled={restOnly}
          title={restOnlyTitle}
        />
        <FilterSelect
          id="analytics-operation"
          label={t('analytics.filters.operation')}
          value={restOnly ? '' : params.operation}
          options={operations}
          onChange={(value) => onFilter('operation', value)}
          anyLabel={t('analytics.filters.anyOperation')}
          disabled={restOnly}
          title={restOnlyTitle}
        />
        <FilterSelect
          id="analytics-container"
          label={t('analytics.filters.container')}
          value={restOnly ? '' : params.container}
          options={containers}
          onChange={(value) => onFilter('container', value)}
          anyLabel={t('analytics.filters.anyContainer')}
          disabled={restOnly}
          title={restOnlyTitle}
        />
        {mode === 'Durable' ? (
          <FilterSelect
            id="analytics-node"
            label={t('analytics.filters.node')}
            value={restOnly ? '' : params.node}
            options={nodes}
            onChange={(value) => onFilter('node', value)}
            anyLabel={t('analytics.filters.anyNode')}
            disabled={restOnly}
            title={restOnlyTitle}
          />
        ) : null}
      </div>
    </div>
  );
}
