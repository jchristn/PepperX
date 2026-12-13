/**
 * Error rates: client and server errors stacked per bucket with the error rate on its own axis,
 * tables by protocol and by API, and the status code and RESP error kind distributions (extra E1),
 * with a toggle that hides 404s (a miss on an object read is a client error, as in HTTP).
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import { StatusBadge } from '@components/Badges.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import {
  KpiRow,
  PanelGrid,
  noRequests,
  sentence,
  seriesTimes,
  timeTable,
  useBreakdown,
  useContainerScope,
  useNotPerContainer,
  useProtocolLabel,
  useSelectBucket,
  useSeries,
  useWindowText,
} from './panelKit.jsx';

export default function ErrorsPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, params, setFilter } = useAnalytics();
  const protocolLabel = useProtocolLabel();
  const [hide404Choice, setHide404] = useState(false);
  // Status codes are not kept per container, so with a container scope the 404 toggle has nothing to act on.
  const scoped = useContainerScope();
  const hide404 = hide404Choice && !scoped;

  // `excludeStatus=404` is applied by the server before aggregation, so chart, tiles, and table agree.
  const errors = useSeries('errors', hide404 ? { excludeStatus: '404' } : {});
  const byProtocol = useBreakdown({ groupBy: 'protocol', orderBy: 'errors', limit: 50 });
  const byApi = useBreakdown({ groupBy: 'operation', orderBy: 'errors', limit: 25 });
  const statusCodes = useBreakdown({ groupBy: 'statusCode', limit: 50 });
  // Error kinds exist for RESP (error prefixes) and S3 (error codes); the toolbar's filters apply.
  const kindsApply = !params.protocol || params.protocol.split(',').some((protocol) => protocol === 'Resp' || protocol === 'S3');
  const errorKinds = useBreakdown({ groupBy: 'errorKind', limit: 50 });
  const byApiScope = useNotPerContainer(byApi);
  const statusCodesScope = useNotPerContainer(statusCodes);
  const errorKindsScope = useNotPerContainer(errorKinds);

  const { times, openIndex } = seriesTimes(errors.data);
  const select = useSelectBucket(times);
  const points = errors.data?.Series?.[0]?.Points ?? [];
  const series = [
    { key: 'client', label: t('analytics.metrics.clientErrors'), color: 'var(--color-warning)', values: points.map((point) => point.ClientErrorCount) },
    { key: 'server', label: t('analytics.metrics.serverErrors'), color: 'var(--color-danger)', values: points.map((point) => point.ServerErrorCount) },
  ];
  const rateLine = {
    label: t('analytics.metrics.errorRate'),
    color: 'var(--color-text)',
    dash: '4,3',
    values: points.map((point) => (point.Count ? point.ErrorRate : null)),
    format: (value) => formatters.percentOne(value),
  };

  const sum = (field) => points.reduce((total, point) => total + (point[field] ?? 0), 0);
  const count = sum('Count');
  const clientErrors = sum('ClientErrorCount');
  const serverErrors = sum('ServerErrorCount');
  const shownClient = clientErrors;
  const windowText = useWindowText(errors.data);

  const summary = sentence(t('analytics.charts.errorsOverTime'), windowText, [
    t('analytics.aria.errors', { count: shownClient + serverErrors, formatted: formatters.count(shownClient + serverErrors) }),
    `${t('analytics.metrics.errorRate')} ${formatters.percentOne(count ? (shownClient + serverErrors) / count : 0)}`,
  ]);

  const errorColumns = (nameColumn) => [
    nameColumn,
    { key: 'Count', label: t('analytics.columns.requests'), align: 'right', render: (row) => formatters.number(row.Count) },
    { key: 'client', label: t('analytics.metrics.clientErrors'), value: (row) => row.ClientErrorCount, align: 'right', render: (row) => formatters.number(row.ClientErrorCount) },
    { key: 'server', label: t('analytics.metrics.serverErrors'), value: (row) => row.ServerErrorCount, align: 'right', render: (row) => formatters.number(row.ServerErrorCount) },
    { key: 'ErrorRate', label: t('analytics.columns.errorRate'), unit: 'ratio', align: 'right', render: (row) => formatters.percentOne(row.ErrorRate) },
  ];

  const codeRows = (statusCodes.data?.Rows ?? []).filter((row) => !hide404 || String(row.Value) !== '404');
  const codeTotal = codeRows.reduce((total, row) => total + row.Count, 0);
  const valueColumns = (label, badge, total) => [
    { key: 'Value', label, render: (row) => (badge && /^\d+$/.test(String(row.Value)) ? <StatusBadge status={row.Value} /> : <span className="mono">{row.Value}</span>) },
    { key: 'Count', label: t('analytics.chart.count'), align: 'right', render: (row) => formatters.number(row.Count) },
    { key: 'share', label: t('analytics.columns.share'), unit: 'ratio', value: (row) => (total ? row.Count / total : 0), align: 'right', render: (row) => formatters.percentOne(total ? row.Count / total : 0) },
  ];

  return (
    <>
      <KpiRow
        items={[
          { key: 'errors', label: t('analytics.metrics.errors'), value: formatters.count(shownClient + serverErrors), tone: serverErrors > 0 ? 'danger' : null },
          { key: 'rate', label: t('analytics.metrics.errorRate'), value: formatters.percentOne(count ? (shownClient + serverErrors) / count : null) },
          { key: 'client', label: t('analytics.metrics.clientErrors'), value: formatters.count(shownClient) },
          { key: 'server', label: t('analytics.metrics.serverErrors'), value: formatters.count(serverErrors), tone: serverErrors > 0 ? 'danger' : null },
        ]}
      />

      <ChartFrame
        title={t('analytics.charts.errorsOverTime')}
        help={hide404 ? t('analytics.charts.hide404ChartNote') : null}
        legend={[
          ...series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true })),
          { key: 'rate', label: rateLine.label, color: rateLine.color, dash: rateLine.dash },
        ]}
        summary={summary}
        state={frameState(errors, catalog, noRequests)}
        actions={
          scoped ? null : (
            <label className="checkbox-inline">
              <input type="checkbox" checked={hide404} onChange={(event) => setHide404(event.target.checked)} />
              {t('analytics.filters.hide404')}
            </label>
          )
        }
        table={timeTable(times, [...series, { key: 'rate', label: rateLine.label, values: rateLine.values, format: rateLine.format, unit: 'ratio' }], formatters.number, t, formatters)}
      >
        <StackedBarChart
          times={times}
          series={series}
          line={rateLine}
          formatValue={formatters.count}
          onSelect={select}
          openIndex={openIndex}
          ariaLabel={t('analytics.charts.errorsOverTime')}
        />
      </ChartFrame>

      <PanelGrid>
        <ChartFrame title={t('analytics.charts.errorsByProtocol')} state={frameState(byProtocol, catalog, (data) => !data.Rows?.length)}>
          <DataTable
            columns={errorColumns({ key: 'Protocol', label: t('analytics.columns.protocol'), render: (row) => protocolLabel(row.Protocol) })}
            items={byProtocol.data?.Rows ?? []}
            rowId={(row) => row.Protocol}
            onRowClick={(row) => setFilter('protocol', row.Protocol)}
            attached
          />
        </ChartFrame>
        <ChartFrame title={t('analytics.charts.statusCodes')} help={t('analytics.charts.statusCodesHelp')} state={frameState(statusCodes, catalog, (data) => !data.Rows?.length)} {...statusCodesScope}>
          <DataTable columns={valueColumns(t('analytics.columns.statusCode'), true, codeTotal)} items={codeRows} rowId={(row) => row.Value} attached />
        </ChartFrame>
      </PanelGrid>

      <ChartFrame title={t('analytics.charts.errorsByApi')} help={t('analytics.charts.rowSetsOperation')} state={frameState(byApi, catalog, (data) => !data.Rows?.length)} {...byApiScope}>
        <DataTable
          columns={errorColumns({ key: 'Operation', label: t('analytics.columns.api'), render: (row) => <span className="mono">{row.Operation}</span> })}
          items={byApi.data?.Rows ?? []}
          rowId={(row) => `${row.Protocol}|${row.Operation}`}
          onRowClick={(row) => setFilter('operation', row.Operation)}
          attached
        />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.respErrorKinds')}
        help={t('analytics.charts.respErrorKindsHelp')}
        state={frameState(errorKinds, catalog, (data) => !data.Rows?.length)}
        notApplicable={!kindsApply || errorKindsScope.notApplicable}
        notApplicableMessage={kindsApply ? errorKindsScope.notApplicableMessage : t('analytics.empty.kindsFiltered')}
      >
        <DataTable columns={valueColumns(t('analytics.columns.errorKind'), false, (errorKinds.data?.Rows ?? []).reduce((total, row) => total + row.Count, 0))} items={errorKinds.data?.Rows ?? []} rowId={(row) => row.Value} attached />
      </ChartFrame>
    </>
  );
}
