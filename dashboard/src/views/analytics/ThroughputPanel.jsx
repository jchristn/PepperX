/**
 * Throughput and payloads: bytes in and out per second by protocol, requests per second, request and
 * response size distributions, and per-API average and p95 sizes, largest first.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import HistogramChart from '@components/analytics/HistogramChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { bucketMinutesOf } from '@utils/analytics.js';
import {
  KpiRow,
  PanelGrid,
  Toggle,
  chartSeries,
  noRequests,
  sentence,
  seriesTimes,
  timeTable,
  useBreakdown,
  useHistogram,
  useProtocolLabel,
  useSelectBucket,
  useNotPerContainer,
  useSeries,
  useWindowText,
} from './panelKit.jsx';

export default function ThroughputPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, setFilter } = useAnalytics();
  const protocolLabel = useProtocolLabel();
  const [direction, setDirection] = useState('in');

  const throughput = useSeries('throughput', { groupBy: 'protocol' });
  const requests = useSeries('requests');
  const requestSizes = useHistogram('requestBytes');
  const responseSizes = useHistogram('responseBytes');
  const byApi = useBreakdown({ groupBy: 'operation', orderBy: 'bytes', limit: 25 });
  const byApiScope = useNotPerContainer(byApi);
  const requestSizesScope = useNotPerContainer(requestSizes);
  const responseSizesScope = useNotPerContainer(responseSizes);

  const { times, openIndex } = seriesTimes(throughput.data);
  const select = useSelectBucket(times);
  const field = direction === 'in' ? 'BytesInPerSecond' : 'BytesOutPerSecond';
  const series = chartSeries(throughput.data, field, protocolLabel);
  const totals = requests.data?.Totals;
  const windowText = useWindowText(throughput.data);
  const seconds = bucketMinutesOf(throughput.data) * 60 * Math.max(1, times.length);

  const rate = seriesTimes(requests.data);
  const rateLine = [{
    key: 'rps',
    label: t('analytics.metrics.requestsPerSecond'),
    color: 'var(--color-chart-1)',
    values: (requests.data?.Series?.[0]?.Points ?? []).map((point) => point.RequestsPerSecond),
  }];

  const title = direction === 'in' ? t('analytics.charts.bytesInPerSecond') : t('analytics.charts.bytesOutPerSecond');
  const summary = sentence(title, windowText, [
    totals ? `${t('analytics.metrics.bytesIn')} ${formatters.bytes(totals.BytesIn)}` : null,
    totals ? `${t('analytics.metrics.bytesOut')} ${formatters.bytes(totals.BytesOut)}` : null,
  ]);

  const sizeColumns = [
    { key: 'Operation', label: t('analytics.columns.api'), render: (row) => <span className="mono">{row.Operation}</span> },
    { key: 'Protocol', label: t('analytics.columns.protocol'), render: (row) => protocolLabel(row.Protocol) },
    { key: 'Count', label: t('analytics.columns.requests'), align: 'right', render: (row) => formatters.number(row.Count) },
    { key: 'reqAvg', label: t('analytics.columns.requestAvg'), unit: 'bytes', value: (row) => row.RequestBytesAverage, align: 'right', render: (row) => formatters.bytes(row.RequestBytesAverage === null ? null : Math.round(row.RequestBytesAverage)) },
    { key: 'reqP95', label: t('analytics.columns.requestP95'), unit: 'bytes', value: (row) => row.RequestBytesP95, align: 'right', render: (row) => formatters.bytes(row.RequestBytesP95 === null ? null : Math.round(row.RequestBytesP95)) },
    { key: 'resAvg', label: t('analytics.columns.responseAvg'), unit: 'bytes', value: (row) => row.ResponseBytesAverage, align: 'right', render: (row) => formatters.bytes(row.ResponseBytesAverage === null ? null : Math.round(row.ResponseBytesAverage)) },
    { key: 'resP95', label: t('analytics.columns.responseP95'), unit: 'bytes', value: (row) => row.ResponseBytesP95, align: 'right', render: (row) => formatters.bytes(row.ResponseBytesP95 === null ? null : Math.round(row.ResponseBytesP95)) },
    {
      key: 'bytes',
      label: t('analytics.columns.totalBytes'),
      unit: 'bytes',
      value: (row) => row.BytesIn + row.BytesOut,
      align: 'right',
      render: (row) => (
        <span title={row.BytesMeasured === false ? t('analytics.metrics.bytesNotMeasured') : undefined}>
          {formatters.bytes(row.BytesIn + row.BytesOut)}
          {row.BytesMeasured === false ? '*' : ''}
        </span>
      ),
    },
  ];

  const histogramFrame = (result, key, scope) => (
    <ChartFrame
      {...scope}
      title={t(`analytics.charts.${key}`)}
      help={t('analytics.charts.distributionHelp')}
      state={frameState(result, catalog, (data) => !data.Bins?.length)}
      summary={result.data ? sentence(t(`analytics.charts.${key}`), windowText, [t('analytics.aria.samples', { count: result.data.Count, formatted: formatters.count(result.data.Count) })]) : ''}
      table={{
        columns: [
          { key: 'LowerBound', label: t('analytics.columns.from'), unit: 'bytes', render: (bin) => formatters.bytes(Math.round(bin.LowerBound)) },
          { key: 'UpperBound', label: t('analytics.columns.to'), unit: 'bytes', render: (bin) => formatters.bytes(Math.round(bin.UpperBound)) },
          { key: 'Count', label: t('analytics.chart.count'), align: 'right', render: (bin) => formatters.number(bin.Count) },
        ],
        rows: result.data?.Bins ?? [],
        rowId: (bin) => bin.LowerBound,
      }}
    >
      <HistogramChart bins={result.data?.Bins ?? []} unit="bytes" ariaLabel={t(`analytics.charts.${key}`)} />
    </ChartFrame>
  );

  return (
    <>
      <KpiRow
        items={[
          { key: 'in', label: t('analytics.metrics.bytesIn'), value: formatters.bytes(totals?.BytesIn), note: totals ? formatters.byteRate(totals.BytesIn / seconds) : null },
          { key: 'out', label: t('analytics.metrics.bytesOut'), value: formatters.bytes(totals?.BytesOut), note: totals ? formatters.byteRate(totals.BytesOut / seconds) : null },
          { key: 'rps', label: t('analytics.metrics.avgRate'), value: formatters.rate(totals ? totals.Count / seconds : null) },
          { key: 'peak', label: t('analytics.metrics.peakRate'), value: formatters.rate(totals?.PeakRequestsPerSecond) },
        ]}
      />

      <ChartFrame
        title={title}
        legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        summary={summary}
        state={frameState(throughput, catalog, noRequests)}
        actions={
          <Toggle
            label={t('analytics.charts.direction')}
            value={direction}
            onChange={setDirection}
            options={[
              { value: 'in', label: t('analytics.metrics.bytesIn') },
              { value: 'out', label: t('analytics.metrics.bytesOut') },
            ]}
          />
        }
        table={timeTable(times, series, formatters.byteRate, t, formatters)}
      >
        <StackedBarChart times={times} series={series} formatValue={formatters.byteRate} onSelect={select} openIndex={openIndex} ariaLabel={title} />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.metrics.requestsPerSecond')}
        state={frameState(requests, catalog, noRequests)}
        summary={totals ? sentence(t('analytics.metrics.requestsPerSecond'), windowText, [t('analytics.aria.peak', { rate: formatters.rate(totals.PeakRequestsPerSecond), time: formatters.timeShort(totals.PeakBucketStartUtc) })]) : ''}
        table={timeTable(rate.times, rateLine, formatters.rate, t, formatters)}
      >
        <MultiLineChart times={rate.times} series={rateLine} formatValue={formatters.rate} openIndex={rate.openIndex} ariaLabel={t('analytics.metrics.requestsPerSecond')} height={400} />
      </ChartFrame>

      <PanelGrid>
        {histogramFrame(requestSizes, 'requestSizes', requestSizesScope)}
        {histogramFrame(responseSizes, 'responseSizes', responseSizesScope)}
      </PanelGrid>

      <ChartFrame title={t('analytics.charts.payloadsByApi')} help={t('analytics.charts.payloadsByApiHelp')} state={frameState(byApi, catalog, (data) => !data.Rows?.length)} {...byApiScope}>
        <DataTable
          columns={sizeColumns}
          items={byApi.data?.Rows ?? []}
          rowId={(row) => `${row.Protocol}|${row.Operation}`}
          onRowClick={(row) => setFilter('operation', row.Operation)}
          attached
        />
      </ChartFrame>
    </>
  );
}
