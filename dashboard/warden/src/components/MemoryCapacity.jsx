/**
 * Memory-mode capacity (M16-04): the limit and usage, memory per container, the type distribution,
 * and the largest keys. Disk and database figures do not apply to a node that keeps everything in
 * memory, so the Capacity view shows this in their place.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { VALUE_TYPES, hitRate } from '@utils/valueTypes.js';
import { Card, Metric } from './PageHeader.jsx';
import { LoadingState } from './EmptyState.jsx';
import { MemoryGauge, TopKeysTable, TypeDistribution, useValueTypeLabel } from './DataTypePanels.jsx';
import { MISSING_VALUE } from '../i18n/formatters.js';

export default function MemoryCapacity({ memory, stats, topKeys, topKeysLoading, topFilter, onTopFilterChange }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();

  if (!memory) return <LoadingState />;

  const containers = [...(memory.Containers ?? [])].sort((a, b) => b.AccountedBytes - a.AccountedBytes);
  const largest = containers[0]?.AccountedBytes ?? 0;
  const rate = hitRate(memory.KeyspaceHits, memory.KeyspaceMisses);

  return (
    <>
      <div className="metric-grid">
        <Metric
          label={t('home.memoryUsed')}
          value={formatters.bytes(memory.UsedBytes)}
          note={t('capacity.rss', { value: formatters.bytes(memory.UsedMemoryRssBytes) })}
        />
        <Metric
          label={t('capacity.memoryLimit')}
          value={memory.MaxMemoryBytes > 0 ? formatters.bytes(memory.MaxMemoryBytes) : t('memory.noLimit')}
          note={memory.EvictionPolicy}
        />
        <Metric
          label={t('capacity.keys')}
          value={formatters.number(memory.Keys)}
          note={t('capacity.expiringKeys', { count: memory.ExpiringKeys })}
        />
        <Metric
          label={t('memory.hitRate')}
          value={rate === null ? MISSING_VALUE : formatters.percent(rate)}
          note={t('capacity.evictedExpired', { evicted: memory.EvictedKeys, expired: memory.ExpiredKeys })}
          tone={memory.OomRejections > 0 ? 'warning' : null}
        />
      </div>

      <Card title={t('home.memory')} help={t('capacity.memoryHelp')}>
        <div className="card-padded">
          <MemoryGauge usedBytes={memory.UsedBytes} maxBytes={memory.MaxMemoryBytes} />
          <dl className="detail-grid is-compact memory-facts">
            <dt>{t('capacity.oomRejections')}</dt>
            <dd>{formatters.number(memory.OomRejections)}</dd>
            <dt>{t('capacity.evictedBytes')}</dt>
            <dd>{formatters.bytes(memory.EvictedBytes)}</dd>
            <dt>{t('capacity.expiredFields')}</dt>
            <dd>{formatters.number(memory.ExpiredFields)}</dd>
            <dt>{t('capacity.historyRing')}</dt>
            <dd>
              {t('capacity.historyRingValue', {
                used: formatters.number(memory.RequestHistoryEntries),
                capacity: formatters.number(memory.RequestHistoryCapacity),
              })}
            </dd>
          </dl>
        </div>
      </Card>

      <div className="split-grid">
        <Card title={t('capacity.memoryByContainer')}>
          {containers.length === 0 ? (
            <p className="muted card-padded">{t('containers.empty')}</p>
          ) : (
            <ul className="usage-list">
              {containers.map((entry) => (
                <li key={entry.Name}>
                  <div className="usage-row">
                    <span className="usage-name">{entry.Name}</span>
                    <span className="usage-value">
                      {formatters.bytes(entry.AccountedBytes)}
                      <span className="muted"> · {t('memory.keysCount', { count: entry.Keys })}</span>
                    </span>
                  </div>
                  <div className="usage-bar">
                    <span style={{ width: `${largest > 0 ? (entry.AccountedBytes / largest) * 100 : 0}%` }} />
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Card>

        <Card title={t('capacity.typeDistribution')}>
          <TypeDistribution bytesByType={memory.BytesByType} keysByType={memory.KeysByType} />
        </Card>
      </div>

      <Card title={t('capacity.topKeys')} help={t('capacity.topKeysHelp')}>
        <div className="inline-filters">
          <label htmlFor="top-container">
            <span>{t('search.container')}</span>
            <select
              id="top-container"
              value={topFilter.container}
              onChange={(event) => onTopFilterChange({ ...topFilter, container: event.target.value })}
            >
              <option value="">{t('capacity.allContainers')}</option>
              {(stats?.Containers ?? []).map((entry) => (
                <option key={entry.Id} value={entry.Name}>
                  {entry.Name}
                </option>
              ))}
            </select>
          </label>
          <label htmlFor="top-type">
            <span>{t('objects.valueType')}</span>
            <select
              id="top-type"
              value={topFilter.valueType}
              onChange={(event) => onTopFilterChange({ ...topFilter, valueType: event.target.value })}
            >
              <option value="">{t('valueTypes.all')}</option>
              {VALUE_TYPES.map((type) => (
                <option key={type} value={type}>
                  {typeLabel(type)}
                </option>
              ))}
            </select>
          </label>
          <label htmlFor="top-count">
            <span>{t('capacity.topCount')}</span>
            <select
              id="top-count"
              value={topFilter.count}
              onChange={(event) => onTopFilterChange({ ...topFilter, count: Number(event.target.value) })}
            >
              {[10, 20, 50, 100].map((count) => (
                <option key={count} value={count}>
                  {count}
                </option>
              ))}
            </select>
          </label>
          {topKeys ? <span className="muted">{t('capacity.keysScanned', { count: topKeys.KeysScanned })}</span> : null}
        </div>
        <TopKeysTable keys={topKeys?.Keys} loading={topKeysLoading && !topKeys} />
      </Card>
    </>
  );
}
