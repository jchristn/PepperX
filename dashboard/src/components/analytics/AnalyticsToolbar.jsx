/**
 * The Analytics toolbar, one wrapping row: the view selector, the shared range control, the custom
 * window chip, the TTFB/Total switch on the Latency view, the filters filled from `/catalog`, auto
 * refresh, and a refresh button. Below it, every filter that is set shows as a removable chip, with
 * "Clear filters". It sits above the panel, outside every chart, and every chart on the view reads
 * from it; all of it lives in the URL.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import AutoRefresh from '@components/AutoRefresh.jsx';
import TimeRangeControl, { ANALYTICS_RANGES } from '@components/TimeRangeControl.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { PROTOCOLS } from '@utils/analytics.js';

function FilterSelect({ id, label, value, options, onChange, anyLabel, disabled = false, title = undefined }) {
  const known = options.some((option) => option.value === value);
  return (
    <label className={`analytics-filter${value ? ' is-set' : ''}`} htmlFor={id} title={title}>
      <span className="analytics-filter-label" id={`${id}-label`}>
        {label}
      </span>
      <select id={id} aria-labelledby={`${id}-label`} value={value} onChange={(event) => onChange(event.target.value)} disabled={disabled}>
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

/**
 * Catalog nodes as select options: `{ Id, Name, Live }` (contract clarification 17); the filter value
 * is the id, the label the name, with a marker for a node that is not live.
 */
export function nodeOptions(catalog, t) {
  return (catalog?.Nodes ?? [])
    .map((entry) => (typeof entry === 'string' ? { Id: entry, Name: entry, Live: true } : entry))
    .filter((entry) => entry?.Id)
    .map((entry) => ({
      value: entry.Id,
      label: entry.Live === false ? t('analytics.filters.nodeNotLive', { name: entry.Name || entry.Id }) : entry.Name || entry.Id,
    }));
}

/** Catalog containers (`{ Id, Name }`, clarification 7) by name, which is what the filter takes. */
function containerNames(catalog) {
  return (catalog?.Containers ?? [])
    .map((entry) => (typeof entry === 'string' ? entry : entry?.Name ?? null))
    .filter(Boolean);
}

export default function AnalyticsToolbar({
  view = null,
  tab,
  params,
  catalog,
  mode,
  busy,
  onRange,
  onClearWindow,
  onFilter,
  onClearFilters = null,
  onRefresh,
}) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const restOnly = tab === 'requests';
  const restOnlyTitle = restOnly ? t('analytics.filters.restOnly') : undefined;

  const protocols = (catalog?.Protocols?.length ? catalog.Protocols.filter((value) => typeof value === 'string' && value !== 'All') : PROTOCOLS).map((value) => ({
    value,
    label: t(`analytics.protocols.${value}`, { defaultValue: value }),
  }));
  const operations = (catalog?.Operations ?? [])
    .filter((entry) => !params.protocol || params.protocol.split(',').includes(entry.Protocol))
    .map((entry) => ({ value: entry.Operation, label: params.protocol ? entry.Operation : `${entry.Operation} (${t(`analytics.protocols.${entry.Protocol}`, { defaultValue: entry.Protocol })})` }))
    .filter((entry, index, all) => all.findIndex((other) => other.value === entry.value) === index);
  const containers = containerNames(catalog).map((value) => ({ value, label: value }));
  const nodes = nodeOptions(catalog, t);

  // The filters that are set, as chips. On the request history view they do not apply (REST only).
  const chips = restOnly
    ? []
    : [
      ['protocol', params.protocol ? params.protocol.split(',').map((value) => t(`analytics.protocols.${value}`, { defaultValue: value })).join(', ') : ''],
      ['operation', params.operation],
      ['container', params.container],
      ['node', mode === 'Durable' && params.node ? nodes.find((option) => option.value === params.node)?.label ?? params.node : ''],
    ].filter(([, value]) => value);

  return (
    <div className="analytics-toolbar" role="toolbar" aria-label={t('analytics.filters.toolbar')}>
      <div className="analytics-toolbar-row">
        {view}
        <TimeRangeControl
          value={params.from ? null : params.range}
          onChange={onRange}
          label={t('analytics.filters.range')}
          ranges={ANALYTICS_RANGES}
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
      {chips.length ? (
        <div className="analytics-toolbar-row analytics-chips" aria-label={t('analytics.filters.active')} role="group">
          {chips.map(([name, value]) => (
            <span key={name} className="chip analytics-filter-chip">
              <span>
                {t(`analytics.filters.${name}`)}: {value}
              </span>
              <button
                type="button"
                onClick={() => onFilter(name, '')}
                aria-label={t('analytics.filters.remove', { name: t(`analytics.filters.${name}`), value })}
                title={t('analytics.filters.remove', { name: t(`analytics.filters.${name}`), value })}
              >
                ×
              </button>
            </span>
          ))}
          {chips.length > 1 && onClearFilters ? (
            <button type="button" className="button-secondary button-small" onClick={onClearFilters}>
              {t('analytics.filters.clearAll')}
            </button>
          ) : null}
        </div>
      ) : null}
    </div>
  );
}
