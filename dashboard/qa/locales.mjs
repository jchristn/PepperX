// Locale QA: every shipped locale (en, es, fr, de, zh, ja; German has the longest strings, Chinese and
// Japanese the CJK glyphs). Overflow here means a layout that breaks in that language. The list and
// each locale's direction come from the dashboard's locale registry, so a new locale is swept too.
import { chromium } from 'playwright';
import fs from 'node:fs';

import { LOCALE_CODES, directionFor } from '../src/i18n/localeRegistry.js';

const OUT = process.argv[2];
const BASE = process.env.PEPPERX_DASHBOARD || 'http://localhost:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://localhost:8100';
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
// The dev-only analytics mock scenario (see visual.mjs); unset, the Analytics tabs talk to the node.
const ANALYTICS_MOCK = process.env.PEPPERX_ANALYTICS_MOCK || '';
// With the mock, the mode its answers are computed in (Durable or Memory); default: the node's mode.
const ANALYTICS_MOCK_MODE = process.env.PEPPERX_ANALYTICS_MOCK_MODE || '';
const ANALYTICS_TABS = [
  'requests', 'protocols', 'latency', 'errors', 'throughput', 'connections',
  'uploads', 'capacity', 'inventory', 'keyspace', 'hotspots',
];

const LOCALES = LOCALE_CODES;
const ROUTES = [
  ['home', '/'],
  ['containers', '/data/containers'],
  ['objects-selected', '/data/objects?container=telemetry'],
  ['search', '/data/search'],
  ['capacity', '/node/capacity'],
  ['observability', '/analytics/protocols#observability'],
  ['backups', '/data/backups'],
  ['snapshots', '/data/snapshots'],
  ['container-snapshots', '/data/containers/telemetry/snapshots'],
  ['container-lineage', '/data/containers/telemetry/lineage'],
  ['container-files', '/data/containers/telemetry/files'],
  ['nfs-exports', '/files/exports'],
  ['smb-shares', '/files/shares'],
  ['smb-accounts', '/files/accounts'],
  ['open-files', '/files/open-files'],
  ['key-renames', '/files/key-renames'],
  ['uploads-selected', '/data/uploads?container=telemetry'],
  ['clients', '/node/clients'],
  ['settings', '/node/settings'],
  ...ANALYTICS_TABS.map((tab) => [`analytics-${tab}`, `/analytics/${tab}?range=day`]),
];

fs.mkdirSync(OUT, { recursive: true });
const problems = [];
const browser = await chromium.launch();

for (const locale of LOCALES) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript(
    ([endpoint, localeValue, mock, mockMode]) => {
      window.localStorage.setItem('pepperx.endpoint', endpoint);
      window.localStorage.setItem('pepperx.locale', localeValue);
      window.localStorage.setItem('pepperx.setupDismissed', 'true');
      if (mock) window.localStorage.setItem('pepperx.analyticsMock', mock);
      else window.localStorage.removeItem('pepperx.analyticsMock');
      if (mockMode) window.localStorage.setItem('pepperx.analyticsMockMode', mockMode);
      else window.localStorage.removeItem('pepperx.analyticsMockMode');
    },
    [ENDPOINT, locale, ANALYTICS_MOCK, ANALYTICS_MOCK_MODE],
  );

  const page = await context.newPage();
  page.on('pageerror', (error) => problems.push(`[pageerror ${locale}] ${error.message}`));

  for (const [name, route] of ROUTES) {
    await page.goto(BASE + route, { waitUntil: 'networkidle' });
    await page.waitForTimeout(600);

    const state = await page.evaluate(() => ({
      lang: document.documentElement.lang,
      dir: document.documentElement.dir,
      overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    }));

    if (state.overflow > 1) problems.push(`[overflow ${locale}/${name}] ${state.overflow}px`);
    // A translation key printed instead of its text (analytics.metrics.p99, snapshots.kind.Manual, and the like).
    const rawKey = await page.evaluate(() => (document.querySelector('main, .app-content')?.innerText || '').match(/\b(?:analytics\.[a-zA-Z]+\.[a-zA-Z0-9_]+|snapshots\.[a-zA-Z][a-zA-Z0-9_.]*[a-zA-Z0-9])\b/)?.[0] ?? null);
    if (rawKey) problems.push(`[i18n ${locale}/${name}] raw translation key: ${rawKey}`);
    if (state.lang !== locale) problems.push(`[lang ${locale}/${name}] document.lang is "${state.lang}"`);

    const expectedDir = directionFor(locale);
    if (state.dir !== expectedDir) problems.push(`[dir ${locale}/${name}] expected ${expectedDir}, got "${state.dir}"`);

    await page.screenshot({ path: `${OUT}/${PREFIX}${locale}-${name}.png`, fullPage: true });
  }

  await context.close();
}

await browser.close();
fs.writeFileSync(`${OUT}/${PREFIX}locales-report.txt`, problems.join('\n') || 'no problems detected');
console.log(problems.length ? problems.join('\n') : 'CLEAN: all locales render without overflow, lang/dir correct');
