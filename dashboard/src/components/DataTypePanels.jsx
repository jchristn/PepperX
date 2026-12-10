/**
 * Panels shared by Home and Capacity for the v0.2.0 data types: the memory gauge, per-type key
 * counts, the type distribution bars, and the largest-keys table.
 *
 * They take already-fetched data as props so the two views decide when to load and how to degrade.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { VALUE_TYPES, memoryLevel } from '@utils/valueTypes.js';
import DataTable from './DataTable.jsx';
import KeyLabel from './KeyLabel.jsx';
import { keyId, keyQuery, objectKeyOf } from '@utils/keys.js';

/** The translated name of a value type (falls back to the server's name for a type this build does not know). */
export function useValueTypeLabel() {
  const { t } = useTranslation();
  return (type) => t(`valueTypes.${type}`, { defaultValue: type });
}

/**
 * Used-versus-limit bar with the 50%, 80%, and 95% thresholds marked. The level is also written as text
 * so color is never the only signal.
 */
export function MemoryGauge({ usedBytes, maxBytes }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  const ratio = maxBytes > 0 ? Math.min(usedBytes / maxBytes, 1) : null;
  const level = memoryLevel(ratio);

  return (
    <div className={`memory-gauge is-${level}`}>
      <div className="memory-gauge-head">
        <span className="memory-gauge-value">
          {formatters.bytes(usedBytes)} <span className="muted">/ {maxBytes > 0 ? formatters.bytes(maxBytes) : t('memory.noLimit')}</span>
        </span>
        <span className="memory-gauge-level">
          {ratio === null ? t('memory.levelUnknown') : `${formatters.percent(ratio)} · ${t(`memory.level.${level}`)}`}
        </span>
      </div>
      <div
        className="memory-gauge-track"
        role="meter"
        aria-label={t('memory.gaugeLabel')}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={ratio === null ? 0 : Math.round(ratio * 100)}
      >
        <span className="memory-gauge-fill" style={{ width: `${ratio === null ? 0 : ratio * 100}%` }} />
        {[50, 80, 95].map((mark) => (
          <span key={mark} className="memory-gauge-mark" style={{ left: `${mark}%` }} title={`${mark}%`} />
        ))}
      </div>
    </div>
  );
}

/**
 * Key counts per value type as a compact tile grid. Types with no keys are dimmed rather than hidden,
 * so the grid has the same shape on every node. When `container` is given each tile links to the
 * Objects view filtered to that type.
 */
export function TypeCountGrid({ keysByType, container = null }) {
  const formatters = useFormatters();
  const label = useValueTypeLabel();
  const counts = keysByType ?? {};
  const extra = Object.keys(counts).filter((type) => !VALUE_TYPES.includes(type));

  return (
    <ul className="type-count-grid">
      {[...VALUE_TYPES, ...extra].map((type) => {
        const count = counts[type] ?? 0;
        const body = (
          <>
            <span className="type-count-name">{label(type)}</span>
            <span className="type-count-value" title={formatters.number(count)}>
              {formatters.count(count)}
            </span>
          </>
        );
        return (
          <li key={type} className={count > 0 ? '' : 'is-empty'}>
            {container && count > 0 ? (
              <Link to={`/data/objects?container=${encodeURIComponent(container)}&valueType=${encodeURIComponent(type)}`}>{body}</Link>
            ) : (
              body
            )}
          </li>
        );
      })}
    </ul>
  );
}

/** Bytes per value type as horizontal bars scaled to the largest type. */
export function TypeDistribution({ bytesByType, keysByType }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const label = useValueTypeLabel();

  const entries = Object.entries(bytesByType ?? {})
    .filter(([, bytes]) => bytes > 0)
    .sort((a, b) => b[1] - a[1]);
  const largest = entries[0]?.[1] ?? 0;

  if (entries.length === 0) return <p className="muted card-padded">{t('memory.noKeys')}</p>;

  return (
    <ul className="usage-list">
      {entries.map(([type, bytes]) => (
        <li key={type}>
          <div className="usage-row">
            <span className="usage-name">{label(type)}</span>
            <span className="usage-value">
              {formatters.bytes(bytes)}
              <span className="muted"> · {t('memory.keysCount', { count: keysByType?.[type] ?? 0 })}</span>
            </span>
          </div>
          <div className="usage-bar">
            <span style={{ width: `${largest > 0 ? (bytes / largest) * 100 : 0}%` }} />
          </div>
        </li>
      ))}
    </ul>
  );
}

/** The largest keys by accounted bytes (`GET /admin/memory/top-keys`). */
export function TopKeysTable({ keys, loading = false }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const label = useValueTypeLabel();

  return (
    <DataTable
      columns={[
        {
          key: 'Key',
          label: t('objects.key'),
          render: (item) => (
            <Link
              className="mono link-text"
              to={`/data/objects?container=${encodeURIComponent(item.Container)}&${keyQuery(objectKeyOf(item))}`}
            >
              <KeyLabel item={item} className="mono link-text" />
            </Link>
          ),
        },
        { key: 'Container', label: t('search.container'), render: (item) => item.Container },
        { key: 'ValueType', label: t('objects.valueType'), render: (item) => label(item.ValueType) },
        { key: 'AccountedBytes', label: t('memory.accounted'), align: 'right', render: (item) => formatters.bytes(item.AccountedBytes) },
        { key: 'MemberCount', label: t('objects.members'), align: 'right', render: (item) => formatters.number(item.MemberCount) },
        {
          key: 'IdleSeconds',
          label: t('memory.idle'),
          align: 'right',
          render: (item) => formatters.duration((item.IdleSeconds ?? 0) * 1000),
        },
      ]}
      items={keys ?? []}
      loading={loading}
      emptyMessage={t('memory.noKeys')}
      rowId={(item) => `${item.Container}/${keyId(objectKeyOf(item))}`}
    />
  );
}
