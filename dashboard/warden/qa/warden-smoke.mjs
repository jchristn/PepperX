/**
 * Warden dashboard smoke test (W16.13 QA): signs in against a mocked management API and visits every built page at
 * 1280 px, in the light and the dark theme. It fails on a console error, an uncaught page error, a raw i18n key on
 * screen, or a page wider than the viewport, and writes one screenshot per page and theme to qa-output/.
 *
 * Playwright is not a dependency of the app. Run it with:
 *   npm install --no-save playwright
 *   npm run build && npx vite preview --host 127.0.0.1 --port 3010 --strictPort &
 *   node qa/warden-smoke.mjs [http://127.0.0.1:3010]
 */

import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright';

const APP = process.argv[2] || 'http://127.0.0.1:3010';
const API = 'http://127.0.0.1:9000';
const OUT = path.resolve('qa-output');
const WIDTH = 1280;
const HEIGHT = 800;

const ADMIN = {
  principalType: 'Administrator',
  principalId: '00000000-0000-0000-0000-000000000001',
  email: 'admin@example.com',
  scheme: 'BearerToken',
  sessionId: 'ses-1',
  isAdmin: true,
  isTenantAdmin: false,
  fullAccess: true,
  roles: [],
  permissions: [],
  issuedUtc: new Date().toISOString(),
  expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
};

const now = Date.now();
const HISTORY = Array.from({ length: 12 }, (_, index) => ({
  id: `req-${index}`,
  createdUtc: new Date(now - index * 300_000).toISOString(),
  method: index % 3 === 0 ? 'PUT' : 'GET',
  path: index % 4 === 0 ? '/v1.0/tenants' : `/v1.0/containers/photos/objects/${index}.jpg`,
  statusCode: index % 4 === 0 ? 404 : index % 5 === 0 ? 403 : 200,
  durationMs: 4 + index,
  protocol: index % 2 ? 'Rest' : 'Management',
  userId: null,
}));
const BUCKETS = Array.from({ length: 24 }, (_, index) => ({
  bucketStartUtc: new Date(now - (24 - index) * 3_600_000).toISOString(),
  bucketEndUtc: new Date(now - (23 - index) * 3_600_000).toISOString(),
  successCount: (index * 7) % 13,
  failureCount: index % 4,
  averageDurationMs: 5 + (index % 6),
}));
const SUMMARY = {
  totalSuccess: BUCKETS.reduce((sum, bucket) => sum + bucket.successCount, 0),
  totalFailure: BUCKETS.reduce((sum, bucket) => sum + bucket.failureCount, 0),
  averageDurationMs: 7.5,
  buckets: BUCKETS,
};
SUMMARY.totalCount = SUMMARY.totalSuccess + SUMMARY.totalFailure;
const OPENAPI = {
  openapi: '3.0.1',
  info: { title: 'Warden', version: '0.1.0' },
  paths: {
    '/v1.0/token': { post: { summary: 'Issue a session token', tags: ['Tokens'] }, delete: { summary: 'Revoke the session', tags: ['Tokens'] } },
    '/v1.0/whoami': { get: { summary: 'The caller', tags: ['Tokens'] } },
    '/v1.0/api/request-history': { get: { summary: 'Request history', tags: ['History'], parameters: [{ name: 'method', in: 'query' }] } },
    '/v1.0/api/request-history/{id}': { get: { summary: 'One entry', tags: ['History'], parameters: [{ name: 'id', in: 'path' }] } },
  },
};

const SETTINGS = {
  management: { hostname: '127.0.0.1', port: 9000, corsOrigins: [] },
  dataPlane: {
    s3Protocol: { regions: ['us-west-1'], service: 's3', clockSkewSeconds: 900, baseDomains: ['s3.localhost'], postObjectEnabled: true, verifyChunkSignatures: true },
    hookTimeoutMs: 5000,
  },
  audit: { retentionDays: 90 },
  overriddenFields: [],
};

function json(route, status, body) {
  return route.fulfill({ status, contentType: 'application/json', headers: { 'Access-Control-Allow-Origin': '*' }, body: body === undefined ? '' : JSON.stringify(body) });
}

/** The W1, W4, and W6 routes answer; every W15 route answers 404 "No route matches", as today's server does. */
async function mockApi(page) {
  await page.route(`${API}/**`, async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    if (method === 'OPTIONS') return route.fulfill({ status: 204, headers: { 'Access-Control-Allow-Origin': '*', 'Access-Control-Allow-Headers': '*', 'Access-Control-Allow-Methods': '*' } });
    const p = url.pathname;
    if (p === '/v1.0/api/health') return json(route, 200, { status: 'Healthy', product: 'PepperX Warden', version: '0.1.0', startTimeUtc: new Date(now - 7_200_000).toISOString(), uptimeMs: 7_200_000 });
    if (p === '/v1.0/api/ready') return json(route, 200, { ready: true, draining: false, timestampUtc: new Date().toISOString() });
    if (p === '/v1.0/token' && method === 'POST') return json(route, 200, { token: 'smoke-token', expiresUtc: ADMIN.expiresUtc, sessionId: 'ses-1', principalType: 'Administrator' });
    if (p === '/v1.0/token' && method === 'DELETE') return json(route, 204);
    if (p === '/v1.0/token/details' || p === '/v1.0/whoami') return json(route, 200, ADMIN);
    if (p === '/openapi.json') return json(route, 200, OPENAPI);
    // S22.2: the settings, so the S3 card and the Connect page's shared base domains render.
    if (p === '/v1.0/settings' && method === 'GET') return json(route, 200, SETTINGS);
    if (p === '/v1.0/api/request-history/summary') return json(route, 200, SUMMARY);
    if (p === '/v1.0/api/request-history') return json(route, 200, { objects: HISTORY, totalRecords: HISTORY.length, endOfResults: true });
    if (p.startsWith('/v1.0/api/request-history/')) return json(route, 200, { ...HISTORY[0], requestHeaders: { Accept: 'application/json' }, responseHeaders: {}, requestBody: '', responseBody: '{}' });
    return json(route, 404, { error: 'NotFound', message: `No route matches ${method} ${p}`, requestId: 'smoke' });
  });
}

const PAGES = ['home', 'tenancy/tenants', 'access/users', 'access/credentials', 'access/roles', 'access/assignments', 'access/effective-permissions', 'activity/audit', 'activity/requests', 'explorer', 'system/proxy', 'system/settings', 'system/server', 'data/containers', 'data/connect'];

async function run() {
  fs.mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch();
  const failures = [];

  for (const theme of ['light', 'dark']) {
    const context = await browser.newContext({ viewport: { width: WIDTH, height: HEIGHT } });
    await context.addInitScript((value) => window.localStorage.setItem('pepperx.theme', value), theme);
    const page = await context.newPage();
    const problems = [];
    page.on('console', (message) => {
      if (message.type() === 'error') problems.push(`console: ${message.text()}`);
    });
    page.on('pageerror', (error) => problems.push(`pageerror: ${error.message}`));
    await mockApi(page);

    await page.goto(`${APP}/`);
    await page.getByLabel('Email').fill('admin@example.com');
    await page.getByLabel('Password', { exact: true }).fill('development-password');
    await page.screenshot({ path: path.join(OUT, `${theme}-login.png`) });
    await page.getByRole('button', { name: 'Sign in' }).click();
    await page.waitForURL('**/dashboard/home');

    for (const name of PAGES) {
      await page.goto(`${APP}/dashboard/${name}`);
      await page.waitForLoadState('networkidle');
      await page.waitForTimeout(150);
      const check = await page.evaluate(() => ({
        overflow: document.documentElement.scrollWidth - window.innerWidth,
        rawKeys: (document.body.innerText.match(/\bwarden\.[a-z]+\.[A-Za-z.]+/g) || []).slice(0, 3),
        theme: document.documentElement.getAttribute('data-theme'),
      }));
      if (check.overflow > 1) failures.push(`${theme}/${name}: ${check.overflow}px wider than the viewport`);
      if (check.rawKeys.length) failures.push(`${theme}/${name}: raw keys ${check.rawKeys.join(', ')}`);
      if (check.theme !== theme) failures.push(`${theme}/${name}: data-theme is ${check.theme}`);
      await page.screenshot({ path: path.join(OUT, `${theme}-${name.replace(/\//g, '-')}.png`), fullPage: true });
    }

    // The 404s from W15 routes are expected; the browser logs every failed fetch as a console error.
    const unexpected = problems.filter((problem) => !/404 \(Not Found\)|Failed to load resource/.test(problem));
    failures.push(...unexpected.map((problem) => `${theme}: ${problem}`));
    await context.close();
  }

  await browser.close();
  if (failures.length) {
    console.error(`Smoke test failed (${failures.length}):\n${failures.map((line) => `  ${line}`).join('\n')}`);
    process.exit(1);
  }
  console.log(`Smoke test passed: ${PAGES.length + 1} pages in light and dark at ${WIDTH} px. Screenshots in ${OUT}.`);
}

run().catch((error) => {
  console.error(error);
  process.exit(1);
});
