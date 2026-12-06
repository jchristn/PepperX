/**
 * A small SVG line chart for time-series samples and t-digest quantiles.
 *
 * Hand-rolled like ActivityChart, for the same reason: a charting library would outweigh the view.
 * It draws in a fixed coordinate space with `width="100%"` so it is fluid without a resize observer,
 * and every color comes from a theme token.
 */

import React from 'react';

const WIDTH = 640;
const HEIGHT = 220;
const PAD_LEFT = 56;
const PAD_RIGHT = 12;
const PAD_TOP = 12;
const PAD_BOTTOM = 28;

/** Compute the drawable path and axis ticks for a list of `{ x, y }` points (pure, for testing). */
export function chartGeometry(points) {
  const valid = (points ?? []).filter((point) => Number.isFinite(point.x) && Number.isFinite(point.y));
  if (valid.length === 0) return null;

  const xs = valid.map((point) => point.x);
  const ys = valid.map((point) => point.y);
  let minX = Math.min(...xs);
  let maxX = Math.max(...xs);
  let minY = Math.min(...ys);
  let maxY = Math.max(...ys);
  if (minX === maxX) {
    minX -= 1;
    maxX += 1;
  }
  if (minY === maxY) {
    minY -= 1;
    maxY += 1;
  }

  const plotWidth = WIDTH - PAD_LEFT - PAD_RIGHT;
  const plotHeight = HEIGHT - PAD_TOP - PAD_BOTTOM;
  const sx = (x) => PAD_LEFT + ((x - minX) / (maxX - minX)) * plotWidth;
  const sy = (y) => PAD_TOP + plotHeight - ((y - minY) / (maxY - minY)) * plotHeight;

  const path = valid.map((point, index) => `${index === 0 ? 'M' : 'L'}${sx(point.x).toFixed(1)},${sy(point.y).toFixed(1)}`).join(' ');
  const yTicks = [0, 0.5, 1].map((fraction) => ({ value: minY + fraction * (maxY - minY), y: sy(minY + fraction * (maxY - minY)) }));
  const xTicks = [0, 0.5, 1].map((fraction) => ({ value: minX + fraction * (maxX - minX), x: sx(minX + fraction * (maxX - minX)) }));
  const dots = valid.length <= 60 ? valid.map((point) => ({ cx: sx(point.x), cy: sy(point.y), point })) : [];

  return { path, yTicks, xTicks, dots };
}

export default function LineChart({ points, formatX = String, formatY = String, label, emptyMessage = null }) {
  const geometry = chartGeometry(points);
  if (!geometry) return emptyMessage ? <p className="muted">{emptyMessage}</p> : null;

  return (
    <svg
      className="line-chart"
      viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
      width="100%"
      role="img"
      aria-label={label}
      preserveAspectRatio="none"
    >
      {geometry.yTicks.map((tick) => (
        <g key={`y${tick.y}`}>
          <line className="line-chart-grid" x1={PAD_LEFT} x2={WIDTH - PAD_RIGHT} y1={tick.y} y2={tick.y} />
          <text className="line-chart-label" x={PAD_LEFT - 6} y={tick.y + 4} textAnchor="end">
            {formatY(tick.value)}
          </text>
        </g>
      ))}
      {geometry.xTicks.map((tick, index) => (
        <text
          key={`x${tick.x}`}
          className="line-chart-label"
          x={tick.x}
          y={HEIGHT - 8}
          textAnchor={index === 0 ? 'start' : index === 2 ? 'end' : 'middle'}
        >
          {formatX(tick.value)}
        </text>
      ))}
      <path className="line-chart-line" d={geometry.path} />
      {geometry.dots.map((dot) => (
        <circle key={`${dot.cx},${dot.cy}`} className="line-chart-dot" cx={dot.cx} cy={dot.cy} r={2.5}>
          <title>{`${formatX(dot.point.x)}: ${formatY(dot.point.y)}`}</title>
        </circle>
      ))}
    </svg>
  );
}
