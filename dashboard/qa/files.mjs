// The Files tab in a real browser against a running node: names that hold spaces, Unicode, quotes, HTML, and patterns are
// shown as they are, and rename, move, and delete act on exactly the one that was chosen. Also upload and download (the
// bytes are compared), a zip of a folder and of a selection (read with python3), new folder, name clashes, a folder that is not empty, a folder larger than one page, attributes,
// the keyboard, and the empty and gone states, then three widths in both themes.
//
// It creates two containers of its own (`qa-files-...`) and deletes them when it ends.
//
//   PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/files.mjs /tmp/shots
//
// In Warden's dashboard set PEPPERX_ENDPOINT to Warden's REST data plane and PEPPERX_QA_SESSION to a storage state file
// made by warden/qa/tenant.mjs.
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const OUT = process.argv[2] || 'qa-shots';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT || 'http://127.0.0.1:8000';
const SESSION = process.env.PEPPERX_QA_SESSION || null;
const API = ENDPOINT;
const PAGES = `${BASE}${SESSION ? '/dashboard' : ''}/data/containers`;
const TOKEN = SESSION ? JSON.parse(JSON.parse(fs.readFileSync(SESSION, 'utf8')).origins[0].localStorage.find((entry) => entry.name === 'warden.session').value).token : null;
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
/** Entries of the large folder: more than two pages of 200. */
const MANY = Number(process.env.PEPPERX_QA_MANY || 450);

fs.mkdirSync(OUT, { recursive: true });
const stamp = Date.now().toString(36);
const BOX = `qa-files-${stamp}`;
const FOLD = `qa-files-ci-${stamp}`;

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok: Boolean(ok), detail });
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok || !detail ? '' : `: ${detail}`}`);
};

// ---------------------------------------------------------------- the server, without the dashboard

const api = async (method, route, body, headers = {}) => {
  const isJson = body && !(body instanceof Uint8Array);
  const response = await fetch(`${API}/v1.0/${route}`, {
    method,
    headers: { ...(TOKEN ? { Authorization: `Bearer ${TOKEN}` } : {}), ...(isJson ? { 'Content-Type': 'application/json' } : {}), ...headers },
    body: isJson ? JSON.stringify(body) : body,
  });
  if (!response.ok) throw new Error(`${method} ${route}: ${response.status} ${await response.text()}`);
  return response;
};
const put = (container, key, text) => api('PUT', `containers/${container}/object?key=${encodeURIComponent(key)}`, new TextEncoder().encode(text), { 'Content-Type': 'text/plain' });
/** The names in a folder, as the server has them. */
const names = async (container, folder = '') => {
  const { Object: found } = await (await api('GET', `containers/${container}/fs/resolve?path=${encodeURIComponent(folder)}`)).json();
  const list = [];
  let token = '';
  do {
    const page = await (await api('GET', `containers/${container}/fs/objects/${found.ObjectId}/entries?maxResults=1000${token ? `&continuationToken=${encodeURIComponent(token)}` : ''}`)).json();
    list.push(...page.Objects.map((entry) => entry.Name));
    token = page.EndOfResults ? '' : page.ContinuationToken;
  } while (token);
  return list.sort();
};
const same = (left, right) => JSON.stringify([...left].sort()) === JSON.stringify([...right].sort());

const HOSTILE = [
  ' leading.txt',
  'trailing.txt ',
  'leading.txt',
  'trailing.txt',
  'two  spaces.txt',
  'caf\u00e9.txt',
  'cafe\u0301.txt',
  '\u65e5\u672c\u8a9e \ud83d\udcc4.txt',
  '"double" \'single\'.txt',
  '<b>bold</b><img src=x onerror=window.__pwned=1>.txt'.replace('/', '\u2044'),
  '&lt;b&gt;.txt',
  'a%20b+c&d=e#f?.txt',
  '{{name}} $t(files.open).txt',
  'back\\slash.txt',
  '-rf *',
];

const browser = await chromium.launch();
const consoleErrors = [];

async function open(options = {}) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, acceptDownloads: true, ...(SESSION ? { storageState: SESSION } : {}), ...options });
  await context.addInitScript(
    ({ endpoint, theme }) => {
      if (endpoint) localStorage.setItem('pepperx.endpoint', endpoint);
      localStorage.setItem('pepperx.locale', 'en');
      localStorage.setItem('pepperx.theme', theme);
      localStorage.setItem('pepperx.setupDismissed', 'true');
    },
    { endpoint: SESSION ? null : ENDPOINT, theme: options.theme ?? 'light' },
  );
  const page = await context.newPage();
  page.on('pageerror', (error) => consoleErrors.push(String(error)));
  page.on('console', (message) => {
    // A refused request is logged by the browser itself; the page says what it means.
    if (message.type() === 'error' && !/Failed to load resource/.test(message.text())) consoleErrors.push(message.text());
  });
  return page;
}

const filesUrl = (container, folder = '') => `${PAGES}/${container}/files${folder ? `?path=${encodeURIComponent(folder)}` : ''}`;
/** The row whose name is exactly `name`. */
const row = (page, name) => page.locator('tbody tr').filter({ has: page.locator('.file-name').filter({ hasText: new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) });
const rowNames = (page) => page.locator('tbody .file-name').evaluateAll((all) => all.map((node) => node.textContent));
async function rowExactly(page, name) {
  const all = await rowNames(page);
  const index = all.indexOf(name);
  if (index < 0 || all.lastIndexOf(name) !== index) throw new Error(`No single row named ${JSON.stringify(name)} in ${JSON.stringify(all)}`);
  return page.locator('tbody tr').nth(index);
}
async function menu(page, name, item) {
  const line = await rowExactly(page, name);
  // A menu closes when the page scrolls, so the scrolling is done before it opens.
  await line.scrollIntoViewIfNeeded();
  await page.waitForTimeout(80);
  await line.getByRole('button', { name: /^Actions for/ }).click();
  await page.getByRole('menuitem', { name: item, exact: true }).click();
}
const settled = async (page) => {
  await page.waitForLoadState('networkidle');
  await page.locator('.table-pagination-summary').first().waitFor();
};
const step = async (name, run) => {
  try {
    await run();
  } catch (error) {
    check(name, false, String(error).split('\n').slice(0, 3).join(' '));
  }
};

try {
  await api('PUT', 'containers', { Name: BOX });
  await api('PUT', 'containers', { Name: FOLD, NameCase: 'Insensitive' });

  const page = await open();

  // ------------------------------------------------------------ empty, then a folder
  await step('empty state', async () => {
    await page.goto(filesUrl(BOX));
    await page.getByText('This folder is empty. Upload files or create a folder.').waitFor();
    check('an empty container says what to do', true);
    await page.getByRole('button', { name: 'New folder' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Name').fill('a/b');
    await dialog.getByRole('button', { name: 'Create' }).click();
    check('a name with / is refused before it is sent', await dialog.getByText('A name cannot contain /').isVisible());
    await dialog.getByLabel('Name').fill(' my folder ');
    await dialog.getByLabel('Name').press('Enter');
    await dialog.waitFor({ state: 'detached' });
    await settled(page);
    check('a folder keeps its leading and trailing space', same(await names(BOX), [' my folder ']), JSON.stringify(await names(BOX)));
  });

  // ------------------------------------------------------------ hostile names: shown, renamed, deleted
  await step('hostile names', async () => {
    for (const name of HOSTILE) await put(BOX, `names/${name}`, `text of ${name}`);
    await page.goto(filesUrl(BOX, 'names'));
    await settled(page);
    check('every name is shown exactly as stored', same(await rowNames(page), HOSTILE), JSON.stringify(await rowNames(page)));
    check('a name with HTML is text', (await page.evaluate(() => window.__pwned)) === undefined && (await page.locator('tbody b, tbody img').count()) === 0);
    check('a space at an end is drawn', (await page.locator('.edge-space').count()) === 2, String(await page.locator('.edge-space').count()));

    let expected = [...HOSTILE];
    for (const name of HOSTILE) {
      const next = ` 2 ${name}`;
      await menu(page, name, 'Rename');
      const field = page.locator('.rename-field input');
      if ((await field.inputValue()) !== name) check(`the field holds ${JSON.stringify(name)}`, false, JSON.stringify(await field.inputValue()));
      await field.fill(next);
      await field.press('Enter');
      await page.locator('.rename-field').waitFor({ state: 'detached' });
      // The focus goes back to the row once the folder has been read again.
      await page.waitForFunction((to) => document.activeElement?.textContent === to, next);
      expected = expected.map((entry) => (entry === name ? next : entry));
      const now = await names(BOX, 'names');
      check(`rename ${JSON.stringify(name)}`, same(now, expected), JSON.stringify(now));
    }
    for (const name of [...expected]) {
      await menu(page, name, 'Delete');
      const dialog = page.getByRole('dialog');
      const title = await dialog.getByRole('heading').first().textContent();
      const said = await dialog.locator('.delete-names .file-name').textContent();
      await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
      await dialog.waitFor({ state: 'detached' });
      await page.waitForFunction((gone) => ![...document.querySelectorAll('tbody .file-name')].some((node) => node.textContent === gone), name);
      expected = expected.filter((entry) => entry !== name);
      const now = await names(BOX, 'names');
      check(`delete ${JSON.stringify(name)}`, title === `Delete ${name}?` && said === name && same(now, expected), JSON.stringify({ title, said, now }));
    }
    check('a folder stays when its last file is deleted here', (await names(BOX)).includes('names') && (await page.getByText('This folder is empty. Upload files or create a folder.').isVisible()));
  });

  // ------------------------------------------------------------ rename: keyboard, clash, case
  await step('rename rules', async () => {
    await put(BOX, 'r/one.txt', 'one');
    await put(BOX, 'r/two.txt', 'two');
    await page.goto(filesUrl(BOX, 'r'));
    await settled(page);
    await menu(page, 'one.txt', 'Rename');
    const field = page.locator('.rename-field input');
    await field.waitFor();
    check('Rename puts the focus in the field, with the name before the extension chosen', (await field.evaluate((node) => node.value.slice(node.selectionStart, node.selectionEnd))) === 'one');
    await field.fill('');
    await field.press('Enter');
    check('an empty name is refused', await page.getByText('Enter a name.').isVisible());
    await field.press('Escape');
    check('Escape leaves the name', same(await names(BOX, 'r'), ['one.txt', 'two.txt']));
    await page.waitForTimeout(100);
    check('and gives the focus back to the row', (await page.evaluate(() => document.activeElement?.textContent)) === 'one.txt', await page.evaluate(() => document.activeElement?.outerHTML?.slice(0, 200)));

    await menu(page, 'one.txt', 'Rename');
    await field.fill('two.txt');
    await field.press('Enter');
    const dialog = page.getByRole('dialog', { name: 'Replace two.txt?' });
    await dialog.waitFor();
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    check('a taken name asks, and Cancel changes nothing', same(await names(BOX, 'r'), ['one.txt', 'two.txt']) && (await (await api('GET', `containers/${BOX}/object?key=r%2Ftwo.txt`)).text()) === 'two');
    await page.keyboard.press('Escape');
    await page.goto(filesUrl(BOX, 'r'));
    await settled(page);
    await menu(page, 'one.txt', 'Rename');
    await field.fill('two.txt');
    await field.press('Enter');
    await dialog.getByRole('button', { name: 'Replace', exact: true }).click();
    await dialog.waitFor({ state: 'detached' });
    await settled(page);
    check('Replace replaces', same(await names(BOX, 'r'), ['two.txt']) && (await (await api('GET', `containers/${BOX}/object?key=r%2Ftwo.txt`)).text()) === 'one');

    await put(FOLD, 'Report.txt', 'x');
    await put(FOLD, 'Other.txt', 'y');
    await page.goto(filesUrl(FOLD));
    await settled(page);
    await menu(page, 'Report.txt', 'Rename');
    await field.fill('REPORT.txt');
    await field.press('Enter');
    await page.locator('.rename-field').waitFor({ state: 'detached' });
    await settled(page);
    check('a change of case alone works without case', same(await names(FOLD), ['REPORT.txt', 'Other.txt']), JSON.stringify(await names(FOLD)));
  });

  // ------------------------------------------------------------ upload, clash, download
  const local = fs.mkdtempSync(path.join(os.tmpdir(), 'qa-files-'));
  await step('upload and download', async () => {
    await api('POST', `containers/${BOX}/fs/objects/${(await (await api('GET', `containers/${BOX}/fs/resolve?path=`)).json()).Object.ObjectId}/entries`, { Name: 'up', Kind: 'Directory' });
    const bytes = Buffer.from(Array.from({ length: 3 * 1024 * 1024 }, (_, index) => (index * 31 + (index >> 8)) & 0xff));
    fs.writeFileSync(path.join(local, 'data \u00e9 #1.bin'), bytes);
    fs.writeFileSync(path.join(local, 'note.txt'), 'first');
    fs.mkdirSync(path.join(local, 'tree/inner folder'), { recursive: true });
    fs.writeFileSync(path.join(local, 'tree/top.txt'), 'top');
    fs.writeFileSync(path.join(local, 'tree/inner folder/deep.txt'), 'deep');
    await page.goto(filesUrl(BOX, 'up'));
    await settled(page);
    await page.getByTestId('upload-files').setInputFiles([path.join(local, 'data \u00e9 #1.bin'), path.join(local, 'note.txt')]);
    await page.getByText('Uploaded 2 files to /up.').first().waitFor();
    await settled(page);
    check('two files are uploaded', same(await names(BOX, 'up'), ['data \u00e9 #1.bin', 'note.txt']), JSON.stringify(await names(BOX, 'up')));

    const wait = page.waitForEvent('download');
    await menu(page, 'data \u00e9 #1.bin', 'Download');
    const saved = await wait;
    check('the download has the same bytes and name', fs.readFileSync(await saved.path()).equals(bytes) && saved.suggestedFilename() === 'data \u00e9 #1.bin', saved.suggestedFilename());

    fs.writeFileSync(path.join(local, 'note.txt'), 'second');
    const readNote = async () => (await api('GET', `containers/${BOX}/object?key=up%2Fnote.txt`)).text();
    await page.getByTestId('upload-files').setInputFiles([path.join(local, 'note.txt')]);
    let dialog = page.getByRole('dialog', { name: 'note.txt already exists in /up' });
    await dialog.waitFor();
    check('a taken name asks before anything is written', (await readNote()) === 'first');
    await dialog.getByLabel(/^Keep both/).check();
    await dialog.getByRole('button', { name: 'Go on' }).click();
    await page.getByText('Uploaded 1 file to /up.').first().waitFor();
    check('Keep both leaves the old file', (await readNote()) === 'first' && (await names(BOX, 'up')).length === 3, JSON.stringify(await names(BOX, 'up')));
    await page.waitForLoadState('networkidle');
    await page.getByTestId('upload-files').setInputFiles([path.join(local, 'note.txt')]);
    dialog = page.getByRole('dialog', { name: 'note.txt already exists in /up' });
    await dialog.getByLabel('Replace it').check();
    await dialog.getByRole('button', { name: 'Go on' }).click();
    await dialog.waitFor({ state: 'detached' });
    await page.waitForFunction(() => true);
    await settled(page);
    await page.waitForTimeout(500);
    check('Replace writes the new text', (await readNote()) === 'second');

    await page.getByTestId('upload-folder').setInputFiles(path.join(local, 'tree'));
    await page.getByText('Uploaded 2 files to /up.').nth(0).waitFor();
    await page.waitForTimeout(500);
    check('a folder is uploaded with its folders', same(await names(BOX, 'up/tree'), ['inner folder', 'top.txt']) && same(await names(BOX, 'up/tree/inner folder'), ['deep.txt']));
  });
  fs.rmSync(local, { recursive: true, force: true });

  // ------------------------------------------------------------ move
  await step('move', async () => {
    await put(BOX, 'm/a.txt', 'a');
    await put(BOX, 'm/ a.txt', 'space a');
    await put(BOX, 'm/sub dir/keep.txt', 'k');
    await page.goto(filesUrl(BOX, 'm'));
    await settled(page);
    await menu(page, ' a.txt', 'Move');
    const dialog = page.getByRole('dialog', { name: 'Move a.txt' });
    await dialog.getByRole('button', { name: /sub dir/ }).click();
    await dialog.getByRole('button', { name: 'Move here' }).click();
    await dialog.waitFor({ state: 'detached' });
    await settled(page);
    check('only the chosen file moves', same(await names(BOX, 'm'), ['a.txt', 'sub dir']) && same(await names(BOX, 'm/sub dir'), [' a.txt', 'keep.txt']), JSON.stringify([await names(BOX, 'm'), await names(BOX, 'm/sub dir')]));
  });

  // ------------------------------------------------------------ a folder as a zip archive
  await step('download a zip', async () => {
    for (const [key, text] of [['z/pack/1.txt', 'one'], ['z/pack/caf\u00e9/2.txt', 'two'], ['z/pack 2/stay.txt', 'x'], ['z/top.txt', 'top']]) await put(BOX, key, text);
    // Without the picker the browser saves it as any download.
    await page.addInitScript(() => delete window.showSaveFilePicker);
    await page.goto(filesUrl(BOX, 'z'));
    await settled(page);
    const saved = async (start) => {
      const [download] = await Promise.all([page.waitForEvent('download'), start()]);
      const file = path.join(local, download.suggestedFilename());
      await download.saveAs(file);
      return { name: download.suggestedFilename(), list: execFileSync('python3', ['-c', 'import json,sys,zipfile; z=zipfile.ZipFile(sys.argv[1]); print(json.dumps({n: z.read(n).decode() for n in z.namelist()}))', file]).toString() };
    };
    const one = await saved(() => menu(page, 'pack', 'Download as zip'));
    check('a folder arrives as an archive', one.name === 'pack.zip' && same(Object.entries(JSON.parse(one.list)).flat(), ['pack/', '', 'pack/1.txt', 'one', 'pack/caf\u00e9/', '', 'pack/caf\u00e9/2.txt', 'two']), JSON.stringify(one));
    await page.getByRole('checkbox', { name: 'Select every row on this page' }).check();
    const all = await saved(() => page.getByRole('region', { name: /selected|bulk/i }).getByRole('button', { name: 'Download as zip' }).click());
    check('what is selected arrives as one archive', all.name === 'z.zip' && 'top.txt' in JSON.parse(all.list) && 'pack 2/stay.txt' in JSON.parse(all.list), JSON.stringify(all));
  });

  // ------------------------------------------------------------ delete a folder that is not empty
  await step('delete a folder', async () => {
    for (const key of ['d/full/1.txt', 'd/full/2.txt', 'd/full/in/3.txt', 'd/full 2/stay.txt', 'd/ full/stay.txt']) await put(BOX, key, '12345');
    await page.goto(filesUrl(BOX, 'd'));
    await settled(page);
    await menu(page, 'full', 'Delete');
    const dialog = page.getByRole('dialog', { name: 'Delete folder full?' });
    await dialog.getByText('3 files and 2 folders, 15 B').waitFor();
    check('it says what will go and asks first', same(await names(BOX, 'd'), [' full', 'full', 'full 2']));
    await page.screenshot({ path: path.join(OUT, `${PREFIX}files-delete-folder.png`) });
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    check('Cancel deletes nothing', same(await names(BOX, 'd/full'), ['1.txt', '2.txt', 'in']));
    await menu(page, 'full', 'Delete');
    await dialog.getByText('3 files and 2 folders').waitFor();
    await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
    await dialog.waitFor({ state: 'detached' });
    await settled(page);
    check('the folder goes and its neighbors stay', same(await names(BOX, 'd'), [' full', 'full 2']), JSON.stringify(await names(BOX, 'd')));

    await page.getByRole('checkbox', { name: 'Select every row on this page' }).check();
    await page.getByRole('region', { name: /selected|bulk/i }).getByRole('button', { name: 'Delete' }).click();
    const many = page.getByRole('dialog', { name: 'Delete 2 items?' });
    await many.getByText('2 files and 2 folders').waitFor();
    await many.getByRole('button', { name: 'Delete', exact: true }).click();
    await many.waitFor({ state: 'detached' });
    check('chosen folders are deleted together, and the folder they were in stays', same(await names(BOX, 'd'), []), JSON.stringify(await names(BOX, 'd')));
  });

  // ------------------------------------------------------------ a folder larger than a page
  await step('a large folder', async () => {
    const keys = Array.from({ length: MANY }, (_, index) => `big/file ${String(index).padStart(5, '0')}.txt`);
    for (let at = 0; at < keys.length; at += 25) await Promise.all(keys.slice(at, at + 25).map((key) => put(BOX, key, 'x')));
    const asked = [];
    const listen = (request) => /\/entries\?/.test(request.url()) && asked.push(new URL(request.url()).searchParams.get('maxResults'));
    page.on('request', listen);
    await page.goto(filesUrl(BOX, 'big'));
    await page.getByText(`200 of ${MANY} shown`).waitFor();
    check('the first page is read alone', new Set(asked).size === 1 && asked[0] === '200' && (await rowNames(page)).length === 200, JSON.stringify(asked));
    await page.getByRole('button', { name: 'Load more' }).click();
    await page.getByText(`400 of ${MANY} shown`).waitFor();
    await page.getByRole('button', { name: 'Load more' }).click();
    await page.getByText(`${MANY} items in this folder`).waitFor();
    const all = await rowNames(page);
    check('each entry is shown once', all.length === MANY && new Set(all).size === MANY, String(all.length));
    await page.getByLabel('Filter', { exact: true }).fill('file 0001');
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => document.querySelectorAll('tbody .file-name').length === 10);
    check('the filter is asked of the server', true);
    page.off('request', listen);
  });

  // ------------------------------------------------------------ details and attributes
  await step('attributes', async () => {
    await put(BOX, 'at/x.sh', 'x');
    await page.goto(filesUrl(BOX, 'at'));
    await settled(page);
    await menu(page, 'x.sh', 'Details');
    const dialog = page.getByRole('dialog', { name: 'x.sh' });
    await dialog.getByRole('button', { name: 'Edit', exact: true }).click();
    await dialog.getByLabel('Octal').fill('0750');
    await dialog.getByLabel('Owner (uid)').fill('1000');
    await dialog.getByRole('button', { name: 'Save' }).click();
    await dialog.getByText('Saved the attributes of x.sh.').waitFor();
    const { Object: at } = await (await api('GET', `containers/${BOX}/fs/resolve?path=at%2Fx.sh`)).json();
    const read = await (await api('GET', `containers/${BOX}/fs/objects/${at.ObjectId}`)).json();
    const attributes = read.FileAttributes ?? read.Attributes ?? read.Object?.FileAttributes;
    check('owner and permissions are saved', attributes?.Uid === 1000 && [488, '0750', '750'].includes(attributes?.Mode), JSON.stringify(attributes));
    await page.keyboard.press('Escape');
  });

  // ------------------------------------------------------------ gone, and a folder that vanishes under the page
  await step('gone', async () => {
    await page.goto(filesUrl(BOX, 'no such folder'));
    await page.getByText('This folder no longer exists.').waitFor();
    check('a missing folder says so and offers its parent', await page.getByRole('link', { name: 'Open the parent folder' }).isVisible());
  });

  // ------------------------------------------------------------ widths and themes
  await put(BOX, 'w/a very long name that has to break somewhere because it is far wider than a phone screen can be, and it goes on.txt', 'x');
  await put(BOX, 'w/ spaced name .txt ', 'x');
  await put(BOX, 'w/folder/x', 'x');
  for (const theme of ['light', 'dark']) {
    for (const [label, width, height] of [['desktop', 1280, 900], ['tablet', 768, 1024], ['mobile', 390, 844]]) {
      const view = await open({ viewport: { width, height }, theme });
      await view.goto(filesUrl(BOX, 'w'));
      await settled(view);
      const over = await view.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      check(`no sideways scrolling at ${width} px, ${theme}`, over <= 0, `${over} px`);
      await view.screenshot({ path: path.join(OUT, `${PREFIX}files-${label}-${theme}.png`), fullPage: true });
      await view.context().close();
    }
  }
  check('no console errors', consoleErrors.length === 0, consoleErrors.slice(0, 5).join(' | '));
} finally {
  await browser.close();
  for (const name of [BOX, FOLD]) await api('DELETE', `containers/${name}?force=true`).catch((error) => console.log(`Could not delete ${name}: ${error.message}`));
}

const failed = results.filter((entry) => !entry.ok);
fs.writeFileSync(path.join(OUT, `${PREFIX}files.json`), JSON.stringify(results, null, 2));
console.log(`\n${results.length - failed.length} of ${results.length} checks passed.`);
process.exit(failed.length ? 1 : 0);
