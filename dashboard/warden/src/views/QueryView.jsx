/**
 * Query Engine view (M16-05A): the search indexes of a container with their FT.INFO details and
 * indexing progress, a query box with dialect and options, results with scores and highlighting, and
 * an aggregate builder. Below them is the editor for Lua scripts, which works on any container.
 *
 * Indexes are listed through `GET /containers/{c}/indexes` (FT._LIST through the command endpoint on a
 * node without that route); queries run as FT.SEARCH and FT.AGGREGATE through `/command`. A node that
 * answers "unknown command" has no Query Engine yet, and the view says so instead of failing.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { Field } from '@components/FilterBar.jsx';
import { Badge } from '@components/Badges.jsx';
import ScriptEditor from '@components/values/ScriptEditor.jsx';
import { ContainerIcon, PlusIcon, RefreshIcon, SearchIcon, TrashIcon } from '@components/Icons.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import { isIndexDbZeroError, isUnknownCommandError } from '@utils/api.js';
import { parseAggregateReply, parseSearchReply } from '@utils/valueTypes.js';
import {
  DIALECTS,
  REDUCERS,
  SCORERS,
  buildAggregatePipeline,
  buildCreateIndexArgs,
  buildSearchOptions,
  canCreateIndexOn,
  highlightParts,
  indexSummary,
} from '@utils/search.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

const SEARCH_DEFAULTS = {
  query: '*',
  dialect: 2,
  noContent: false,
  verbatim: false,
  noStopWords: false,
  withScores: true,
  inOrder: false,
  highlight: false,
  scorer: '',
  returnFields: '',
  sortBy: '',
  sortDescending: false,
  limit: 10,
};

/** Text the server highlighted, rendered with marks and no injected HTML. */
export function Highlighted({ text }) {
  return (
    <>
      {highlightParts(text).map((part, index) =>
        // Parts are positional slices of one string.
        // eslint-disable-next-line react/no-array-index-key
        part.match ? <mark key={index}>{part.text}</mark> : <React.Fragment key={index}>{part.text}</React.Fragment>,
      )}
    </>
  );
}

/** The message shown when the node has no Query Engine (an "unknown command" reply). */
function Unavailable({ error }) {
  const { t } = useTranslation();
  return (
    <EmptyState
      icon={<SearchIcon size={22} />}
      title={t('query.unavailable')}
      message={
        <>
          {t('query.unavailableHint')}
          {error?.message ? (
            <>
              <br />
              <code>{error.message}</code>
            </>
          ) : null}
        </>
      }
    />
  );
}

export default function QueryView() {
  const { t } = useTranslation();
  const { client, mayDo } = useApp();
  const formatters = useFormatters();
  const [searchParams, setSearchParams] = useSearchParams();
  const container = searchParams.get('container') || '';

  const [containers, setContainers] = useState([]);
  const [indexes, setIndexes] = useState(null);
  const [listError, setListError] = useState(null);
  const [selected, setSelected] = useState('');
  const [info, setInfo] = useState(null);
  const [infoError, setInfoError] = useState(null);
  const [unavailable, setUnavailable] = useState(null);
  const [creating, setCreating] = useState(false);
  const [dropping, setDropping] = useState(false);
  const containerEntry = containers.find((entry) => entry.Name === container) ?? null;
  const indexable = canCreateIndexOn(containerEntry);

  useEffect(() => {
    if (!client) return;
    client
      .enumerateContainers({ pageSize: 100 })
      .then((result) => setContainers(result.items))
      .catch(() => setContainers([]));
  }, [client]);

  const loadIndexes = useCallback(async () => {
    if (!client || !container) return;
    setListError(null);
    setUnavailable(null);
    setIndexes(null);
    try {
      const names = await client.listIndexes(container);
      setIndexes(names);
      setSelected((previous) => (names.includes(previous) ? previous : names[0] ?? ''));
    } catch (caught) {
      if (isUnknownCommandError(caught)) setUnavailable(caught);
      else setListError(caught);
      setIndexes([]);
    }
  }, [client, container]);

  useEffect(() => {
    void loadIndexes();
  }, [loadIndexes]);

  const loadInfo = useCallback(async () => {
    if (!client || !container || !selected) {
      setInfo(null);
      return;
    }
    setInfoError(null);
    try {
      setInfo(await client.indexInfo(container, selected));
    } catch (caught) {
      if (isUnknownCommandError(caught)) setUnavailable(caught);
      else setInfoError(caught);
      setInfo(null);
    }
  }, [client, container, selected]);

  useEffect(() => {
    void loadInfo();
  }, [loadInfo]);

  // While an index builds in the background, poll its progress.
  const summary = info ? indexSummary(info) : null;
  useEffect(() => {
    if (!summary?.indexing) return undefined;
    const timer = window.setInterval(() => void loadInfo(), 2000);
    return () => window.clearInterval(timer);
  }, [summary?.indexing, loadInfo]);

  const selectContainer = (name) => {
    const next = new URLSearchParams(searchParams);
    if (name) next.set('container', name);
    else next.delete('container');
    setSearchParams(next, { replace: true });
    setSelected('');
  };

  return (
    <div className="page">
      <PageHeader
        title={t('query.title')}
        subtitle={t('query.subtitle')}
        actions={
          container ? (
            <>
              <button type="button" className="button-secondary" onClick={() => void loadIndexes()}>
                <RefreshIcon size={16} />
                {t('common.refresh')}
              </button>
              <button type="button" className="button-primary" onClick={() => setCreating(true)} disabled={Boolean(unavailable)}>
                <PlusIcon size={16} />
                {t('query.createIndex')}
              </button>
            </>
          ) : null
        }
      />

      <Card>
        <div className="inline-filters card-padded">
          <label htmlFor="query-container">
            <span>{t('objects.selectContainer')}</span>
            <select id="query-container" value={container} onChange={(event) => selectContainer(event.target.value)}>
              <option value="">{t('objects.selectContainerPlaceholder')}</option>
              {containers.map((entry) => (
                <option key={entry.Id} value={entry.Name}>
                  {entry.Name}
                </option>
              ))}
            </select>
          </label>
          {indexes && indexes.length > 0 ? (
            <label htmlFor="query-index">
              <span>{t('query.index')}</span>
              <select id="query-index" value={selected} onChange={(event) => setSelected(event.target.value)}>
                {indexes.map((name) => (
                  <option key={name} value={name}>
                    {name}
                  </option>
                ))}
              </select>
            </label>
          ) : null}
          {selected ? (
            <button type="button" className="button-secondary" onClick={() => setDropping(true)}>
              <TrashIcon size={14} />
              {t('query.dropIndex')}
            </button>
          ) : null}
        </div>
        <p className="field-hint card-padded" id="query-db-zero-hint">
          {indexable ? t('query.dbZeroHint') : t('query.dbZeroBlocked', { container, database: containerEntry?.RespDatabaseIndex })}
        </p>
      </Card>

      <CreateIndexModal
        open={creating}
        container={container}
        indexable={indexable}
        database={containerEntry?.RespDatabaseIndex}
        onClose={() => setCreating(false)}
        onCreated={async (name) => {
          setCreating(false);
          await loadIndexes();
          setSelected(name);
        }}
      />
      <ConfirmModal
        open={dropping}
        title={t('query.dropTitle', { name: selected })}
        message={t('query.dropMessage', { name: selected })}
        confirmLabel={t('query.dropIndex')}
        danger
        onCancel={() => setDropping(false)}
        onConfirm={async () => {
          try {
            await client.dropIndex(container, selected);
            setDropping(false);
            setSelected('');
            await loadIndexes();
          } catch (caught) {
            setDropping(false);
            setListError(caught);
          }
        }}
      />

      {!container ? (
        <EmptyState icon={<ContainerIcon size={22} />} title={t('objects.selectPrompt')} message={t('query.selectHint')} />
      ) : unavailable ? (
        <Unavailable error={unavailable} />
      ) : indexes === null ? (
        <LoadingState />
      ) : (
        <>
          <ErrorBanner error={listError} onRetry={() => void loadIndexes()} />
          {indexes.length === 0 && !listError ? (
            <EmptyState icon={<SearchIcon size={22} />} title={t('query.noIndexes')} message={t('query.noIndexesHint')} />
          ) : null}

          {selected ? (
            <>
              <ErrorBanner error={infoError} onRetry={() => void loadInfo()} />
              {summary ? <IndexDetails summary={summary} info={info} formatters={formatters} /> : null}
              <SearchPanel key={`search-${container}-${selected}`} container={container} index={selected} onUnavailable={setUnavailable} />
              <AggregatePanel key={`agg-${container}-${selected}`} container={container} index={selected} onUnavailable={setUnavailable} />
            </>
          ) : null}
        </>
      )}

      {container && (!mayDo || mayDo('Script', 'Read')) ? (
        <Card title={t('scripts.title')} help={t('scripts.help', { container })}>
          <ScriptEditor container={container} />
        </Card>
      ) : null}
    </div>
  );
}

/** FT.CREATE from a small form: name, key type, prefixes, and the schema as typed. */
export function CreateIndexModal({ open, container, indexable, database, onClose, onCreated }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [form, setForm] = useState({ name: '', on: 'HASH', prefixes: '', schema: '' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!open) return;
    setForm({ name: '', on: 'HASH', prefixes: '', schema: '' });
    setError(null);
  }, [open]);

  const set = (field, value) => setForm((previous) => ({ ...previous, [field]: value }));

  const submit = async () => {
    const name = form.name.trim();
    const definition = buildCreateIndexArgs(form);
    if (!name) {
      setError(t('query.createNameRequired'));
      return;
    }
    if (definition === null || definition[definition.length - 1] === 'SCHEMA') {
      setError(t('query.createSchemaRequired'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await client.createIndex(container, name, definition);
      await onCreated(name);
    } catch (caught) {
      setError(isIndexDbZeroError(caught) ? t('query.dbZeroError', { container, database }) : caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('query.createTitle', { container })}
      subtitle={t('query.dbZeroHint')}
      size="medium"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('common.loading') : t('query.createIndex')}
          </KeepFocusButton>
        </>
      }
    >
      {!indexable ? (
        <p className="field-error" role="alert">
          {t('query.dbZeroBlocked', { container, database })}
        </p>
      ) : null}
      <Field id="create-index-name" label={t('common.name')}>
        <input id="create-index-name" type="text" value={form.name} onChange={(event) => set('name', event.target.value)} />
      </Field>
      <Field id="create-index-on" label={t('query.createOn')}>
        <select id="create-index-on" value={form.on} onChange={(event) => set('on', event.target.value)}>
          <option value="HASH">HASH</option>
          <option value="JSON">JSON</option>
        </select>
      </Field>
      <Field id="create-index-prefixes" label={t('query.createPrefixes')} hint={t('query.createPrefixesHint')}>
        <input id="create-index-prefixes" type="text" value={form.prefixes} placeholder="doc:" onChange={(event) => set('prefixes', event.target.value)} />
      </Field>
      <Field id="create-index-schema" label={t('query.createSchema')} hint={t('query.createSchemaHint')}>
        <textarea
          id="create-index-schema"
          className="mono"
          rows={3}
          spellCheck={false}
          value={form.schema}
          placeholder="title TEXT SORTABLE price NUMERIC tags TAG"
          onChange={(event) => set('schema', event.target.value)}
        />
      </Field>
      {error ? <p className="field-error" role="alert">{error}</p> : null}
    </Modal>
  );
}

function IndexDetails({ summary, info, formatters }) {
  const { t } = useTranslation();
  const percent = summary.percentIndexed === null ? (summary.indexing ? 0 : 1) : summary.percentIndexed;

  return (
    <>
      <div className="metric-grid">
        <Metric label={t('query.documents')} value={formatters.number(summary.documents)} note={summary.keyType} />
        <Metric label={t('query.terms')} value={formatters.number(summary.terms)} />
        <Metric
          label={t('query.failures')}
          value={formatters.number(summary.failures)}
          tone={summary.failures > 0 ? 'warning' : null}
        />
        <Metric
          label={t('query.indexed')}
          value={formatters.percent(percent)}
          note={summary.indexing ? t('query.indexing') : t('query.indexReady')}
        />
      </div>
      <Card title={t('query.indexTitle', { name: summary.name })} help={summary.prefixes?.length ? t('query.prefixes', { prefixes: summary.prefixes.join(', ') }) : null}>
        {summary.indexing ? (
          <div className="card-padded">
            <div className="usage-bar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(percent * 100)} aria-label={t('query.indexing')}>
              <span style={{ width: `${percent * 100}%` }} />
            </div>
          </div>
        ) : null}
        <DataTable
          columns={[
            { key: 'identifier', label: t('query.field'), render: (row) => <code>{row.identifier}</code> },
            { key: 'attribute', label: t('query.alias'), render: (row) => row.attribute },
            { key: 'type', label: t('query.fieldType'), render: (row) => <Badge tone="info">{row.type}</Badge> },
            { key: 'options', label: t('query.options'), render: (row) => <span className="mono">{row.options.join(' ') || MISSING_VALUE}</span> },
          ]}
          items={summary.attributes}
          rowId={(row) => row.identifier}
          emptyMessage={t('common.none')}
        />
        <details className="card-padded">
          <summary>{t('query.rawInfo')}</summary>
          <JsonViewer value={info} maxHeight="320px" />
        </details>
      </Card>
    </>
  );
}

function SearchPanel({ container, index, onUnavailable }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();

  const [form, setForm] = useState(SEARCH_DEFAULTS);
  const [pageNumber, setPageNumber] = useState(1);
  const [result, setResult] = useState(null);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);

  const set = (field, value) => setForm((previous) => ({ ...previous, [field]: value }));

  const run = async (page = 1) => {
    setBusy(true);
    setError(null);
    try {
      const options = buildSearchOptions({ ...form, offset: (page - 1) * form.limit });
      const reply = await client.searchIndex(container, index, form.query || '*', options);
      setResult(parseSearchReply(reply?.Reply, { withScores: form.withScores }));
      setPageNumber(page);
    } catch (caught) {
      if (isUnknownCommandError(caught)) onUnavailable(caught);
      else setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  const fieldNames = result ? Array.from(new Set(result.results.flatMap((row) => Object.keys(row.fields ?? {})))).slice(0, 8) : [];
  const totalPages = result ? Math.max(1, Math.ceil(result.total / Math.max(1, form.limit))) : 1;

  return (
    <Card title={t('query.searchTitle')} help={t('query.searchHelp')}>
      <div className="card-padded query-form">
        <Field id="query-text" label={t('query.query')}>
          <input
            id="query-text"
            className="mono"
            type="text"
            value={form.query}
            spellCheck={false}
            onChange={(event) => set('query', event.target.value)}
            onKeyDown={(event) => event.key === 'Enter' && void run(1)}
          />
        </Field>
        <div className="inline-filters">
          <label htmlFor="query-dialect">
            <span>{t('query.dialect')}</span>
            <select id="query-dialect" value={form.dialect} onChange={(event) => set('dialect', Number(event.target.value))}>
              {DIALECTS.map((dialect) => (
                <option key={dialect} value={dialect}>
                  {dialect}
                </option>
              ))}
            </select>
          </label>
          <label htmlFor="query-scorer">
            <span>{t('query.scorer')}</span>
            <select id="query-scorer" value={form.scorer} onChange={(event) => set('scorer', event.target.value)}>
              <option value="">{t('query.scorerDefault')}</option>
              {SCORERS.map((scorer) => (
                <option key={scorer} value={scorer}>
                  {scorer}
                </option>
              ))}
            </select>
          </label>
          <label htmlFor="query-return">
            <span>{t('query.returnFields')}</span>
            <input id="query-return" type="text" value={form.returnFields} placeholder="title, body" onChange={(event) => set('returnFields', event.target.value)} />
          </label>
          <label htmlFor="query-sort">
            <span>{t('query.sortBy')}</span>
            <input id="query-sort" type="text" value={form.sortBy} onChange={(event) => set('sortBy', event.target.value)} />
          </label>
          <label className="checkbox-row" htmlFor="query-desc">
            <input id="query-desc" type="checkbox" checked={form.sortDescending} onChange={(event) => set('sortDescending', event.target.checked)} />
            <span>{t('query.descending')}</span>
          </label>
          <label htmlFor="query-limit">
            <span>{t('query.pageSize')}</span>
            <select id="query-limit" value={form.limit} onChange={(event) => set('limit', Number(event.target.value))}>
              {[10, 25, 50, 100].map((size) => (
                <option key={size} value={size}>
                  {size}
                </option>
              ))}
            </select>
          </label>
        </div>
        <div className="inline-filters">
          {[
            ['withScores', 'WITHSCORES'],
            ['highlight', 'HIGHLIGHT'],
            ['noContent', 'NOCONTENT'],
            ['verbatim', 'VERBATIM'],
            ['noStopWords', 'NOSTOPWORDS'],
            ['inOrder', 'INORDER'],
          ].map(([field, label]) => (
            <label key={field} className="checkbox-row" htmlFor={`query-${field}`}>
              <input id={`query-${field}`} type="checkbox" checked={form[field]} onChange={(event) => set(field, event.target.checked)} />
              <span className="mono">{label}</span>
            </label>
          ))}
          <button type="button" className="button-primary" onClick={() => void run(1)} disabled={busy}>
            <SearchIcon size={14} />
            {busy ? t('common.loading') : t('common.search')}
          </button>
        </div>
        {error ? <p className="field-error" role="alert">{error}</p> : null}
      </div>

      {result ? (
        <>
          <div className="table-pagination">
            <span className="table-pagination-summary">{t('query.total', { count: result.total, formatted: formatters.number(result.total) })}</span>
            <div className="table-pagination-controls">
              <button type="button" className="button-secondary" disabled={busy || pageNumber <= 1} onClick={() => void run(pageNumber - 1)}>
                {t('query.previous')}
              </button>
              <span className="muted">{t('query.page', { page: pageNumber, pages: totalPages })}</span>
              <button type="button" className="button-secondary" disabled={busy || pageNumber >= totalPages} onClick={() => void run(pageNumber + 1)}>
                {t('query.next')}
              </button>
            </div>
          </div>
          <DataTable
            columns={[
              { key: 'id', label: t('objects.key'), render: (row) => <code>{row.id}</code> },
              ...(form.withScores
                ? [{ key: 'score', label: t('viewer.score'), align: 'right', render: (row) => <span className="mono">{formatters.score(row.score)}</span> }]
                : []),
              ...fieldNames.map((name) => ({
                key: `f:${name}`,
                label: name,
                render: (row) => (row.fields?.[name] === undefined ? <span className="muted">{MISSING_VALUE}</span> : <Highlighted text={typeof row.fields[name] === 'string' ? row.fields[name] : JSON.stringify(row.fields[name])} />),
              })),
            ]}
            items={result.results}
            rowId={(row) => row.id}
            emptyMessage={t('query.noResults')}
          />
        </>
      ) : null}
    </Card>
  );
}

const STEP_KINDS = ['LOAD', 'GROUPBY', 'APPLY', 'FILTER', 'SORTBY', 'LIMIT'];

function newStep(kind) {
  switch (kind) {
    case 'GROUPBY':
      return { kind, fields: '', reducers: [{ name: 'COUNT', args: '', as: 'count' }] };
    case 'APPLY':
      return { kind, expression: '', as: '' };
    case 'FILTER':
      return { kind, expression: '' };
    case 'SORTBY':
      return { kind, field: '', descending: true, max: '' };
    case 'LIMIT':
      return { kind, offset: 0, count: 10 };
    default:
      return { kind, fields: '' };
  }
}

function AggregatePanel({ container, index, onUnavailable }) {
  const { t } = useTranslation();
  const { client } = useApp();

  const [query, setQuery] = useState('*');
  const [steps, setSteps] = useState([newStep('GROUPBY')]);
  const [result, setResult] = useState(null);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);

  const update = (position, patch) => setSteps((previous) => previous.map((step, index2) => (index2 === position ? { ...step, ...patch } : step)));
  const pipeline = buildAggregatePipeline(steps);

  const run = async () => {
    setBusy(true);
    setError(null);
    try {
      const reply = await client.aggregateIndex(container, index, query || '*', pipeline);
      setResult(parseAggregateReply(reply?.Reply));
    } catch (caught) {
      if (isUnknownCommandError(caught)) onUnavailable(caught);
      else setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  const columns = result ? Array.from(new Set(result.rows.flatMap((row) => Object.keys(row ?? {})))) : [];

  return (
    <Card title={t('query.aggregateTitle')} help={t('query.aggregateHelp')}>
      <div className="card-padded query-form">
        <Field id="aggregate-query" label={t('query.query')}>
          <input id="aggregate-query" className="mono" type="text" value={query} spellCheck={false} onChange={(event) => setQuery(event.target.value)} />
        </Field>

        <ol className="aggregate-steps">
          {steps.map((step, position) => (
            // Steps are an ordered pipeline without identities of their own.
            // eslint-disable-next-line react/no-array-index-key
            <li key={position} className="aggregate-step">
              <span className="badge badge-neutral mono">{step.kind}</span>
              {step.kind === 'LOAD' || step.kind === 'GROUPBY' ? (
                <input type="text" aria-label={t('query.fields')} placeholder={t('query.fields')} value={step.fields} onChange={(event) => update(position, { fields: event.target.value })} />
              ) : null}
              {step.kind === 'GROUPBY'
                ? step.reducers.map((reducer, reducerIndex) => (
                    // eslint-disable-next-line react/no-array-index-key
                    <span key={reducerIndex} className="aggregate-reducer">
                      <select
                        aria-label={t('query.reducer')}
                        value={reducer.name}
                        onChange={(event) =>
                          update(position, { reducers: step.reducers.map((entry, i) => (i === reducerIndex ? { ...entry, name: event.target.value } : entry)) })
                        }
                      >
                        {Object.keys(REDUCERS).map((name) => (
                          <option key={name} value={name}>
                            {name}
                          </option>
                        ))}
                      </select>
                      {REDUCERS[reducer.name] > 0 ? (
                        <input
                          type="text"
                          aria-label={t('query.reducerArgs')}
                          placeholder={t('query.reducerArgs')}
                          value={reducer.args}
                          onChange={(event) =>
                            update(position, { reducers: step.reducers.map((entry, i) => (i === reducerIndex ? { ...entry, args: event.target.value } : entry)) })
                          }
                        />
                      ) : null}
                      <input
                        type="text"
                        aria-label={t('query.as')}
                        placeholder={t('query.as')}
                        value={reducer.as}
                        onChange={(event) =>
                          update(position, { reducers: step.reducers.map((entry, i) => (i === reducerIndex ? { ...entry, as: event.target.value } : entry)) })
                        }
                      />
                    </span>
                  ))
                : null}
              {step.kind === 'GROUPBY' ? (
                <button type="button" className="button-secondary" onClick={() => update(position, { reducers: [...step.reducers, { name: 'COUNT', args: '', as: '' }] })}>
                  {t('query.addReducer')}
                </button>
              ) : null}
              {step.kind === 'APPLY' || step.kind === 'FILTER' ? (
                <input type="text" className="mono" aria-label={t('query.expression')} placeholder={t('query.expression')} value={step.expression} onChange={(event) => update(position, { expression: event.target.value })} />
              ) : null}
              {step.kind === 'APPLY' ? (
                <input type="text" aria-label={t('query.as')} placeholder={t('query.as')} value={step.as} onChange={(event) => update(position, { as: event.target.value })} />
              ) : null}
              {step.kind === 'SORTBY' ? (
                <>
                  <input type="text" aria-label={t('query.sortBy')} placeholder={t('query.sortBy')} value={step.field} onChange={(event) => update(position, { field: event.target.value })} />
                  <label className="checkbox-row">
                    <input type="checkbox" checked={step.descending} onChange={(event) => update(position, { descending: event.target.checked })} />
                    <span>{t('query.descending')}</span>
                  </label>
                </>
              ) : null}
              {step.kind === 'LIMIT' ? (
                <>
                  <input type="number" min="0" aria-label={t('query.offset')} value={step.offset} onChange={(event) => update(position, { offset: event.target.value })} />
                  <input type="number" min="1" aria-label={t('query.count')} value={step.count} onChange={(event) => update(position, { count: event.target.value })} />
                </>
              ) : null}
              <button
                type="button"
                className="button-icon"
                onClick={() => setSteps((previous) => previous.filter((_, i) => i !== position))}
                title={t('query.removeStep')}
                aria-label={t('query.removeStep')}
              >
                <TrashIcon size={14} />
              </button>
            </li>
          ))}
        </ol>

        <div className="inline-filters">
          {STEP_KINDS.map((kind) => (
            <button key={kind} type="button" className="button-secondary" onClick={() => setSteps((previous) => [...previous, newStep(kind)])}>
              <PlusIcon size={14} />
              <span className="mono">{kind}</span>
            </button>
          ))}
        </div>

        <p className="field-hint">
          {t('query.pipeline')}: <code className="break-all">FT.AGGREGATE {index} {JSON.stringify(query || '*')} {pipeline.join(' ')}</code>
        </p>
        <button type="button" className="button-primary" onClick={() => void run()} disabled={busy}>
          {busy ? t('common.loading') : t('query.runAggregate')}
        </button>
        {error ? <p className="field-error" role="alert">{error}</p> : null}
      </div>

      {result ? (
        <DataTable
          columns={columns.map((name) => ({
            key: name,
            label: name,
            render: (row) => <span className="mono">{typeof row[name] === 'string' ? row[name] : JSON.stringify(row[name])}</span>,
          }))}
          items={result.rows.map((row, i) => ({ ...row, __row: i }))}
          rowId={(row) => row.__row}
          emptyMessage={t('query.noResults')}
        />
      ) : null}
    </Card>
  );
}
