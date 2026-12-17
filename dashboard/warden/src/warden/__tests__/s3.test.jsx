/**
 * S22: S3 through Warden in the dashboard, against a mocked management API. The snippet and endpoint helpers; the
 * Settings S3 card (base domains, POST uploads, chunk signatures); the Connect page; the tenant
 * page's S3 endpoint column and connection dialog; the credential connection dialog; and the audit and request
 * history filters that list the S3 request types and status codes.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import de from '../../i18n/warden/de.json';
import en from '../../i18n/warden/en.json';
import es from '../../i18n/warden/es.json';
import fr from '../../i18n/warden/fr.json';
import ja from '../../i18n/warden/ja.json';
import zh from '../../i18n/warden/zh.json';
import { SESSION_KEY, TENANT_KEY } from '../auth/AuthContext.jsx';
import { availableDomains } from '../components/S3Connect.jsx';
import {
  S3_CLIENTS,
  S3_REQUEST_TYPES,
  S3_STATUS_CODES,
  S3_TOPICS,
  clientEndpoint,
  isValidDomain,
  normalizeDomain,
  objectUrl,
  s3DocsUrl,
  s3Snippets,
  virtualHostEndpoint,
} from '../s3.js';
import { parseDomainLines } from '../views/SettingsView.jsx';

const BASE = 'http://127.0.0.1:9000';
const S3 = 'http://127.0.0.1:8001';
const ADMIN = { principalType: 'Administrator', principalId: 'adm1', email: 'admin@example.com', isAdmin: true, fullAccess: true, roles: [], permissions: [], expiresUtc: '2030-01-01T00:00:00Z' };
const VIEWER = {
  principalType: 'User',
  principalId: 'usr_v',
  userId: 'usr_v',
  email: 'v@acme.test',
  tenantId: 'ten_acme',
  tenantName: 'acme',
  isAdmin: false,
  isTenantAdmin: false,
  fullAccess: false,
  roles: ['Viewer'],
  permissions: [{ name: 'Read objects', type: 'permit', resourceTypes: ['object'], operationTypes: ['read'], scope: 'tenant' }],
  expiresUtc: '2030-01-01T00:00:00Z',
};
const ACME = { id: 'ten_acme', name: 'acme', s3BaseDomain: 'acme.s3.example.com', isProtected: false, active: true, createdUtc: '2026-12-09T00:00:00Z' };
const CREDENTIAL = { id: 'cred_1', tenantId: 'ten_acme', name: 'ci', accessKey: 'AKIDACME1', authMode: 'hybrid', userId: 'usr_v', active: true, createdUtc: '2026-12-09T00:00:00Z' };
const SETTINGS = {
  management: { port: 9000, corsOrigins: [] },
  dataPlane: {
    rest: { port: 8000 },
    s3Protocol: {
      regions: ['us-west-1'],
      service: 's3',
      clockSkewSeconds: 900,
      baseDomains: ['s3.example.com'],
      postObjectEnabled: true,
      verifyChunkSignatures: true,
    },
    hookTimeoutMs: 5000,
  },
  overriddenFields: [],
};

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

function mockServer({ whoami = ADMIN, settings = SETTINGS } = {}) {
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.3.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, whoami);
    if (pathname === '/v1.0/settings' && method === 'GET') return whoami.isAdmin ? reply(200, settings) : reply(403, { error: 'Forbidden', message: 'System administrators only.' });
    if (pathname === '/v1.0/settings' && method === 'PUT') return reply(200, { settings, appliedLive: ['DataPlane.S3Protocol.BaseDomains'], restartRequired: [], warnings: [], persisted: true });
    if (pathname === '/v1.0/tenants' && method === 'GET') return reply(200, { objects: [ACME], totalRecords: 1 });
    if (pathname === '/v1.0/tenants/ten_acme' && method === 'GET') return reply(200, ACME);
    if (pathname === '/v1.0/tenants/ten_acme/credentials' && method === 'GET') return reply(200, { objects: [CREDENTIAL], totalRecords: 1 });
    if (pathname === '/v1.0/tenants/ten_acme/audit' && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === '/v1.0/api/request-history' && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === '/v1.0/api/request-history/summary') return reply(200, { totalCount: 0, totalSuccess: 0, totalFailure: 0, totalConnections: 0, averageDurationMs: 0, buckets: [] });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path, whoami, tenant = 'ten_acme') {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: whoami.principalType }));
  if (tenant && whoami.isAdmin) window.localStorage.setItem(TENANT_KEY, JSON.stringify(tenant));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

async function openRowMenu(name) {
  fireEvent.click(await screen.findByRole('button', { name: `Actions for ${name}` }));
  return screen.findByRole('menu');
}

beforeEach(async () => {
  window.localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('S3 helpers', () => {
  it('normalizes and checks base domains as Warden does', () => {
    expect(normalizeDomain(' *.S3.Example.com. ')).toBe('s3.example.com');
    expect(isValidDomain('s3.localhost')).toBe(true);
    expect(isValidDomain('*.S3.Example.com.')).toBe(true);
    expect(isValidDomain('not a domain')).toBe(false);
    expect(isValidDomain('http://s3.example.com')).toBe(false);
    expect(isValidDomain('localhost')).toBe(false);
    expect(parseDomainLines('s3.example.com\n\n  s3.localhost , other.test')).toEqual(['s3.example.com', 's3.localhost', 'other.test']);
  });

  it('builds path-style and virtual-hosted endpoints on the S3 port', () => {
    expect(clientEndpoint(S3, 'path')).toBe('http://127.0.0.1:8001');
    expect(clientEndpoint(S3, 'virtual', 's3.example.com')).toBe('http://s3.example.com:8001');
    expect(clientEndpoint(S3, 'virtual', '')).toBe('http://127.0.0.1:8001');
    expect(virtualHostEndpoint(S3, '*.S3.example.com', 'photos')).toBe('http://photos.s3.example.com:8001');
    expect(virtualHostEndpoint('https://warden.example.com', 's3.example.com', 'photos')).toBe('https://photos.s3.example.com');
    expect(virtualHostEndpoint(S3, '', 'photos')).toBeNull();
    expect(objectUrl(S3, 'path', '', 'photos', 'a b/c.jpg')).toBe('http://127.0.0.1:8001/photos/a%20b/c.jpg');
    expect(objectUrl(S3, 'virtual', 's3.example.com', 'photos', 'a.jpg')).toBe('http://photos.s3.example.com:8001/a.jpg');
    expect(s3DocsUrl('https://github.com/jchristn/PepperX/', 'through-warden')).toBe('https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md#through-warden');
  });

  it('writes every client and topic in both styles, never with a secret', () => {
    const path = s3Snippets({ s3Url: S3, accessKey: 'AKIDACME1', bucket: 'photos', key: 'a/b.jpg' });
    const virtual = s3Snippets({ s3Url: S3, style: 'virtual', baseDomain: 's3.example.com', accessKey: 'AKIDACME1', bucket: 'photos', key: 'a/b.jpg' });
    for (const client of S3_CLIENTS) {
      for (const topic of S3_TOPICS) {
        expect(path[client][topic], `${client}.${topic}`).toBeTruthy();
        expect(virtual[client][topic], `${client}.${topic}`).toBeTruthy();
      }
    }
    expect(path.awsCli.basics).toContain('aws --endpoint-url http://127.0.0.1:8001 s3 cp ./summary.csv s3://photos/a/b.jpg');
    expect(path.awsCli.basics).toContain('export AWS_ACCESS_KEY_ID=AKIDACME1');
    expect(path.awsCli.presignedUrl).toContain('s3 presign s3://photos/a/b.jpg --expires-in 600');
    expect(virtual.awsCli.basics).toContain('addressing_style virtual');
    expect(virtual.awsCli.basics).toContain('--endpoint-url http://s3.example.com:8001');
    expect(path.boto3.basics).toContain('"addressing_style": "path"');
    expect(virtual.boto3.basics).toContain('"addressing_style": "virtual"');
    expect(path.boto3.presignedPost).toContain('generate_presigned_post');
    expect(path.boto3.presignedPost).toContain('"a/${filename}"');
    expect(path.jsV3.basics).toContain('forcePathStyle: true');
    expect(virtual.jsV3.basics).toContain('forcePathStyle: false');
    expect(path.jsV3.presignedUrl).toContain("from '@aws-sdk/s3-request-presigner'");
    expect(path.jsV3.presignedPost).toContain("from '@aws-sdk/s3-presigned-post'");
    expect(path.dotnet.basics).toContain('ForcePathStyle = true');
    expect(virtual.dotnet.basics).toContain('ServiceURL = "http://s3.example.com:8001"');
    expect(path.dotnet.presignedUrl).toContain('GetPreSignedURLAsync');
    expect(path.dotnet.presignedPost).toContain('CreatePresignedPostAsync');
    // Virtual-hosted without a base domain falls back to path-style.
    expect(s3Snippets({ s3Url: S3, style: 'virtual' }).boto3.basics).toContain('"addressing_style": "path"');
    for (const snippets of [path, virtual]) {
      for (const client of S3_CLIENTS) expect(Object.values(snippets[client]).join('\n')).toMatch(/AWS_SECRET_ACCESS_KEY/);
    }
  });

  it('lists the tenant domain first and each domain once', () => {
    expect(availableDomains('Acme.S3.example.com', ['s3.example.com', 'acme.s3.example.com', ''])).toEqual([
      { domain: 'acme.s3.example.com', source: 'tenant' },
      { domain: 's3.example.com', source: 'shared' },
    ]);
  });

  it('names every S3 operation PepperX supports under its request type, and the S3 error statuses', () => {
    const operations = S3_REQUEST_TYPES.flatMap((entry) => entry.operations);
    for (const name of ['PostObject', 'GetBucketAcl', 'PutObjectAcl', 'GetBucketOwnershipControls', 'ListObjectVersions', 'GetBucketVersioning', 'CopyObject', 'UploadPartCopy']) {
      expect(operations, name).toContain(name);
    }
    expect(new Set(S3_REQUEST_TYPES.map((entry) => entry.value)).size).toBe(S3_REQUEST_TYPES.length);
    const errors = S3_STATUS_CODES.flatMap((entry) => entry.errors);
    for (const code of ['NotModified', 'PreconditionFailed', 'BadDigest', 'InvalidDigest', 'AccessControlListNotSupported', 'ConditionalRequestConflict', 'InvalidPartNumber', 'NotImplemented']) {
      expect(errors, code).toContain(code);
    }
  });

  it('labels every client and topic in every locale', () => {
    for (const [locale, catalog] of Object.entries({ en, de, es, fr, ja, zh })) {
      for (const client of S3_CLIENTS) expect(catalog.s3.client[client], `${locale}: ${client}`).toBeTruthy();
      for (const topic of S3_TOPICS) expect(catalog.s3.topic[topic], `${locale}: ${topic}`).toBeTruthy();
    }
  });
});

describe('Settings, S3 card (S22.2)', () => {
  it('edits base domains and POST uploads in one card, links the documentation, and sends only what changed', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/system/settings', ADMIN);

    const card = (await screen.findByRole('heading', { name: 'S3' })).closest('section');
    const domains = within(card).getByLabelText(/Shared base domains/);
    expect(domains).toHaveValue('s3.example.com');
    // S19.3: chunk-signature verification is a live switch, on by default.
    expect(within(card).queryByText('Not available yet')).not.toBeInTheDocument();
    expect(within(card).getByLabelText('dataPlane.s3Protocol.verifyChunkSignatures')).toBeChecked();
    expect(within(card).getByLabelText('dataPlane.s3Protocol.verifyChunkSignatures')).not.toBeDisabled();
    expect(within(card).getByText(/403 SignatureDoesNotMatch/)).toBeInTheDocument();
    const links = within(card).getAllByRole('link', { name: 'S3 API documentation' }).map((link) => link.getAttribute('href'));
    expect(links).toContain('https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md#virtual-hosted-style-addressing');
    expect(links).toContain('https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md#browser-based-post-uploads');
    expect(links).toContain('https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md#chunk-and-trailer-signatures');
    // The S3 fields are not repeated in the generic Data plane section.
    expect(document.querySelectorAll('[id="setting-dataPlane.s3Protocol.regions"]')).toHaveLength(1);
    expect(document.getElementById('setting-dataPlane.hookTimeoutMs')).not.toBeNull();

    fireEvent.change(domains, { target: { value: 's3.example.com\nnot a domain\n*.S3.Localhost.' } });
    expect(within(card).getByRole('alert')).toHaveTextContent('not a domain');
    expect(within(card).getByText('Saved as: s3.localhost')).toBeInTheDocument();
    fireEvent.change(domains, { target: { value: 's3.example.com\ns3.localhost' } });
    fireEvent.click(within(card).getByLabelText('dataPlane.s3Protocol.postObjectEnabled'));
    fireEvent.click(within(card).getByLabelText('dataPlane.s3Protocol.verifyChunkSignatures'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      const put = fetchMock.mock.calls.find(([url, init]) => url.endsWith('/v1.0/settings') && init.method === 'PUT');
      expect(JSON.parse(put[1].body)).toEqual({ dataPlane: { s3Protocol: { baseDomains: ['s3.example.com', 's3.localhost'], postObjectEnabled: false, verifyChunkSignatures: false } } });
    });
  });

  it('locks a field an environment variable sets', async () => {
    vi.stubGlobal('fetch', mockServer({ settings: { ...SETTINGS, overriddenFields: ['DataPlane.S3Protocol.BaseDomains'] } }));
    renderAt('/dashboard/system/settings', ADMIN);
    const card = (await screen.findByRole('heading', { name: 'S3' })).closest('section');
    expect(within(card).getByLabelText(/Shared base domains/)).toBeDisabled();
  });
});

describe('Connect (S22.4)', () => {
  it('shows the tenant and shared virtual-hosted endpoints and switches snippets by style and client', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/data/connect', ADMIN);

    expect(await screen.findByText('http://my-bucket.acme.s3.example.com:8001')).toBeInTheDocument();
    expect(screen.getByText('http://my-bucket.s3.example.com:8001')).toBeInTheDocument();
    expect(screen.getByText('http://127.0.0.1:8001/my-bucket')).toBeInTheDocument();
    expect(screen.getByText('Virtual-hosted (tenant domain)')).toBeInTheDocument();
    expect(screen.getByText(/s3 cp \.\/summary\.csv s3:\/\/my-bucket/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Bucket'), { target: { value: 'photos' } });
    fireEvent.change(screen.getByLabelText('Access key'), { target: { value: 'AKIDACME1' } });
    fireEvent.click(screen.getByRole('tab', { name: 'boto3 (Python)' }));
    expect(screen.getAllByText(/"addressing_style": "path"/).length).toBeGreaterThan(0);
    fireEvent.change(screen.getByLabelText('Addressing'), { target: { value: 'virtual' } });
    expect(screen.getAllByText(/endpoint_url="http:\/\/acme\.s3\.example\.com:8001"/).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/aws_access_key_id="AKIDACME1"/).length).toBeGreaterThan(0);
    fireEvent.change(screen.getByLabelText('Base domain'), { target: { value: 's3.example.com' } });
    expect(screen.getAllByText(/endpoint_url="http:\/\/s3\.example\.com:8001"/).length).toBeGreaterThan(0);
    expect(screen.getByText(/\*\.s3\.example\.com, pointing at Warden/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'AWSSDK.S3 (.NET)' }));
    expect(screen.getByText(/CreatePresignedPostAsync/)).toBeInTheDocument();
  });

  it('works for a viewer, who cannot read settings, and says where shared domains come from', async () => {
    vi.stubGlobal('fetch', mockServer({ whoami: VIEWER }));
    renderAt('/dashboard/data/connect', VIEWER);
    expect(await screen.findByText('http://my-bucket.acme.s3.example.com:8001')).toBeInTheDocument();
    expect(screen.queryByText('http://my-bucket.s3.example.com:8001')).toBeNull();
    expect(screen.getByText(/Shared S3 base domains are set by a system administrator/)).toBeInTheDocument();
  });

  it('warns when POST uploads are off', async () => {
    vi.stubGlobal('fetch', mockServer({ settings: { ...SETTINGS, dataPlane: { ...SETTINGS.dataPlane, s3Protocol: { ...SETTINGS.dataPlane.s3Protocol, postObjectEnabled: false } } } }));
    renderAt('/dashboard/data/connect', ADMIN);
    expect(await screen.findByText(/Browser POST uploads are turned off/)).toBeInTheDocument();
  });
});

describe('tenants and credentials (S22.3, S22.4)', () => {
  it('shows a tenant\'s virtual-hosted endpoint and opens its connection dialog', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/tenancy/tenants', ADMIN);
    expect(await screen.findByText('http://{bucket}.acme.s3.example.com:8001')).toBeInTheDocument();
    const menu = await openRowMenu('acme');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'S3 connection' }));
    const dialog = await screen.findByRole('dialog', { name: 'S3 connection for acme' });
    expect(await within(dialog).findByText('http://my-bucket.acme.s3.example.com:8001')).toBeInTheDocument();
    expect(within(dialog).getByText('http://my-bucket.s3.example.com:8001')).toBeInTheDocument();
  });

  it('fills a credential\'s access key into its snippets', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/access/credentials', ADMIN);
    const menu = await openRowMenu('ci');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'S3 connection' }));
    const dialog = await screen.findByRole('dialog', { name: 'S3 connection with ci' });
    expect((await within(dialog).findAllByText(/export AWS_ACCESS_KEY_ID=AKIDACME1/)).length).toBeGreaterThan(0);
    expect(within(dialog).getByLabelText('Access key')).toHaveValue('AKIDACME1');
  });
});

describe('filters (S22.5)', () => {
  it('filters the audit by protocol, request type, and status, labelled with the S3 names', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/activity/audit', ADMIN);
    const requestType = await screen.findByLabelText('Request type');
    expect(within(requestType).getByRole('option', { name: 'ContainerAclRead (GetBucketAcl)' })).toBeInTheDocument();
    expect(within(requestType).getByRole('option', { name: 'ObjectWrite (PutObject, PostObject)' })).toBeInTheDocument();
    const status = screen.getByLabelText('Status code');
    expect(within(status).getByRole('option', { name: '412: PreconditionFailed' })).toBeInTheDocument();
    fireEvent.change(requestType, { target: { value: 'ContainerAclRead' } });
    fireEvent.change(status, { target: { value: '403' } });
    fireEvent.change(screen.getByLabelText('Protocol'), { target: { value: 'S3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => {
      const call = fetchMock.mock.calls.map(([url]) => new URL(url)).find((url) => url.pathname === '/v1.0/tenants/ten_acme/audit' && url.searchParams.get('requestType'));
      expect(call.searchParams.get('requestType')).toBe('ContainerAclRead');
      expect(call.searchParams.get('statusCode')).toBe('403');
      expect(call.searchParams.get('protocol')).toBe('S3');
    });
  });

  it('suggests the S3 statuses in request history', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/activity/requests', ADMIN);
    const input = await screen.findByLabelText('Status code');
    const list = document.getElementById(input.getAttribute('list'));
    const labels = [...list.querySelectorAll('option')].map((option) => option.getAttribute('label'));
    expect(labels).toContain('304: NotModified');
    expect(labels.find((label) => label.startsWith('400:'))).toContain('BadDigest');
  });
});

describe('Settings, scripting section', () => {
  it('explains the section and sends only the switch that changed', async () => {
    const fetchMock = mockServer({ settings: { ...SETTINGS, scripting: { enabled: false, maxConcurrentPerTenant: 4 } } });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/system/settings', ADMIN);

    const card = (await screen.findByRole('heading', { name: 'Scripts' })).closest('section');
    expect(within(card).getByText(/Warden denies every script command/)).toBeInTheDocument();
    fireEvent.click(within(card).getByLabelText('scripting.enabled'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT');
      expect(JSON.parse(put[1].body)).toEqual({ scripting: { enabled: true } });
    });
  });
});
