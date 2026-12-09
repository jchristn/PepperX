/**
 * Stacked areas over time: used against free capacity per node, bytes by container, keys by value
 * type. A bucket with no reading (`SampleCount: 0`) breaks every band, so a gap stays a gap. An
 * optional reference line marks a limit (`MaxMemoryBytes`).
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { ChartCanvas, niceTicks } from './chartKit.jsx';

/** Contiguous runs of buckets where every series has a value. */
function segments(series, count) {
  const runs = [];
  let start = null;
  for (let index = 0; index <= count; index += 1) {
    const present = index < count && series.every((item) => item.values[index] !== null && item.values[index] !== undefined);
    if (present && start === null) start = index;
    if (!present && start !== null) {
      runs.push([start, index - 1]);
      start = null;
    }
  }
  return runs;
}

export default function StackedAreaChart({
  times,
  series,
  formatValue,
  reference = null,
  onSelect = null,
  ariaLabel,
  height = 480,
}) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const count = times.length;
  const stacked = times.map((_, index) => {
    let sum = 0;
    return series.map((item) => {
      const value = item.values[index];
      if (value === null || value === undefined) return null;
      sum += value;
      return sum;
    });
  });
  const maxTotal = Math.max(0, ...stacked.map((row) => row[row.length - 1] ?? 0), reference?.value ?? 0);
  const { ceiling, ticks } = niceTicks(maxTotal);

  const describe = (index) => ({
    title: formatters.dateTimeShort(times[index]),
    rows: series.map(
      (item) => `${item.label}: ${item.values[index] === null || item.values[index] === undefined ? t('analytics.chart.gap') : formatValue(item.values[index])}`,
    ),
  });

  return (
    <ChartCanvas
      height={height}
      count={count}
      times={times}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={formatValue}
      describe={describe}
      onSelect={onSelect}
      ariaLabel={ariaLabel}
    >
      {({ box, y, xOf, columnWidth }) => {
        const cx = (index) => xOf(index) + columnWidth / 2;
        const runs = segments(series, count);
        return (
          <>
            {series.map((item, seriesIndex) =>
              runs.map(([from, to]) => {
                const top = [];
                const bottom = [];
                for (let index = from; index <= to; index += 1) {
                  top.push(`${cx(index).toFixed(1)},${y(stacked[index][seriesIndex]).toFixed(1)}`);
                  const below = seriesIndex === 0 ? 0 : stacked[index][seriesIndex - 1];
                  bottom.unshift(`${cx(index).toFixed(1)},${y(below).toFixed(1)}`);
                }
                if (from === to) {
                  // A single reading between gaps: draw it as a narrow bar so it is visible.
                  const below = seriesIndex === 0 ? 0 : stacked[from][seriesIndex - 1];
                  return (
                    <rect
                      key={`${item.key}-${from}`}
                      x={cx(from) - 2}
                      y={y(stacked[from][seriesIndex])}
                      width="4"
                      height={Math.max(0.5, y(below) - y(stacked[from][seriesIndex]))}
                      fill={item.color}
                      opacity="0.7"
                    />
                  );
                }
                return (
                  <g key={`${item.key}-${from}`}>
                    <polygon points={[...top, ...bottom].join(' ')} fill={item.color} opacity="0.55" />
                    <polyline points={top.join(' ')} fill="none" stroke={item.color} strokeWidth="1.5" strokeDasharray={item.dash || 'none'} />
                  </g>
                );
              }),
            )}
            {reference ? (
              <g>
                <line className="analytics-chart-reference" x1={box.left} x2={box.right} y1={y(reference.value)} y2={y(reference.value)} />
                <text className="analytics-chart-label" x={box.right - 4} y={y(reference.value) - 4} textAnchor="end">
                  {reference.label}
                </text>
              </g>
            ) : null}
          </>
        );
      }}
    </ChartCanvas>
  );
}

/** `ChartFrame` offers a PNG download for frames that hold an SVG chart. */
StackedAreaChart.isSvgChart = true;
