// Visual QA sweep: every route at three widths in both themes, capturing screenshots plus any
// console error or horizontal-overflow the page produces.
import { chromium } from 'playwright';
import fs from 'node:fs';

const OUT = process.argv[2];
// Prefixes every screenshot name, so a Durable and a Memory sweep can share one directory.
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://127.0.0.1:8100';
// The dev-only analytics mock (`data`, `empty`, `disabled`, `partial`, `nokeys`), for nodes that do not
// serve /v1.0/admin/analytics yet. Unset, the Analytics tabs talk to the node.
const ANALYTICS_MOCK = process.env.PEPPERX_ANALYTICS_MOCK || '';
// With the mock, the mode its answers are computed in (Durable or Memory); default: the node's mode.
const ANALYTICS_MOCK_MODE = process.env.PEPPERX_ANALYTICS_MOCK_MODE || '';

/** Every Analytics tab (M25.10), plus a deep link with filters and a custom window. */
const ANALYTICS_TABS = [
  'requests', 'protocols', 'latency', 'errors', 'throughput', 'connections',
  'uploads', 'capacity', 'inventory', 'keyspace', 'hotspots',
];
const ANALYTICS_ROUTES = [
  ...ANALYTICS_TABS.map((tab) => [`analytics-${tab}`, `/analytics/${tab}?range=day`]),
  ['analytics-latency-deeplink', '/analytics/latency?range=week&protocol=Resp&operation=GET&latency=ttfb'],
  ['analytics-protocols-window', `/analytics/protocols?range=hour&from=${encodeURIComponent(new Date(Date.now() - 1_800_000).toISOString())}&to=${encodeURIComponent(new Date(Date.now() - 1_740_000).toISOString())}`],
];

/**
 * A 404 from an analytics route is the "not available on this node" state working as designed on a
 * node without the routes, not a page error, so it is reported separately.
 */
function isExpectedAnalytics404(message) {
  return /status of 404/.test(message.text()) && /\/v1\.0\/admin\/analytics/.test(message.location()?.url || '');
}

const VIEWPORTS = [
  { name: 'desktop', width: 1280, height: 900 },
  { name: 'tablet', width: 768, height: 1024 },
  { name: 'mobile', width: 390, height: 844 },
];

const ROUTES = [
  ['home', '/'],
  ['data', '/data'],
  ['containers', '/data/containers'],
  ['objects', '/data/objects'],
  ['objects-selected', '/data/objects?container=telemetry'],
  ['container-objects', '/data/containers/telemetry'],
  ['uploads', '/data/uploads'],
  ['uploads-selected', '/data/uploads?container=telemetry'],
  ['search', '/data/search'],
  ['query', '/data/query'],
  ['backups', '/data/backups'],
  ['node', '/node'],
  ['capacity', '/node/capacity'],
  ['clients', '/node/clients'],
  ['settings', '/node/settings'],
  ['requests-redirect', '/requests'],
  ['observability', '/analytics/protocols#observability'],
  ['explorer', '/explorer'],
  // Old top-level URLs redirect to their tabs.
  ['containers-redirect', '/containers/telemetry'],
  ['capacity-redirect', '/capacity'],
  ['settings-redirect', '/settings#analytics-settings'],
  ...ANALYTICS_ROUTES,
];

fs.mkdirSync(OUT, { recursive: true });
const problems = [];
const notes = [];

const browser = await chromium.launch();

for (const theme of ['light', 'dark']) {
  for (const viewport of VIEWPORTS) {
    const context = await browser.newContext({ viewport: { width: viewport.width, height: viewport.height } });
    await context.addInitScript(
      ([endpoint, themeValue, mock, mockMode]) => {
        window.localStorage.setItem('pepperx.endpoint', endpoint);
        window.localStorage.setItem('pepperx.theme', themeValue);
        window.localStorage.setItem('pepperx.setupDismissed', 'true');
        if (mock) window.localStorage.setItem('pepperx.analyticsMock', mock);
        else window.localStorage.removeItem('pepperx.analyticsMock');
        if (mockMode) window.localStorage.setItem('pepperx.analyticsMockMode', mockMode);
        else window.localStorage.removeItem('pepperx.analyticsMockMode');
      },
      [ENDPOINT, theme, ANALYTICS_MOCK, ANALYTICS_MOCK_MODE],
    );

    const page = await context.newPage();
    page.on('console', (message) => {
      if (message.type() !== 'error') return;
      if (isExpectedAnalytics404(message)) notes.push(`[analytics-404 ${theme}/${viewport.name}] ${message.location()?.url}`);
      else problems.push(`[console ${theme}/${viewport.name}] ${message.text()}`);
    });
    page.on('pageerror', (error) => problems.push(`[pageerror ${theme}/${viewport.name}] ${error.message}`));

    for (const [name, route] of ROUTES) {
      await page.goto(BASE + route, { waitUntil: 'networkidle' });
      await page.waitForTimeout(700);

      const overflow = await page.evaluate(
        () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
      );
      if (overflow > 1) problems.push(`[overflow ${theme}/${viewport.name}/${name}] ${overflow}px horizontal scroll`);

      // Analytics: nothing on the page scrolls sideways, at any width (owner requirement), except a
      // data table that is wider than a phone, which is reported as a note.
      if (name.startsWith('analytics-')) {
        const scrollers = await page.evaluate(() =>
          [...document.querySelectorAll('.analytics-page *')]
            .filter((element) => {
              const style = getComputedStyle(element);
              return ['auto', 'scroll'].includes(style.overflowX) && element.scrollWidth > element.clientWidth + 1;
            })
            .map((element) => ({ table: Boolean(element.closest('.table-wrapper, .chart-frame-table')), name: element.className || element.tagName })),
        );
        for (const scroller of scrollers) {
          if (scroller.table) notes.push(`[table-scroll ${theme}/${viewport.name}/${name}] ${scroller.name}`);
          else problems.push(`[scroll ${theme}/${viewport.name}/${name}] ${scroller.name} scrolls sideways`);
        }
      }

      await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-${viewport.name}-${name}.png`, fullPage: true });
    }

    await context.close();
  }
}

// Connect screen has no endpoint, so it gets its own pass.
for (const theme of ['light', 'dark']) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript((themeValue) => window.localStorage.setItem('pepperx.theme', themeValue), theme);
  const page = await context.newPage();
  await page.goto(`${BASE}/connect`, { waitUntil: 'networkidle' });
  await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-desktop-connect.png`, fullPage: true });
  await context.close();
}

await browser.close();

const report = [problems.join('\n') || 'no problems detected'];
const notFound = notes.filter((note) => note.startsWith('[analytics-404'));
const tableScroll = notes.filter((note) => note.startsWith('[table-scroll'));
if (notFound.length) report.push('', `Expected analytics 404s (node without analytics routes): ${notFound.length}`);
if (tableScroll.length) report.push('', `Data tables wider than the viewport (they scroll inside their frame): ${tableScroll.length}`, ...tableScroll);
fs.writeFileSync(`${OUT}/${PREFIX}visual-report.txt`, report.join('\n'));
console.log(problems.length ? problems.join('\n') : 'CLEAN: no console errors or overflow');
