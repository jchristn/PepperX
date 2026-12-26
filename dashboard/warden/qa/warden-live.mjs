/**
 * Warden dashboard visual QA against a live Warden (W16.11): signs in through the login page, visits every page at
 * 1280, 768, and 390 px in the light and dark themes, and opens the D18 dialogs (tenant delete refused, tenant nuke,
 * user form and nuke) and the Proxy page's node details and drain confirmation. It also checks the section tabs: old
 * page URLs land on their tabs, a tab click changes the URL, and Back returns to the previous tab. It fails on a console error, an uncaught page error, a raw i18n key on screen, or a page wider
 * than the viewport, and writes one screenshot per page, width, and theme.
 *
 * Nothing is mocked except `config.json`, which points the app at the servers below. Destructive dialogs are opened
 * and cancelled, never confirmed, except the node drain when `WARDEN_QA_DRAIN=1`: then the first node is drained
 * through the page, the draining state is captured, and the node is resumed through the page, and the multi-delete
 * step, which deletes only the two `qa-bulk-` tenants it creates.
 *
 *   npm install --no-save playwright
 *   npx vite --host 127.0.0.1 --port 3010 --strictPort &
 *   WARDEN_EMAIL=admin@example.com WARDEN_PASSWORD=... node qa/warden-live.mjs
 *
 * | Variable | Default | Meaning |
 * |---|---|---|
 * | `WARDEN_APP` | `http://127.0.0.1:3010` | The dashboard (dev server or `vite preview`) |
 * | `WARDEN_MANAGEMENT` | `http://127.0.0.1:9000` | Warden's management API |
 * | `WARDEN_DATA` | `http://127.0.0.1:8000` | Warden's REST data plane |
 * | `WARDEN_EMAIL`, `WARDEN_PASSWORD` | none | A system administrator |
 * | `WARDEN_TENANT` | the first non-protected tenant | Tenant to switch into for tenant pages |
 * | `WARDEN_QA_OUT` | `qa-output-live` | Screenshot directory |
 * | `WARDEN_QA_WIDTHS`, `WARDEN_QA_THEMES` | `1280,768,390`, `light,dark` | A subset, for a quick pass |
 * | `WARDEN_QA_DRAIN` | off | `1` drains the first node through the Proxy page and resumes it (use a node nobody else needs) |
 * | `WARDEN_QA_PAGES` | every page | A comma-separated subset of pages (paths under `/dashboard/`), for a quick pass |
 * | `WARDEN_QA_PAGES_ONLY` | off | `1` skips the dialogs, the tour, the multi-delete step, and the Proxy dialogs |
 * | `WARDEN_QA_BULK` | off | `1` runs the multi-delete step even with `WARDEN_QA_PAGES_ONLY=1` (it creates two `qa-bulk-` tenants, deletes them from the Tenants page, and nukes the one refused) |
 * | `WARDEN_TENANT_EMAIL`, `WARDEN_TENANT_PASSWORD`, `WARDEN_TENANT_ID` | none | A tenant administrator: when set, a second pass signs in as them and visits the tenant pages (Backups, Snapshots, Users, Analytics, Capacity), and checks that the node pages (Clients, Node settings) and Tenants are neither listed nor open |
 * | `WARDEN_QA_CORS_SHIM` | off | `1` papers over two server CORS defects (see HANDOFF.md) so the pages behind them can be checked: adds `Access-Control-Allow-Origin` to data plane answers Warden builds itself, and collapses the doubled header on the management `/openapi.json`. Off, the run reports them |
 */

import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright';

const APP = process.env.WARDEN_APP || 'http://127.0.0.1:3010';
const MANAGEMENT = process.env.WARDEN_MANAGEMENT || 'http://127.0.0.1:9000';
const DATA = process.env.WARDEN_DATA || 'http://127.0.0.1:8000';
const EMAIL = process.env.WARDEN_EMAIL;
const PASSWORD = process.env.WARDEN_PASSWORD;
const OUT = path.resolve(process.env.WARDEN_QA_OUT || 'qa-output-live');
const WIDTHS = (process.env.WARDEN_QA_WIDTHS || '1280,768,390').split(',').map(Number);
const THEMES = (process.env.WARDEN_QA_THEMES || 'light,dark').split(',');

const ALL_PAGES = [
  'home', 'setup', 'data/containers', 'data/objects', 'data/uploads', 'data/search', 'data/query', 'data/registry', 'data/backups', 'data/snapshots', 'data/shares', 'data/connect',
  'analytics/protocols', 'analytics/latency', 'analytics/errors', 'analytics/hotspots', 'analytics/connections', 'analytics/capacity',
  'tenancy/tenants', 'tenancy/accounts', 'access/users', 'access/credentials', 'access/roles', 'access/permissions',
  'access/role-permissions', 'access/assignments', 'access/effective-permissions', 'activity/requests', 'activity/audit',
  'activity/sessions', 'activity/open-files', 'cluster', 'storage/overview', 'storage/volumes', 'storage/policies', 'storage/jobs', 'storage/rebalance', 'jobs', 'node/capacity', 'node/clients', 'node/settings', 'system/settings', 'system/proxy', 'system/administrators',
  'system/server', 'explorer',
];

/** Old page URLs (before the sections) and the tab each must land on. */
const LEGACY_REDIRECTS = [
  ['users?search=a', 'access/users?search=a'],
  ['node-settings', 'node/settings'],
  ['requests', 'activity/requests'],
  ['tenants', 'tenancy/tenants'],
];
const PAGES = process.env.WARDEN_QA_PAGES ? process.env.WARDEN_QA_PAGES.split(',') : ALL_PAGES;
const PAGES_ONLY = process.env.WARDEN_QA_PAGES_ONLY === '1';

/** The tenant administrator's pass (optional): the pages a tenant sees, and the node pages it must not. */
const TENANT_EMAIL = process.env.WARDEN_TENANT_EMAIL;
const TENANT_PASSWORD = process.env.WARDEN_TENANT_PASSWORD;
const TENANT_ID = process.env.WARDEN_TENANT_ID;
const TENANT_PAGES = ['home', 'data/backups', 'data/snapshots', 'data/shares', 'data/connect', 'access/users', 'analytics/protocols', 'analytics/latency', 'analytics/errors', 'analytics/hotspots', 'node/capacity'];
const NODE_ONLY_PAGES = ['cluster', 'storage/overview', 'storage/policies', 'node/clients', 'node/settings', 'tenancy/tenants'];

const DRAIN = process.env.WARDEN_QA_DRAIN === '1';
const BULK = process.env.WARDEN_QA_BULK === '1';

async function firstTenant() {
  if (process.env.WARDEN_TENANT) return { id: process.env.WARDEN_TENANT };
  const token = await (await fetch(`${MANAGEMENT}/v1.0/token`, { method: 'POST', headers: { 'x-email': EMAIL, 'x-password': PASSWORD } })).json();
  const list = await (await fetch(`${MANAGEMENT}/v1.0/tenants?ordering=NameAscending`, { headers: { Authorization: `Bearer ${token.token}` } })).json();
  return list.objects.find((tenant) => !tenant.isProtected) || list.objects[0];
}

async function signIn(page, email = EMAIL, password = PASSWORD, tenantId = null) {
  await page.goto(`${APP}/`);
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  if (tenantId) await page.getByLabel('Tenant', { exact: true }).fill(tenantId);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL('**/dashboard/home');
}

async function settle(page) {
  await page.waitForLoadState('networkidle');
  await page.waitForTimeout(200);
}

async function check(page, label, failures) {
  const result = await page.evaluate(() => ({
    overflow: document.documentElement.scrollWidth - window.innerWidth,
    rawKeys: (document.body.innerText.match(/\bwarden\.[a-z]+\.[A-Za-z.]+/g) || []).slice(0, 3),
    theme: document.documentElement.getAttribute('data-theme'),
  }));
  if (result.overflow > 1) failures.push(`${label}: ${result.overflow}px wider than the viewport`);
  if (result.rawKeys.length) failures.push(`${label}: raw keys ${result.rawKeys.join(', ')}`);
  return result;
}

/**
 * Open a row menu. The menu closes on any scroll (PepperX's ActionMenu), so the trigger is scrolled into view first
 * and the menu is opened once the table has stopped moving.
 */
async function openRowMenu(page, trigger) {
  await trigger.scrollIntoViewIfNeeded();
  await page.waitForTimeout(250);
  await trigger.click();
  await page.getByRole('menu').waitFor();
}

async function shot(page, name) {
  await page.screenshot({ path: path.join(OUT, `${name.replace(/\//g, '-')}.png`), fullPage: true });
}

/** The Capacity page's tenant view (a system administrator with a tenant chosen). */
async function capacityTenant(page, prefix, failures) {
  await page.goto(`${APP}/dashboard/node/capacity`);
  await settle(page);
  await page.getByRole('tab', { name: 'Tenant' }).click();
  await settle(page);
  if (!(await page.getByText(/What Warden can count for/).count())) failures.push(`${prefix}: the Capacity tenant view did not open`);
  await check(page, `${prefix}/capacity-tenant`, failures);
  await shot(page, `${prefix}-capacity-tenant`);
}

/** Sign in as a tenant administrator, visit the tenant pages, and check the node pages stay closed. */
async function tenantPass(page, prefix, failures) {
  await page.context().clearCookies();
  await page.evaluate(() => window.localStorage.removeItem('warden.session'));
  await signIn(page, TENANT_EMAIL, TENANT_PASSWORD, TENANT_ID);
  let count = 0;
  for (const name of TENANT_PAGES) {
    await page.goto(`${APP}/dashboard/${name}`);
    await settle(page);
    await check(page, `${prefix}/tenant/${name}`, failures);
    if (await page.getByText('Not allowed').count()) failures.push(`${prefix}/tenant/${name}: not allowed for a tenant administrator`);
    await shot(page, `${prefix}-tenant-${name}`);
    count += 1;
  }
  const nav = page.getByRole('navigation', { name: 'Main navigation' });
  if (await nav.getByText('Tenants', { exact: true }).count()) failures.push(`${prefix}/tenant: the sidebar lists Tenants`);
  await page.goto(`${APP}/dashboard/node`);
  await settle(page);
  for (const name of ['Clients', 'Controller settings']) {
    if (await page.locator('.section-tabs').getByText(name, { exact: true }).count()) failures.push(`${prefix}/tenant: the Controller tabs list ${name}`);
  }
  for (const name of NODE_ONLY_PAGES) {
    await page.goto(`${APP}/dashboard/${name}`);
    await settle(page);
    if (!(await page.getByText('Not allowed').count())) failures.push(`${prefix}/tenant/${name}: a tenant administrator can open a node page`);
  }
  return count;
}

/** Open the D18 dialogs on Tenants and Users, screenshot them, and cancel. */
async function dialogs(page, prefix, tenant, failures) {
  await page.goto(`${APP}/dashboard/tenancy/tenants`);
  await settle(page);
  await openRowMenu(page, page.getByRole('button', { name: `Actions for ${tenant.name}` }));
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await page.getByLabel(`Type ${tenant.name} to confirm`).fill(tenant.name);
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click();
  await page.getByText(`${tenant.name} still has containers`).waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: no TenantHasContainers dialog (does ${tenant.name} have containers?)`));
  await check(page, `${prefix}/tenant-delete-refused`, failures);
  await shot(page, `${prefix}-dialog-tenant-delete-refused`);
  await page.getByRole('dialog').getByRole('button', { name: 'Nuke tenant' }).click();
  await page.getByLabel("To confirm, type this tenant ID").fill(tenant.id);
  await check(page, `${prefix}/tenant-nuke`, failures);
  await shot(page, `${prefix}-dialog-tenant-nuke`);
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();

  await page.goto(`${APP}/dashboard/access/users`);
  await settle(page);
  await page.getByRole('button', { name: /Add/ }).first().click();
  await page.getByLabel('System administrator').waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: IsAdmin toggle missing for a system administrator`));
  await shot(page, `${prefix}-dialog-user-form`);
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
  const rowMenu = page.getByRole('button', { name: /^Actions for / }).first();
  if (await rowMenu.count()) {
    await openRowMenu(page, rowMenu);
    const nuke = page.getByRole('menuitem', { name: 'Nuke user' });
    if (await nuke.count()) {
      await nuke.click();
      await check(page, `${prefix}/user-nuke`, failures);
      await shot(page, `${prefix}-dialog-user-nuke`);
      await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
    } else {
      await page.keyboard.press('Escape');
    }
  }
}

/**
 * The Proxy page (W14.5): the first node's details and its drain confirmation, cancelled; with `WARDEN_QA_DRAIN=1`,
 * the drain confirmed, the draining state captured, and the node resumed. Returns the number of screenshots.
 */
async function proxy(page, prefix, failures) {
  await page.goto(`${APP}/dashboard/system/proxy`);
  await settle(page);
  const details = page.getByRole('button', { name: /^Details for / }).first();
  if (!(await details.count())) {
    failures.push(`${prefix}: the Proxy page lists no nodes`);
    return 0;
  }
  if (!(await page.getByText(/are for the replica that answered/).count())) failures.push(`${prefix}: the Proxy page does not name the replica that answered`);
  await details.scrollIntoViewIfNeeded();
  await details.click();
  await page.getByRole('dialog').waitFor();
  await check(page, `${prefix}/proxy-details`, failures);
  await shot(page, `${prefix}-dialog-proxy-details`);
  await page.keyboard.press('Escape');

  const drain = page.getByRole('button', { name: /^Drain / }).first();
  if (!(await drain.count())) {
    failures.push(`${prefix}: no node offers Drain (is one already draining?)`);
    return 1;
  }
  await drain.scrollIntoViewIfNeeded();
  await drain.click();
  await page.getByRole('dialog').getByText('Drain controller?').waitFor();
  await check(page, `${prefix}/proxy-drain`, failures);
  await shot(page, `${prefix}-dialog-proxy-drain`);
  if (!DRAIN) {
    await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
    return 2;
  }
  await page.getByRole('dialog').getByRole('button', { name: 'Drain' }).click();
  await page.getByText(/ is draining\.$/).waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: no drain toast`));
  const resume = page.getByRole('button', { name: /^Resume / }).first();
  await resume.waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: the drained node offers no Resume`));
  await page.waitForTimeout(300);
  await check(page, `${prefix}/proxy-draining`, failures);
  await shot(page, `${prefix}-proxy-draining`);
  await resume.scrollIntoViewIfNeeded();
  await resume.click();
  await page.getByRole('dialog').getByRole('button', { name: 'Resume' }).click();
  await page.getByText(/ is back in rotation\.$/).waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: no resume toast`));
  await page.getByRole('button', { name: /^Drain / }).first().waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: the node did not return to rotation`));
  return 3;
}

/** The tour (W16.10): started from Home, its card and highlighted target checked on the first two steps. */
async function tour(page, prefix, failures) {
  await page.goto(`${APP}/dashboard/home`);
  await settle(page);
  await page.getByRole('button', { name: 'Take the tour' }).click();
  await page.getByRole('dialog', { name: 'Welcome to Warden' }).waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: the tour did not start`));
  await check(page, `${prefix}/tour-welcome`, failures);
  await shot(page, `${prefix}-tour-welcome`);
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByRole('button', { name: 'Next' }).click();
  if ((await page.locator('.warden-tour-target').count()) !== 1) failures.push(`${prefix}: the tour step has no highlighted target`);
  await check(page, `${prefix}/tour-tenant`, failures);
  await shot(page, `${prefix}-tour-tenant`);
  await page.getByRole('button', { name: 'End tour' }).click();
}

/**
 * The section tabs: every old page URL lands on its tab, the tab strip names the active tab, a tab click changes
 * the URL, and Back returns to the previous tab.
 */
async function navigation(page, prefix, failures) {
  for (const [from, to] of LEGACY_REDIRECTS) {
    await page.goto(`${APP}/dashboard/${from}`);
    await page.waitForURL(`**/dashboard/${to}`, { timeout: 5000 }).catch(() => failures.push(`${prefix}: /dashboard/${from} did not land on /dashboard/${to} (${page.url()})`));
  }
  await page.goto(`${APP}/dashboard/access`);
  await page.waitForURL('**/dashboard/access/users', { timeout: 5000 }).catch(() => failures.push(`${prefix}: /dashboard/access did not open its first tab`));
  await settle(page);
  const strip = page.getByRole('navigation', { name: 'Access pages' });
  await strip.getByRole('link', { name: 'Roles' }).click();
  await page.waitForURL('**/dashboard/access/roles', { timeout: 5000 }).catch(() => failures.push(`${prefix}: the Roles tab did not change the URL`));
  await settle(page);
  if ((await strip.locator('[aria-current="page"]').textContent()) !== 'Roles') failures.push(`${prefix}: the Roles tab is not marked current`);
  await check(page, `${prefix}/access-roles-tab`, failures);
  await shot(page, `${prefix}-nav-access-roles`);
  await page.goBack();
  await page.waitForURL('**/dashboard/access/users', { timeout: 5000 }).catch(() => failures.push(`${prefix}: Back did not return to the Users tab`));
}

/** A management call with a system administrator's token, for the setup and cleanup around a page step. */
async function management(method, route, body) {
  const { token } = await (await fetch(`${MANAGEMENT}/v1.0/token`, { method: 'POST', headers: { 'x-email': EMAIL, 'x-password': PASSWORD } })).json();
  const response = await fetch(`${MANAGEMENT}${route}`, {
    method,
    headers: { Authorization: `Bearer ${token}`, ...(body ? { 'Content-Type': 'application/json' } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await response.text();
  return { status: response.status, json: text ? JSON.parse(text) : null, token };
}

/**
 * Multi-delete (the shared table checkboxes): two throwaway tenants are created through the API, one of them with a
 * container, and both are deleted from the Tenants page. The empty one goes; the other is refused
 * (`TenantHasContainers`), named in the failure list, and stays selected. Checks the system tenant's disabled
 * checkbox and its reason, the bar, and the typed-count confirmation, then nukes the leftover tenant through the API.
 * Returns the number of screenshots.
 */
async function multiDelete(page, prefix, failures) {
  const stamp = `qa-bulk-${prefix}-${Date.now().toString(36)}`;
  const empty = (await management('PUT', '/v1.0/tenants', { name: `${stamp}-empty` })).json;
  const full = await management('PUT', '/v1.0/tenants', { name: `${stamp}-full` });
  await fetch(`${DATA}/v1.0/containers`, {
    method: 'PUT',
    headers: { Authorization: `Bearer ${full.token}`, 'x-tenant-guid': full.json.id, 'Content-Type': 'application/json' },
    body: JSON.stringify({ Name: 'keep' }),
  });

  await page.goto(`${APP}/dashboard/tenancy/tenants`);
  await settle(page);
  const system = page.getByRole('checkbox', { name: /cannot be selected: The system tenant cannot be deleted$/ });
  if (!(await system.count())) failures.push(`${prefix}: the system tenant's checkbox is not disabled with its reason`);
  else if ((await system.first().getAttribute('title')) !== 'The system tenant cannot be deleted') failures.push(`${prefix}: the system tenant's checkbox has no tooltip`);
  await check(page, `${prefix}/bulk-tenants`, failures);
  await shot(page, `${prefix}-bulk-tenants`);

  await page.getByLabel('Search', { exact: true }).fill(stamp);
  await page.getByRole('button', { name: 'Apply' }).click();
  await settle(page);
  await page.getByRole('checkbox', { name: 'Select every row on this page' }).check();
  await page.getByText('2 selected').waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: selecting the page did not select both throwaway tenants`));
  await check(page, `${prefix}/bulk-selected`, failures);
  await shot(page, `${prefix}-bulk-selected`);

  await page.getByRole('button', { name: 'Delete selected' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByText('Delete the selected records (2)? This cannot be undone.').waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: the confirmation does not name the count`));
  await dialog.getByLabel('Type 2 to confirm').fill('2');
  await check(page, `${prefix}/bulk-confirm`, failures);
  await shot(page, `${prefix}-bulk-confirm`);
  await dialog.getByRole('button', { name: 'Delete selected' }).click();

  const alert = page.getByRole('alert').filter({ hasText: 'could not be deleted and stay selected' });
  await alert.waitFor({ timeout: 10000 }).catch(() => failures.push(`${prefix}: no partial-failure report`));
  if (!(await alert.getByText(`${stamp}-full`).count())) failures.push(`${prefix}: the failure list does not name ${stamp}-full`);
  await page.getByText('1 selected').waitFor({ timeout: 5000 }).catch(() => failures.push(`${prefix}: the refused tenant is not still selected`));
  if (await page.locator('.data-table').getByText(`${stamp}-empty`, { exact: true }).count()) failures.push(`${prefix}: the deleted tenant is still listed`);
  await page.waitForTimeout(300);
  await check(page, `${prefix}/bulk-partial`, failures);
  await shot(page, `${prefix}-bulk-partial`);
  await page.getByRole('button', { name: 'Clear selection' }).click();

  if ((await management('GET', `/v1.0/tenants/${empty.id}`)).status !== 404) failures.push(`${prefix}: ${stamp}-empty was not deleted`);
  await management('DELETE', `/v1.0/tenants/${full.json.id}/nuke?confirm=${full.json.id}`);
  return 4;
}

/** See `WARDEN_QA_CORS_SHIM`. Only answers that lack a usable `Access-Control-Allow-Origin` are touched. */
async function corsShim(context) {
  const fix = async (route) => {
    if (route.request().method() === 'OPTIONS') return route.fallback();
    const response = await route.fetch();
    const headers = { ...response.headers() };
    const origin = headers['access-control-allow-origin'];
    if (origin && !origin.includes(',')) return route.fulfill({ response });
    headers['access-control-allow-origin'] = '*';
    return route.fulfill({ response, headers });
  };
  await context.route(`${DATA}/**`, fix);
  await context.route(`${MANAGEMENT}/openapi.json`, fix);
}

async function run() {
  if (!EMAIL || !PASSWORD) throw new Error('Set WARDEN_EMAIL and WARDEN_PASSWORD to a system administrator.');
  fs.mkdirSync(OUT, { recursive: true });
  const tenant = await firstTenant();
  const browser = await chromium.launch();
  const failures = [];
  let screenshots = 0;

  for (const theme of THEMES) {
    for (const width of WIDTHS) {
      const prefix = `${theme}-${width}`;
      const context = await browser.newContext({ viewport: { width, height: 900 } });
      await context.addInitScript(
        ({ value, tenantId }) => {
          window.localStorage.setItem('pepperx.theme', value);
          window.localStorage.setItem('warden.activeTenant', JSON.stringify(tenantId));
        },
        { value: theme, tenantId: tenant.id },
      );
      await context.route('**/config.json', (route) =>
        route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ managementUrl: MANAGEMENT, dataUrl: DATA, developmentCredentials: [] }) }),
      );
      if (process.env.WARDEN_QA_CORS_SHIM === '1') await corsShim(context);
      const page = await context.newPage();
      const problems = [];
      page.on('console', (message) => {
        if (message.type() === 'error') problems.push(message.text());
      });
      page.on('pageerror', (error) => problems.push(`pageerror: ${error.message}`));
      page.on('response', (response) => {
        if (response.status() >= 500) problems.push(`${response.status()} ${response.request().method()} ${response.url()}`);
      });

      await signIn(page);
      for (const name of PAGES) {
        await page.goto(`${APP}/dashboard/${name}`);
        await settle(page);
        const result = await check(page, `${prefix}/${name}`, failures);
        if (result.theme !== theme) failures.push(`${prefix}/${name}: data-theme is ${result.theme}`);
        await shot(page, `${prefix}-${name}`);
        screenshots += 1;
      }
      if (!PAGES_ONLY || BULK) screenshots += await multiDelete(page, prefix, failures);
      if (!PAGES_ONLY) {
        await capacityTenant(page, prefix, failures);
        screenshots += 1;
        await dialogs(page, prefix, tenant, failures);
        screenshots += 4;
        await tour(page, prefix, failures);
        screenshots += 2;
        await navigation(page, prefix, failures);
        screenshots += 1;
        screenshots += await proxy(page, prefix, failures);
      }
      if (TENANT_EMAIL && TENANT_PASSWORD && TENANT_ID) screenshots += await tenantPass(page, prefix, failures);

      const unexpected = problems.filter((problem) => !/404 \(Not Found\)|Failed to load resource/.test(problem));
      failures.push(...unexpected.map((problem) => `${prefix}: ${problem}`));
      await context.close();
    }
  }

  await browser.close();
  if (failures.length) {
    console.error(`Live QA failed (${failures.length}):\n${failures.map((line) => `  ${line}`).join('\n')}`);
    process.exit(1);
  }
  console.log(`Live QA passed: ${PAGES.length} pages${TENANT_EMAIL ? `, ${TENANT_PAGES.length} tenant pages` : ''}, the D18 dialogs, and the Proxy dialogs${DRAIN ? ' (with a drain and resume)' : ''} at ${WIDTHS.join(', ')} px in ${THEMES.join(' and ')}; ${screenshots} screenshots in ${OUT}.`);
}

run().catch((error) => {
  console.error(error);
  process.exit(1);
});
