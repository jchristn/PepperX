/**
 * A latency or payload size distribution on a logarithmic x axis (extra E9). Percentiles hide bimodal
 * shapes; this shows them. The server sends log-linear bins with adjacent empty bins coalesced, so each
 * bar is placed by its own bounds rather than by index.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { ChartCanvas, niceTicks } from './chartKit.jsx';

/**
 * @param {{LowerBound:number,UpperBound:number,Count:number}[]} bins
 * @param {'ms'|'bytes'} unit
 */
export default function HistogramChart({ bins, unit, ariaLabel, height = 220 }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const formatBound = unit === 'bytes' ? formatters.bytes : formatters.latency;
  const usable = (bins ?? []).filter((bin) => bin.UpperBound > 0);
  const floor = Math.max(1e-6, Math.min(...usable.map((bin) => (bin.LowerBound > 0 ? bin.LowerBound : bin.UpperBound / 2))));
  const top = Math.max(...usable.map((bin) => bin.UpperBound), floor * 10);
  const logMin = Math.log10(floor);
  const logMax = Math.log10(top);
  // The plot box comes from ChartCanvas, which sizes it to the chart's measured width.
  const xIn = (box) => (value) => box.left + ((Math.log10(Math.max(floor, value)) - logMin) / Math.max(1e-9, logMax - logMin)) * box.width;
  const { ceiling, ticks } = niceTicks(Math.max(0, ...usable.map((bin) => bin.Count)));
  const total = usable.reduce((sum, bin) => sum + bin.Count, 0);

  const describe = (index) => {
    const bin = usable[index];
    return {
      title: `${formatBound(bin.LowerBound)} - ${formatBound(bin.UpperBound)}`,
      rows: [
        `${t('analytics.chart.count')}: ${formatters.number(bin.Count)}`,
        `${t('analytics.chart.share')}: ${formatters.percentOne(total ? bin.Count / total : 0)}`,
      ],
    };
  };

  // Decade ticks under the bars (1 ms, 10 ms, 100 ms, ...), the conventional log-axis labels.
  const decades = [];
  for (let power = Math.ceil(logMin); power <= Math.floor(logMax); power += 1) decades.push(10 ** power);

  return (
    <ChartCanvas
      height={height}
      count={usable.length}
      yTicks={ticks}
      yCeiling={ceiling}
      formatY={(value) => formatters.count(value)}
      describe={describe}
      ariaLabel={ariaLabel}
      xLabels={usable.map(() => '')}
      columnX={(index, box) => xIn(box)(usable[index].LowerBound > 0 ? usable[index].LowerBound : floor)}
      columnWidthOf={(index, box) => xIn(box)(usable[index].UpperBound) - xIn(box)(usable[index].LowerBound > 0 ? usable[index].LowerBound : floor)}
    >
      {({ box, y, active }) => {
        const xOfValue = xIn(box);
        return (
        <>
          {usable.map((bin, index) => {
            const x1 = xOfValue(bin.LowerBound > 0 ? bin.LowerBound : floor);
            const x2 = xOfValue(bin.UpperBound);
            return (
              <rect
                key={`${bin.LowerBound}-${bin.UpperBound}`}
                x={x1 + 0.5}
                y={y(bin.Count)}
                width={Math.max(1, x2 - x1 - 1)}
                height={Math.max(0, y(0) - y(bin.Count))}
                fill="var(--color-chart-1)"
                opacity={active === index ? 1 : 0.8}
              />
            );
          })}
          {decades.map((value) => (
            <text key={value} className="analytics-chart-label" x={xOfValue(value)} y={height - 8} textAnchor="middle" aria-hidden="true">
              {formatBound(value)}
            </text>
          ))}
        </>
        );
      }}
    </ChartCanvas>
  );
}

/** `ChartFrame` offers a PNG download for frames that hold an SVG chart. */
HistogramChart.isSvgChart = true;
