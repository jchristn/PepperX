/**
 * Active multipart uploads: active uploads and staged bytes over time; initiated, completed, aborted,
 * and expired per bucket; and the live list, linking each container to the Uploads page.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import KeyLabel from '@components/analytics/KeyLabel.jsx';
import {
  KpiRow,
  PanelGrid,
  gaugeSeries,
  gaugeTimes,
  gaugeValues,
  noReadings,
  sentence,
  timeTable,
  useGauges,
  useLive,
  useSelectBucket,
  useWindowText,
  useGaugeNote,
} from './panelKit.jsx';

const EVENTS = [
  ['MultipartInitiated', 'initiated', 'var(--color-chart-1)'],
  ['MultipartCompleted', 'completed', 'var(--color-chart-2)'],
  ['MultipartAborted', 'aborted', 'var(--color-chart-3)'],
  ['MultipartExpired', 'expired', 'var(--color-chart-6)'],
];

export default function UploadsPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, params } = useAnalytics();

  const levels = useGauges(['MultipartUploadsActive', 'MultipartStagedBytes']);
  const events = useGauges(EVENTS.map(([metric]) => metric));
  // `maxUploads` is 1 to 100 (contract clarification 21).
  const live = useLive({ maxUploads: 100 });
  const levelsNote = useGaugeNote(['MultipartUploadsActive', 'MultipartStagedBytes']);
  const eventsNote = useGaugeNote(EVENTS.map(([metric]) => metric));

  const times = gaugeTimes(levels.data);
  const select = useSelectBucket(times);
  const active = [{ key: 'active', label: t('analytics.metrics.activeUploads'), color: 'var(--color-chart-1)', values: gaugeValues(gaugeSeries(levels.data, 'MultipartUploadsActive')[0]) }];
  const staged = [{ key: 'staged', label: t('analytics.metrics.stagedBytes'), color: 'var(--color-chart-4)', values: gaugeValues(gaugeSeries(levels.data, 'MultipartStagedBytes')[0]) }];
  const eventTimes = gaugeTimes(events.data);
  const eventSeries = EVENTS.map(([metric, key, color]) => ({
    key,
    label: t(`analytics.metrics.${key}`),
    color,
    values: gaugeValues(gaugeSeries(events.data, metric)[0], { counter: true }),
  }));
  const windowText = useWindowText(levels.data);
  // `live` takes no filters, so the list follows the container filter here.
  const uploads = (live.data?.MultipartUploads ?? []).filter((upload) => !params.container || upload.ContainerName === params.container);
  const stagedNow = uploads.reduce((sum, upload) => sum + (upload.StagedBytes ?? 0), 0);

  return (
    <>
      <KpiRow
        items={[
          { key: 'active', label: t('analytics.metrics.activeUploads'), value: formatters.number(live.data ? (params.container ? uploads.length : live.data.MultipartUploadCount) : null) },
          { key: 'staged', label: t('analytics.metrics.stagedBytes'), value: formatters.bytes(live.data ? stagedNow : null) },
          ...eventSeries.slice(0, 2).map((item) => ({ key: item.key, label: item.label, value: formatters.count(events.data ? Math.round(item.values.reduce((sum, value) => sum + (value ?? 0), 0)) : null) })),
        ]}
      />

      <PanelGrid>
        <ChartFrame
          title={t('analytics.metrics.activeUploads')}
          state={frameState(levels, catalog, noReadings)}
          note={levelsNote}
          summary={sentence(t('analytics.metrics.activeUploads'), windowText, [t('analytics.aria.uploadsNow', { count: live.data?.MultipartUploadCount ?? 0, formatted: formatters.number(live.data?.MultipartUploadCount ?? 0) })])}
          table={timeTable(times, active, formatters.number, t, formatters)}
        >
          <MultiLineChart times={times} series={active} formatValue={formatters.count} onSelect={select} ariaLabel={t('analytics.metrics.activeUploads')} height={400} />
        </ChartFrame>
        <ChartFrame
          title={t('analytics.metrics.stagedBytes')}
          state={frameState(levels, catalog, noReadings)}
          note={levelsNote}
          summary={sentence(t('analytics.metrics.stagedBytes'), windowText, [formatters.bytes(stagedNow)])}
          table={timeTable(times, staged, formatters.bytes, t, formatters)}
        >
          <MultiLineChart times={times} series={staged} formatValue={formatters.bytes} onSelect={select} ariaLabel={t('analytics.metrics.stagedBytes')} height={400} />
        </ChartFrame>
      </PanelGrid>

      <ChartFrame
        title={t('analytics.charts.uploadEvents')}
        legend={eventSeries.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        state={frameState(events, catalog, noReadings)}
        note={eventsNote}
        summary={sentence(t('analytics.charts.uploadEvents'), windowText, eventSeries.map((item) => `${item.label} ${formatters.count(Math.round(item.values.reduce((sum, value) => sum + (value ?? 0), 0)))}`))}
        table={timeTable(eventTimes, eventSeries, (value) => formatters.number(Math.round(value)), t, formatters)}
      >
        <StackedBarChart times={eventTimes} series={eventSeries} formatValue={(value) => formatters.count(Math.round(value))} ariaLabel={t('analytics.charts.uploadEvents')} height={400} />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.liveUploads')}
        help={t('analytics.charts.liveUploadsHelp')}
        state={frameState(live, catalog, (data) => !data.MultipartUploads?.length)}
        emptyMessage={t('analytics.empty.noUploads')}
      >
        <DataTable
          columns={[
            {
              key: 'ContainerName',
              label: t('analytics.columns.container'),
              render: (row) => (
                <Link className="link-text" to={`/data/uploads?container=${encodeURIComponent(row.ContainerName)}`}>
                  {row.ContainerName}
                </Link>
              ),
            },
            { key: 'Key', label: t('analytics.columns.key'), render: (row) => <KeyLabel value={row.Key} base64={row.KeyBase64} /> },
            { key: 'UploadId', label: t('analytics.columns.uploadId'), render: (row) => <CopyableId value={row.UploadId} /> },
            { key: 'InitiatedUtc', label: t('analytics.columns.initiated'), render: (row) => formatters.relative(row.InitiatedUtc) },
            { key: 'ExpiresUtc', label: t('analytics.columns.expires'), render: (row) => formatters.dateTimeShort(row.ExpiresUtc) },
            { key: 'PartCount', label: t('analytics.columns.parts'), align: 'right', render: (row) => formatters.number(row.PartCount) },
            { key: 'StagedBytes', label: t('analytics.columns.bytes'), unit: 'bytes', align: 'right', render: (row) => formatters.bytes(row.StagedBytes) },
          ]}
          items={uploads}
          rowId={(row) => row.UploadId}
          attached
        />
      </ChartFrame>
    </>
  );
}
