// Chart downloads sweep (M25): on every Analytics view, in both themes, download one CSV and one PNG
// through a chart's share menu, using Playwright's download event, and check the files: the CSV starts
// with a UTF-8 byte order mark and a header row; the PNG decodes and is not blank.
//
// Runs once per base URL, so plain http on 127.0.0.1 and on a LAN address (a non-localhost, insecure
// origin) are both covered: the downloads use no API that needs a secure context.
//
//   PEPPERX_DOWNLOAD_BASES="http://127.0.0.1:5173=http://127.0.0.1:8000 http://192.168.1.20:5173=http://192.168.1.20:8000"
//   (each entry is dashboard=endpoint)
import { chromium } from 'playwright';
import fs from 'node:fs';

const OUT = process.argv[2];
const PREFIX = process.env.PEPPERX_QA_PREFIX ? `${process.env.PEPPERX_QA_PREFIX}-` : '';
const ANALYTICS_MOCK = process.env.PEPPERX_ANALYTICS_MOCK || '';
const ANALYTICS_MOCK_MODE = process.env.PEPPERX_ANALYTICS_MOCK_MODE || '';
const BASES = (process.env.PEPPERX_DOWNLOAD_BASES || `${process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000'}=${process.env.PEPPERX_ENDPOINT || 'http://127.0.0.1:8100'}`)
  .split(/\s+/)
  .filter(Boolean)
  .map((entry) => entry.split('='));
// Hot spots holds tables only, so its share menus offer CSV and no PNG; the sweep checks that too.
const TABLE_ONLY = new Set(['hotspots']);
const VIEWS = ['requests', 'protocols', 'latency', 'errors', 'throughput', 'connections', 'uploads', 'capacity', 'inventory', 'keyspace', 'hotspots'];

fs.mkdirSync(OUT, { recursive: true });
const browser = await chromium.launch();
const problems = [];
const results = [];

/** Download through the first share menu on the page that offers `label`. */
async function download(page, label) {
  const buttons = page.getByRole('button', { name: 'Share or download' });
  const count = await buttons.count();
  for (let index = 0; index < count; index += 1) {
    const button = buttons.nth(index);
    await button.scrollIntoViewIfNeeded();
    await button.click();
    const item = page.getByRole('menuitem', { name: label });
    if (await item.count()) {
      const [file] = await Promise.all([page.waitForEvent('download', { timeout: 15_000 }), item.click()]);
      return file;
    }
    await page.keyboard.press('Escape');
  }
  return null;
}

/** Decode a PNG in the page and count distinct colors on a grid of samples; blank means one color. */
async function pngInfo(page, bytes) {
  return page.evaluate(async (base64) => {
    const image = new Image();
    image.src = `data:image/png;base64,${base64}`;
    await image.decode();
    const canvas = document.createElement('canvas');
    canvas.width = image.naturalWidth;
    canvas.height = image.naturalHeight;
    const context = canvas.getContext('2d');
    context.drawImage(image, 0, 0);
    const colors = new Set();
    for (let y = 0; y < canvas.height; y += Math.max(1, Math.floor(canvas.height / 60))) {
      for (let x = 0; x < canvas.width; x += Math.max(1, Math.floor(canvas.width / 60))) {
        colors.add(context.getImageData(x, y, 1, 1).data.join(','));
      }
    }
    return { width: image.naturalWidth, height: image.naturalHeight, colors: colors.size, corner: context.getImageData(1, 1, 1, 1).data.join(',') };
  }, bytes.toString('base64'));
}

for (const [base, endpoint] of BASES) {
  const host = new URL(base).hostname.replace(/[^a-z0-9]+/gi, '-');
  for (const theme of ['light', 'dark']) {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, acceptDownloads: true, deviceScaleFactor: 1 });
    await context.addInitScript(
      ([endpointValue, themeValue, mock, mockMode]) => {
        window.localStorage.setItem('pepperx.endpoint', endpointValue);
        window.localStorage.setItem('pepperx.theme', themeValue);
        window.localStorage.setItem('pepperx.locale', 'en');
        window.localStorage.setItem('pepperx.setupDismissed', 'true');
        if (mock) window.localStorage.setItem('pepperx.analyticsMock', mock);
        else window.localStorage.removeItem('pepperx.analyticsMock');
        if (mockMode) window.localStorage.setItem('pepperx.analyticsMockMode', mockMode);
        else window.localStorage.removeItem('pepperx.analyticsMockMode');
      },
      [endpoint, theme, ANALYTICS_MOCK, ANALYTICS_MOCK_MODE],
    );
    const page = await context.newPage();
    page.on('pageerror', (error) => problems.push(`[pageerror ${host}/${theme}] ${error.message}`));
    const secure = await page.goto(base, { waitUntil: 'networkidle' }).then(() => page.evaluate(() => window.isSecureContext));

    for (const view of VIEWS) {
      await page.goto(`${base}/analytics/${view}?range=day`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(700);
      const tag = `${host}/${theme}/${view}`;

      const csv = await download(page, 'Download CSV');
      if (!csv) problems.push(`[csv ${tag}] no chart offered a CSV`);
      else {
        const path = `${OUT}/${PREFIX}${host}-${theme}-${csv.suggestedFilename()}`;
        await csv.saveAs(path);
        const bytes = fs.readFileSync(path);
        const bom = bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf;
        const lines = bytes.toString('utf8').replace(/^﻿/, '').split('\r\n').filter(Boolean);
        if (!bom) problems.push(`[csv ${tag}] no byte order mark`);
        if (lines.length < 2) problems.push(`[csv ${tag}] ${lines.length} lines`);
        if (!/^pepperx-[a-z0-9-]+-\d{8}-\d{6}\.csv$/.test(csv.suggestedFilename())) problems.push(`[csv ${tag}] file name ${csv.suggestedFilename()}`);
        results.push(`${tag} CSV ${csv.suggestedFilename()} ${lines.length} lines, header: ${lines[0]}`);
      }

      const png = await download(page, 'Download PNG');
      if (TABLE_ONLY.has(view)) {
        if (png) problems.push(`[png ${tag}] a PNG offered for a view without a chart`);
        else results.push(`${tag} PNG not offered (tables only), as expected`);
      } else if (!png) problems.push(`[png ${tag}] no chart offered a PNG`);
      else {
        const path = `${OUT}/${PREFIX}${host}-${theme}-${png.suggestedFilename()}`;
        await png.saveAs(path);
        const bytes = fs.readFileSync(path);
        const signature = bytes.subarray(0, 8).toString('hex') === '89504e470d0a1a0a';
        const info = signature ? await pngInfo(page, bytes) : null;
        if (!signature) problems.push(`[png ${tag}] not a PNG`);
        else if (info.colors < 3) problems.push(`[png ${tag}] blank (${info.colors} colors)`);
        if (info && info.width < 1000) problems.push(`[png ${tag}] ${info.width}px wide, below 2x`);
        results.push(`${tag} PNG ${png.suggestedFilename()} ${info ? `${info.width}x${info.height}, ${info.colors} colors, background ${info.corner}` : 'invalid'}`);
      }
    }
    results.push(`${host}/${theme}: window.isSecureContext = ${secure}`);
    await context.close();
  }
}

await browser.close();
const report = [problems.join('\n') || 'no problems detected', '', ...results];
fs.writeFileSync(`${OUT}/${PREFIX}downloads-report.txt`, report.join('\n'));
console.log(problems.length ? problems.join('\n') : `CLEAN: ${results.filter((line) => / (CSV|PNG) /.test(line)).length} downloads checked`);
