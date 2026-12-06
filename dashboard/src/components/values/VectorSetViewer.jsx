/**
 * Vector sets (M16-05): the elements with their (quantized) vectors and attributes, and a similarity
 * tester that runs VSIM by an existing element or by a typed vector.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import DataTable from '../DataTable.jsx';
import { ValueCell } from './CollectionViewers.jsx';
import { MISSING_VALUE } from '../../i18n/formatters.js';

/** How many vector components a table cell shows before eliding the rest. */
const VECTOR_PREVIEW = 6;

/**
 * Build the VSIM arguments for the tester (pure, for testing). `by` is `element` or `vector`; a typed
 * vector is split on commas or spaces. Returns `{ args }` or `{ error }` (a translation key).
 */
export function vsimArguments({ by, element, vector, count, dimensions }) {
  const limit = Math.max(1, Math.min(1000, Number(count) || 10));
  if (by === 'element') {
    if (!element) return { error: 'viewer.vsimElementRequired' };
    return { args: ['ELE', element, 'WITHSCORES', 'COUNT', limit] };
  }
  const parts = String(vector || '')
    .split(/[\s,]+/)
    .filter(Boolean)
    .map(Number);
  if (parts.length === 0 || parts.some((part) => !Number.isFinite(part))) return { error: 'viewer.vsimVectorInvalid' };
  if (dimensions && parts.length !== dimensions) return { error: 'viewer.vsimVectorDimensions' };
  return { args: ['VALUES', parts.length, ...parts, 'WITHSCORES', 'COUNT', limit] };
}

export default function VectorSetViewer({ envelope, show, container, objectKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();

  const [by, setBy] = useState('element');
  const [element, setElement] = useState('');
  const [vector, setVector] = useState('');
  const [count, setCount] = useState('10');
  const [matches, setMatches] = useState(null);
  const [error, setError] = useState(null);

  const search = async () => {
    const built = vsimArguments({ by, element, vector, count, dimensions: envelope.Dimensions });
    if (built.error) {
      setError(t(built.error, { dimensions: envelope.Dimensions }));
      return;
    }
    setError(null);
    try {
      const reply = (await client.command(container, objectKey, 'VSIM', built.args))?.Reply ?? {};
      const rows = Array.isArray(reply)
        ? reply.reduce((list, entry, index) => (index % 2 === 0 ? [...list, { element: entry, score: Number(reply[index + 1]) }] : list), [])
        : Object.entries(reply).map(([name, score]) => ({ element: name, score: Number(score) }));
      setMatches(rows);
    } catch (caught) {
      setError(caught.message);
    }
  };

  return (
    <>
      <dl className="detail-grid is-compact">
        <dt>{t('viewer.dimensions')}</dt>
        <dd>{formatters.number(envelope.Dimensions)}</dd>
        <dt>{t('viewer.quantization')}</dt>
        <dd>{envelope.Quantization ?? MISSING_VALUE}</dd>
        <dt>{t('viewer.graphM')}</dt>
        <dd>{envelope.M ?? MISSING_VALUE}</dd>
      </dl>

      <DataTable
        columns={[
          { key: 'Element', label: t('viewer.element'), render: (item) => <ValueCell shown={show(item.Element)} /> },
          {
            key: 'Vector',
            label: t('viewer.vector'),
            render: (item) => {
              const values = item.Vector ?? [];
              const preview = values.slice(0, VECTOR_PREVIEW).map((value) => formatters.number(value, { maximumFractionDigits: 4 }));
              return (
                <span className="mono" title={values.join(', ')}>
                  [{preview.join(', ')}
                  {values.length > VECTOR_PREVIEW ? `, … +${values.length - VECTOR_PREVIEW}` : ''}]
                </span>
              );
            },
          },
          {
            key: 'Attributes',
            label: t('viewer.attributes'),
            render: (item) =>
              item.Attributes ? <code className="break-all">{JSON.stringify(item.Attributes)}</code> : <span className="muted">{t('common.none')}</span>,
          },
        ]}
        items={envelope.Value ?? []}
        rowId={(item) => item.Element}
        emptyMessage={t('viewer.emptyPage')}
      />

      <h3 className="detail-heading">{t('viewer.similarity')}</h3>
      <div className="viewer-subbar">
        <div className="segmented" role="group" aria-label={t('viewer.similarityBy')}>
          <button type="button" className={`segmented-option${by === 'element' ? ' is-active' : ''}`} onClick={() => setBy('element')}>
            {t('viewer.byElement')}
          </button>
          <button type="button" className={`segmented-option${by === 'vector' ? ' is-active' : ''}`} onClick={() => setBy('vector')}>
            {t('viewer.byVector')}
          </button>
        </div>
        {by === 'element' ? (
          <input type="text" value={element} aria-label={t('viewer.element')} placeholder={t('viewer.element')} onChange={(event) => setElement(event.target.value)} />
        ) : (
          <input
            type="text"
            value={vector}
            aria-label={t('viewer.vector')}
            placeholder={t('viewer.vectorPlaceholder', { dimensions: envelope.Dimensions })}
            onChange={(event) => setVector(event.target.value)}
          />
        )}
        <label htmlFor="vsim-count">
          <span>{t('viewer.count')}</span>
          <input id="vsim-count" type="number" min="1" max="1000" value={count} onChange={(event) => setCount(event.target.value)} />
        </label>
        <button type="button" className="button-primary" onClick={() => void search()}>
          {t('viewer.findSimilar')}
        </button>
      </div>
      {error ? <p className="field-error">{error}</p> : null}
      {matches ? (
        <DataTable
          columns={[
            { key: 'element', label: t('viewer.element'), render: (row) => <code>{row.element}</code> },
            { key: 'score', label: t('viewer.similarityScore'), align: 'right', render: (row) => <span className="mono">{formatters.score(row.score)}</span> },
          ]}
          items={matches}
          rowId={(row) => row.element}
          emptyMessage={t('viewer.noMatches')}
        />
      ) : null}
    </>
  );
}
