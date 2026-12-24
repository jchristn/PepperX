// Visual QA sweep: every route at three widths in both themes, capturing screenshots plus any
// console error or horizontal-overflow the page produces.
import { chromium } from 'playwright';
import fs from 'node:fs';

const OUT = process.argv[2];
// Prefixes every screenshot name, so a Durable and a Memory sweep can share one directory.
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://localhost:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://localhost:8100';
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

/**
 * A 409 from a snapshot route is a node without snapshots (Snapshots.Enabled off, or no snapshot store): the
 * Snapshots pages show their "not available" state, so it is reported separately, like the analytics 404s.
 */
function isExpectedSnapshot409(message) {
  return /status of 409/.test(message.text()) && /\/v1\.0\/(snapshots|containers\/[^/]+\/(snapshots|snapshot-space|snapshot-schedules|lineage))/.test(message.location()?.url || '');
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
  ['snapshots', '/data/snapshots'],
  ['container-snapshots', '/data/containers/telemetry/snapshots'],
  ['container-lineage', '/data/containers/telemetry/lineage'],
  ['container-key-renames', '/data/containers/telemetry/key-renames'],
  ['key-renames', '/files/key-renames'],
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
      else if (isExpectedSnapshot409(message)) notes.push(`[snapshots-409 ${theme}/${viewport.name}] ${message.location()?.url}`);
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

// Multi-delete on the Containers page (the shared table checkboxes), at 1280 and 390 px in both themes. Each pass
// creates three `qa-bulk-` containers (one holding an object, so the confirmation asks for the count), selects them,
// deletes one behind the page's back so the run shows a partial failure, and deletes the rest from the page. It
// touches only the containers it creates. Set PEPPERX_QA_BULK=0 to skip it.
async function nodeCall(method, path, body, contentType = 'application/json') {
  const response = await fetch(`${ENDPOINT}${path}`, {
    method,
    headers: body === undefined ? {} : { 'Content-Type': contentType },
    body: body === undefined ? undefined : typeof body === 'string' ? body : JSON.stringify(body),
  });
  return response.status;
}

if (process.env.PEPPERX_QA_BULK !== '0') {
  for (const theme of ['light', 'dark']) {
    for (const viewport of VIEWPORTS.filter((entry) => entry.name !== 'tablet')) {
      const label = `${theme}/${viewport.name}/bulk`;
      const stamp = `qa-bulk-${theme}-${viewport.name}-${Date.now().toString(36)}`;
      const names = [`${stamp}-a`, `${stamp}-b`, `${stamp}-c`];
      for (const name of names) await nodeCall('PUT', '/v1.0/containers', { Name: name });
      await nodeCall('PUT', `/v1.0/containers/${names[1]}/object?key=keep`, 'kept', 'text/plain');

      const context = await browser.newContext({ viewport: { width: viewport.width, height: viewport.height } });
      await context.addInitScript(
        ([endpoint, themeValue]) => {
          window.localStorage.setItem('pepperx.endpoint', endpoint);
          window.localStorage.setItem('pepperx.theme', themeValue);
          window.localStorage.setItem('pepperx.setupDismissed', 'true');
        },
        [ENDPOINT, theme],
      );
      const page = await context.newPage();
      page.on('console', (message) => {
        // The container deleted behind the page's back answers 404 on purpose.
        if (message.type() === 'error' && !/status of 404/.test(message.text())) problems.push(`[console ${label}] ${message.text()}`);
      });
      page.on('pageerror', (error) => problems.push(`[pageerror ${label}] ${error.message}`));
      const shot = (name) => page.screenshot({ path: `${OUT}/${PREFIX}${theme}-${viewport.name}-${name}.png`, fullPage: true });

      await page.goto(`${BASE}/data/containers`, { waitUntil: 'networkidle' });
      for (const name of names) await page.getByRole('checkbox', { name: `Select ${name}` }).check();
      if (!(await page.getByText('3 selected').count())) problems.push(`[bulk ${label}] the bar does not count three rows`);
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      if (overflow > 1) problems.push(`[overflow ${label}] ${overflow}px horizontal scroll`);
      await shot('bulk-selected');

      await nodeCall('DELETE', `/v1.0/containers/${names[2]}`);
      await page.getByRole('button', { name: 'Delete selected' }).click();
      const dialog = page.getByRole('dialog');
      if (!(await dialog.getByText('Delete the selected records (3)? This cannot be undone.').count())) problems.push(`[bulk ${label}] the confirmation does not name the count`);
      await dialog.getByLabel('Type 3 to confirm').fill('3');
      await shot('bulk-confirm');
      await dialog.getByRole('button', { name: 'Delete selected' }).click();

      const report = page.getByRole('alert').filter({ hasText: 'could not be deleted' });
      await report.waitFor({ timeout: 10000 }).catch(() => problems.push(`[bulk ${label}] no partial-failure report`));
      if (!(await report.getByText(names[2]).count())) problems.push(`[bulk ${label}] the failure list does not name ${names[2]}`);
      await page.waitForTimeout(500);
      await shot('bulk-partial');
      for (const name of names.slice(0, 2)) {
        if ((await nodeCall('GET', `/v1.0/containers/${name}`)) !== 404) problems.push(`[bulk ${label}] ${name} was not deleted`);
      }
      await context.close();
    }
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
