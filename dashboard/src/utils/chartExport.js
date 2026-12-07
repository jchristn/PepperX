/**
 * Chart downloads for the Analytics page: CSV from a chart's data table and PNG from its SVG.
 *
 * Everything here works in an insecure context (plain http, any host): no Web Share API, no
 * `navigator.clipboard`, nothing that needs `window.isSecureContext`. A file is a `Blob` handed to a
 * temporary `<a download>` through an object URL, which is revoked afterwards.
 */

/** RFC 4180 field: quoted when it holds a comma, a quote, CR, or LF; quotes doubled. */
export function csvField(value) {
  if (value === null || value === undefined) return '';
  let text;
  if (typeof value === 'number') text = Number.isFinite(value) ? String(value) : '';
  else if (value instanceof Date) text = value.toISOString();
  else text = String(value);
  return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
}

/** CSV text: a header row and one row per record, CRLF line ends (RFC 4180). */
export function toCsv(header, rows) {
  return [header, ...rows].map((row) => row.map(csvField).join(',')).join('\r\n') + '\r\n';
}

/** A UTF-8 CSV blob with a byte order mark, so Excel reads non-ASCII text correctly. */
export function csvBlob(text) {
  return new Blob(['﻿', text], { type: 'text/csv;charset=utf-8' });
}

/** Plain text of a rendered label (a string, a number, or a React element such as a sort header). */
export function textOf(node) {
  if (node === null || node === undefined || typeof node === 'boolean') return '';
  if (typeof node === 'string' || typeof node === 'number') return String(node);
  if (Array.isArray(node)) return node.map(textOf).join('');
  if (typeof node === 'object' && node.props) {
    if (typeof node.props.label === 'string') return node.props.label;
    return textOf(node.props.children);
  }
  return '';
}

/**
 * The raw value of one table cell, for CSV: the column's `value(row)` when it has one; else the row's
 * own field under the column key (ISO strings and numbers pass through unformatted); a binary key as
 * `base64:<value>`; and only as a last resort the rendered text.
 */
export function rawCell(column, row) {
  if (typeof column.value === 'function') {
    const value = column.value(row);
    return value instanceof Date ? value.toISOString() : value;
  }
  if (column.key === 'Key' && row && (row.Key === null || row.Key === undefined) && row.KeyBase64) return `base64:${row.KeyBase64}`;
  if (row && Object.prototype.hasOwnProperty.call(row, column.key)) {
    const value = row[column.key];
    if (value === null || ['string', 'number', 'boolean'].includes(typeof value)) return value;
  }
  return column.render ? textOf(column.render(row)) : '';
}

/**
 * CSV for a table model (`{ columns, rows }`, the shape `ChartFrame`'s data table uses). Column headers
 * carry their unit: "Used (bytes)". `unitLabel(unit)` translates a unit key.
 */
export function tableCsv(table, unitLabel = (unit) => unit) {
  const columns = table?.columns ?? [];
  const header = columns.map((column) => {
    const label = textOf(column.label) || column.key;
    return column.unit ? `${label} (${unitLabel(column.unit)})` : label;
  });
  const rows = (table?.rows ?? []).map((row) => columns.map((column) => rawCell(column, row)));
  return toCsv(header, rows);
}

/** ASCII-only slug: letters, digits, and single hyphens. */
export function slug(text, fallback = 'chart') {
  const value = String(text ?? '')
    .normalize('NFKD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 48);
  return value || fallback;
}

/** `pepperx-<view>-<chart>-<range>-<yyyyMMdd-HHmmss>.<ext>`, local time, safe characters only. */
export function exportFileName({ view, chart, range, extension, now = new Date() }) {
  const pad = (value) => String(value).padStart(2, '0');
  const stamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
  return `pepperx-${slug(view, 'analytics')}-${slug(chart)}-${slug(range, 'custom')}-${stamp}.${extension}`;
}

/** Save a blob as a file: object URL, a temporary `<a download>`, then the URL is revoked. */
export function downloadBlob(blob, filename, doc = document) {
  const url = URL.createObjectURL(blob);
  const anchor = doc.createElement('a');
  anchor.href = url;
  anchor.download = filename;
  anchor.rel = 'noopener';
  anchor.style.display = 'none';
  doc.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  // Revoked on the next tick: some browsers start the download only after the click handler returns.
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** Style properties copied onto every SVG element, so the image does not depend on the page's CSS. */
const SVG_STYLE_PROPERTIES = [
  'fill', 'fill-opacity', 'stroke', 'stroke-width', 'stroke-dasharray', 'stroke-opacity', 'stroke-linecap',
  'stroke-linejoin', 'opacity', 'font-size', 'font-weight', 'font-style', 'text-anchor', 'dominant-baseline',
  'visibility', 'display',
];

const SYSTEM_FONTS = "-apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif";

/**
 * A standalone copy of an on-screen SVG: computed styles inlined (theme variables resolved to colors),
 * system fonts, explicit pixel size, and nothing that loads from outside, so drawing it does not taint
 * a canvas.
 */
export function standaloneSvg(svg, view = window) {
  const clone = svg.cloneNode(true);
  const sources = [svg, ...svg.querySelectorAll('*')];
  const targets = [clone, ...clone.querySelectorAll('*')];
  sources.forEach((source, index) => {
    const target = targets[index];
    if (!target || !target.setAttribute) return;
    const computed = view.getComputedStyle(source);
    const declarations = SVG_STYLE_PROPERTIES.map((property) => {
      const value = computed.getPropertyValue(property);
      return value ? `${property}:${value}` : null;
    }).filter(Boolean);
    declarations.push(`font-family:${SYSTEM_FONTS}`);
    target.setAttribute('style', declarations.join(';'));
    target.removeAttribute('class');
    target.removeAttribute('tabindex');
  });
  // Anything that could load from outside goes.
  clone.querySelectorAll('image, foreignObject, use').forEach((element) => element.remove());
  const rect = svg.getBoundingClientRect();
  const width = Math.max(1, Math.round(rect.width || Number(svg.getAttribute('width')) || 600));
  const height = Math.max(1, Math.round(rect.height || Number(svg.getAttribute('height')) || 300));
  clone.setAttribute('xmlns', 'http://www.w3.org/2000/svg');
  clone.setAttribute('width', String(width));
  clone.setAttribute('height', String(height));
  return { markup: new XMLSerializer().serializeToString(clone), width, height };
}

/** Load SVG markup as an image from a data URL (same origin, no taint). */
export function loadSvgImage(markup) {
  return new Promise((resolve, reject) => {
    const image = new Image();
    image.onload = () => resolve(image);
    image.onerror = () => reject(new Error('The chart image could not be drawn.'));
    image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(markup)}`;
  });
}

/** Wrap text into lines that fit a width. */
function wrap(context, text, width) {
  const words = String(text).split(/(\s+)/);
  const lines = [];
  let line = '';
  for (const word of words) {
    const next = line + word;
    if (line && context.measureText(next).width > width) {
      lines.push(line.trim());
      line = word.trimStart();
    } else {
      line = next;
    }
  }
  if (line.trim()) lines.push(line.trim());
  return lines;
}

/**
 * Draw a chart to a PNG blob: a solid background, a caption (title, then range and filters), the
 * legend, and every SVG of the chart at its on-screen position, at `scale` (device pixel ratio, at
 * least 2). `createCanvas` and `loadImage` are injectable for tests.
 *
 * @param {{ svgs: {markup:string,width:number,height:number,x:number,y:number}[], width:number, height:number }} layout
 * @param {{ title:string, subtitle:string, legend:{label:string,color:string}[], background:string, text:string, muted:string, scale:number }} options
 */
export async function renderPng(layout, options, { createCanvas = () => document.createElement('canvas'), loadImage = loadSvgImage } = {}) {
  const scale = Math.max(2, options.scale || 1);
  const padding = 20;
  const width = Math.max(320, Math.ceil(layout.width + padding * 2));
  const measureCanvas = createCanvas();
  const measure = measureCanvas.getContext('2d');
  measure.font = `600 16px ${SYSTEM_FONTS}`;
  const titleLines = wrap(measure, options.title || '', width - padding * 2);
  measure.font = `13px ${SYSTEM_FONTS}`;
  const subtitleLines = options.subtitle ? wrap(measure, options.subtitle, width - padding * 2) : [];
  const legend = options.legend ?? [];
  const legendHeight = legend.length ? 22 : 0;
  const captionHeight = titleLines.length * 22 + subtitleLines.length * 18 + legendHeight + 8;
  const height = Math.ceil(padding + captionHeight + layout.height + padding);

  const canvas = createCanvas();
  canvas.width = Math.round(width * scale);
  canvas.height = Math.round(height * scale);
  const context = canvas.getContext('2d');
  context.scale(scale, scale);
  context.fillStyle = options.background || '#ffffff';
  context.fillRect(0, 0, width, height);

  let y = padding;
  context.textBaseline = 'top';
  context.fillStyle = options.text || '#111111';
  context.font = `600 16px ${SYSTEM_FONTS}`;
  for (const line of titleLines) {
    context.fillText(line, padding, y);
    y += 22;
  }
  context.fillStyle = options.muted || options.text || '#555555';
  context.font = `13px ${SYSTEM_FONTS}`;
  for (const line of subtitleLines) {
    context.fillText(line, padding, y);
    y += 18;
  }
  if (legend.length) {
    let x = padding;
    for (const item of legend) {
      const labelWidth = context.measureText(item.label).width;
      if (x + 18 + labelWidth > width - padding && x > padding) break;
      context.fillStyle = item.color || options.text || '#111111';
      context.fillRect(x, y + 3, 12, 10);
      context.fillStyle = options.text || '#111111';
      context.fillText(item.label, x + 16, y + 1);
      x += 16 + labelWidth + 14;
    }
    y += legendHeight;
  }
  y += 8;

  for (const svg of layout.svgs) {
    const image = await loadImage(svg.markup);
    context.drawImage(image, padding + svg.x, y + svg.y, svg.width, svg.height);
  }

  return new Promise((resolve, reject) => {
    canvas.toBlob((blob) => (blob && blob.size ? resolve(blob) : reject(new Error('The PNG could not be created.'))), 'image/png');
  });
}

/** The layout of every chart SVG inside a container, relative to its top left corner. */
export function chartLayout(container, view = window, selector = 'svg.analytics-chart') {
  const svgs = [...container.querySelectorAll(selector)];
  const origin = container.getBoundingClientRect();
  const placed = svgs.map((svg) => {
    const rect = svg.getBoundingClientRect();
    return { ...standaloneSvg(svg, view), x: Math.max(0, rect.left - origin.left), y: Math.max(0, rect.top - origin.top) };
  });
  const width = Math.max(1, ...placed.map((item) => item.x + item.width));
  const height = Math.max(1, ...placed.map((item) => item.y + item.height));
  return { svgs: placed, width, height };
}

/** A CSS color for a value that may be a theme variable (`var(--color-chart-1)`), resolved on `element`. */
export function resolveColor(value, element, view = window) {
  const match = /^var\((--[\w-]+)\)$/.exec(String(value || '').trim());
  if (!match) return value;
  return view.getComputedStyle(element).getPropertyValue(match[1]).trim() || '#888888';
}
