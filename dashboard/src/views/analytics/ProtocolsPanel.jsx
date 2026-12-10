/**
 * Requests by protocol: stacked bars per bucket by protocol (requests or bytes), a table by protocol
 * (count, share, average and peak requests per second, error rate), and the RESP command family mix
 * (extra E4).
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { argMax, bucketMinutesOf } from '@utils/analytics.js';
import {
  KpiRow,
  ShareBars,
  Toggle,
  chartSeries,
  noRequests,
  sentence,
  seriesTimes,
  timeTable,
  useBreakdown,
  useNotPerContainer,
  useProtocolLabel,
  useSelectBucket,
  useSeries,
  useWindowText,
} from './panelKit.jsx';

export default function ProtocolsPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, params, window } = useAnalytics();
  const protocolLabel = useProtocolLabel();
  const [measure, setMeasure] = useState('requests');

  const requests = useSeries('requests', { groupBy: 'protocol' });
  const bytes = useSeries('throughput', { groupBy: 'protocol' });
  const byProtocol = useBreakdown({ groupBy: 'protocol', orderBy: 'count', limit: 50 });
  const respIncluded = !params.protocol || params.protocol.split(',').includes('Resp');
  const families = useBreakdown({ groupBy: 'commandFamily', protocol: 'Resp', orderBy: 'count', limit: 20 });
  const familiesScope = useNotPerContainer(families);

  const source = measure === 'bytes' ? bytes : requests;
  const { times, openIndex } = seriesTimes(source.data);
  const select = useSelectBucket(times);
  const series = measure === 'bytes'
    ? chartSeries(source.data, 'BytesIn', protocolLabel).map((item, index) => ({
      ...item,
      values: source.data.Series[index].Points.map((point) => (point.BytesIn ?? 0) + (point.BytesOut ?? 0)),
    }))
    : chartSeries(source.data, 'Count', protocolLabel);
  const format = measure === 'bytes' ? formatters.bytes : formatters.count;

  const totals = requests.data?.Totals;
  const windowText = useWindowText(requests.data);
  const seconds = (bucketMinutesOf(requests.data, window.bucketMinutes) * 60) * Math.max(1, times.length);
  const top = [...(byProtocol.data?.Rows ?? [])].sort((a, b) => b.Count - a.Count)[0];
  const summary = sentence(t('analytics.charts.requestsByProtocol'), windowText, [
    t('analytics.aria.requests', { count: totals?.Count ?? 0, formatted: formatters.count(totals?.Count ?? 0) }),
    totals?.PeakBucketStartUtc
      ? t('analytics.aria.peak', { rate: formatters.rate(totals.PeakRequestsPerSecond), time: formatters.timeShort(totals.PeakBucketStartUtc) })
      : null,
    top ? t('analytics.aria.share', { name: protocolLabel(top.Protocol), share: formatters.percentOne(top.SharePercent, { percent: true }) }) : null,
  ]);

  const peakFor = (protocol) => {
    const item = (requests.data?.Series ?? []).find((entry) => entry.Protocol === protocol);
    if (!item) return null;
    const index = argMax(item.Points.map((point) => point.RequestsPerSecond));
    return index >= 0 ? item.Points[index].RequestsPerSecond : null;
  };

  const tableColumns = [
    { key: 'Protocol', label: t('analytics.columns.protocol'), render: (row) => protocolLabel(row.Protocol) },
    { key: 'Count', label: t('analytics.columns.requests'), align: 'right', render: (row) => formatters.number(row.Count) },
    { key: 'SharePercent', label: t('analytics.columns.share'), unit: 'percent', align: 'right', render: (row) => formatters.percentOne(row.SharePercent, { percent: true }) },
    { key: 'avg', label: t('analytics.columns.avgRate'), unit: 'perSecond', value: (row) => row.Count / seconds, align: 'right', render: (row) => formatters.rate(row.Count / seconds) },
    { key: 'peak', label: t('analytics.columns.peakRate'), unit: 'perSecond', value: (row) => peakFor(row.Protocol), align: 'right', render: (row) => formatters.rate(peakFor(row.Protocol)) },
    { key: 'ErrorRate', label: t('analytics.columns.errorRate'), unit: 'ratio', align: 'right', render: (row) => formatters.percentOne(row.ErrorRate) },
  ];

  // The family is the row's Value (contract clarification 1); Operation is null when grouped by family.
  const familyRows = (families.data?.Rows ?? []).map((row) => {
    const family = row.Value ?? row.Operation ?? '?';
    return { key: family, label: family, value: row.Count };
  });

  return (
    <>
      <KpiRow
        items={[
          { key: 'count', label: t('analytics.metrics.requests'), value: formatters.count(totals?.Count) },
          { key: 'peak', label: t('analytics.metrics.peakRate'), value: formatters.rate(totals?.PeakRequestsPerSecond), note: totals?.PeakBucketStartUtc ? formatters.dateTimeShort(totals.PeakBucketStartUtc) : null },
          { key: 'errors', label: t('analytics.metrics.errorRate'), value: formatters.percentOne(totals?.ErrorRate), tone: totals?.ErrorRate > 0.05 ? 'danger' : null },
          { key: 'bytes', label: t('analytics.metrics.bytesInOut'), value: totals ? `${formatters.bytes(totals.BytesIn)} / ${formatters.bytes(totals.BytesOut)}` : '\u2014' },
        ]}
      />

      <ChartFrame
        title={measure === 'bytes' ? t('analytics.charts.bytesByProtocol') : t('analytics.charts.requestsByProtocol')}
        help={t('analytics.charts.requestsByProtocolHelp')}
        legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        summary={summary}
        state={frameState(source, catalog, noRequests)}
        actions={
          <Toggle
            label={t('analytics.charts.measure')}
            value={measure}
            onChange={setMeasure}
            options={[
              { value: 'requests', label: t('analytics.metrics.requests') },
              { value: 'bytes', label: t('analytics.metrics.bytes') },
            ]}
          />
        }
        table={timeTable(times, series, format, t, formatters)}
      >
        <StackedBarChart
          times={times}
          series={series}
          formatValue={format}
          onSelect={select}
          openIndex={openIndex}
          ariaLabel={measure === 'bytes' ? t('analytics.charts.bytesByProtocol') : t('analytics.charts.requestsByProtocol')}
        />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.protocolTable')}
        state={frameState(byProtocol, catalog, (data) => !data.Rows?.length)}
      >
        <DataTable columns={tableColumns} items={byProtocol.data?.Rows ?? []} rowId={(row) => row.Protocol} attached />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.commandFamilies')}
        help={t('analytics.charts.commandFamiliesHelp')}
        state={frameState(families, catalog, (data) => !data.Rows?.length)}
        notApplicable={!respIncluded || familiesScope.notApplicable}
        notApplicableMessage={respIncluded ? familiesScope.notApplicableMessage : t('analytics.empty.respFiltered')}
        summary={familyRows.length ? sentence(t('analytics.charts.commandFamilies'), windowText, familyRows.slice(0, 3).map((row) => `${row.label} ${formatters.count(row.value)}`)) : ''}
      >
        <div className="card-padded">
          <ShareBars rows={familyRows} label={t('analytics.charts.commandFamilies')} formatValue={formatters.count} />
        </div>
      </ChartFrame>
    </>
  );
}
