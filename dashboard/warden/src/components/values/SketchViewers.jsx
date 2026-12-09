/**
 * Viewers for the probabilistic types: Bloom and Cuckoo filters (info and a membership tester),
 * Count-min sketches (info and a count query), Top-K (the current top items with counts), and t-digest
 * (a quantile chart). Their payloads are opaque bytes, so each viewer shows the envelope's `Info` and
 * asks the server the questions the type exists to answer.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { tokenizeCommandLine } from '@utils/valueTypes.js';
import DataTable from '../DataTable.jsx';
import LineChart from './LineChart.jsx';

/** The envelope's `Info` block (what BF.INFO, CMS.INFO, ... report) as a definition list. */
export function InfoTable({ info }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const entries = Object.entries(info ?? {});
  if (entries.length === 0) return <p className="muted">{t('common.none')}</p>;
  return (
    <dl className="detail-grid is-compact">
      {entries.map(([name, value]) => (
        <React.Fragment key={name}>
          <dt>{name}</dt>
          <dd className="mono">{typeof value === 'number' ? formatters.number(value) : String(value)}</dd>
        </React.Fragment>
      ))}
    </dl>
  );
}

/** Split the tester's input into items: words, with quotes for items that contain spaces. */
function itemsOf(text) {
  return (tokenizeCommandLine(text) ?? []).filter((item) => item.length > 0);
}

/** Bloom and Cuckoo filters: info plus a tester that asks BF.MEXISTS or CF.EXISTS for each item. */
export function FilterViewer({ envelope, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [input, setInput] = useState('');
  const [results, setResults] = useState(null);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  const cuckoo = envelope.Type === 'CuckooFilter';

  const test = async () => {
    const items = itemsOf(input);
    if (items.length === 0) return;
    setBusy(true);
    setError(null);
    try {
      let answers;
      if (cuckoo) {
        answers = await Promise.all(items.map((item) => client.command(container, objectKey, 'CF.EXISTS', [item]).then((result) => result?.Reply)));
      } else {
        answers = (await client.command(container, objectKey, 'BF.MEXISTS', items))?.Reply ?? [];
      }
      setResults(items.map((item, index) => ({ item, present: answers[index] === true || answers[index] === 1 })));
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <InfoTable info={envelope.Info} />
      <h3 className="detail-heading">{t('viewer.membershipTester')}</h3>
      <p className="field-hint">{t(cuckoo ? 'viewer.cuckooHint' : 'viewer.bloomHint')}</p>
      <div className="inline-form">
        <input
          type="text"
          value={input}
          aria-label={t('viewer.itemsToTest')}
          placeholder={t('viewer.itemsPlaceholder')}
          onChange={(event) => setInput(event.target.value)}
          onKeyDown={(event) => event.key === 'Enter' && void test()}
        />
        <button type="button" className="button-primary" onClick={() => void test()} disabled={busy || !input.trim()}>
          {t('viewer.test')}
        </button>
      </div>
      {error ? <p className="field-error">{error}</p> : null}
      {results ? (
        <DataTable
          columns={[
            { key: 'item', label: t('viewer.item'), render: (row) => <code>{row.item}</code> },
            {
              key: 'present',
              label: t('viewer.result'),
              render: (row) => (
                <span className={`badge badge-${row.present ? 'success' : 'neutral'}`}>
                  {row.present ? t('viewer.maybePresent') : t('viewer.definitelyAbsent')}
                </span>
              ),
            },
          ]}
          items={results}
          rowId={(row) => row.item}
        />
      ) : null}
    </>
  );
}

/** Count-min sketch: info plus CMS.QUERY for the items the operator types. */
export function CountMinViewer({ envelope, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [input, setInput] = useState('');
  const [results, setResults] = useState(null);
  const [error, setError] = useState(null);

  const query = async () => {
    const items = itemsOf(input);
    if (items.length === 0) return;
    setError(null);
    try {
      const counts = (await client.command(container, objectKey, 'CMS.QUERY', items))?.Reply ?? [];
      setResults(items.map((item, index) => ({ item, count: counts[index] ?? 0 })));
    } catch (caught) {
      setError(caught.message);
    }
  };

  return (
    <>
      <InfoTable info={envelope.Info} />
      <h3 className="detail-heading">{t('viewer.countQuery')}</h3>
      <div className="inline-form">
        <input
          type="text"
          value={input}
          aria-label={t('viewer.itemsToQuery')}
          placeholder={t('viewer.itemsPlaceholder')}
          onChange={(event) => setInput(event.target.value)}
          onKeyDown={(event) => event.key === 'Enter' && void query()}
        />
        <button type="button" className="button-primary" onClick={() => void query()} disabled={!input.trim()}>
          {t('viewer.query')}
        </button>
      </div>
      {error ? <p className="field-error">{error}</p> : null}
      {results ? (
        <DataTable
          columns={[
            { key: 'item', label: t('viewer.item'), render: (row) => <code>{row.item}</code> },
            { key: 'count', label: t('viewer.estimatedCount'), align: 'right', render: (row) => formatters.number(row.count) },
          ]}
          items={results}
          rowId={(row) => row.item}
        />
      ) : null}
    </>
  );
}

/** Top-K: info plus the current top items with their estimated counts (TOPK.LIST WITHCOUNT). */
export function TopKViewer({ envelope, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [rows, setRows] = useState(null);
  const [error, setError] = useState(null);

  const load = useCallback(async () => {
    try {
      const reply = (await client.command(container, objectKey, 'TOPK.LIST', ['WITHCOUNT']))?.Reply ?? [];
      const next = [];
      for (let index = 0; index + 1 < reply.length; index += 2) next.push({ rank: index / 2 + 1, item: reply[index], count: reply[index + 1] });
      setRows(next);
    } catch (caught) {
      setError(caught.message);
    }
  }, [client, container, objectKey]);

  useEffect(() => {
    void load();
  }, [load]);

  return (
    <>
      <InfoTable info={envelope.Info} />
      <h3 className="detail-heading">{t('viewer.topItems')}</h3>
      {error ? <p className="field-error">{error}</p> : null}
      <DataTable
        columns={[
          { key: 'rank', label: t('viewer.rank'), align: 'right', style: { width: '80px' }, render: (row) => formatters.number(row.rank) },
          { key: 'item', label: t('viewer.item'), render: (row) => <code>{row.item}</code> },
          { key: 'count', label: t('viewer.estimatedCount'), align: 'right', render: (row) => formatters.number(row.count) },
        ]}
        items={rows ?? []}
        loading={rows === null && !error}
        rowId={(row) => row.item}
        emptyMessage={t('viewer.noTopItems')}
      />
    </>
  );
}

/** The quantiles the t-digest chart asks for. */
export const TDIGEST_QUANTILES = [0, 0.01, 0.05, 0.1, 0.25, 0.5, 0.75, 0.9, 0.95, 0.99, 1];

/** t-digest: info plus a quantile chart (TDIGEST.QUANTILE) from the minimum to the maximum. */
export function TDigestViewer({ envelope, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [points, setPoints] = useState(null);
  const [error, setError] = useState(null);

  useEffect(() => {
    let cancelled = false;
    client
      .command(container, objectKey, 'TDIGEST.QUANTILE', TDIGEST_QUANTILES)
      .then((result) => {
        if (cancelled) return;
        const values = result?.Reply ?? [];
        setPoints(TDIGEST_QUANTILES.map((quantile, index) => ({ x: quantile, y: Number(values[index]) })).filter((point) => Number.isFinite(point.y)));
      })
      .catch((caught) => !cancelled && setError(caught.message));
    return () => {
      cancelled = true;
    };
  }, [client, container, objectKey]);

  return (
    <>
      <InfoTable info={envelope.Info} />
      <h3 className="detail-heading">{t('viewer.quantiles')}</h3>
      {error ? <p className="field-error">{error}</p> : null}
      <LineChart
        points={points ?? []}
        label={t('viewer.quantiles')}
        formatX={(value) => formatters.percent(value, 0)}
        formatY={(value) => formatters.score(Number(value.toPrecision(6)))}
        emptyMessage={points === null ? t('common.loading') : t('viewer.noSamples')}
      />
      {points?.length ? (
        <DataTable
          columns={[
            { key: 'x', label: t('viewer.quantile'), render: (row) => formatters.percent(row.x, 0) },
            { key: 'y', label: t('viewer.value'), align: 'right', render: (row) => <span className="mono">{formatters.score(row.y)}</span> },
          ]}
          items={points}
          rowId={(row) => String(row.x)}
        />
      ) : null}
    </>
  );
}
