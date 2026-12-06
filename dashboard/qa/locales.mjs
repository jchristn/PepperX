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

const LOCALES = LOCALE_CODES;
const ROUTES = [
  ['home', '/'],
  ['containers', '/containers'],
  ['objects-selected', '/objects?container=telemetry'],
  ['search', '/search'],
  ['capacity', '/capacity'],
  ['requests', '/requests'],
  ['observability', '/observability'],
  ['backups', '/backups'],
  ['settings', '/settings'],
];

fs.mkdirSync(OUT, { recursive: true });
const problems = [];
const browser = await chromium.launch();

for (const locale of LOCALES) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript(
    ([endpoint, localeValue]) => {
      window.localStorage.setItem('pepperx.endpoint', endpoint);
      window.localStorage.setItem('pepperx.locale', localeValue);
      window.localStorage.setItem('pepperx.setupDismissed', 'true');
    },
    [ENDPOINT, locale],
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
