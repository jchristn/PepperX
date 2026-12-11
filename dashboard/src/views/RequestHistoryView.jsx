/**
 * Every REST request the node served, with full request and response detail: the first Analytics tab
 * (M25.10). `/requests` redirects here, keeping its query string.
 *
 * The window comes from the Analytics toolbar's shared range control (it replaced this view's own
 * range state and from/to fields), so it matches every other tab. Clicking a bar narrows the window
 * to that bucket through the URL, shown as a removable chip, so "what happened during that spike" is
 * one click. Method, status, and path filters stay here: request history records REST only.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import ActivityChart from '@components/ActivityChart.jsx';
import Collapsible from '@components/Collapsible.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import Modal from '@components/Modal.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import { useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import ShareMenu from '@components/analytics/ShareMenu.jsx';
import { useChartExport } from '@components/analytics/ChartFrame.jsx';
import TableFrame from '@components/TableFrame.jsx';
import CopyButton, { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import BodyViewer from '@components/BodyViewer.jsx';
import { MethodBadge, StatusBadge } from '@components/Badges.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';

const METHODS = ['GET', 'HEAD', 'POST', 'PUT', 'DELETE', 'PATCH'];
const DEFAULT_FILTERS = { method: '', statusCode: '', outcome: '', pathContains: '' };
const OUTCOMES = ['failure', 'success'];

/** `?outcome=failure` (Home's "failed requests" link) pre-selects the outcome filter. */
function initialFilters(searchParams) {
  const outcome = (searchParams.get('outcome') || '').toLowerCase();
  return { ...DEFAULT_FILTERS, outcome: OUTCOMES.includes(outcome) ? outcome : '' };
}

export default function RequestHistoryPanel() {
  const chartRef = useRef(null);
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const { window: timeWindow, params, setWindow, refreshKey, track } = useAnalytics();
  const fromUtc = new Date(timeWindow.fromMs).toISOString();
  const toUtc = new Date(timeWindow.toMs).toISOString();
  const bucketMinutes = timeWindow.bucketMinutes;

  const [searchParams, setSearchParams] = useSearchParams();
  const [filters, setFilters] = useState(() => initialFilters(searchParams));
  const [entries, setEntries] = useState([]);
  const [totalCount, setTotalCount] = useState(0);
  const [summary, setSummary] = useState(null);
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize('requests', 25));
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const [detail, setDetail] = useState(null);
  const [jsonTarget, setJsonTarget] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [bulkOpen, setBulkOpen] = useState(false);

  const load = useCallback(
    async (nextFilters = filters, nextPageNumber = pageNumber, nextPageSize = pageSize) => {
      if (!client) return;
      setLoading(true);
      setError(null);

      const shared = {
        method: nextFilters.method || undefined,
        statusCode: nextFilters.statusCode || undefined,
        outcome: nextFilters.outcome || undefined,
        pathContains: nextFilters.pathContains || undefined,
        fromUtc,
        toUtc,
      };

      const [pageResult, summaryResult] = await track(Promise.allSettled([
        client.requestHistory({ ...shared, pageNumber: nextPageNumber, pageSize: nextPageSize }),
        client.requestHistorySummary({ ...shared, bucketMinutes }),
      ]));

      if (pageResult.status === 'fulfilled') {
        setEntries(pageResult.value?.Entries ?? []);
        setTotalCount(pageResult.value?.TotalCount ?? 0);
      } else {
        setError(pageResult.reason);
      }
      setSummary(summaryResult.status === 'fulfilled' ? summaryResult.value : null);
      setLoading(false);
    },
    [client, filters, pageNumber, pageSize, fromUtc, toUtc, bucketMinutes, track],
  );

  useEffect(() => {
    setPageNumber(1);
    void load(filters, 1, pageSize);
    // Filters are applied explicitly; the endpoint, the toolbar's window, and its refresh reload here.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [client, params.range, params.from, params.to, refreshKey]);

  /** Mirror the applied outcome into the query string, so the link and the back button agree with the table. */
  const syncOutcomeParam = (outcome) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (outcome) next.set('outcome', outcome);
        else next.delete('outcome');
        return next;
      },
      { replace: true },
    );
  };

  const applyBucket = (bucket) => setWindow(bucket.bucketStartUtc, bucket.bucketEndUtc);

  // The list query omits headers and bodies; the detail and JSON views need the full record, so both
  // fetch it by id rather than reusing the row.
  const openDetail = async (item) => {
    try {
      setDetail(await client.requestHistoryEntry(item.Id));
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const openJson = async (item) => {
    try {
      setJsonTarget(await client.requestHistoryEntry(item.Id));
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const submitDelete = async () => {
    try {
      await client.deleteRequestHistoryEntry(deleteTarget.Id);
      setDeleteTarget(null);
      notify(t('common.delete'), 'success');
      await load();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const submitBulkDelete = async () => {
    try {
      await client.deleteRequestHistoryBulk({
        method: filters.method || undefined,
        statusCode: filters.statusCode || undefined,
        outcome: filters.outcome || undefined,
        pathContains: filters.pathContains || undefined,
        fromUtc,
        toUtc,
      });
      setBulkOpen(false);
      notify(t('common.delete'), 'success');
      setPageNumber(1);
      await load(filters, 1, pageSize);
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const successRate = summary?.TotalCount > 0 ? summary.TotalSuccess / summary.TotalCount : null;

  const columns = [
    {
      key: 'CreatedUtc',
      label: t('requests.when'),
      render: (item) => (
        <div className="cell-stack">
          <span>{formatters.relative(item.CreatedUtc)}</span>
          <span className="cell-secondary">{formatters.dateTimeShort(item.CreatedUtc)}</span>
        </div>
      ),
    },
    { key: 'Method', label: t('requests.method'), render: (item) => <MethodBadge method={item.Method} /> },
    { key: 'StatusCode', label: t('requests.status'), render: (item) => <StatusBadge status={item.StatusCode} /> },
    { key: 'Path', label: t('requests.path'), render: (item) => <span className="mono">{item.Path}</span> },
    {
      key: 'DurationMs',
      label: t('requests.duration'),
      align: 'right',
      render: (item) => formatters.duration(item.DurationMs),
    },
    { key: 'SourceIp', label: t('requests.source'), render: (item) => item.SourceIp || '—' },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          items={[
            { key: 'view', label: t('common.view'), onClick: () => void openDetail(item) },
            { key: 'json', label: t('common.viewJson'), onClick: () => void openJson(item) },
            { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item) },
          ]}
        />
      ),
    },
  ];

  // The chart's buckets as a table, for the CSV download (the PNG draws the chart itself).
  const bucketRows = summary?.Buckets ?? summary?.buckets ?? [];
  const shareItems = useChartExport({
    title: t('home.activity'),
    exportName: 'requests',
    legend: [
      { label: t('chart.success'), color: 'var(--color-success)' },
      { label: t('chart.failure'), color: 'var(--color-danger)' },
    ],
    table: bucketRows.length
      ? {
        columns: [
          { key: 'BucketStartUtc', label: t('analytics.chart.bucket'), value: (row) => new Date(row.BucketStartUtc ?? row.bucketStartUtc).toISOString() },
          { key: 'SuccessCount', label: t('chart.success'), value: (row) => row.SuccessCount ?? row.successCount ?? 0 },
          { key: 'FailureCount', label: t('chart.failure'), value: (row) => row.FailureCount ?? row.failureCount ?? 0 },
          { key: 'AverageDurationMs', label: t('chart.avgDuration'), unit: 'ms', value: (row) => row.AverageDurationMs ?? row.averageDurationMs ?? null },
        ],
        rows: bucketRows,
      }
      : null,
    png: true,
    frameRef: chartRef,
    bodyRef: chartRef,
    svgSelector: 'svg',
  });

  return (
    <div className="analytics-requests">
      <p className="analytics-note">{t('requests.subtitle')}</p>

      <ErrorBanner error={error} onRetry={() => void load()} />

      <div className="metric-grid">
        <Metric label={t('requests.retained')} value={formatters.number(summary?.TotalCount ?? 0)} />
        <Metric
          label={t('requests.failures')}
          value={formatters.number(summary?.TotalFailure ?? 0)}
          tone={summary?.TotalFailure > 0 ? 'danger' : null}
        />
        <Metric label={t('requests.successRate')} value={successRate === null ? '—' : formatters.percent(successRate)} />
        <Metric label={t('requests.avgDuration')} value={formatters.duration(summary?.AverageDurationMs ?? 0)} />
      </div>

      <Card title={t('home.activity')} actions={<ShareMenu items={shareItems} />}>
        <div ref={chartRef} className="analytics-requests-chart">
        <ActivityChart
          summary={summary}
          rangeId={params.range}
          window={{ fromMs: timeWindow.fromMs, toMs: timeWindow.toMs, stepMs: bucketMinutes * 60_000 }}
          showRangeControl={false}
          onBucketClick={applyBucket}
          loading={loading}
          showStats={false}
          height={400}
        />
        </div>
      </Card>

      <Card
        title={t('common.filters')}
        actions={
          <div className="row">
          <button type="button" className="button-danger" onClick={() => setBulkOpen(true)} disabled={totalCount === 0}>
            {t('requests.bulkDelete')}
          </button>
          <FilterActions
            disabled={loading}
            onApply={() => {
              setPageNumber(1);
              syncOutcomeParam(filters.outcome);
              void load(filters, 1, pageSize);
            }}
            onClear={() => {
              setFilters(DEFAULT_FILTERS);
              setPageNumber(1);
              syncOutcomeParam('');
              void load(DEFAULT_FILTERS, 1, pageSize);
            }}
          />
          </div>
        }
      >
        <FilterGrid wide>
          <Field id="filter-method" label={t('requests.method')}>
            <select
              id="filter-method"
              value={filters.method}
              onChange={(event) => setFilters({ ...filters, method: event.target.value })}
            >
              <option value="">{t('requests.anyMethod')}</option>
              {METHODS.map((method) => (
                <option key={method} value={method}>
                  {method}
                </option>
              ))}
            </select>
          </Field>

          <Field id="filter-status" label={t('requests.status')}>
            <input
              id="filter-status"
              type="text"
              inputMode="numeric"
              value={filters.statusCode}
              placeholder={t('requests.statusPlaceholder')}
              onChange={(event) => setFilters({ ...filters, statusCode: event.target.value.replace(/[^\d]/g, '') })}
            />
          </Field>

          <Field id="filter-outcome" label={t('requests.outcome')}>
            <select
              id="filter-outcome"
              value={filters.outcome}
              onChange={(event) => setFilters({ ...filters, outcome: event.target.value })}
            >
              <option value="">{t('requests.outcomeAny')}</option>
              <option value="failure">{t('requests.outcomeFailure')}</option>
              <option value="success">{t('requests.outcomeSuccess')}</option>
            </select>
          </Field>

          <Field id="filter-path" label={t('requests.pathContains')}>
            <input
              id="filter-path"
              type="text"
              value={filters.pathContains}
              spellCheck={false}
              onChange={(event) => setFilters({ ...filters, pathContains: event.target.value })}
            />
          </Field>

        </FilterGrid>
      </Card>

      <TableFrame
        columns={columns}
        items={entries}
        totalRecords={totalCount}
        pageNumber={pageNumber}
        pageSize={pageSize}
        onPageChange={(next) => {
          setPageNumber(next);
          void load(filters, next, pageSize);
        }}
        onPageSizeChange={(size) => {
          setPageSize(size);
          setPageNumber(1);
          void load(filters, 1, size);
        }}
        onRefresh={() => void load()}
        autoRefresh={false}
        loading={loading}
        storageKey="requests"
        emptyMessage={totalCount === 0 && !filters.method && !filters.statusCode && !filters.outcome && !filters.pathContains ? t('requests.empty') : t('requests.noMatches')}
        rowId={(item) => item.Id}
        onRowClick={(item) => void openDetail(item)}
        selectionKey={JSON.stringify(filters)}
        bulkDelete={{
          deleteOne: (item) => client.deleteRequestHistoryEntry(item.Id),
          rowLabel: (item) => `${item.Method} ${item.Path}`,
          onDone: () => load(),
        }}
      />

      <RequestDetailModal detail={detail} onClose={() => setDetail(null)} />

      <JsonViewerModal
        open={Boolean(jsonTarget)}
        onClose={() => setJsonTarget(null)}
        type={t('common.typeRequest')}
        id={jsonTarget?.Id}
        value={jsonTarget}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('common.delete')}
        message={t('requests.deleteConfirm')}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />

      <ConfirmModal
        open={bulkOpen}
        danger
        title={t('requests.bulkDelete')}
        message={t('requests.bulkDeleteConfirm', {
          count: formatters.number(totalCount),
          filters:
            [filters.method, filters.statusCode, filters.outcome ? t(`requests.outcome${filters.outcome === 'failure' ? 'Failure' : 'Success'}`) : '', filters.pathContains]
              .filter(Boolean)
              .join(', ') || t('requests.bulkDeleteAll'),
        })}
        confirmLabel={t('common.delete')}
        onConfirm={submitBulkDelete}
        onCancel={() => setBulkOpen(false)}
      />
    </div>
  );
}

/** Pretty-print a header dictionary for display and copying. */
function stringifyHeaders(headers) {
  return JSON.stringify(headers ?? {}, null, 2);
}

/**
 * One expandable Headers or Body block inside the Request/Response panels.
 *
 * Headers are pretty-printed JSON; bodies are shown verbatim. Both carry a copy button, and bodies
 * flag truncation. Empty content still renders a block so the operator can see there was nothing,
 * rather than the section silently disappearing.
 */
function DetailBlock({ title, value, empty, truncatedNote = null, defaultOpen = true, formattable = false }) {
  const text = value ?? '';
  const isEmpty = text.length === 0;
  // Bodies may be minified JSON or XML; the viewer supplies its own copy button and pretty/raw toggle, so
  // the block's own copy affordance would be redundant there. Headers stay a plain pre with the copy button.
  return (
    <Collapsible
      title={title}
      defaultOpen={defaultOpen}
      actions={isEmpty || formattable ? null : <CopyButton value={text} />}
    >
      {truncatedNote ? <p className="field-hint request-block-note">{truncatedNote}</p> : null}
      {isEmpty ? (
        <pre className="request-block-body">{empty}</pre>
      ) : formattable ? (
        <div className="request-block-viewer">
          <BodyViewer body={text} maxHeight="460px" />
        </div>
      ) : (
        <pre className="request-block-body">{text}</pre>
      )}
    </Collapsible>
  );
}

/** Full request and response detail for one entry. */
function RequestDetailModal({ detail, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  if (!detail) return null;

  const requestBodyNote = detail.RequestBodyTruncated
    ? t('requests.truncated', { shown: formatters.bytes(detail.RequestBody?.length ?? 0), total: formatters.bytes(detail.RequestBodyBytes) })
    : null;
  const responseBodyNote = detail.ResponseBodyTruncated
    ? t('requests.truncated', { shown: formatters.bytes(detail.ResponseBody?.length ?? 0), total: formatters.bytes(detail.ResponseBodyBytes) })
    : null;

  return (
    <Modal
      open={Boolean(detail)}
      onClose={onClose}
      title={t('requests.detailTitle')}
      subtitle={<CopyableId value={detail.Id} />}
      size="full"
    >
      <div className="request-detail">
        <div className="request-detail-hero">
          <div className="request-detail-badges">
            <MethodBadge method={detail.Method} />
            <StatusBadge status={detail.StatusCode} />
          </div>
          <div className="request-detail-url mono">{detail.Url || detail.Path}</div>
          <div className="request-detail-stats">
            <div className="stat-card">
              <span className="stat-card-label">{t('requests.duration')}</span>
              <span className="stat-card-value">{formatters.duration(detail.DurationMs)}</span>
            </div>
            <div className="stat-card">
              <span className="stat-card-label">{t('requests.status')}</span>
              <span className="stat-card-value">{detail.StatusCode}</span>
            </div>
            <div className="stat-card">
              <span className="stat-card-label">{t('requests.requestBody')}</span>
              <span className="stat-card-value">{formatters.bytes(detail.RequestBodyBytes ?? 0)}</span>
            </div>
            <div className="stat-card">
              <span className="stat-card-label">{t('requests.responseBody')}</span>
              <span className="stat-card-value">{formatters.bytes(detail.ResponseBodyBytes ?? 0)}</span>
            </div>
            <div className="stat-card">
              <span className="stat-card-label">{t('requests.when')}</span>
              <span className="stat-card-value stat-card-value-sm">{formatters.dateTimeShort(detail.CreatedUtc)}</span>
            </div>
          </div>
        </div>

        <dl className="detail-grid">
          <dt>{t('requests.method')}</dt>
          <dd>{detail.Method}</dd>
          <dt>{t('requests.path')}</dt>
          <dd className="mono break-all">{detail.Path}</dd>
          <dt>{t('requests.source')}</dt>
          <dd>{detail.SourceIp || '—'}</dd>
          <dt>{t('requests.when')}</dt>
          <dd>{formatters.dateTime(detail.CreatedUtc)}</dd>
          <dt>URL</dt>
          <dd className="mono break-all">{detail.Url}</dd>
        </dl>

        <div className="request-detail-panels">
          <section className="request-detail-section">
            <div className="request-detail-section-title">{t('requests.requestSection')}</div>
            <DetailBlock title={t('requests.requestHeaders')} value={stringifyHeaders(detail.RequestHeaders)} empty="{}" />
            <DetailBlock
              title={t('requests.requestBody')}
              value={detail.RequestBody}
              empty={t('requests.noBody')}
              truncatedNote={requestBodyNote}
              formattable
            />
          </section>

          <section className="request-detail-section">
            <div className="request-detail-section-title">{t('requests.responseSection')}</div>
            <DetailBlock title={t('requests.responseHeaders')} value={stringifyHeaders(detail.ResponseHeaders)} empty="{}" />
            <DetailBlock
              title={t('requests.responseBody')}
              value={detail.ResponseBody}
              empty={t('requests.noBody')}
              truncatedNote={responseBodyNote}
              formattable
            />
          </section>
        </div>
      </div>
    </Modal>
  );
}
