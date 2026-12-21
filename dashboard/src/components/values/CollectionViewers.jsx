/**
 * Viewers for the core Redis types: strings (with HyperLogLog), hashes with field TTLs, lists, sets,
 * sorted sets (with a geo presentation), and streams with their consumer groups.
 *
 * Each receives the page of members the server returned and a `show` function that applies the
 * operator's text or base64 choice to one string, so binary members are never mangled.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { decodeGeohashScore, isHyperLogLog, looksLikeGeo } from '@utils/valueTypes.js';
import CopyButton, { CopyableId } from '../CopyButton.jsx';
import DataTable from '../DataTable.jsx';
import { ExpiryValue } from '../ObjectModals.jsx';
import { MISSING_VALUE } from '../../i18n/formatters.js';

/** One string cell: monospaced, with a marker when the bytes were shown as base64. */
export function ValueCell({ shown }) {
  const { t } = useTranslation();
  return (
    <span className="mono break-all">
      {shown.text}
      {shown.binary ? (
        <span className="badge badge-neutral value-binary" title={t('viewer.binaryHint')}>
          {t('viewer.binary')}
        </span>
      ) : null}
    </span>
  );
}

export function HashViewer({ envelope, show }) {
  const { t } = useTranslation();
  const ttls = envelope.FieldExpiresUtc ?? {};
  const items = Object.entries(envelope.Value ?? {}).map(([field, value]) => ({ field, value }));

  return (
    <DataTable
      columns={[
        { key: 'field', label: t('viewer.field'), render: (item) => <ValueCell shown={show(item.field)} /> },
        { key: 'value', label: t('viewer.value'), render: (item) => <ValueCell shown={show(item.value)} /> },
        {
          key: 'ttl',
          label: t('viewer.fieldTtl'),
          render: (item) => (ttls[item.field] ? <ExpiryValue value={ttls[item.field]} compact /> : <span className="muted">{t('expiry.never')}</span>),
        },
      ]}
      items={items}
      rowId={(item) => item.field}
      emptyMessage={t('viewer.emptyPage')}
    />
  );
}

export function ListViewer({ envelope, show, offset }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const items = (envelope.Value ?? []).map((value, index) => ({ index: offset + index, value }));

  return (
    <DataTable
      columns={[
        { key: 'index', label: t('viewer.index'), align: 'right', style: { width: '90px' }, render: (item) => formatters.number(item.index) },
        { key: 'value', label: t('viewer.value'), render: (item) => <ValueCell shown={show(item.value)} /> },
      ]}
      items={items}
      rowId={(item) => item.index}
      emptyMessage={t('viewer.emptyPage')}
    />
  );
}

export function SetViewer({ envelope, show }) {
  const { t } = useTranslation();
  const items = (envelope.Value ?? []).map((member) => ({ member }));

  return (
    <DataTable
      columns={[{ key: 'member', label: t('viewer.member'), render: (item) => <ValueCell shown={show(item.member)} /> }]}
      items={items}
      rowId={(item) => item.member}
      emptyMessage={t('viewer.emptyPage')}
    />
  );
}

/**
 * Sorted sets, ranked by score. Redis stores a geo set as a sorted set of geohash scores, so when the
 * scores look like geohashes the viewer starts in the geo presentation (longitude and latitude, as
 * GEOPOS answers) and the operator can switch back.
 */
export function SortedSetViewer({ envelope, show, offset }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const members = envelope.Value ?? [];
  const [geo, setGeo] = useState(() => looksLikeGeo(members));

  const items = members.map((entry, index) => {
    const position = geo ? decodeGeohashScore(entry.Score) : null;
    return { rank: offset + index, member: entry.Member, score: entry.Score, position };
  });

  const columns = [
    { key: 'rank', label: t('viewer.rank'), align: 'right', style: { width: '80px' }, render: (item) => formatters.number(item.rank) },
    { key: 'member', label: t('viewer.member'), render: (item) => <ValueCell shown={show(item.member)} /> },
  ];
  if (geo) {
    columns.push(
      {
        key: 'longitude',
        label: t('viewer.longitude'),
        align: 'right',
        render: (item) => (item.position ? formatters.number(item.position.longitude, { maximumFractionDigits: 6 }) : MISSING_VALUE),
      },
      {
        key: 'latitude',
        label: t('viewer.latitude'),
        align: 'right',
        render: (item) => (item.position ? formatters.number(item.position.latitude, { maximumFractionDigits: 6 }) : MISSING_VALUE),
      },
    );
  } else {
    columns.push({ key: 'score', label: t('viewer.score'), align: 'right', render: (item) => <span className="mono">{formatters.score(item.score)}</span> });
  }

  return (
    <>
      <div className="viewer-subbar">
        <label className="checkbox-row" htmlFor="viewer-geo">
          <input id="viewer-geo" type="checkbox" checked={geo} onChange={(event) => setGeo(event.target.checked)} />
          <span>{t('viewer.showAsGeo')}</span>
        </label>
        <span className="field-hint">{t('viewer.geoHint')}</span>
      </div>
      <DataTable columns={columns} items={items} rowId={(item) => `${item.rank}`} emptyMessage={t('viewer.emptyPage')} />
    </>
  );
}

/** Stream entries with their ids, and the consumer groups with pending counts. */
export function StreamViewer({ envelope, show }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const entries = envelope.Value ?? [];
  const groups = envelope.Groups ?? [];

  const fieldsOf = (fields) => {
    const pairs = [];
    for (let index = 0; index + 1 < (fields ?? []).length; index += 2) pairs.push([fields[index], fields[index + 1]]);
    return pairs;
  };

  return (
    <>
      {envelope.LastId ? (
        <p className="field-hint">
          {t('viewer.lastId')}: <CopyableId value={envelope.LastId} />
        </p>
      ) : null}
      <DataTable
        columns={[
          {
            key: 'Id',
            label: t('viewer.entryId'),
            render: (item) => {
              const formatted = formatters.streamId(item.Id);
              return (
                <span className="copyable-id">
                  <code>{formatted.id}</code>
                  {formatted.time ? <span className="muted stream-time"> {formatted.time}</span> : null}
                  <CopyButton value={item.Id} />
                </span>
              );
            },
          },
          {
            key: 'Fields',
            label: t('viewer.fields'),
            render: (item) => (
              <dl className="stream-fields">
                {fieldsOf(item.Fields).map(([field, value], index) => (
                  // Stream fields may repeat; position is the identity.
                  // eslint-disable-next-line react/no-array-index-key
                  <React.Fragment key={index}>
                    <dt>
                      <ValueCell shown={show(field)} />
                    </dt>
                    <dd>
                      <ValueCell shown={show(value)} />
                    </dd>
                  </React.Fragment>
                ))}
              </dl>
            ),
          },
        ]}
        items={entries}
        rowId={(item) => item.Id}
        emptyMessage={t('viewer.emptyPage')}
      />

      <h3 className="detail-heading">{t('viewer.consumerGroups')}</h3>
      <DataTable
        columns={[
          { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name}</strong> },
          { key: 'LastDeliveredId', label: t('viewer.lastDelivered'), render: (item) => <CopyableId value={item.LastDeliveredId} /> },
          { key: 'EntriesRead', label: t('viewer.entriesRead'), align: 'right', render: (item) => formatters.number(item.EntriesRead) },
          { key: 'Pending', label: t('viewer.pending'), align: 'right', render: (item) => formatters.number(item.Pending) },
          {
            key: 'Consumers',
            label: t('viewer.consumers'),
            render: (item) =>
              item.Consumers?.length ? (
                <span className="chip-list">
                  {item.Consumers.map((name) => (
                    <span className="chip is-static" key={typeof name === 'string' ? name : name?.Name}>
                      {typeof name === 'string' ? name : name?.Name}
                    </span>
                  ))}
                </span>
              ) : (
                <span className="muted">{t('common.none')}</span>
              ),
          },
        ]}
        items={groups}
        rowId={(item) => item.Name}
        emptyMessage={t('viewer.noGroups')}
      />
    </>
  );
}

/**
 * A string value. Text is shown as text; bytes that are not UTF-8 are shown as base64. A HyperLogLog
 * (a string starting with `HYLL`) shows its estimated cardinality from PFCOUNT instead of its bytes.
 */
export function StringViewer({ value, show, container, objectKey, live = true }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  // A snapshot's copy is not the live key, so PFCOUNT would count the wrong value.
  const hll = live && isHyperLogLog(value.bytes);
  const [cardinality, setCardinality] = useState(null);
  const [hllError, setHllError] = useState(null);

  useEffect(() => {
    if (!hll || !client) return;
    let cancelled = false;
    client
      .command(container, objectKey, 'PFCOUNT')
      .then((result) => !cancelled && setCardinality(result?.Reply ?? null))
      .catch((caught) => !cancelled && setHllError(caught.message));
    return () => {
      cancelled = true;
    };
  }, [client, container, objectKey, hll]);

  return (
    <>
      {hll ? (
        <div className="viewer-hll">
          <span className="metric-label">{t('viewer.hllCardinality')}</span>
          <span className="metric-value">{cardinality === null ? MISSING_VALUE : formatters.number(cardinality)}</span>
          <span className="field-hint">{hllError ?? t('viewer.hllHint')}</span>
        </div>
      ) : null}
      <dl className="detail-grid is-compact">
        <dt>{t('objects.size')}</dt>
        <dd>{formatters.bytes(value.totalBytes)}</dd>
        <dt>{t('objects.contentType')}</dt>
        <dd>{value.contentType || MISSING_VALUE}</dd>
      </dl>
      {value.truncated ? <p className="field-hint">{t('viewer.truncatedString', { shown: formatters.bytes(value.bytes.length) })}</p> : null}
      {value.bytes.length === 0 ? (
        <p className="muted">{t('viewer.emptyString')}</p>
      ) : (
        <pre className="value-pre">
          <ValueCell shown={show(value.bytes)} />
        </pre>
      )}
    </>
  );
}
