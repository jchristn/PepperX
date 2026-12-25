// Storage sweep: Cluster, the Storage pages, the pages that show storage (Home, Containers, Capacity), and their
// dialogs, at three widths in both themes. Nothing is changed on the server: every dialog is opened and closed again.
// Reports console errors, sideways overflow, and translation keys that leaked into the page.
//
//   PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/storage.mjs /tmp/shots
import { chromium } from 'playwright';
import fs from 'node:fs';

const OUT = process.argv[2] || 'qa-shots';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://127.0.0.1:8000';
const LOCALE = process.env.PEPPERX_QA_LOCALE || 'en';
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';

const VIEWPORTS = [
  { name: 'desktop', width: 1280, height: 900 },
  { name: 'tablet', width: 768, height: 1024 },
  { name: 'mobile', width: 390, height: 844 },
];

const list = async (path) => (await (await fetch(`${ENDPOINT}/v1.0/admin/storage/${path}`)).json()).Objects ?? [];
const [nodes, jobs, plans] = await Promise.all([list('nodes'), list('jobs?pageSize=1'), list('rebalance/plans?pageSize=1')]);

const ROUTES = [
  ['home', '/'],
  ['cluster', '/cluster'],
  ...(nodes.length ? [['storage-node', `/cluster/storage-nodes/${nodes[0].Id}`]] : []),
  ['storage-node-missing', '/cluster/storage-nodes/stn_none'],
  ['overview', '/storage/overview'],
  ['volumes', '/storage/volumes'],
  ['volumes-none', '/storage/volumes?state=Retired'],
  ['policies', '/storage/policies'],
  ['jobs', '/storage/jobs'],
  ...(jobs.length ? [['job', `/storage/jobs?job=${jobs[0].Id}`]] : []),
  ['all-jobs', '/jobs'],
  ['rebalance', '/storage/rebalance'],
  ...(plans.length ? [['plan', `/storage/rebalance/${plans[0].Id}`]] : []),
  ['containers', '/data/containers'],
  ['backups', '/data/backups'],
  ['capacity', '/node/capacity'],
  ['settings', '/node/settings'],
];

/** Dialogs, opened by the button with this accessible name (a pattern in English; run dialogs with the en locale). */
const DIALOGS = [
  ['add-nodes', '/cluster', [/^Add storage nodes$/]],
  ['drain-node', '/cluster', [/^Actions for storage node/, /^Drain$/]],
  ['drain-volume', '/storage/volumes', [/^Actions for volume/, /^Drain$/]],
  ['new-policy', '/storage/policies', [/^New policy$/]],
  ['edit-policy', '/storage/policies', [/^Actions for policy/, /^Edit/]],
  ['dry-run', '/storage/rebalance', [/^New dry run$/]],
  ['new-container', '/data/containers', [/^(New|Create) container$/]],
];

fs.mkdirSync(OUT, { recursive: true });
const problems = [];
const browser = await chromium.launch();

async function settle(page) {
  await page.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => {});
  await page.waitForTimeout(250);
}

async function inspect(page, label) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  if (overflow > 1) problems.push(`${label}: page overflows by ${overflow}px`);
  const raw = await page.evaluate(() => document.body.innerText.match(/\b(storage|cluster|containers|home|capacity|nav|common)\.[a-z][A-Za-z]+(\.[A-Za-z]+)*\b/g));
  if (raw) problems.push(`${label}: untranslated ${[...new Set(raw)].join(', ')}`);
  if (await page.evaluate(() => /\{\{|NaN|undefined|\[object/.test(document.body.innerText))) problems.push(`${label}: unfilled text`);
  // The shell scrolls inside itself, so a full-page picture needs a window as tall as the content.
  const size = page.viewportSize();
  const height = await page.evaluate(() => Math.max(...[...document.querySelectorAll('main, main *')].map((element) => element.scrollHeight)) + 80);
  if (!label.includes('dialog-') && height > size.height) await page.setViewportSize({ width: size.width, height: Math.min(height, 6000) });
  await page.screenshot({ path: `${OUT}/${label}.png` });
  await page.setViewportSize(size);
}

/** Narrow the sweep while working on one page: `PEPPERX_QA_ONLY=volumes,policies`. */
const ONLY = (process.env.PEPPERX_QA_ONLY || '').split(',').filter(Boolean);
const wanted = ([name]) => !ONLY.length || ONLY.includes(name);

for (const theme of ['light', 'dark']) {
  for (const viewport of VIEWPORTS) {
    const context = await browser.newContext({ viewport: { width: viewport.width, height: viewport.height } });
    await context.addInitScript(
      ([endpoint, themeValue, locale]) => {
        window.localStorage.setItem('pepperx.endpoint', endpoint);
        window.localStorage.setItem('pepperx.theme', themeValue);
        window.localStorage.setItem('pepperx.locale', locale);
        window.localStorage.setItem('pepperx.setupDismissed', 'true');
      },
      [ENDPOINT, theme, LOCALE],
    );
    const page = await context.newPage();
    let label = '';
    page.on('pageerror', (error) => problems.push(`${label}: ${error.message}`));
    page.on('console', (message) => {
      if (message.type() !== 'error') return;
      // The page for a storage node that does not exist asks for it and gets the 404 that it is there to show.
      if (label.includes('storage-node-missing') && /status of 404/.test(message.text())) return;
      problems.push(`${label}: ${message.text()} ${message.location()?.url ?? ''}`);
    });

    for (const [name, route] of ROUTES.filter(wanted)) {
      label = `${PREFIX}${name}-${viewport.name}-${theme}`;
      await page.goto(BASE + route);
      await settle(page);
      await inspect(page, label);
    }

    if (LOCALE === 'en') {
      for (const [name, route, steps] of DIALOGS.filter(wanted)) {
        label = `${PREFIX}dialog-${name}-${viewport.name}-${theme}`;
        await page.goto(BASE + route);
        await settle(page);
        let reached = true;
        for (const step of steps) {
          const control = page.getByRole('button', { name: step }).or(page.getByRole('menuitem', { name: step })).filter({ visible: true }).first();
          if (!(await control.count()) || (await control.getAttribute('aria-disabled')) === 'true' || (await control.isDisabled())) {
            reached = false;
            break;
          }
          // An open menu closes when anything scrolls, so the scrolling is done before the click.
          await control.scrollIntoViewIfNeeded();
          await page.waitForTimeout(100);
          await control.click();
          await page.waitForTimeout(150);
        }
        if (!reached) {
          console.log(`${label}: not offered here`);
          continue;
        }
        await page.waitForTimeout(250);
        if (!(await page.getByRole('dialog').count())) problems.push(`${label}: no dialog opened`);
        await inspect(page, label);
        await page.keyboard.press('Escape');
      }
    }
    await context.close();
  }
}

await browser.close();
console.log(problems.length ? problems.join('\n') : 'No problems.');
process.exitCode = problems.length ? 1 : 0;
