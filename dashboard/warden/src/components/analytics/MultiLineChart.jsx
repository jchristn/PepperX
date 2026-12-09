/**
 * Several lines over time: percentile lines (p50, p95, p99, p99.9 and a dashed average), gauges such
 * as connections per protocol, or one line per small multiple. Generalizes `values/LineChart`'s
 * `chartGeometry` with gaps (a null value breaks the line, so a missing reading is never drawn as a
 * zero) and an optional reference line for a limit.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { ChartCanvas, linePath, niceTicks } from './chartKit.jsx';

/**
 * @param {{key:string,label:string,color:string,dash?:string,values:(number|null)[]}[]} series
 * @param {{value:number,label:string}} [reference]
 */
export default function MultiLineChart({
  times,
  series,
  formatValue,
  reference = null,
  onSelect = null,
  ariaLabel,
  height = 480,
  openIndex = -1,
}) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const values = series.flatMap((item) => item.values.filter((value) => value !== null && value !== undefined));
  const { ceiling, ticks } = niceTicks(Math.max(0, ...values, reference?.value ?? 0));

  const describe = (index) => ({
    title: `${formatters.dateTimeShort(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: series.map(
      (item) => `${item.label}: ${item.values[index] === null || item.values[index] === undefined ? t('analytics.chart.gap') : formatValue(item.values[index])}`,
    ),
  });

  return (
    <ChartCanvas
      height={height}
      count={times.length}
      times={times}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={formatValue}
      describe={describe}
      onSelect={onSelect}
      ariaLabel={ariaLabel}
    >
      {({ box, y, xOf, columnWidth, active }) => {
        const cx = (index) => xOf(index) + columnWidth / 2;
        return (
          <>
            {reference ? (
              <g>
                <line
                  className="analytics-chart-reference"
                  x1={box.left}
                  x2={box.right}
                  y1={y(reference.value)}
                  y2={y(reference.value)}
                />
                <text className="analytics-chart-label" x={box.right - 4} y={y(reference.value) - 4} textAnchor="end">
                  {reference.label}
                </text>
              </g>
            ) : null}
            {series.map((item) => {
              const isolated = item.values
                .map((value, index) => ({ value, index }))
                .filter(({ value, index }) => value !== null && value !== undefined
                  && (item.values[index - 1] ?? null) === null && (item.values[index + 1] ?? null) === null);
              return (
                <g key={item.key}>
                  <path
                    d={linePath(item.values, cx, y)}
                    fill="none"
                    stroke={item.color}
                    strokeWidth={item.width ?? 2}
                    strokeDasharray={item.dash || 'none'}
                    strokeLinejoin="round"
                  />
                  {isolated.map(({ value, index }) => (
                    <circle key={index} cx={cx(index)} cy={y(value)} r="2.5" fill={item.color} />
                  ))}
                  {active !== null && item.values[active] !== null && item.values[active] !== undefined ? (
                    <circle cx={cx(active)} cy={y(item.values[active])} r="3.5" fill={item.color} />
                  ) : null}
                </g>
              );
            })}
            {openIndex >= 0 ? (
              <rect
                className="analytics-chart-open"
                x={xOf(openIndex)}
                y={box.top}
                width={Math.max(1, columnWidth)}
                height={box.height}
              />
            ) : null}
          </>
        );
      }}
    </ChartCanvas>
  );
}

/** `ChartFrame` offers a PNG download for frames that hold an SVG chart. */
MultiLineChart.isSvgChart = true;
