// Modal QA: opens the dialogs added for v0.2.0 (the value viewer for every value type, its command
// console tab, the envelope editor, the restart confirmation, the mode-switch confirmation, and the
// backup form) in both themes and checks keyboard behaviour: focus starts inside the dialog, Tab and
// Shift+Tab stay inside it, Escape closes it, and focus returns to the control that opened it. It also opens the
// upload dialog's S3 attributes and an object's S3 details (S3_IMPROVEMENTS_PLAN.md S23), and the snapshot dialogs
// (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): take snapshot, clone container, add schedule, and on a snapshot the sweep takes
// itself (qa-snap-..., deleted at the end) the rollback, restore, and clone dialogs, plus its page and object viewer.
//
// The value viewers read keys from the RESP database 0 container (resp0), so load data over RESP first
// (one key per type: str:1, h:1, l:1, s:1, z:1, stream:1, geo:1, hll:1, json:1, bf:1, cf:1, cms:1,
// topk:1, td:1, ts:1, vs:1). Missing keys are reported, not skipped silently.
import { chromium } from 'playwright';
import fs from 'node:fs';

const OUT = process.argv[2];
const BASE = process.env.PEPPERX_DASHBOARD || 'http://localhost:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://localhost:8100';
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
const CONTAINER = process.env.PEPPERX_QA_CONTAINER || 'resp0';
// A container with versioning enabled and at least one overwritten key, for the version listing and history
// (S3_VERSIONING_PLAN.md V14). Unset skips those checks.
const VERSIONED_CONTAINER = process.env.PEPPERX_QA_VERSIONED_CONTAINER || '';
// The dev-only analytics mock scenario (see visual.mjs). The Analytics checks need it until the node
// serves /v1.0/admin/analytics: without it the tabs show the "not available" state and have no charts.
const ANALYTICS_MOCK = process.env.PEPPERX_ANALYTICS_MOCK || '';
// With the mock, the mode its answers are computed in (Durable or Memory); default: the node's mode.
const ANALYTICS_MOCK_MODE = process.env.PEPPERX_ANALYTICS_MOCK_MODE || '';

// Binary and empty keys (M24): load them over RESP into the same container, for example with
// redis-cli: SET "\xff\x00abc" bin, HSET "h:\xff" f v, and SET "" empty. Missing keys are reported.
const BINARY_KEY = '"\\xff\\x00abc"';
const BINARY_KEY_BASE64 = '/wBhYmM=';
const BINARY_HASH_BASE64 = 'aDr/';

const VALUE_KEYS = [
  'str:1', 'h:1', 'l:1', 's:1', 'z:1', 'stream:1', 'geo:1', 'hll:1', 'json:1',
  'bf:1', 'cf:1', 'cms:1', 'topk:1', 'td:1', 'ts:1', 'vs:1',
];

fs.mkdirSync(OUT, { recursive: true });
const problems = [];
const browser = await chromium.launch();

/** Where focus is: inside the open dialog or not, plus a short description of the element. */
async function focusState(page) {
  return page.evaluate(() => {
    const active = document.activeElement;
    const dialog = document.querySelector('[role="dialog"]');
    const describe = (element) =>
      element
        ? `${element.tagName.toLowerCase()}${element.id ? `#${element.id}` : ''}${element.getAttribute('aria-label') ? `[${element.getAttribute('aria-label')}]` : ''}${element.textContent ? ` "${element.textContent.trim().slice(0, 24)}"` : ''}`
        : 'none';
    return { inside: Boolean(dialog && active && dialog.contains(active)), open: Boolean(dialog), active: describe(active) };
  });
}

/**
 * Run the keyboard checks on the dialog that `open` produces. `trigger` is the element focus must
 * return to after Escape (null when the opener is itself inside a closed menu).
 */
async function checkDialog(page, label, open, { trigger = null, screenshot = null } = {}) {
  if (trigger) await trigger.focus();
  await open();
  await page.waitForSelector('[role="dialog"]', { timeout: 5000 });
  await page.waitForTimeout(500);
  if (screenshot) await page.screenshot({ path: screenshot, fullPage: false });

  const initial = await focusState(page);
  if (!initial.inside) problems.push(`[focus-start ${label}] focus is on ${initial.active}, not inside the dialog`);

  const order = [];
  const count = await page.evaluate(
    () =>
      document
        .querySelector('[role="dialog"]')
        .querySelectorAll('a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])').length,
  );
  for (let index = 0; index < count + 2; index += 1) {
    await page.keyboard.press('Tab');
    const state = await focusState(page);
    order.push(state.active);
    if (!state.inside) {
      problems.push(`[focus-trap ${label}] Tab ${index + 1} left the dialog to ${state.active}`);
      break;
    }
  }
  for (let index = 0; index < count + 2; index += 1) {
    await page.keyboard.press('Shift+Tab');
    const state = await focusState(page);
    if (!state.inside) {
      problems.push(`[focus-trap ${label}] Shift+Tab ${index + 1} left the dialog to ${state.active}`);
      break;
    }
  }

  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const after = await focusState(page);
  if (after.open) problems.push(`[escape ${label}] dialog still open after Escape`);
  if (trigger) {
    const returned = await trigger.evaluate((element) => element === document.activeElement);
    if (!returned) problems.push(`[focus-return ${label}] focus went to ${after.active}, not the opener`);
  }
  return order;
}

const orders = [];

// Snapshot dialogs: one snapshot of the QA container, taken here over REST and deleted at the end, so the row dialogs
// have a ready snapshot to open on. A node without snapshots answers 409 and the row dialogs are skipped.
const SNAPSHOT_NAME = `qa-snap-${Date.now()}`;
async function takeQaSnapshot() {
  // A run that stopped early leaves its qa-snap- snapshot behind; take it away first.
  const listed = await fetch(`${ENDPOINT}/v1.0/containers/${encodeURIComponent(CONTAINER)}/snapshots?maxResults=1000`).catch(() => null);
  if (listed?.ok) {
    for (const old of (await listed.json()).Objects ?? []) {
      if (old.Name?.startsWith('qa-snap-')) await fetch(`${ENDPOINT}/v1.0/snapshots/${encodeURIComponent(old.Id)}`, { method: 'DELETE' });
    }
  }
  const response = await fetch(`${ENDPOINT}/v1.0/containers/${encodeURIComponent(CONTAINER)}/snapshots`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ Name: SNAPSHOT_NAME, Description: 'Dashboard QA, deleted by the sweep', RetentionDays: 1 }),
  });
  if (response.status === 201) return response.json();
  console.log(`snapshots: not offered here (${response.status}); the snapshot row dialogs are skipped`);
  return null;
}
const qaSnapshot = await takeQaSnapshot();

/** A 409 from a snapshot route: a node without snapshots, whose pages say so. Not a page error. */
const isSnapshot409 = (message) =>
  /status of 409/.test(message.text()) && /\/v1\.0\/(snapshots|containers\/[^/]+\/(snapshots|snapshot-space|snapshot-schedules|lineage))/.test(message.location()?.url || '');

for (const theme of ['light', 'dark']) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript(
    ([endpoint, themeValue, mock, mockMode]) => {
      window.localStorage.setItem('pepperx.endpoint', endpoint);
      window.localStorage.setItem('pepperx.theme', themeValue);
      window.localStorage.setItem('pepperx.locale', 'en');
      window.localStorage.setItem('pepperx.setupDismissed', 'true');
      if (mock) window.localStorage.setItem('pepperx.analyticsMock', mock);
      else window.localStorage.removeItem('pepperx.analyticsMock');
      if (mockMode) window.localStorage.setItem('pepperx.analyticsMockMode', mockMode);
      else window.localStorage.removeItem('pepperx.analyticsMockMode');
    },
    [ENDPOINT, theme, ANALYTICS_MOCK, ANALYTICS_MOCK_MODE],
  );
  const page = await context.newPage();
  page.on('pageerror', (error) => problems.push(`[pageerror ${theme}] ${error.message}`));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;
    // A 404 from an analytics route is the "not available on this node" state, not a page error.
    if (/status of 404/.test(message.text()) && /\/v1\.0\/admin\/analytics/.test(message.location()?.url || '')) return;
    if (isSnapshot409(message)) return;
    problems.push(`[console ${theme}] ${message.text()}`);
  });

  // Value viewer for every type, opened through the ?key= link (the same path the top-keys table uses).
  for (const key of VALUE_KEYS) {
    const name = key.replace(':', '-');
    await page.goto(`${BASE}/data/containers/${CONTAINER}?key=${encodeURIComponent(key)}`, { waitUntil: 'networkidle' });
    const dialog = await page.waitForSelector('[role="dialog"]', { timeout: 5000 }).catch(() => null);
    if (!dialog) {
      problems.push(`[value ${theme}/${key}] no dialog opened (key missing?)`);
      continue;
    }
    await page.waitForTimeout(700);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-value-${name}.png` });
    const text = await dialog.innerText();
    if (/\b[a-z]+\.[a-zA-Z]+\.[a-zA-Z]+\b/.test(text.replace(/\S+@\S+|\S+:\d+|[\w.-]+\.(json|com|io)\b/g, ''))) {
      const match = text.match(/\b[a-z]+\.[a-zA-Z]+\.[a-zA-Z]+\b/);
      problems.push(`[i18n ${theme}/${key}] possible raw translation key: ${match?.[0]}`);
    }
    if (key === 'h:1' || key === 'stream:1') {
      orders.push([`${theme} value ${key}`, await checkDialog(page, `${theme}/value ${key}`, async () => {})]);
      // Console tab of the same object.
      await page.goto(`${BASE}/data/containers/${CONTAINER}?key=${encodeURIComponent(key)}`, { waitUntil: 'networkidle' });
      await page.waitForSelector('[role="dialog"]');
      await page.click('#object-tab-console');
      await page.waitForTimeout(300);
      const input = page.locator('[role="dialog"] input, [role="dialog"] textarea').first();
      // The console adds the object's key itself, so only the command name is typed.
      await input.fill(key === 'h:1' ? 'HGETALL' : 'XLEN');
      await input.press('Enter');
      await page.waitForTimeout(600);
      await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-console-${name}.png` });
      await page.keyboard.press('Escape');
    } else {
      await page.keyboard.press('Escape');
    }
  }

  // Binary and empty keys (M24.7): the binary key's viewer through ?keyBase64= shows its redis-cli
  // quoted form and the "binary" badge; a binary hash opens its viewer; the empty key's link opens the
  // command console; the listing shows both badges; and the empty key's row disables the actions that
  // need object routes, with the console offered instead.
  for (const [label, base64] of [['binary string', BINARY_KEY_BASE64], ['binary hash', BINARY_HASH_BASE64]]) {
    await page.goto(`${BASE}/data/containers/${CONTAINER}?keyBase64=${encodeURIComponent(base64)}`, { waitUntil: 'networkidle' });
    const dialog = await page.waitForSelector('[role="dialog"]', { timeout: 5000 }).catch(() => null);
    if (!dialog) {
      problems.push(`[keys ${theme}/${label}] no dialog opened for ?keyBase64=${base64} (key missing?)`);
      continue;
    }
    await page.waitForTimeout(500);
    const text = await dialog.innerText();
    if (!/\bbinary\b/.test(text)) problems.push(`[keys ${theme}/${label}] no "binary" badge in the dialog`);
    if (label === 'binary string' && !text.includes(BINARY_KEY)) problems.push(`[keys ${theme}/${label}] the dialog does not show ${BINARY_KEY}`);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-keys-${label.replace(' ', '-')}.png` });
    orders.push([`${theme} ${label}`, await checkDialog(page, `${theme}/${label}`, async () => {})]);
  }

  await page.goto(`${BASE}/data/containers/${CONTAINER}?key=`, { waitUntil: 'networkidle' });
  const emptyDialog = await page.waitForSelector('[role="dialog"]', { timeout: 5000 }).catch(() => null);
  if (!emptyDialog) {
    problems.push(`[keys ${theme}/empty] no dialog opened for ?key=`);
  } else {
    const consoleTab = await page.locator('#object-tab-console').getAttribute('aria-selected').catch(() => null);
    if (consoleTab !== 'true') problems.push(`[keys ${theme}/empty] the empty key did not open on the console tab`);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-keys-empty-console.png` });
    await page.keyboard.press('Escape');
  }

  await page.goto(`${BASE}/data/containers/${CONTAINER}`, { waitUntil: 'networkidle' });
  await page.waitForTimeout(500);
  const listing = await page.locator('main').innerText();
  if (!listing.includes(BINARY_KEY)) problems.push(`[keys ${theme}/listing] ${BINARY_KEY} not listed`);
  if (!/\bbinary\b/.test(listing)) problems.push(`[keys ${theme}/listing] no "binary" badge`);
  if (!/empty key/.test(listing)) problems.push(`[keys ${theme}/listing] no "empty key" badge`);
  const emptyRow = page.locator('tr', { hasText: 'empty key' }).first();
  if (await emptyRow.count()) {
    await emptyRow.getByRole('button', { name: 'Actions' }).click();
    const view = page.getByRole('menuitem', { name: 'View', exact: true });
    if (!(await view.isDisabled())) problems.push(`[keys ${theme}/listing] View is enabled on the empty key`);
    if (!/command interface/.test((await view.getAttribute('title')) || '')) problems.push(`[keys ${theme}/listing] no tooltip on the disabled View`);
    if (!(await page.getByRole('menuitem', { name: 'Open in console' }).count())) problems.push(`[keys ${theme}/listing] no "Open in console" on the empty key`);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-keys-empty-actions.png` });
    await page.keyboard.press('Escape');
  } else {
    problems.push(`[keys ${theme}/listing] no row for the empty key`);
  }

  // Envelope editor, from the New value button.
  await page.goto(`${BASE}/data/containers/${CONTAINER}`, { waitUntil: 'networkidle' });
  const newValue = page.getByRole('button', { name: 'New value' });
  orders.push([
    `${theme} editor`,
    await checkDialog(page, `${theme}/editor`, () => newValue.click(), { trigger: newValue, screenshot: `${OUT}/${PREFIX}${theme}-editor.png` }),
  ]);

  // S3 attributes (S3_IMPROVEMENTS_PLAN.md S23): the upload dialog with its S3 section open, and the details of an
  // object written over REST with user metadata (one value not US-ASCII), content headers, and the default checksum.
  const upload = page.getByRole('button', { name: 'Upload object' });
  orders.push([
    `${theme} upload s3`,
    await checkDialog(
      page,
      `${theme}/upload-s3`,
      async () => {
        await upload.click();
        await page.getByRole('button', { name: /S3 attributes/ }).click();
      },
      { trigger: upload, screenshot: `${OUT}/${PREFIX}${theme}-upload-s3.png` },
    ),
  ]);
  const attributesKey = 'qa-s3-attributes.txt';
  const written = await fetch(`${ENDPOINT}/v1.0/containers/${encodeURIComponent(CONTAINER)}/object?key=${attributesKey}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'text/plain',
      'Content-Disposition': 'attachment; filename="qa.txt"',
      'Cache-Control': 'max-age=60',
      'x-pepperx-user-owner': 'qa',
      'x-pepperx-user-city': `=?UTF-8?B?${Buffer.from('Zürich').toString('base64')}?=`,
    },
    body: 'qa',
  }).catch((error) => ({ ok: false, status: error.message }));
  if (!written.ok) {
    problems.push(`[s3 ${theme}/details] could not write ${attributesKey} (${written.status})`);
  } else {
    await page.goto(`${BASE}/data/containers/${CONTAINER}?key=${attributesKey}`, { waitUntil: 'networkidle' });
    await page.waitForSelector('[role="dialog"]', { timeout: 5000 });
    await page.getByRole('tab', { name: 'Details' }).click();
    const section = page.getByRole('region', { name: 'S3 attributes' });
    const text = (await section.textContent()) || '';
    for (const expected of ['x-amz-meta-owner', 'x-amz-meta-city', 'Zürich', 'Content-Disposition', 'CRC64NVME', 'FULL_OBJECT']) {
      if (!text.includes(expected)) problems.push(`[s3 ${theme}/details] "${expected}" not shown`);
    }
    await section.scrollIntoViewIfNeeded();
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-details-s3.png` });
    await page.keyboard.press('Escape');
  }

  // Restart confirmation.
  await page.goto(`${BASE}/node/settings`, { waitUntil: 'networkidle' });
  const restart = page.getByRole('button', { name: 'Restart controller' });
  orders.push([
    `${theme} restart`,
    await checkDialog(page, `${theme}/restart`, () => restart.click(), { trigger: restart, screenshot: `${OUT}/${PREFIX}${theme}-restart.png` }),
  ]);

  // Mode-switch confirmation (never confirmed: Escape cancels it).
  const modeSelect = page.locator('#storage-mode');
  const current = await modeSelect.inputValue();
  await modeSelect.selectOption(current === 'Memory' ? 'Durable' : 'Memory');
  const save = page.locator('.card', { has: page.locator('#storage-mode') }).getByRole('button', { name: 'Save' }).first();
  orders.push([
    `${theme} mode switch`,
    await checkDialog(page, `${theme}/mode-switch`, () => save.click(), { trigger: save, screenshot: `${OUT}/${PREFIX}${theme}-mode-switch.png` }),
  ]);
  await modeSelect.selectOption(current);

  // Analytics view selector (M25.10, owner decision): a labelled native select with four groups, no tab
  // roles. Choosing a view navigates, keeps the query string, leaves focus on the select, and the back
  // button returns to the previous view.
  await page.goto(`${BASE}/analytics/latency?range=week&protocol=Resp`, { waitUntil: 'networkidle' });
  const viewSelect = page.getByLabel('View', { exact: true });
  const shape = await page.evaluate(() => {
    const select = document.getElementById('analytics-view');
    return {
      groups: select ? [...select.querySelectorAll('optgroup')].map((group) => `${group.label}:${group.querySelectorAll('option').length}`) : [],
      tabs: document.querySelectorAll('[role="tab"], [role="tablist"], [role="tabpanel"]').length,
      region: document.getElementById('analytics-panel')?.getAttribute('aria-labelledby'),
      heading: document.getElementById('analytics-view-heading')?.textContent,
    };
  });
  if (shape.groups.join(',') !== 'Traffic:3,Performance:2,Resources:4,Insights:2') problems.push(`[views ${theme}] groups ${shape.groups.join(',')}`);
  if (shape.tabs) problems.push(`[views ${theme}] ${shape.tabs} tab roles left`);
  if (shape.region !== 'analytics-view-heading' || shape.heading !== 'Latency') problems.push(`[views ${theme}] region labelled by ${shape.region}, heading ${shape.heading}`);
  // Focus the select first, as a keyboard or pointer user would; the change must not move it.
  for (const view of ['errors', 'hotspots', 'requests']) {
    await viewSelect.focus();
    await viewSelect.selectOption(view);
    await page.waitForTimeout(400);
    const state = await page.evaluate(() => ({ path: location.pathname, search: location.search, focused: document.activeElement?.id }));
    if (state.path !== `/analytics/${view}`) problems.push(`[views ${theme}] at ${state.path}, expected /analytics/${view}`);
    if (!state.search.includes('range=week') || !state.search.includes('protocol=Resp')) problems.push(`[views ${theme}] query string lost (${state.search})`);
    if (state.focused !== 'analytics-view') problems.push(`[views ${theme}] focus moved to ${state.focused}`);
  }
  // Keyboard: focus the select and type the first letters of a view (a native select's type-ahead).
  await viewSelect.focus();
  await page.keyboard.type('Lat');
  await page.waitForTimeout(400);
  const typed = await page.evaluate(() => location.pathname);
  if (typed !== '/analytics/latency') problems.push(`[views ${theme}] type-ahead went to ${typed}`);
  await page.goBack();
  await page.waitForTimeout(400);
  const back = await page.evaluate(() => ({ path: location.pathname, value: document.getElementById('analytics-view')?.value }));
  if (back.path !== '/analytics/requests' || back.value !== 'requests') problems.push(`[views ${theme}] back went to ${back.path} (${back.value})`);

  // The protocol filter narrows what a chart draws: after choosing REST, the data table of "Requests by
  // protocol" has the bucket column and REST only, and the filter shows as a chip.
  if (ANALYTICS_MOCK) {
    await page.goto(`${BASE}/analytics/protocols?range=hour`, { waitUntil: 'networkidle' });
    await page.getByLabel('Protocol', { exact: true }).selectOption('Rest');
    await page.waitForTimeout(800);
    const frame = page.locator('figure', { has: page.locator('h3', { hasText: /^Requests by protocol$/ }) });
    await frame.getByRole('button', { name: 'Show data table' }).click();
    const headers = await frame.locator('th').allTextContents(); // text, not the CSS uppercase rendering
    if (headers.map((text) => text.trim()).join('|') !== 'Bucket|REST') problems.push(`[filter ${theme}] table columns ${headers.join('|')}`);
    const chip = await page.getByRole('group', { name: 'Active filters' }).innerText().catch(() => '');
    if (!chip.includes('Protocol: REST')) problems.push(`[filter ${theme}] no protocol chip (${chip})`);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-analytics-protocol-filter.png` });
  }

  // A chart's buckets by keyboard: Tab reaches one bucket, arrows move, the tooltip follows, Enter narrows
  // the window to that bucket (a removable chip), and the chip's button clears it.
  if (ANALYTICS_MOCK) {
    await page.goto(`${BASE}/analytics/protocols?range=hour`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(500);
    const column = page.locator('.analytics-chart-column[tabindex="0"]').first();
    await column.focus();
    await page.keyboard.press('ArrowLeft');
    await page.keyboard.press('ArrowLeft');
    const tooltip = await page.locator('[role="tooltip"]').count();
    if (!tooltip) problems.push(`[chart ${theme}] no tooltip after moving with the arrow keys`);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-analytics-chart-keyboard.png` });
    await page.keyboard.press('Enter');
    await page.waitForTimeout(300);
    if (!/from=.*&to=/.test(await page.evaluate(() => window.location.search))) problems.push(`[chart ${theme}] Enter did not set a custom window`);
    const chip = page.getByRole('button', { name: 'Remove the custom window' });
    if (!(await chip.count())) problems.push(`[chart ${theme}] no custom window chip`);
    else {
      await chip.click();
      await page.waitForTimeout(200);
      if (/from=/.test(await page.evaluate(() => window.location.search))) problems.push(`[chart ${theme}] the chip did not clear the window`);
    }

    // The Analytics reset confirmation in Settings.
    await page.goto(`${BASE}/node/settings`, { waitUntil: 'networkidle' });
    const reset = page.getByRole('button', { name: 'Reset analytics' });
    if (await reset.count()) {
      orders.push([
        `${theme} analytics reset`,
        await checkDialog(page, `${theme}/analytics-reset`, () => reset.click(), { trigger: reset, screenshot: `${OUT}/${PREFIX}${theme}-analytics-reset.png` }),
      ]);
    } else {
      problems.push(`[settings ${theme}] no Reset analytics button`);
    }
  }

  // Versioning: "Show versions" swaps the object table for the version listing, and a row's Versions action opens
  // that key's history.
  if (VERSIONED_CONTAINER) {
    await page.goto(`${BASE}/data/containers/${VERSIONED_CONTAINER}`, { waitUntil: 'networkidle' });
    const toggle = page.getByLabel('Show versions');
    if (await toggle.count()) {
      await toggle.check();
      await page.waitForTimeout(500);
      await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-versions-listing.png` });
      const actions = page.locator('tbody tr').first().getByRole('button', { name: 'Actions' });
      if (await actions.count()) {
        orders.push([
          `${theme} versions`,
          await checkDialog(
            page,
            `${theme}/versions`,
            async () => {
              await actions.click();
              await page.getByRole('menuitem', { name: 'Versions' }).click();
            },
            { screenshot: `${OUT}/${PREFIX}${theme}-versions-history.png` },
          ),
        ]);
      } else {
        problems.push(`[versions ${theme}] the version listing of ${VERSIONED_CONTAINER} is empty`);
      }
    } else {
      problems.push(`[versions ${theme}] no Show versions toggle on ${VERSIONED_CONTAINER}; is versioning enabled?`);
    }
  }

  // Backup form. A Memory-mode node has no backups, so the page shows an explanation and no button.
  await page.goto(`${BASE}/data/backups`, { waitUntil: 'networkidle' });
  const create = page.locator('.page-header button.button-primary').first();
  if (await create.count()) {
    orders.push([
      `${theme} backup`,
      await checkDialog(page, `${theme}/backup`, () => create.click(), { trigger: create, screenshot: `${OUT}/${PREFIX}${theme}-backup.png` }),
    ]);
  }

  // Snapshots tab: take snapshot, clone container, and add schedule from their buttons (opened and closed, never
  // submitted); then, on the sweep's own snapshot, the row menu's rollback, restore, and clone dialogs, the rollback
  // dialog again with the safety snapshot unchecked, the snapshot's page, and an object in it.
  await page.goto(`${BASE}/data/containers/${encodeURIComponent(CONTAINER)}/snapshots`, { waitUntil: 'networkidle' });
  for (const [label, name] of [
    ['snapshot-create', 'Take snapshot'],
    ['snapshot-clone-live', 'Clone container'],
    ['snapshot-schedule', 'Add schedule'],
  ]) {
    const button = page.getByRole('button', { name, exact: true }).first();
    if (!(await button.count())) continue;
    orders.push([`${theme} ${label}`, await checkDialog(page, `${theme}/${label}`, () => button.click(), { trigger: button, screenshot: `${OUT}/${PREFIX}${theme}-${label}.png` })]);
  }
  if (qaSnapshot) {
    const row = page.locator('tbody tr', { hasText: SNAPSHOT_NAME }).first();
    if (await row.count()) {
      for (const [label, item] of [
        ['snapshot-rollback', 'Roll back'],
        ['snapshot-restore', 'Restore'],
        ['snapshot-clone', 'Clone'],
      ]) {
        orders.push([
          `${theme} ${label}`,
          await checkDialog(
            page,
            `${theme}/${label}`,
            async () => {
              await row.getByRole('button', { name: 'Actions' }).click();
              await page.getByRole('menuitem', { name: item, exact: true }).click();
            },
            { screenshot: `${OUT}/${PREFIX}${theme}-${label}.png` },
          ),
        ]);
      }
      // Rollback without a safety snapshot: the warning and the typed confirmation, then Cancel.
      await row.getByRole('button', { name: 'Actions' }).click();
      await page.getByRole('menuitem', { name: 'Roll back', exact: true }).click();
      const dialog = page.locator('[role="dialog"]');
      await dialog.getByLabel('Take a safety snapshot of the container first').uncheck();
      await page.waitForTimeout(300);
      await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-snapshot-rollback-unsafe.png` });
      if (!(await dialog.getByRole('button', { name: 'Roll back' }).isDisabled())) {
        problems.push(`[snapshot-rollback ${theme}] Roll back is enabled without a safety snapshot before the name is typed`);
      }
      await dialog.getByRole('button', { name: 'Cancel' }).click();
    } else {
      problems.push(`[snapshots ${theme}] ${SNAPSHOT_NAME} is not listed on the Snapshots tab of ${CONTAINER}`);
    }

    await page.goto(`${BASE}/data/containers/${encodeURIComponent(CONTAINER)}/snapshots/${qaSnapshot.Id}`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(500);
    await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-snapshot-page.png`, fullPage: true });
    const objectRow = page.locator('tbody tr').filter({ hasText: 'str:1' }).first();
    if (await objectRow.count()) {
      orders.push([
        `${theme} snapshot-object`,
        await checkDialog(page, `${theme}/snapshot-object`, () => objectRow.locator('td').nth(1).click(), { screenshot: `${OUT}/${PREFIX}${theme}-snapshot-object.png` }),
      ]);
    } else {
      problems.push(`[snapshot-object ${theme}] str:1 is not listed in ${SNAPSHOT_NAME}`);
    }
  }

  await page.goto(`${BASE}/data/containers/${encodeURIComponent(CONTAINER)}/lineage`, { waitUntil: 'networkidle' });
  await page.waitForTimeout(300);
  await page.screenshot({ path: `${OUT}/${PREFIX}${theme}-snapshot-lineage.png`, fullPage: true });

  await context.close();
}

await browser.close();
if (qaSnapshot) {
  const removed = await fetch(`${ENDPOINT}/v1.0/snapshots/${encodeURIComponent(qaSnapshot.Id)}`, { method: 'DELETE' });
  if (removed.status !== 204) problems.push(`[snapshots] could not delete ${SNAPSHOT_NAME} (${removed.status}); delete it by hand`);
}
const report = [
  problems.join('\n') || 'no problems detected',
  '',
  'Tab order per dialog:',
  ...orders.map(([label, order]) => `${label}: ${order.join(' -> ')}`),
].join('\n');
fs.writeFileSync(`${OUT}/${PREFIX}modals-report.txt`, report);
console.log(problems.length ? problems.join('\n') : 'CLEAN: every dialog keeps focus, closes on Escape, and returns focus');
