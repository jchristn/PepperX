/**
 * Containers and objects: container and object (key) counts over time, objects and bytes by
 * container, and keys by value type over time.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import StackedAreaChart from '@components/analytics/StackedAreaChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { styleForSeries } from '@utils/analytics.js';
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

const last = (values) => values.filter((value) => value !== null).pop() ?? null;

export default function InventoryPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, setFilter } = useAnalytics();

  const counts = useGauges(['ContainerCount', 'ObjectCount']);
  const perContainer = useGauges(['ContainerObjects', 'ContainerBytes'], { groupBy: 'container', top: 8 });
  const types = useGauges(['KeysByType'], { groupBy: 'valueType' });
  const live = useLive();
  const countsNote = useGaugeNote(['ContainerCount', 'ObjectCount']);
  const perContainerNote = useGaugeNote(['ContainerObjects', 'ContainerBytes']);
  const typesNote = useGaugeNote(['KeysByType']);

  const times = gaugeTimes(counts.data);
  const select = useSelectBucket(times);
  const windowText = useWindowText(counts.data);
  const containerLine = [{ key: 'containers', label: t('analytics.metrics.containers'), color: 'var(--color-chart-1)', values: gaugeValues(gaugeSeries(counts.data, 'ContainerCount')[0]) }];
  const objectLine = [{ key: 'objects', label: t('analytics.metrics.objects'), color: 'var(--color-chart-2)', values: gaugeValues(gaugeSeries(counts.data, 'ObjectCount')[0]) }];

  const typeTimes = gaugeTimes(types.data);
  const typeSeries = gaugeSeries(types.data, 'KeysByType').map((item, index) => ({
    key: item.Dimension ?? `t${index}`,
    label: t(`valueTypes.${item.Dimension}`, { defaultValue: item.Dimension ?? '' }),
    ...styleForSeries(item.Dimension, index),
    values: gaugeValues(item),
  }));

  const containerRows = gaugeSeries(perContainer.data, 'ContainerObjects').map((item) => {
    const bytes = gaugeSeries(perContainer.data, 'ContainerBytes').find((entry) => entry.Dimension === item.Dimension);
    return { name: item.Dimension, objects: last(gaugeValues(item)), bytes: last(gaugeValues(bytes)) };
  }).sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0));

  const capacity = live.data?.Capacity;

  return (
    <>
      <KpiRow
        items={[
          { key: 'containers', label: t('analytics.metrics.containers'), value: formatters.number(capacity?.ContainerCount) },
          { key: 'objects', label: t('analytics.metrics.objects'), value: formatters.count(capacity?.ObjectCount) },
          { key: 'logical', label: t('analytics.metrics.logicalBytes'), value: formatters.bytes(capacity?.LogicalBytes) },
          { key: 'types', label: t('analytics.metrics.valueTypes'), value: formatters.number(types.data ? typeSeries.length : null) },
        ]}
      />

      <PanelGrid>
        <ChartFrame
          title={t('analytics.metrics.containers')}
          state={frameState(counts, catalog, noReadings)}
          note={countsNote}
          summary={sentence(t('analytics.metrics.containers'), windowText, [formatters.number(last(containerLine[0].values) ?? 0)])}
          table={timeTable(times, containerLine, formatters.number, t, formatters)}
        >
          <MultiLineChart times={times} series={containerLine} formatValue={formatters.count} onSelect={select} ariaLabel={t('analytics.metrics.containers')} height={200} />
        </ChartFrame>
        <ChartFrame
          title={t('analytics.metrics.objects')}
          state={frameState(counts, catalog, noReadings)}
          note={countsNote}
          summary={sentence(t('analytics.metrics.objects'), windowText, [formatters.count(last(objectLine[0].values) ?? 0)])}
          table={timeTable(times, objectLine, formatters.number, t, formatters)}
        >
          <MultiLineChart times={times} series={objectLine} formatValue={formatters.count} onSelect={select} ariaLabel={t('analytics.metrics.objects')} height={200} />
        </ChartFrame>
      </PanelGrid>

      <ChartFrame
        title={t('analytics.charts.keysByType')}
        legend={typeSeries.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        state={frameState(types, catalog, noReadings)}
        note={typesNote}
        summary={sentence(t('analytics.charts.keysByType'), windowText, typeSeries.slice(0, 3).map((item) => `${item.label} ${formatters.count(last(item.values) ?? 0)}`))}
        table={timeTable(typeTimes, typeSeries, formatters.number, t, formatters)}
      >
        <StackedAreaChart times={typeTimes} series={typeSeries} formatValue={formatters.count} ariaLabel={t('analytics.charts.keysByType')} />
      </ChartFrame>

      <ChartFrame title={t('analytics.charts.byContainer')} help={t('analytics.charts.rowSetsContainer')} state={frameState(perContainer, catalog, noReadings)} note={perContainerNote}>
        <DataTable
          columns={[
            { key: 'name', label: t('analytics.columns.container'), render: (row) => row.name },
            { key: 'objects', label: t('analytics.metrics.objects'), align: 'right', render: (row) => formatters.number(row.objects) },
            { key: 'bytes', label: t('analytics.columns.bytes'), unit: 'bytes', align: 'right', render: (row) => formatters.bytes(row.bytes) },
          ]}
          items={containerRows}
          rowId={(row) => row.name}
          onRowClick={(row) => (row.name && row.name !== '(other)' ? setFilter('container', row.name) : null)}
          attached
        />
      </ChartFrame>
    </>
  );
}
