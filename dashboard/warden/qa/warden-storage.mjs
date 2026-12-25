/**
 * The storage parts of the Warden dashboard against a live Warden with storage nodes behind it (ST18.3, ST24.3, ST24.7).
 *
 * It makes what it needs through the API (tenants, users, policies, and containers named `qa-storage-...`) and removes it
 * at the end, then goes through the pages as three people:
 *
 * - a system administrator: Cluster, a storage node, every Storage page, and Proxy, with their dialogs, at 1280, 768,
 *   and 390 px in both themes; publishing a policy to chosen tenants, to all, and to none, which is read back from the
 *   API; and the audit events;
 * - a tenant administrator: no Cluster or Storage page; a container created with a published policy; the policy changed;
 *   a policy that is no longer offered; one that the cluster cannot meet; the refusal of one withdrawn meanwhile;
 * - a viewer: the protection is shown and nothing can be changed.
 *
 * It fails on a console error, an uncaught page error, a translation key or an unfilled text on screen, a page wider than
 * the viewport, and a dialog that does not keep or return the focus. The last pass visits the pages in every language.
 *
 *   npx vite --host 127.0.0.1 --port 3010 --strictPort &
 *   WARDEN_EMAIL=admin@example.com WARDEN_PASSWORD=... node qa/warden-storage.mjs ./qa-output-storage
 *
 * | Variable | Default | Meaning |
 * |---|---|---|
 * | `WARDEN_APP`, `WARDEN_MANAGEMENT`, `WARDEN_DATA` | `http://127.0.0.1:3010`, `:9000`, `:8000` | The dashboard, the management API, and the REST data plane |
 * | `WARDEN_EMAIL`, `WARDEN_PASSWORD` | none | A system administrator |
 * | `WARDEN_QA_WIDTHS`, `WARDEN_QA_THEMES` | `1280,768,390`, `light,dark` | A subset, for a quick pass |
 * | `WARDEN_QA_LOCALES` | `de,es,fr,ja,zh` | Languages of the last pass; empty skips it |
 * | `WARDEN_QA_DRAIN` | off | `1` drains the last storage node through the page and cancels the drain (a cluster nobody else needs) |
 */

import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright';

const APP = process.env.WARDEN_APP || 'http://127.0.0.1:3010';
const MANAGEMENT = process.env.WARDEN_MANAGEMENT || 'http://127.0.0.1:9000';
const DATA = process.env.WARDEN_DATA || 'http://127.0.0.1:8000';
const EMAIL = process.env.WARDEN_EMAIL;
const PASSWORD = process.env.WARDEN_PASSWORD;
const OUT = path.resolve(process.argv[2] || 'qa-output-storage');
const WIDTHS = (process.env.WARDEN_QA_WIDTHS || '1280,768,390').split(',').map(Number);
const THEMES = (process.env.WARDEN_QA_THEMES || 'light,dark').split(',');
const LOCALES = (process.env.WARDEN_QA_LOCALES ?? 'de,es,fr,ja,zh').split(',').filter(Boolean);
const DRAIN = process.env.WARDEN_QA_DRAIN === '1';

/** Tenants besides the two that take part, so that the tenant choice has more than one page. */
const EXTRA_TENANTS = 14;
const USER_PASSWORD = 'qa-Storage-1';

const problems = [];
let shots = 0;
let label = 'setup';
const fail = (text) => problems.push(`${label}: ${text}`);
const expect = (condition, text) => {
  if (!condition) fail(text);
};

// -------------------------------------------------------------------- the API

async function call(base, method, route, { token, tenant, body, headers = {} } = {}) {
  const response = await fetch(`${base}${route}`, {
    method,
    headers: {
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...(tenant ? { 'x-tenant-guid': tenant } : {}),
      ...(body ? { 'Content-Type': 'application/json' } : {}),
      ...headers,
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await response.text();
  let json = null;
  try {
    json = text ? JSON.parse(text) : null;
  } catch {
    json = text;
  }
  return { status: response.status, json };
}

async function must(...args) {
  const answer = await call(...args);
  if (answer.status >= 300) throw new Error(`${args[1]} ${args[2]} answered ${answer.status}: ${JSON.stringify(answer.json)}`);
  return answer.json;
}

const signInApi = async (email, password, tenant) => (await must(MANAGEMENT, 'POST', '/v1.0/token', { headers: { 'x-email': email, 'x-password': password }, tenant })).token;

const stamp = `qa-storage-${Date.now().toString(36)}`;
const made = { tenants: [], policies: [] };

async function setUp(token, nodes) {
  const tenant = async (name) => {
    const record = await must(MANAGEMENT, 'PUT', '/v1.0/tenants', { token, body: { name: `${stamp}-${name}` } });
    made.tenants.push(record);
    return record;
  };
  const acme = await tenant('acme');
  const globex = await tenant('globex');
  for (let index = 1; index <= EXTRA_TENANTS; index += 1) await tenant(`t${String(index).padStart(2, '0')}`);

  const user = (body) => must(MANAGEMENT, 'PUT', `/v1.0/tenants/${acme.id}/users`, { token, body: { password: USER_PASSWORD, ...body } });
  await user({ email: 'admin@qa-storage.test', isTenantAdmin: true });
  const viewer = await user({ email: 'viewer@qa-storage.test' });
  await must(MANAGEMENT, 'PUT', `/v1.0/tenants/${acme.id}/userroleassignments`, { token, body: { userId: viewer.id, roleId: 'rol_builtin_viewer' } });

  const policy = async (name, fields) => {
    const record = await must(DATA, 'POST', '/v1.0/admin/storage/policies', { token, body: { Name: `${stamp}-${name}`, FailureDomainLevel: 'Host', ...fields } });
    made.policies.push(record);
    return record;
  };
  const policies = {
    archive: await policy('archive', { Scheme: 'ErasureCoding', DataShards: 2, ParityShards: 1 }),
    pairs: await policy('pairs', { Scheme: 'Replication', Copies: 2 }),
    old: await policy('old', { Scheme: 'Replication', Copies: 2 }),
    // One copy on every host, so that it cannot be met while a storage node is drained.
    wide: await policy('wide', { Scheme: 'Replication', Copies: Math.min(8, nodes.length) }),
  };
  const publish = (record) => must(MANAGEMENT, 'PUT', `/v1.0/protection-policies/${record.Id}/publication`, { token, body: { scope: 'tenants', tenantIds: [acme.id] } });
  await publish(policies.pairs);
  await publish(policies.old);
  await publish(policies.wide);
  const container = (name, fields) => must(DATA, 'PUT', '/v1.0/containers', { token, tenant: acme.id, body: { Name: name, ...fields } });
  await container('qa-media', {});
  await container('qa-history', { ProtectionPolicyId: policies.old.Id });
  await fetch(`${DATA}/v1.0/containers/qa-media/object?key=hello`, { method: 'PUT', headers: { Authorization: `Bearer ${token}`, 'x-tenant-guid': acme.id }, body: 'hello' });
  // Withdrawn while a container uses it.
  await must(MANAGEMENT, 'PUT', `/v1.0/protection-policies/${policies.old.Id}/publication`, { token, body: { scope: 'none' } });
  return { acme, globex, policies, nodes };
}

async function cleanUp(token) {
  for (const tenant of made.tenants) await call(MANAGEMENT, 'DELETE', `/v1.0/tenants/${tenant.id}/nuke?confirm=${tenant.id}`, { token });
  for (const policy of made.policies) {
    // What a nuke leaves behind is purged in the background, so a policy can be in use for a moment longer.
    for (let attempt = 0; attempt < 20; attempt += 1) {
      const { status } = await call(DATA, 'DELETE', `/v1.0/admin/storage/policies/${policy.Id}`, { token });
      if (status !== 409) break;
      await new Promise((resolve) => setTimeout(resolve, 1000));
    }
  }
}

// ------------------------------------------------------------------ the pages

async function settle(page) {
  await page.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => {});
  await page.waitForTimeout(250);
}

async function open(page, route) {
  await page.goto(`${APP}/dashboard/${route}`);
  await settle(page);
}

/** The checks that hold for every page and dialog, and the picture. */
async function look(page, name) {
  const state = await page.evaluate(() => ({
    overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    text: document.body.innerText,
    dialogs: [...document.querySelectorAll('[role="dialog"]')].map((dialog) => dialog.scrollWidth - dialog.clientWidth),
  }));
  if (state.overflow > 1) fail(`${name}: the page overflows by ${state.overflow}px`);
  if (state.dialogs.some((extra) => extra > 1)) fail(`${name}: the dialog overflows sideways`);
  const raw = state.text.match(/\b(warden|storage|cluster|containers|common)\.[a-z][A-Za-z]+(\.[A-Za-z]+)*\b/g);
  if (raw) fail(`${name}: untranslated ${[...new Set(raw)].join(', ')}`);
  if (/\{\{|NaN|undefined|\[object/.test(state.text)) fail(`${name}: unfilled text`);
  if (/[\u2013\u2014]/.test(state.text)) fail(`${name}: a long dash in a text`);
  // The shell scrolls inside itself, so a picture of the whole page needs a window as tall as the content.
  const size = page.viewportSize();
  if (!state.dialogs.length) {
    const height = await page.evaluate(() => Math.max(...[...document.querySelectorAll('main, main *')].map((element) => element.scrollHeight)) + 80);
    if (height > size.height) await page.setViewportSize({ width: size.width, height: Math.min(height, 6000) });
  }
  await page.screenshot({ path: path.join(OUT, `${label}-${name}.png`) });
  await page.setViewportSize(size);
  shots += 1;
}

const dialogOf = (page) => page.getByRole('dialog');

/** Open a row menu and choose from it. The menu closes when anything scrolls, so that is done first. */
async function choose(page, menu, item) {
  const trigger = page.getByRole('button', { name: menu }).first();
  const entry = page.getByRole('menuitem', { name: item });
  for (let attempt = 0; attempt < 3; attempt += 1) {
    await trigger.scrollIntoViewIfNeeded();
    await settle(page);
    await trigger.click();
    // The scroll event of the click's own scrolling arrives a frame later and closes the menu again.
    await page.waitForTimeout(200);
    if (await entry.count()) break;
  }
  await entry.click();
}

/** Tab stays inside an open dialog, Escape closes it, and the focus goes back to where it was. */
async function keyboard(page, name) {
  for (let index = 0; index < 12; index += 1) {
    await page.keyboard.press('Tab');
    if (!(await page.evaluate(() => Boolean(document.activeElement?.closest('[role="dialog"]'))))) {
      fail(`${name}: Tab leaves the dialog`);
      break;
    }
  }
  await page.keyboard.press('Escape');
  await page.waitForTimeout(150);
  expect(!(await dialogOf(page).count()), `${name}: Escape does not close the dialog`);
  expect(await page.evaluate(() => document.activeElement && document.activeElement !== document.body), `${name}: the focus is lost after the dialog`);
}

async function signIn(page, email, password, tenant = null) {
  await page.goto(`${APP}/`);
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  if (tenant) await page.getByLabel('Tenant', { exact: true }).fill(tenant);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL('**/dashboard/home');
}

async function newPage(browser, { width, theme, locale = 'en' }) {
  const context = await browser.newContext({ viewport: { width, height: width < 500 ? 844 : 900 } });
  await context.route('**/config.json', (route) => route.fulfill({ json: { managementUrl: MANAGEMENT, dataUrl: DATA, developmentCredentials: [] } }));
  await context.addInitScript(
    ([themeValue, localeValue]) => {
      window.localStorage.setItem('pepperx.theme', window.localStorage.getItem('qa.theme') || themeValue);
      window.localStorage.setItem('pepperx.locale', window.localStorage.getItem('qa.locale') || localeValue);
    },
    [theme, locale],
  );
  const page = await context.newPage();
  page.on('pageerror', (error) => fail(error.message));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;
    // Refusals that a step provokes; the step checks the text that the page shows for them.
    if (page.expected?.test(message.text())) return;
    fail(`${message.text()} ${message.location()?.url ?? ''}`);
  });
  return page;
}

// ------------------------------------------------------- the system administrator

const PAGES = [
  ['cluster', 'cluster'],
  ['overview', 'storage/overview'],
  ['volumes', 'storage/volumes'],
  ['volumes-none', 'storage/volumes?state=Retired'],
  ['policies', 'storage/policies'],
  ['jobs', 'storage/jobs'],
  ['rebalance', 'storage/rebalance'],
  ['all-jobs', 'jobs'],
  ['proxy', 'system/proxy'],
];

/** Dialogs, by the buttons that lead to them. */
const DIALOGS = [
  ['add-nodes', 'cluster', [/^Add storage nodes$/]],
  ['drain-node', 'cluster', [/^Actions for storage node/, /^Drain$/]],
  ['drain-volume', 'storage/volumes', [/^Actions for volume/, /^Drain$/]],
  ['new-policy', 'storage/policies', [/^New policy$/]],
  ['dry-run', 'storage/rebalance', [/^New dry run$/]],
];

async function systemAdministrator(page, world, token) {
  for (const [name, route] of PAGES) {
    await open(page, route);
    expect(await page.getByRole('heading', { level: 1 }).count(), `${name}: no heading`);
    expect(!(await page.locator('.banner-danger').count()) || name === 'overview', `${name}: an error banner`);
    await look(page, name);
  }
  await open(page, `cluster/storage-nodes/${world.nodes[0].Id}`);
  expect(!(await page.getByText(/Grafana/).count()), 'storage-node: a link to Grafana, whose address Warden does not know');
  await look(page, 'storage-node');
  page.expected = /status of 404/;
  await open(page, 'cluster/storage-nodes/stn_none');
  await page.getByText(/There is no storage node|not found|no longer/i).first().waitFor({ timeout: 3000 }).catch(() => fail('storage-node-missing: no explanation'));
  await look(page, 'storage-node-missing');
  page.expected = null;

  for (const [name, route, steps] of DIALOGS) {
    await open(page, route);
    for (const step of steps) {
      const control = page.getByRole('button', { name: step }).or(page.getByRole('menuitem', { name: step })).filter({ visible: true }).first();
      await control.scrollIntoViewIfNeeded();
      await page.waitForTimeout(150);
      await control.click();
      await page.waitForTimeout(150);
    }
    expect(await dialogOf(page).count(), `${name}: no dialog`);
    await settle(page);
    await look(page, `dialog-${name}`);
    await keyboard(page, name);
  }

  await proxyPage(page, world);
  await publishing(page, world, token);
}

/** Controllers can be drained; storage nodes are listed beside them and cannot. */
async function proxyPage(page, world) {
  await open(page, 'system/proxy');
  const card = (title) => page.locator('section.card, .card').filter({ has: page.getByRole('heading', { name: title, exact: true }) }).first();
  const storage = card('Storage nodes');
  expect((await storage.locator('tbody tr').count()) === world.nodes.length, 'proxy: not every storage node is listed');
  expect(!(await storage.getByRole('button', { name: /Drain|Resume/ }).count()), 'proxy: a storage node can be drained on the Proxy page');
  const drain = card('Controllers').getByRole('button', { name: /^Drain / }).first();
  await drain.scrollIntoViewIfNeeded();
  await drain.click();
  await dialogOf(page).getByText('Drain controller?').waitFor();
  expect(await dialogOf(page).getByText(/No data moves\./).count(), 'proxy: the dialog does not say that no data moves');
  await look(page, 'dialog-drain-controller');
  await keyboard(page, 'drain-controller');
  await storage.getByRole('link', { name: 'See storage nodes on the Cluster page' }).click();
  await page.waitForURL('**/dashboard/cluster');
}

/** Publish `archive` to chosen tenants, to all, and to none, and read each back. */
async function publishing(page, world, token) {
  const { archive } = world.policies;
  const publication = () => must(MANAGEMENT, 'GET', `/v1.0/protection-policies/${archive.Id}/publication`, { token });
  const menu = new RegExp(`^Actions for policy ${archive.Name}$`);
  const row = page.locator('tbody tr').filter({ hasText: archive.Name });
  await must(MANAGEMENT, 'PUT', `/v1.0/protection-policies/${archive.Id}/publication`, { token, body: { scope: 'none' } });
  await open(page, 'storage/policies');
  await row.getByText('Not published').waitFor({ timeout: 5000 }).catch(() => fail('policies: the list does not say that the policy is not published'));

  await choose(page, menu, 'Publish to tenants');
  const dialog = dialogOf(page);
  await dialog.getByRole('radio', { name: 'Not published' }).waitFor();
  await look(page, 'dialog-publish-none');
  await dialog.getByRole('radio', { name: 'Chosen tenants' }).check();
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await dialog.getByText('Choose at least one tenant, or choose Not published.').waitFor({ timeout: 3000 }).catch(() => fail('publish: an empty choice is not refused'));
  await settle(page);
  await look(page, 'dialog-publish-empty');

  const search = dialog.getByLabel('Search tenants');
  await search.fill(stamp);
  await settle(page);
  await dialog.getByText(`Showing 1-12 of ${EXTRA_TENANTS + 2} records`).waitFor({ timeout: 5000 }).catch(() => fail('publish: the search does not page'));
  await dialog.getByRole('checkbox', { name: world.acme.name }).check();
  await dialog.getByRole('button', { name: 'Next page' }).click();
  await dialog.getByText(/Showing 13-/).waitFor();
  await dialog.getByRole('checkbox').first().check();
  await dialog.getByText('2 tenants chosen').waitFor({ timeout: 3000 }).catch(() => fail('publish: the choice is not kept across pages'));
  await look(page, 'dialog-publish-chosen');
  await search.focus();
  await page.keyboard.press('Escape');
  expect((await dialog.count()) === 1 && (await search.inputValue()) === '', 'publish: Escape in the search box does not empty it first');
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await dialog.waitFor({ state: 'detached' });
  await row.getByText('2 tenants', { exact: true }).waitFor({ timeout: 5000 }).catch(() => fail('policies: the list does not show 2 tenants'));
  let stored = await publication();
  expect(stored.scope === 'tenants' && stored.tenantIds.length === 2 && stored.tenantIds.includes(world.acme.id), 'publish: the API has another choice');

  for (const [option, text, scope] of [['All tenants, including new ones', 'All tenants', 'all'], ['Not published', 'Not published', 'none']]) {
    await choose(page, menu, 'Publish to tenants');
    if (scope === 'all') {
      await dialog.getByRole('button', { name: `Remove ${world.acme.name}` }).waitFor({ timeout: 3000 }).catch(() => fail('publish: the chosen tenants are not named'));
    }
    await dialog.getByRole('radio', { name: option }).check();
    await dialog.getByRole('button', { name: 'Save', exact: true }).click();
    await dialog.waitFor({ state: 'detached' });
    await row.getByText(text, { exact: true }).waitFor({ timeout: 5000 }).catch(() => fail(`policies: the list does not show ${text}`));
    stored = await publication();
    expect(stored.scope === scope && !stored.tenantIds.length, `publish: the API does not have ${scope}`);
  }
  await choose(page, menu, 'Publish to tenants');
  await dialog.getByRole('radio', { name: 'Not published' }).waitFor();
  await keyboard(page, 'publish');
}

/** Drain the last storage node from its row and cancel it again. */
async function drainStorageNode(page, world, token) {
  const node = world.nodes.at(-1);
  const state = async () => (await must(DATA, 'GET', `/v1.0/admin/storage/nodes/${node.Id}`, { token })).State;
  await open(page, `cluster/storage-nodes/${node.Id}`);
  await page.getByRole('button', { name: 'Drain', exact: true }).click();
  await dialogOf(page).getByRole('button', { name: /^Drain/ }).click();
  await dialogOf(page).waitFor({ state: 'detached', timeout: 10000 }).catch(() => fail('drain: the dialog stays open'));
  await settle(page);
  expect(['Draining', 'Drained'].includes(await state()), 'drain: the storage node is not draining');
  await look(page, 'storage-node-draining');
  // A drain with little to move may be done by now, and then the way back has another name.
  await page.getByRole('button', { name: /^(Cancel drain|Return to service)$/ }).first().click();
  await dialogOf(page).locator('footer button, .modal-footer button').last().click();
  await dialogOf(page).waitFor({ state: 'detached', timeout: 10000 }).catch(() => fail('drain: the dialog to cancel stays open'));
  await settle(page);
  expect((await state()) === 'Healthy', 'drain: the storage node is not healthy again');
}

async function auditEvents(page) {
  await open(page, 'activity/audit');
  const filter = page.getByLabel('Event', { exact: true });
  const labels = await filter.locator('option').allTextContents();
  for (const text of ['Protection policy changed', 'Protection policy published', 'Storage node state changed', 'Controller drained', 'Controller resumed']) {
    expect(labels.includes(text), `audit: the filter does not offer "${text}"`);
  }
  for (const text of ['Protection policy published', 'Protection policy changed', ...(DRAIN ? ['Storage node state changed'] : [])]) {
    await filter.selectOption({ label: text });
    const apply = page.getByRole('button', { name: 'Apply' });
    if (await apply.count()) await apply.click();
    await settle(page);
    expect(await page.locator('tbody').getByText(text, { exact: true }).count(), `audit: no "${text}" in the list`);
  }
  await look(page, 'audit');
}

// --------------------------------------------------------- a tenant's own people

const row = (page, name) => page.locator('tbody tr').filter({ has: page.getByText(name, { exact: true }) });

async function tenantAdministrator(page, world, token) {
  const { pairs, old, wide, archive } = world.policies;
  const protection = async (name) => must(DATA, 'GET', `/v1.0/containers/${name}/protection`, { token, tenant: world.acme.id });
  const nav = page.getByRole('navigation', { name: 'Main navigation' });
  for (const name of ['Cluster', 'Storage']) expect(!(await nav.getByText(name, { exact: true }).count()), `the sidebar lists ${name}`);
  for (const route of ['cluster', 'storage/policies', `cluster/storage-nodes/${world.nodes[0].Id}`, 'system/proxy']) {
    await open(page, route);
    expect(await page.getByText('Not allowed').count(), `${route}: open to a tenant administrator`);
  }

  await open(page, 'data/containers');
  expect(await row(page, 'qa-history').getByText('No longer offered').count(), 'containers: the list does not say that a policy is no longer offered');
  expect(await row(page, 'qa-media').getByText('Cluster default').count(), 'containers: the list does not show the default');
  await look(page, 'containers');

  await page.getByRole('button', { name: 'New container' }).click();
  const dialog = dialogOf(page);
  const select = dialog.getByLabel('Protection policy');
  const options = await select.locator('option').evaluateAll((elements) => elements.map((element) => ({ text: element.textContent, disabled: element.disabled })));
  expect(options[0]?.text === 'Cluster default', `create: the default reads "${options[0]?.text}" although it is not published`);
  expect(options.some((option) => option.text.startsWith(pairs.Name) && !option.disabled), 'create: the published policy is not offered');
  expect(options.some((option) => option.text.startsWith(wide.Name) && !option.disabled), 'create: the widest policy is not offered');
  expect(!options.some((option) => option.text.includes(old.Name) || option.text.includes(archive.Name)), 'create: a policy that is not published is offered');
  expect(!(await dialog.getByText(/one copy in memory|Rewrite|Re-protect/i).count()), 'create: Volatile or re-protecting is offered');
  await dialog.getByLabel('Name', { exact: true }).fill(`qa-new-${label}`);
  await select.selectOption(pairs.Id);
  await look(page, 'dialog-create');
  await dialog.getByRole('button', { name: 'Create', exact: true }).click();
  await dialog.waitFor({ state: 'detached', timeout: 10000 }).catch(() => fail('create: the dialog stays open'));
  expect((await protection(`qa-new-${label}`)).PolicyId === pairs.Id, 'create: the container has another policy');

  // A container with a policy that is no longer offered: it is shown, saving keeps it, and another can be chosen.
  await open(page, 'data/containers');
  await row(page, 'qa-history').click();
  await select.waitFor();
  expect((await select.locator('option:checked').textContent()) === `${old.Name} (no longer offered)`, 'edit: the policy that is no longer offered is not shown');
  await look(page, 'dialog-withdrawn');
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await dialog.waitFor({ state: 'detached', timeout: 10000 }).catch(() => fail('edit: saving a container with a withdrawn policy fails'));
  expect((await protection('qa-history')).PolicyId === old.Id, 'edit: saving changed a policy that nobody changed');

  // Change a policy, and back to the default.
  await row(page, 'qa-media').click();
  await select.waitFor();
  await select.selectOption(pairs.Id);
  await look(page, 'dialog-edit');
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await dialog.waitFor({ state: 'detached', timeout: 10000 }).catch(() => fail('edit: the dialog stays open'));
  expect((await protection('qa-media')).PolicyId === pairs.Id, 'edit: the policy did not change');
  expect(await row(page, 'qa-media').getByText(pairs.Name).count(), 'containers: the list does not show the new policy');

  // The policy is withdrawn while the dialog is open: the refusal stands beside the field.
  await page.getByRole('button', { name: 'New container' }).click();
  await select.waitFor();
  await dialog.getByLabel('Name', { exact: true }).fill(`qa-late-${label}`);
  await select.selectOption(pairs.Id);
  const publish = (scope) => must(MANAGEMENT, 'PUT', `/v1.0/protection-policies/${pairs.Id}/publication`, { token, body: scope === 'none' ? { scope } : { scope, tenantIds: [world.acme.id] } });
  await publish('none');
  page.expected = /status of 403/;
  await dialog.getByRole('button', { name: 'Create', exact: true }).click();
  await dialog.getByText('This policy is not offered to your tenant. Choose another one.').waitFor({ timeout: 5000 }).catch(() => fail('create: the refusal has no text of its own'));
  await look(page, 'dialog-not-offered');
  page.expected = null;
  await publish('tenants');
  await page.keyboard.press('Escape');

  await must(DATA, 'PUT', '/v1.0/containers/qa-media/protection', { token, tenant: world.acme.id, body: { PolicyId: null, Volatile: false, Reprotect: false } });
  await must(DATA, 'DELETE', `/v1.0/containers/qa-new-${label}`, { token, tenant: world.acme.id });
}

/** A policy that the cluster cannot meet while a storage node is drained: refused beside the field, then not offered. */
async function unavailablePolicy(page, world, token) {
  const { wide } = world.policies;
  const node = world.nodes.at(-1);
  const act = (action) => must(DATA, 'POST', `/v1.0/admin/storage/nodes/${node.Id}/${action}`, { token });
  await open(page, 'data/containers');
  await page.getByRole('button', { name: 'New container' }).click();
  const dialog = dialogOf(page);
  const select = dialog.getByLabel('Protection policy');
  await select.waitFor();
  await dialog.getByLabel('Name', { exact: true }).fill('qa-unavailable');
  await select.selectOption(wide.Id);
  await act('drain');
  try {
    page.expected = /status of 409/;
    await dialog.getByRole('button', { name: 'Create', exact: true }).click();
    await dialog.getByText(/The storage cannot hold data under this policy right now/).waitFor({ timeout: 5000 }).catch(() => fail('create: the refusal of a policy that cannot be met has no text of its own'));
    await look(page, 'dialog-not-available');
    page.expected = null;
    await open(page, 'data/containers');
    await page.getByRole('button', { name: 'New container' }).click();
    await select.waitFor();
    const option = select.locator('option').filter({ hasText: wide.Name });
    expect((await option.textContent()) === `${wide.Name} (not available right now)` && (await option.isDisabled()), 'create: the policy that cannot be met is not marked');
  } finally {
    await act('undrain');
  }
}

async function viewer(page) {
  await open(page, 'data/containers');
  expect(!(await page.getByRole('button', { name: 'New container' }).count()), 'containers: a viewer is offered a new container');
  const menu = row(page, 'qa-history').getByRole('button').last();
  await menu.scrollIntoViewIfNeeded();
  await page.waitForTimeout(150);
  await menu.click();
  expect(!(await page.getByRole('menuitem', { name: /^(Edit|Delete)$/ }).count()), 'containers: a viewer is offered Edit or Delete');
  await page.getByRole('menuitem', { name: 'View', exact: true }).click();
  await dialogOf(page).getByText(/no longer offered/).waitFor({ timeout: 5000 }).catch(() => fail('details: the protection is not shown'));
  expect(!(await dialogOf(page).getByRole('combobox').count()), 'details: a viewer can choose');
  expect(!(await dialogOf(page).getByRole('button', { name: 'Save', exact: true }).count()), 'details: a viewer can save');
  await look(page, 'dialog-details');
  await keyboard(page, 'details');
}

// --------------------------------------------------------------------- the run

if (!EMAIL || !PASSWORD) {
  console.error('Set WARDEN_EMAIL and WARDEN_PASSWORD.');
  process.exit(2);
}
fs.mkdirSync(OUT, { recursive: true });
const token = await signInApi(EMAIL, PASSWORD);
const browser = await chromium.launch();
try {
  const world = await setUp(token, (await must(DATA, 'GET', '/v1.0/admin/storage/nodes', { token })).Objects);

  for (const theme of THEMES) {
    for (const width of WIDTHS) {
      const people = [
        ['system', [EMAIL, PASSWORD], (page) => systemAdministrator(page, world, token)],
        ['tenant', ['admin@qa-storage.test', USER_PASSWORD, world.acme.id], (page) => tenantAdministrator(page, world, token)],
        ['viewer', ['viewer@qa-storage.test', USER_PASSWORD, world.acme.id], viewer],
      ];
      for (const [who, login, visit] of people) {
        label = `${who}-${width}-${theme}`;
        const page = await newPage(browser, { width, theme });
        try {
          await signIn(page, ...login);
          await visit(page);
        } catch (error) {
          fail(error.message.split('\n').slice(0, 3).join(' '));
          await page.screenshot({ path: path.join(OUT, `${label}-failed.png`) }).catch(() => {});
        }
        await page.context().close();
      }
    }
  }

  label = 'system-once';
  const page = await newPage(browser, { width: 1280, theme: 'light' });
  await signIn(page, EMAIL, PASSWORD);
  if (DRAIN) await drainStorageNode(page, world, token);
  await auditEvents(page);
  if (DRAIN) {
    const tenantPage = await newPage(browser, { width: 1280, theme: 'light' });
    await signIn(tenantPage, 'admin@qa-storage.test', USER_PASSWORD, world.acme.id);
    await unavailablePolicy(tenantPage, world, token);
    await tenantPage.context().close();
  }

  // Every language: the pages, and the dialog with the longest texts.
  for (const locale of LOCALES) {
    await page.evaluate((value) => window.localStorage.setItem('qa.locale', value), locale);
    for (const [width, theme] of [[1280, 'light'], [390, 'dark']]) {
      label = `${locale}-${width}`;
      await page.setViewportSize({ width, height: 900 });
      await page.evaluate((value) => window.localStorage.setItem('qa.theme', value), theme);
      for (const [name, route] of PAGES) {
        await open(page, route);
        expect((await page.evaluate(() => document.documentElement.lang)) === locale, `${name}: shown in another language`);
        await look(page, name);
      }
    }
  }
  await page.context().close();
} catch (error) {
  fail(error.stack);
} finally {
  await browser.close();
  await cleanUp(token);
}

console.log(`${shots} screenshots in ${OUT}`);
console.log(problems.length ? problems.join('\n') : 'No problems.');
process.exitCode = problems.length ? 1 : 0;
