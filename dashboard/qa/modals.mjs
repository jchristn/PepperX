// Modal QA: opens the dialogs added for v0.2.0 (the value viewer for every value type, its command
// console tab, the envelope editor, the restart confirmation, the mode-switch confirmation, and the
// backup form) in both themes and checks keyboard behaviour: focus starts inside the dialog, Tab and
// Shift+Tab stay inside it, Escape closes it, and focus returns to the control that opened it.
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

for (const theme of ['light', 'dark']) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript(
    ([endpoint, themeValue]) => {
      window.localStorage.setItem('pepperx.endpoint', endpoint);
      window.localStorage.setItem('pepperx.theme', themeValue);
      window.localStorage.setItem('pepperx.locale', 'en');
      window.localStorage.setItem('pepperx.setupDismissed', 'true');
    },
    [ENDPOINT, theme],
  );
  const page = await context.newPage();
  page.on('pageerror', (error) => problems.push(`[pageerror ${theme}] ${error.message}`));
  page.on('console', (message) => {
    if (message.type() === 'error') problems.push(`[console ${theme}] ${message.text()}`);
  });

  // Value viewer for every type, opened through the ?key= link (the same path the top-keys table uses).
  for (const key of VALUE_KEYS) {
    const name = key.replace(':', '-');
    await page.goto(`${BASE}/containers/${CONTAINER}?key=${encodeURIComponent(key)}`, { waitUntil: 'networkidle' });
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
      await page.goto(`${BASE}/containers/${CONTAINER}?key=${encodeURIComponent(key)}`, { waitUntil: 'networkidle' });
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

  // Envelope editor, from the New value button.
  await page.goto(`${BASE}/containers/${CONTAINER}`, { waitUntil: 'networkidle' });
  const newValue = page.getByRole('button', { name: 'New value' });
  orders.push([
    `${theme} editor`,
    await checkDialog(page, `${theme}/editor`, () => newValue.click(), { trigger: newValue, screenshot: `${OUT}/${PREFIX}${theme}-editor.png` }),
  ]);

  // Restart confirmation.
  await page.goto(`${BASE}/settings`, { waitUntil: 'networkidle' });
  const restart = page.getByRole('button', { name: 'Restart node' });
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

  // Backup form. A Memory-mode node has no backups, so the page shows an explanation and no button.
  await page.goto(`${BASE}/backups`, { waitUntil: 'networkidle' });
  const create = page.locator('.page-header button.button-primary').first();
  if (await create.count()) {
    orders.push([
      `${theme} backup`,
      await checkDialog(page, `${theme}/backup`, () => create.click(), { trigger: create, screenshot: `${OUT}/${PREFIX}${theme}-backup.png` }),
    ]);
  }

  await context.close();
}

await browser.close();
const report = [
  problems.join('\n') || 'no problems detected',
  '',
  'Tab order per dialog:',
  ...orders.map(([label, order]) => `${label}: ${order.join(' -> ')}`),
].join('\n');
fs.writeFileSync(`${OUT}/${PREFIX}modals-report.txt`, report);
console.log(problems.length ? problems.join('\n') : 'CLEAN: every dialog keeps focus, closes on Escape, and returns focus');
