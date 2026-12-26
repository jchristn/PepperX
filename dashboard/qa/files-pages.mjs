// The Files tab, its dialogs, and the pages that share a container, in either dashboard: the six languages at 1280 and
// 768 px (no key on screen, no page wider than the window), accessibility with axe-core (WCAG A and AA) in both themes,
// one journey with the keyboard alone, and the loading, error, and refused states.
//
//   npm install --no-save playwright axe-core
//   PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/files-pages.mjs /tmp/shots
//
// In Warden's dashboard PEPPERX_ENDPOINT is Warden's REST data plane and PEPPERX_QA_SESSION a session of a tenant
// administrator (warden/qa/tenant.mjs). The container it makes (`qa-pages-...`) is deleted at the end.
import { chromium } from 'playwright';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const OUT = process.argv[2] || 'qa-shots';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://127.0.0.1:8000';
const SESSION = process.env.PEPPERX_QA_SESSION || null;
const ROOT = SESSION ? `${BASE}/dashboard` : BASE;
const TOKEN = SESSION ? JSON.parse(JSON.parse(fs.readFileSync(SESSION, 'utf8')).origins[0].localStorage.find((entry) => entry.name === 'warden.session').value).token : null;
const LOCALES = ['en', 'de', 'es', 'fr', 'ja', 'zh'];
const AXE = fs.readFileSync(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const BOX = `qa-pages-${Date.now().toString(36)}`;
fs.mkdirSync(OUT, { recursive: true });

const catalogs = Object.fromEntries(LOCALES.map((code) => [code, JSON.parse(fs.readFileSync(path.join(here, SESSION ? '../warden/src/i18n' : '../src/i18n', `${code}.json`), 'utf8'))]));
/** The text of a key in a language, as the page has it, so the dialogs open in every language. */
const text = (locale, key, values = {}) => key.split('.').reduce((node, part) => node[part], catalogs[locale]).replace(/\{\{(\w+)\}\}/g, (_, name) => values[name]);

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok: Boolean(ok), detail });
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok || !detail ? '' : `: ${detail}`}`);
};
const api = async (method, route, body) => {
  const response = await fetch(`${ENDPOINT}/v1.0/${route}`, { method, headers: { ...(TOKEN ? { Authorization: `Bearer ${TOKEN}` } : {}), ...(typeof body === 'object' ? { 'Content-Type': 'application/json' } : {}) }, body: typeof body === 'object' ? JSON.stringify(body) : body });
  if (!response.ok) throw new Error(`${method} ${route}: ${response.status} ${await response.text()}`);
};

const browser = await chromium.launch();
const pageErrors = [];
async function open(locale, { theme = 'light', width = 1280 } = {}) {
  const context = await browser.newContext({ viewport: { width, height: 900 }, ...(SESSION ? { storageState: SESSION } : {}) });
  await context.addInitScript(
    ({ endpoint, language, look }) => {
      if (endpoint) localStorage.setItem('pepperx.endpoint', endpoint);
      localStorage.setItem('pepperx.locale', language);
      localStorage.setItem('pepperx.theme', look);
      localStorage.setItem('pepperx.setupDismissed', 'true');
    },
    { endpoint: SESSION ? null : ENDPOINT, language: locale, look: theme },
  );
  const page = await context.newPage();
  page.on('pageerror', (error) => pageErrors.push(String(error)));
  return page;
}

const files = `${ROOT}/data/containers/${BOX}/files`;
const PAGES = [
  ['files', files],
  ['connect', SESSION ? `${ROOT}/data/connect?container=${BOX}` : `${ROOT}/node/clients`],
  ...(SESSION ? [['shares', `${ROOT}/data/shares`]] : [['exports', `${ROOT}/files/exports`], ['smb-shares', `${ROOT}/files/shares`], ['accounts', `${ROOT}/files/accounts`]]),
];
const rowOf = (page, name) => page.locator('tbody tr').filter({ has: page.locator('.file-name').getByText(name, { exact: true }) });
async function menu(page, locale, name, key) {
  // A menu closes when the page scrolls, so the button is brought into view first.
  const button = rowOf(page, name).locator('.action-menu-trigger');
  await button.scrollIntoViewIfNeeded();
  await page.waitForTimeout(250);
  await button.click();
  await page.getByRole('menuitem', { name: text(locale, key), exact: true }).click();
}
/** Dialogs: how each opens, from the Files tab or a page of its own. */
const DIALOGS = [
  ['new-folder', files, (page, locale) => page.getByRole('button', { name: text(locale, 'files.newFolder'), exact: true }).first().click()],
  ['details', files, (page, locale) => menu(page, locale, 'report.txt', 'files.details')],
  ['move', files, (page, locale) => menu(page, locale, 'report.txt', 'files.move')],
  ['delete-file', files, (page, locale) => menu(page, locale, 'report.txt', 'common.delete')],
  ['delete-folder', files, (page, locale) => menu(page, locale, 'photos', 'common.delete')],
  ['create-container', `${ROOT}/data/containers`, (page, locale) => page.getByRole('button', { name: text(locale, 'containers.create') }).first().click()],
  ...(SESSION ? [] : [['export', `${ROOT}/files/exports?add=${BOX}`, async () => {}], ['share', `${ROOT}/files/shares?add=${BOX}`, async () => {}], ['account', `${ROOT}/files/accounts?add=1`, async () => {}]]),
];

const problems = [];
async function look(page, label, locale) {
  await page.waitForTimeout(250);
  const seen = await page.evaluate(() => {
    const dialog = document.querySelector('[role="dialog"], [role="alertdialog"]');
    return {
      overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
      dialogOverflow: dialog ? dialog.scrollWidth - dialog.clientWidth : 0,
      raw: document.body.innerText.match(/\b(?:files|exports|smbShares|smbAccounts|containers|connect|warden|storage|common|errors)\.[a-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)*\b(?!\()/g)?.filter((word) => !/\.(txt|com|test|md|json|jpg)$/.test(word)) ?? [],
      braces: /\{\{\w+\}\}/.test(document.body.innerText),
      lang: document.documentElement.lang,
      // A control past the edge of a page that hides its overflow cannot be reached. In a part that scrolls it can.
      clipped: [...document.querySelectorAll('button, a, input, select')]
        .filter((node) => {
          const box = node.getBoundingClientRect();
          if (!box.width || !box.height || (box.right <= window.innerWidth + 1 && box.left >= -1)) return false;
          for (let up = node.parentElement; up; up = up.parentElement) if (/auto|scroll/.test(getComputedStyle(up).overflowX) && up.scrollWidth > up.clientWidth + 1 && !up.matches('main, .app-content, body, html')) return false;
          return true;
        })
        .map((node) => node.textContent.trim() || node.getAttribute('aria-label') || node.id),
    };
  });
  if (seen.overflow > 1) problems.push(`${label}: the page is ${seen.overflow}px too wide`);
  if (seen.dialogOverflow > 1) problems.push(`${label}: the dialog is ${seen.dialogOverflow}px too wide`);
  if (seen.clipped.length) problems.push(`${label}: cut off: ${seen.clipped.join(', ')}`);
  if (seen.raw.length) problems.push(`${label}: shows ${seen.raw.join(', ')}`);
  if (seen.braces) problems.push(`${label}: shows a placeholder`);
  if (seen.lang !== locale) problems.push(`${label}: lang is ${seen.lang}`);
}
const violations = [];
async function axe(page, label) {
  // Entrance animations change the contrast that is measured.
  await page.waitForTimeout(400);
  await page.evaluate(AXE);
  const found = await page.evaluate(async () => (await window.axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] })).violations.map((entry) => ({ id: entry.id, impact: entry.impact, nodes: entry.nodes.map((node) => `${node.target.join(' ')} ${node.any[0]?.message ?? ''}`) })));
  for (const entry of found) violations.push(`${label}: ${entry.id} (${entry.impact}) ${entry.nodes.length}x ${entry.nodes[0].slice(0, 260)}`);
}
const goto = async (page, url) => {
  await page.goto(url);
  await page.waitForLoadState('networkidle');
};

try {
  await api('PUT', 'containers', { Name: BOX });
  for (const key of ['report.txt', 'photos/2026/a.jpg', 'photos/b.jpg', 'notes/readme.md']) await api('PUT', `containers/${BOX}/object?key=${encodeURIComponent(key)}`, 'x');

  // ------------------------------------------------------------ six languages
  for (const locale of LOCALES) {
    const before = problems.length;
    let count = 0;
    for (const width of [1280, 768]) {
      const page = await open(locale, { width });
      for (const [name, url] of PAGES) {
        await goto(page, url);
        await look(page, `${locale} ${width} ${name}`, locale);
        await page.screenshot({ path: path.join(OUT, `pages-${locale}-${width}-${name}.png`), fullPage: true });
        count += 1;
      }
      for (const [name, url, act] of DIALOGS) {
        await goto(page, url);
        await act(page, locale);
        await page.locator('[role="dialog"], [role="alertdialog"]').first().waitFor();
        await look(page, `${locale} ${width} ${name}`, locale);
        await page.screenshot({ path: path.join(OUT, `pages-${locale}-${width}-${name}.png`) });
        count += 1;
      }
      await page.context().close();
    }
    check(`${locale}: ${count} pages and dialogs at 1280 and 768 px`, problems.length === before, problems.slice(before).join('; '));
  }

  // ------------------------------------------------------------ accessibility
  for (const theme of ['light', 'dark']) {
    const before = violations.length;
    const page = await open('en', { theme });
    for (const [name, url] of PAGES) {
      await goto(page, url);
      await axe(page, `${theme} ${name}`);
    }
    for (const [name, url, act] of DIALOGS) {
      await goto(page, url);
      await act(page, 'en');
      await page.locator('[role="dialog"], [role="alertdialog"]').first().waitFor();
      await axe(page, `${theme} ${name}`);
    }
    check(`axe finds nothing in the ${theme} theme`, violations.length === before, `\n  ${violations.slice(before).join('\n  ')}`);
    await page.context().close();
  }

  // ------------------------------------------------------------ the keyboard alone
  const page = await open('en');
  await goto(page, files);
  const focused = () => page.evaluate(() => document.activeElement?.getAttribute('aria-label') || document.activeElement?.textContent?.trim() || '');
  const tabTo = async (wanted) => {
    for (let step = 0; step < 90; step += 1) {
      if ((await focused()) === wanted) return true;
      await page.keyboard.press('Tab');
    }
    return false;
  };
  check('keyboard: Tab reaches New folder', await tabTo('New folder'));
  await page.keyboard.press('Enter');
  await page.getByRole('dialog').waitFor();
  await page.keyboard.type('by keyboard');
  await page.keyboard.press('Enter');
  await rowOf(page, 'by keyboard').waitFor();
  check('keyboard: the name is typed at once and Enter creates the folder', true);
  check('keyboard: Tab reaches a row menu', await tabTo('Actions for by keyboard'));
  await page.keyboard.press('Enter');
  await page.getByRole('menu').waitFor();
  for (let step = 0; step < 12 && (await focused()) !== 'Delete'; step += 1) await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog');
  await dialog.waitFor();
  const inside = async () => page.evaluate(() => Boolean(document.activeElement?.closest('[role="dialog"], [role="alertdialog"]')));
  let kept = await inside();
  for (let step = 0; step < 8; step += 1) {
    await page.keyboard.press('Tab');
    kept = kept && (await inside());
  }
  check('keyboard: a dialog holds the focus', kept);
  await page.keyboard.press('Escape');
  await dialog.waitFor({ state: 'hidden' });
  check('keyboard: Escape closes it and the focus returns to the row', (await focused()) === 'Actions for by keyboard', await focused());
  await page.keyboard.press('Enter');
  await page.getByRole('menu').waitFor();
  for (let step = 0; step < 12 && (await focused()) !== 'Delete'; step += 1) await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await dialog.waitFor();
  await dialog.getByRole('button', { name: /^Delete/ }).waitFor();
  await tabTo('Delete');
  await page.keyboard.press('Enter');
  await rowOf(page, 'by keyboard').waitFor({ state: 'detached' });
  check('keyboard: the folder is deleted', true);

  // ------------------------------------------------------------ loading, error, refused
  let mode = 'hold';
  let release = () => {};
  const held = new Promise((resolve) => {
    release = resolve;
  });
  await page.route('**/v1.0/containers/*/fs/**', async (route) => {
    if (mode === 'hold') await held;
    if (mode === 'fail') return route.fulfill({ status: 500, headers: { 'Access-Control-Allow-Origin': '*' }, json: { Error: 'InternalError', Message: 'The disk is on fire.' } });
    return route.continue();
  });
  await page.goto(files);
  await page.locator('[aria-busy="true"], .skeleton, .loading, .spinner').first().waitFor();
  check('loading: the page says that it loads', true);
  await page.screenshot({ path: path.join(OUT, 'pages-loading.png') });
  release();
  mode = 'pass';
  await rowOf(page, 'report.txt').waitFor();
  mode = 'fail';
  await page.goto(files);
  await page.getByText('The disk is on fire.').first().waitFor();
  await page.screenshot({ path: path.join(OUT, 'pages-error.png') });
  mode = 'pass';
  await page.getByRole('button', { name: 'Retry' }).first().click();
  await rowOf(page, 'report.txt').waitFor();
  check('error: the page says why, and Retry recovers', true);
  await page.unroute('**/v1.0/containers/*/fs/**');
  check('no page errors', pageErrors.length === 0, pageErrors.join(' | '));
} catch (error) {
  check('the sweep completes', false, String(error).split('\n').slice(0, 6).join(' '));
  for (const [index, context] of browser.contexts().entries()) for (const page of context.pages()) await page.screenshot({ path: path.join(OUT, `pages-failed-${index}.png`) });
} finally {
  await api('DELETE', `containers/${BOX}?force=true`).catch((error) => console.log(`Could not remove ${BOX}: ${error.message}`));
  await browser.close();
}
const failed = results.filter((entry) => !entry.ok);
fs.writeFileSync(path.join(OUT, `${process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : ''}files-pages.json`), JSON.stringify(results, null, 2));
console.log(`\n${results.length - failed.length} of ${results.length} checks passed.`);
process.exit(failed.length ? 1 : 0);
