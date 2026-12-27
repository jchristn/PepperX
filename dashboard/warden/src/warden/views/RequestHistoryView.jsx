/**
 * Request history (W16.5) over Warden's own capture (W6, exists): every management and data plane request, plus
 * one entry per RESP or MCP/TCP connection. KPI strip and activity chart from `/summary`, backend filters, server
 * paging, and an inspector with headers and bodies. Deletion needs a tenant or system administrator.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import ActionMenu from '@components/ActionMenu.jsx';
import ActivityChart, { getTimeRange } from '@components/ActivityChart.jsx';
import { LONG_HISTORY_RANGES } from '@components/TimeRangeControl.jsx';
import { MethodBadge, StatusBadge } from '@components/Badges.jsx';
import BodyViewer from '@components/BodyViewer.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { enumLabel, isConnectionEntry } from '../format.js';
import { FailureState, UnavailableState } from '../components/UnavailableState.jsx';
import { S3_STATUS_CODES, statusLabel } from '../s3.js';

export const PROTOCOLS = ['Management', 'Rest', 'S3', 'WebSocket', 'McpHttp', 'McpTcp', 'Resp', 'Nfs', 'Smb'];
export const METHODS = ['GET', 'POST', 'PUT', 'DELETE', 'HEAD', 'PATCH', 'SESSION'];

const EMPTY_FILTERS = { method: '', statusCode: '', pathContains: '', protocol: '', userId: '', tenantId: '' };

/** The time window: an explicit `fromUtc`/`toUtc` from the URL (a chart bucket), else the chosen range. */
export function requestWindow(rangeId, searchParams, now = Date.now()) {
  const range = getTimeRange(rangeId);
  const from = searchParams.get('fromUtc');
  const to = searchParams.get('toUtc');
  if (from && to && !Number.isNaN(Date.parse(from)) && !Number.isNaN(Date.parse(to))) {
    return { fromUtc: new Date(from).toISOString(), toUtc: new Date(to).toISOString(), bucketMinutes: range.bucketMinutes, custom: true };
  }
  return { fromUtc: new Date(now - range.hours * 3_600_000).toISOString(), toUtc: new Date(now).toISOString(), bucketMinutes: range.bucketMinutes, custom: false };
}

function HeaderTable({ headers }) {
  const { t } = useTranslation();
  const entries = Object.entries(headers || {});
  if (!entries.length) return <p className="muted">{t('warden.requests.noHeaders')}</p>;
  return (
    <dl className="detail-grid is-compact">
      {entries.map(([name, value]) => (
        <React.Fragment key={name}>
          <dt className="mono">{name}</dt>
          <dd className="mono break-all">{value}</dd>
        </React.Fragment>
      ))}
    </dl>
  );
}

/** The request inspector: metadata, request and response headers and bodies, raw JSON. */
export function RequestInspector({ entry, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!entry) return null;
  const contentType = (headers) => Object.entries(headers || {}).find(([name]) => name.toLowerCase() === 'content-type')?.[1] || '';

  return (
    <Modal open onClose={onClose} title={t('warden.requests.inspectorTitle')} size="xlarge" headerMeta={<CopyableId value={entry.id} />}>
      <div className="request-detail stack">
        <div className="request-detail-hero row">
          <MethodBadge method={entry.method} />
          <StatusBadge status={entry.statusCode} />
          <code className="request-detail-url break-all">{entry.url || entry.path}</code>
        </div>
        <dl className="detail-grid">
          <dt>{t('warden.fields.protocol')}</dt>
          <dd>{enumLabel(t, 'protocol', entry.protocol)}</dd>
          {isConnectionEntry(entry) ? (
            <>
              <dt>{t('warden.requests.connectionOpen')}</dt>
              <dd>{formatters.duration(entry.durationMs)}</dd>
            </>
          ) : (
            <>
              <dt>{t('warden.fields.duration')}</dt>
              <dd>{formatters.latency(entry.durationMs)}</dd>
            </>
          )}
          <dt>{t('warden.fields.principal')}</dt>
          <dd>
            {entry.principalName ? <span>{entry.principalName} </span> : null}
            {entry.userId ? <CopyableId value={entry.userId} /> : entry.principalName ? null : t('warden.common.none')}
          </dd>
          <dt>{t('warden.fields.tenant')}</dt>
          <dd>{entry.tenantId ? <CopyableId value={entry.tenantId} /> : t('warden.common.none')}</dd>
          <dt>{t('warden.fields.sourceIp')}</dt>
          <dd className="mono">{entry.sourceIp || t('warden.common.none')}</dd>
          <dt>{t('warden.fields.created')}</dt>
          <dd>{formatters.dateTime(entry.createdUtc)}</dd>
          <dt>{t('warden.fields.completed')}</dt>
          <dd>{entry.completedUtc ? formatters.dateTime(entry.completedUtc) : t('warden.common.none')}</dd>
          {entry.sessionCommands !== undefined && entry.sessionCommands !== null ? (
            <>
              <dt>{t('warden.requests.sessionCommands')}</dt>
              <dd>{formatters.number(entry.sessionCommands)}</dd>
              <dt>{t('warden.requests.sessionDenials')}</dt>
              <dd>{formatters.number(entry.sessionDenials ?? 0)}</dd>
            </>
          ) : null}
        </dl>
        <section className="request-detail-section">
          <h3 className="request-detail-section-title">{t('warden.requests.requestHeaders')}</h3>
          <HeaderTable headers={entry.requestHeaders} />
        </section>
        <section className="request-detail-section">
          <h3 className="request-detail-section-title">
            {t('warden.requests.requestBody', { size: formatters.bytes(entry.requestBodyBytes ?? 0) })}
            {entry.requestBodyTruncated ? ` ${t('warden.requests.truncated')}` : ''}
          </h3>
          <BodyViewer body={entry.requestBody} contentType={contentType(entry.requestHeaders)} emptyMessage={t('warden.requests.noBody')} maxHeight={280} />
        </section>
        <section className="request-detail-section">
          <h3 className="request-detail-section-title">{t('warden.requests.responseHeaders')}</h3>
          <HeaderTable headers={entry.responseHeaders} />
        </section>
        <section className="request-detail-section">
          <h3 className="request-detail-section-title">
            {t('warden.requests.responseBody', { size: formatters.bytes(entry.responseBodyBytes ?? 0) })}
            {entry.responseBodyTruncated ? ` ${t('warden.requests.truncated')}` : ''}
          </h3>
          <BodyViewer body={entry.responseBody} contentType={contentType(entry.responseHeaders)} emptyMessage={t('warden.requests.noBody')} maxHeight={280} />
        </section>
        <section className="request-detail-section">
          <h3 className="request-detail-section-title">{t('warden.common.rawJson')}</h3>
          <JsonViewer value={entry} maxHeight={320} />
        </section>
      </div>
    </Modal>
  );
}

export default function RequestHistoryView() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { notify } = useApp();
  const { api, allows } = useAuth();
  const [searchParams, setSearchParams] = useSearchParams();
  const isAdmin = allows('tenantAdmin');
  const isGlobal = allows('globalAdmin');

  const [rangeId, setRangeId] = useState(() => searchParams.get('range') || 'day');
  const [draft, setDraft] = useState(() => ({ ...EMPTY_FILTERS, pathContains: searchParams.get('pathContains') || '', statusCode: searchParams.get('statusCode') || '' }));
  const [filters, setFilters] = useState(draft);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize('warden.requests', 25));
  const [result, setResult] = useState({ items: [], totalRecords: 0 });
  const [summary, setSummary] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [detail, setDetail] = useState(null);
  const [json, setJson] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [bulkOpen, setBulkOpen] = useState(false);
  const [tick, setTick] = useState(0);

  const timeWindow = useMemo(() => requestWindow(rangeId, searchParams), [rangeId, searchParams, tick]); // eslint-disable-line react-hooks/exhaustive-deps

  const query = useMemo(() => {
    const shared = { fromUtc: timeWindow.fromUtc, toUtc: timeWindow.toUtc };
    for (const [key, value] of Object.entries(filters)) if (value) shared[key] = value;
    return shared;
  }, [filters, timeWindow]);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    const [pageResult, summaryResult] = await Promise.allSettled([
      api.requestHistory({ ...query, page, pageSize }),
      api.requestHistorySummary({ ...query, bucketMinutes: timeWindow.bucketMinutes }),
    ]);
    if (pageResult.status === 'fulfilled') setResult(pageResult.value);
    else setError(pageResult.reason);
    setSummary(summaryResult.status === 'fulfilled' ? summaryResult.value : null);
    setLoading(false);
  }, [api, query, page, pageSize, timeWindow.bucketMinutes]);

  useEffect(() => {
    void load();
  }, [load]);

  const openDetail = async (item) => {
    try {
      setDetail(await api.requestHistoryEntry(item.id));
    } catch (caught) {
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const openJson = async (item) => {
    try {
      setJson(await api.requestHistoryEntry(item.id));
    } catch {
      setJson(item);
    }
  };

  const applyBucket = (bucket) => {
    setSearchParams({ range: rangeId, fromUtc: bucket.bucketStartUtc, toUtc: bucket.bucketEndUtc }, { replace: true });
    setPage(1);
  };

  const clearWindow = () => {
    setSearchParams({ range: rangeId }, { replace: true });
    setPage(1);
  };

  const total = summary?.totalCount ?? 0;
  const successRate = total > 0 ? (summary.totalSuccess ?? 0) / total : null;

  const columns = [
    {
      key: 'createdUtc',
      label: t('warden.fields.when'),
      render: (item) => <span title={formatters.dateTime(item.createdUtc)}>{formatters.relative(item.createdUtc)}</span>,
    },
    { key: 'method', label: t('warden.fields.method'), render: (item) => <MethodBadge method={item.method} /> },
    { key: 'path', label: t('warden.fields.path'), cellClass: 'mono break-all', render: (item) => item.path },
    { key: 'statusCode', label: t('warden.fields.status'), render: (item) => <StatusBadge status={item.statusCode} /> },
    { key: 'durationMs', label: t('warden.fields.duration'), align: 'right', render: (item) => (isConnectionEntry(item) ? formatters.duration(item.durationMs) : formatters.latency(item.durationMs)) },
    { key: 'protocol', label: t('warden.fields.protocol'), render: (item) => enumLabel(t, 'protocol', item.protocol) },
    { key: 'principal', label: t('warden.fields.principal'), render: (item) => item.principalName || (item.userId ? <CopyableId value={item.userId} /> : t('warden.common.none')) },
    {
      key: '__actions',
      label: <span className="visually-hidden">{t('warden.table.actions')}</span>,
      render: (item) => (
        <ActionMenu
          label={t('warden.table.actionsFor', { name: item.path })}
          items={[
            { key: 'view', label: t('warden.actions.view'), onClick: () => void openDetail(item) },
            { key: 'json', label: t('warden.actions.viewJson'), onClick: () => void openJson(item) },
            { key: 'delete', label: t('warden.actions.delete'), variant: 'danger', hidden: !isAdmin, onClick: () => setDeleting(item) },
          ]}
        />
      ),
    },
  ];

  const filtersActive = Object.values(filters).some(Boolean) || timeWindow.custom;

  return (
    <div className="page">
      <PageHeader
        title={t('warden.nav.requests')}
        subtitle={t('warden.pages.requests.summary')}
        actions={
          isAdmin ? (
            <button type="button" className="button-danger" onClick={() => setBulkOpen(true)} disabled={!result.totalRecords}>
              {t('warden.requests.deleteMatching')}
            </button>
          ) : null
        }
      />

      {error?.isMissingRoute ? (
        <UnavailableState route="GET /v1.0/api/request-history" planItem="W6" />
      ) : (
        <>
          <div className="metric-grid">
            <Metric label={t('warden.requests.kpiTotal')} value={summary ? formatters.number(total) : t('warden.common.none')} />
            <Metric label={t('warden.requests.kpiSuccessRate')} value={successRate === null ? t('warden.common.none') : formatters.percent(successRate)} tone={successRate !== null && successRate < 0.95 ? 'warning' : null} />
            <Metric label={t('warden.requests.kpiFailures')} value={summary ? formatters.number(summary.totalFailure ?? 0) : t('warden.common.none')} tone={summary?.totalFailure ? 'danger' : null} />
            <Metric label={t('warden.requests.kpiAverage')} value={summary ? formatters.latency(summary.averageDurationMs) : t('warden.common.none')} note={t('warden.requests.latencyNote')} />
          </div>

          <Card>
            <ActivityChart
              height={400}
              summary={summary}
              rangeId={rangeId}
              ranges={LONG_HISTORY_RANGES}
              onRangeChange={(next) => {
                setRangeId(next);
                setSearchParams({ range: next }, { replace: true });
                setPage(1);
              }}
              onBucketClick={applyBucket}
              onRefresh={() => setTick((value) => value + 1)}
              loading={loading}
              title={t('warden.requests.activity')}
              window={timeWindow.custom ? { fromMs: Date.parse(timeWindow.fromUtc), toMs: Date.parse(timeWindow.toUtc), stepMs: timeWindow.bucketMinutes * 60_000 } : null}
            />
            {timeWindow.custom ? (
              <div className="row">
                <span className="chip">
                  {t('warden.requests.window', { from: formatters.dateTimeShort(timeWindow.fromUtc), to: formatters.dateTimeShort(timeWindow.toUtc) })}
                </span>
                <button type="button" className="link-button" onClick={clearWindow}>
                  {t('warden.requests.clearWindow')}
                </button>
              </div>
            ) : null}
          </Card>

          <Card title={t('warden.requests.filters')}>
            <form
              onSubmit={(event) => {
                event.preventDefault();
                setFilters(draft);
                setPage(1);
              }}
            >
              <FilterGrid>
                <Field id="rh-method" label={t('warden.fields.method')}>
                  <select id="rh-method" value={draft.method} onChange={(event) => setDraft({ ...draft, method: event.target.value })}>
                    <option value="">{t('warden.common.any')}</option>
                    {METHODS.map((method) => (
                      <option key={method} value={method}>
                        {method}
                      </option>
                    ))}
                  </select>
                </Field>
                <Field id="rh-status" label={t('warden.fields.statusCode')}>
                  <input
                    id="rh-status"
                    type="number"
                    min="100"
                    max="599"
                    list="rh-status-codes"
                    value={draft.statusCode}
                    onChange={(event) => setDraft({ ...draft, statusCode: event.target.value })}
                  />
                  {/* S22.5: the statuses S3 answers with, named by the S3 error codes that produce them. */}
                  <datalist id="rh-status-codes">
                    {S3_STATUS_CODES.map((entry) => (
                      <option key={entry.code} value={entry.code} label={statusLabel(entry)} />
                    ))}
                  </datalist>
                </Field>
                <Field id="rh-path" label={t('warden.requests.pathContains')}>
                  <input id="rh-path" className="mono" value={draft.pathContains} onChange={(event) => setDraft({ ...draft, pathContains: event.target.value })} />
                </Field>
                <Field id="rh-protocol" label={t('warden.fields.protocol')}>
                  <select id="rh-protocol" value={draft.protocol} onChange={(event) => setDraft({ ...draft, protocol: event.target.value })}>
                    <option value="">{t('warden.common.any')}</option>
                    {PROTOCOLS.map((protocol) => (
                      <option key={protocol} value={protocol}>
                        {enumLabel(t, 'protocol', protocol)}
                      </option>
                    ))}
                  </select>
                </Field>
                <Field id="rh-user" label={t('warden.fields.user')}>
                  <input id="rh-user" className="mono" value={draft.userId} onChange={(event) => setDraft({ ...draft, userId: event.target.value })} />
                </Field>
                {isGlobal ? (
                  <Field id="rh-tenant" label={t('warden.fields.tenant')}>
                    <input id="rh-tenant" className="mono" value={draft.tenantId} onChange={(event) => setDraft({ ...draft, tenantId: event.target.value })} />
                  </Field>
                ) : null}
              </FilterGrid>
              <FilterActions
                onApply={() => {
                  setFilters(draft);
                  setPage(1);
                }}
                onClear={() => {
                  setDraft(EMPTY_FILTERS);
                  setFilters(EMPTY_FILTERS);
                  setPage(1);
                }}
              />
            </form>
          </Card>

          {error ? <FailureState error={error} onRetry={() => void load()} /> : null}

          <TableFrame
            columns={columns}
            items={result.items}
            totalRecords={result.totalRecords}
            pageNumber={page}
            pageSize={pageSize}
            onPageChange={setPage}
            onPageSizeChange={(next) => {
              setPageSize(next);
              setPage(1);
            }}
            onRefresh={() => void load()}
            autoRefresh={false}
            loading={loading}
            storageKey="warden.requests"
            emptyMessage={filtersActive ? t('warden.requests.noMatches') : t('warden.requests.empty')}
            onRowClick={(item) => void openDetail(item)}
            selectionKey={`${rangeId}|${JSON.stringify(filters)}`}
            bulkDelete={{
              // The same gate as the row's Delete; the bulk route deletes by filter, not by ID, so rows go one by one.
              enabled: isAdmin,
              deleteOne: (item) => api.deleteRequestHistoryEntry(item.id),
              rowLabel: (item) => `${item.method} ${item.path}`,
              onDone: () => load(),
            }}
          />
        </>
      )}

      <RequestInspector entry={detail} onClose={() => setDetail(null)} />

      <Modal open={Boolean(json)} onClose={() => setJson(null)} title={t('warden.actions.viewJson')} size="large">
        <JsonViewer value={json} />
      </Modal>

      <ConfirmModal
        open={Boolean(deleting)}
        danger
        title={t('warden.requests.deleteTitle')}
        message={t('warden.requests.deleteMessage', { path: deleting?.path || '' })}
        confirmLabel={t('warden.actions.delete')}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try {
            await api.deleteRequestHistoryEntry(deleting.id);
            notify(t('warden.toasts.deleted'), 'success');
          } catch (caught) {
            notify(caught?.message || t('warden.states.failed'), 'danger');
          }
          setDeleting(null);
          await load();
        }}
      />

      <ConfirmModal
        open={bulkOpen}
        danger
        title={t('warden.requests.deleteMatching')}
        message={t('warden.requests.deleteMatchingMessage', { count: result.totalRecords })}
        confirmLabel={t('warden.actions.delete')}
        onCancel={() => setBulkOpen(false)}
        onConfirm={async () => {
          try {
            const answer = await api.deleteRequestHistory(query);
            notify(t('warden.requests.deleted', { count: answer?.deletedCount ?? 0 }), 'success');
          } catch (caught) {
            notify(caught?.message || t('warden.states.failed'), 'danger');
          }
          setBulkOpen(false);
          setPage(1);
          await load();
        }}
      />
    </div>
  );
}
