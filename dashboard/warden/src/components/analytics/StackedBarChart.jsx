/**
 * N series stacked per bucket (requests by protocol, client and server errors, opened and closed
 * connections). Generalizes `ActivityChart`'s success and failure stack, with an optional line on its
 * own right-hand axis (the error rate on the Errors tab).
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { ChartCanvas, linePath, niceTicks } from './chartKit.jsx';

/**
 * @param {number[]} times Bucket start times in milliseconds.
 * @param {{key:string,label:string,color:string,values:(number|null)[]}[]} series Bottom first.
 * @param {{label:string,color:string,values:(number|null)[],format:(v:number)=>string}} [line]
 * @param {number} [openIndex] The bucket still filling, drawn lighter.
 */
export default function StackedBarChart({
  times,
  series,
  formatValue,
  line = null,
  onSelect = null,
  ariaLabel,
  height = 480,
  openIndex = -1,
}) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const count = times.length;
  const totals = times.map((_, index) => series.reduce((sum, item) => sum + (item.values[index] ?? 0), 0));
  const { ceiling, ticks } = niceTicks(Math.max(0, ...totals));
  const lineMax = line ? Math.max(0, ...line.values.filter((value) => value !== null && value !== undefined)) : 0;
  const lineTicks = line ? niceTicks(lineMax || 0.01) : null;

  const describe = (index) => ({
    title: `${formatters.dateTimeShort(times[index])}${index === openIndex ? ` (${t('analytics.chart.open')})` : ''}`,
    rows: [
      ...series.map((item) => `${item.label}: ${item.values[index] === null ? t('analytics.chart.gap') : formatValue(item.values[index] ?? 0)}`),
      `${t('analytics.chart.total')}: ${formatValue(totals[index])}`,
      ...(line ? [`${line.label}: ${line.values[index] === null ? t('analytics.chart.gap') : line.format(line.values[index])}`] : []),
    ],
  });

  return (
    <ChartCanvas
      height={height}
      count={count}
      times={times}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={formatValue}
      rightTicks={line ? { ...lineTicks, format: line.format } : null}
      describe={describe}
      onSelect={onSelect}
      ariaLabel={ariaLabel}
    >
      {({ box, y, xOf, columnWidth, active }) => {
        const barWidth = Math.min(40, Math.max(1.5, columnWidth * 0.72));
        const lineY = (value) => box.bottom - (value / lineTicks.ceiling) * box.height;
        return (
          <>
            {times.map((time, index) => {
              let base = 0;
              const x = xOf(index) + (columnWidth - barWidth) / 2;
              return (
                <g key={time} opacity={index === openIndex ? 0.55 : active === index ? 1 : 0.88}>
                  {series.map((item) => {
                    const value = item.values[index] ?? 0;
                    if (value <= 0) return null;
                    const top = y(base + value);
                    const bottom = y(base);
                    base += value;
                    return (
                      <rect
                        key={item.key}
                        x={x}
                        y={top}
                        width={barWidth}
                        height={Math.max(0.5, bottom - top)}
                        fill={item.color}
                      />
                    );
                  })}
                </g>
              );
            })}
            {line ? (
              <path
                d={linePath(line.values, (index) => xOf(index) + columnWidth / 2, lineY)}
                fill="none"
                stroke={line.color}
                strokeWidth="2"
                strokeDasharray={line.dash || 'none'}
              />
            ) : null}
          </>
        );
      }}
    </ChartCanvas>
  );
}

/** `ChartFrame` offers a PNG download for frames that hold an SVG chart. */
StackedBarChart.isSvgChart = true;
