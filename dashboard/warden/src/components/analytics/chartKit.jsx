/**
 * Shared pieces of the Analytics charts: geometry, axis ticks, and the keyboard and tooltip layer.
 *
 * Every chart is hand-rolled SVG like `ActivityChart` and `values/LineChart`, with colors only from
 * theme tokens. The coordinate space is the chart's measured width in pixels (a `ResizeObserver`), so
 * labels keep their size on a phone and the chart never needs to scroll sideways; before the first
 * measurement (and in tests) it is `WIDTH` wide and scales.
 * `ChartCanvas` adds what those two lack: each bucket is a focusable column with roving `tabIndex`,
 * Left/Right/Home/End move between buckets, Enter selects one, and an HTML tooltip with
 * `role="tooltip"` describes it (Armada's `UsageOverTimeChart`), so no chart depends on a mouse.
 */

import React, { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';

export const WIDTH = 1000;
export const PAD = { top: 14, right: 16, bottom: 26, left: 64 };

export function plotBox(height, { rightAxis = false, width = WIDTH } = {}) {
  const right = rightAxis ? 56 : PAD.right;
  return {
    left: PAD.left,
    right: width - right,
    top: PAD.top,
    bottom: height - PAD.bottom,
    width: width - PAD.left - right,
    height: height - PAD.top - PAD.bottom,
  };
}

/** A "nice" axis ceiling with four or five ticks (1, 2, 2.5, or 5 times a power of ten). */
export function niceTicks(maximum, count = 4) {
  const max = Number.isFinite(maximum) && maximum > 0 ? maximum : 1;
  const raw = max / count;
  const power = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 2.5, 5, 10].map((factor) => factor * power).find((candidate) => candidate >= raw) ?? raw;
  const ceiling = Math.ceil(max / step - 1e-9) * step;
  const ticks = [];
  for (let value = 0; value <= ceiling + step / 2; value += step) ticks.push(Number(value.toPrecision(12)));
  return { ceiling: ceiling || step, ticks };
}

/** Axis label for a bucket time: time of day for short windows, date and time past two days. */
export function useTimeLabel(times) {
  const formatters = useFormatters();
  const span = times.length > 1 ? times[times.length - 1] - times[0] : 0;
  const compound = span > 48 * 3_600_000;
  return (time) => (compound ? `${formatters.monthDay(time)} ${formatters.timeShort(time)}` : formatters.timeShort(time));
}

/**
 * Which bucket indexes get an axis label. Thinned from the width of a real label rather than a guess,
 * because label width varies a lot across locales (ActivityChart does the same).
 */
export function labelInterval(count, sampleLabel, plotWidth) {
  const estimatedPx = String(sampleLabel).length * 6.2 + 18;
  return Math.max(1, Math.ceil(count / Math.max(1, Math.floor(plotWidth / estimatedPx))));
}

/** A path through points, broken at nulls so a gap is drawn as a gap rather than a line to zero. */
export function linePath(values, x, y) {
  let path = '';
  let pen = false;
  values.forEach((value, index) => {
    if (value === null || value === undefined || !Number.isFinite(value)) {
      pen = false;
      return;
    }
    path += `${pen ? 'L' : 'M'}${x(index).toFixed(1)},${y(value).toFixed(1)} `;
    pen = true;
  });
  return path.trim();
}

/**
 * The SVG frame with axes, focusable bucket columns, and the tooltip.
 *
 * @param {number} count Number of buckets.
 * @param {(index:number) => {title:string, rows:string[]}} describe Text for a bucket's tooltip and label.
 * @param {(index:number) => void} [onSelect] Enter or click on a bucket.
 * @param {(index:number) => boolean} [isMarked] Buckets drawn with a hatched band (open bucket).
 */
export function ChartCanvas({
  height,
  count,
  times = [],
  yTicks = [],
  yCeiling = 1,
  formatY = String,
  rightTicks = null,
  describe,
  onSelect = null,
  ariaLabel,
  children,
  xLabels = null,
  columnX = null,
  columnWidthOf = null,
}) {
  const { t } = useTranslation();
  const svgRef = useRef(null);
  const [measured, setMeasured] = useState(null);
  useLayoutEffect(() => {
    const element = svgRef.current;
    if (!element || typeof ResizeObserver === 'undefined') return undefined;
    const update = () => {
      const width = Math.round(element.getBoundingClientRect().width);
      if (width > 0) setMeasured((previous) => (previous === width ? previous : width));
    };
    update();
    const observer = new ResizeObserver(update);
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  const viewWidth = measured ? Math.max(240, measured) : WIDTH;
  const box = plotBox(height, { rightAxis: Boolean(rightTicks), width: viewWidth });
  const [cursor, setCursor] = useState(Math.max(0, count - 1));
  const [hover, setHover] = useState(null);
  const [focused, setFocused] = useState(false);
  const columns = useRef([]);
  const pendingFocus = useRef(false);
  const tooltipId = useId();
  const helpId = useId();
  const timeLabel = useTimeLabel(times);

  useEffect(() => {
    if (cursor > count - 1) setCursor(Math.max(0, count - 1));
  }, [count, cursor]);

  useEffect(() => {
    if (pendingFocus.current) {
      pendingFocus.current = false;
      columns.current[cursor]?.focus();
    }
  }, [cursor]);

  const columnWidth = box.width / Math.max(1, count);
  const xOf = columnX ? (index) => columnX(index, box) : (index) => box.left + index * columnWidth;
  const widthOf = columnWidthOf ? (index) => columnWidthOf(index, box) : () => columnWidth;
  const y = (value) => box.bottom - (Math.max(0, value) / yCeiling) * box.height;

  const onKeyDown = (event) => {
    let next = cursor;
    if (event.key === 'ArrowRight') next = Math.min(count - 1, cursor + 1);
    else if (event.key === 'ArrowLeft') next = Math.max(0, cursor - 1);
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = count - 1;
    else if ((event.key === 'Enter' || event.key === ' ') && onSelect) {
      event.preventDefault();
      onSelect(cursor);
      return;
    } else if (event.key === 'Escape') {
      setFocused(false);
      return;
    } else return;
    event.preventDefault();
    pendingFocus.current = true;
    setFocused(true);
    setCursor(next);
  };

  const shown = hover ?? (focused ? cursor : null);
  const info = shown !== null && shown < count ? describe(shown) : null;
  const sampleLabel = xLabels ? xLabels[0] ?? '' : times.length ? timeLabel(times[0]) : '';
  const interval = labelInterval(count, sampleLabel, box.width);

  return (
    <div className="chart-canvas">
      <p id={helpId} className="visually-hidden">
        {onSelect ? t('analytics.aria.chartHelpSelect') : t('analytics.aria.chartHelp')}
      </p>
      <svg
        ref={svgRef}
        className="analytics-chart"
        width="100%"
        viewBox={`0 0 ${viewWidth} ${height}`}
        preserveAspectRatio="xMidYMid meet"
        role="group"
        aria-label={ariaLabel}
        aria-describedby={helpId}
      >
        {yTicks.map((tick) => (
          <g key={`y${tick}`}>
            <line
              className="analytics-chart-grid"
              x1={box.left}
              x2={box.right}
              y1={y(tick)}
              y2={y(tick)}
              strokeDasharray={tick === 0 ? 'none' : '4,4'}
            />
            <text className="analytics-chart-label" x={box.left - 6} y={y(tick) + 3} textAnchor="end">
              {formatY(tick)}
            </text>
          </g>
        ))}
        {rightTicks
          ? rightTicks.ticks.map((tick) => (
            <text
              key={`r${tick}`}
              className="analytics-chart-label"
              x={box.right + 6}
              y={box.bottom - (tick / rightTicks.ceiling) * box.height + 3}
              textAnchor="start"
            >
              {rightTicks.format(tick)}
            </text>
          ))
          : null}

        {children({ box, y, xOf, columnWidth, active: shown })}

        {Array.from({ length: count }, (_, index) => {
          const label = xLabels ? xLabels[index] : times[index] !== undefined ? timeLabel(times[index]) : '';
          const description = shown === index || cursor === index ? describe(index) : null;
          return (
            <g key={index}>
              <rect
                ref={(element) => {
                  columns.current[index] = element;
                }}
                className={`analytics-chart-column${shown === index ? ' is-active' : ''}`}
                x={xOf(index)}
                y={box.top}
                width={Math.max(1, widthOf(index))}
                height={box.height}
                tabIndex={index === cursor ? 0 : -1}
                role="img"
                aria-label={description ? [description.title, ...description.rows].join(', ') : undefined}
                aria-describedby={shown === index ? tooltipId : undefined}
                onMouseEnter={() => setHover(index)}
                onMouseLeave={() => setHover(null)}
                onFocus={() => {
                  setCursor(index);
                  setFocused(true);
                }}
                onBlur={() => setFocused(false)}
                onKeyDown={onKeyDown}
                onClick={onSelect ? () => onSelect(index) : undefined}
                style={{ cursor: onSelect ? 'pointer' : 'default' }}
              />
              {index % interval === 0 && label ? (
                <text
                  className="analytics-chart-label"
                  x={xOf(index) + widthOf(index) / 2}
                  y={height - 8}
                  textAnchor="middle"
                  aria-hidden="true"
                >
                  {label}
                </text>
              ) : null}
            </g>
          );
        })}
      </svg>
      {info ? (
        <div
          id={tooltipId}
          role="tooltip"
          className="analytics-chart-tooltip"
          style={{ left: `${Math.min(88, Math.max(12, ((xOf(shown) + widthOf(shown) / 2) / viewWidth) * 100))}%` }}
        >
          <div className="analytics-chart-tooltip-title">{info.title}</div>
          {info.rows.map((row) => (
            <div key={row}>{row}</div>
          ))}
        </div>
      ) : null}
    </div>
  );
}

/** A legend entry's swatch: a short line in the series' color and dash pattern. */
export function LegendSwatch({ color, dash = '', area = false }) {
  return (
    <svg className="legend-line" width="22" height="10" aria-hidden="true" focusable="false">
      {area ? (
        <rect x="1" y="1" width="20" height="8" rx="2" fill={color} opacity="0.75" />
      ) : (
        <line x1="1" y1="5" x2="21" y2="5" stroke={color} strokeWidth="3" strokeDasharray={dash || 'none'} />
      )}
    </svg>
  );
}
