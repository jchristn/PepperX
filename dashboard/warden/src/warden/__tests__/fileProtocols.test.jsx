/**
 * FP9, NFS through Warden: the pure helpers (modes and system limits, POSIX IDs, certificate text, keytab reading,
 * mount commands), the API client's new routes, the record form's `lines` and `validate` fields, and the pages against
 * a mocked management API: Access > File protocols, a credential's client certificates, and the NFS card on Connect.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import App from '../../App.jsx';
import WardenApi from '../api/wardenApi.js';
import { SESSION_KEY } from '../auth/AuthContext.jsx';
import { connectAnswer } from './connectAnswer.js';
import { initialValues, toBody, validate } from '../components/RecordModal.jsx';
import { certificateExpired } from '../components/ClientCertificatesDialog.jsx';
import {
  bytesToBase64,
  certificateProblem,
  flavorsFrom,
  hasPrivateKey,
  methodAllowed,
  mountCommand,
  mountHosts,
  nfsChanges,
  nfsDraft,
  nfsProblem,
  parseLines,
  posixIdProblem,
  readKeytab,
} from '../fileProtocols.js';
import { KERBEROS_CLIENT } from '../components/NfsConnect.jsx';
import { expectedPrincipals, mappingDomainProblem, principalProblem } from '../views/admin/FileProtocolsView.jsx';

const BASE = 'http://127.0.0.1:9000';
const T = '/v1.0/tenants/ten_acme';

const PEM = '-----BEGIN CERTIFICATE-----\nMIIBszCCAVmgAwIBAgIUQ\n-----END CERTIFICATE-----\n';
const KEY = '-----BEGIN PRIVATE KEY-----\nMIGHAgEAMBMGByqGSM49\n-----END PRIVATE KEY-----\n';

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

// ------------------------------------------------------------------------------------------- helpers

describe('file protocol rules', () => {
  const both = { allowedNfsMethods: ['tls', 'kerberos'] };
  const tlsOnly = { allowedNfsMethods: ['Tls'] };

  it('reads the settings case-insensitively, with unknown values as off', () => {
    expect(nfsDraft({ nfs: { enabled: true, tls: 'Required', kerberos: 'nonsense', kerberosMinimumFlavor: 'KRB5I' } })).toEqual({
      enabled: true,
      tls: 'required',
      kerberos: 'off',
      kerberosMinimumFlavor: 'krb5i',
    });
    expect(nfsDraft(null)).toEqual({ enabled: false, tls: 'off', kerberos: 'off', kerberosMinimumFlavor: 'krb5' });
  });

  it('refuses NFS with AUTH_SYS alone, and a method the system does not allow', () => {
    const off = { enabled: true, tls: 'off', kerberos: 'off', kerberosMinimumFlavor: 'krb5' };
    expect(nfsProblem(off, both)).toBe('needsMethod');
    expect(nfsProblem({ ...off, enabled: false }, both)).toBeNull();
    expect(nfsProblem({ ...off, tls: 'allowed' }, both)).toBeNull();
    expect(nfsProblem({ ...off, kerberos: 'required' }, tlsOnly)).toBe('kerberosNotAllowed');
    expect(nfsProblem({ ...off, tls: 'allowed' }, { allowedNfsMethods: [] })).toBe('tlsNotAllowed');
    expect(methodAllowed(tlsOnly, 'tls')).toBe(true);
    expect(methodAllowed(tlsOnly, 'kerberos')).toBe(false);
    expect(methodAllowed(undefined, 'tls')).toBe(false);
  });

  it('sends only what changed, and lists the flavors from the minimum up', () => {
    const original = { enabled: false, tls: 'off', kerberos: 'off', kerberosMinimumFlavor: 'krb5' };
    expect(nfsChanges(original, { ...original })).toEqual({});
    expect(nfsChanges(original, { ...original, enabled: true, tls: 'allowed' })).toEqual({ enabled: true, tls: 'allowed' });
    expect(flavorsFrom('krb5')).toEqual(['krb5', 'krb5i', 'krb5p']);
    expect(flavorsFrom('krb5i')).toEqual(['krb5i', 'krb5p']);
    expect(flavorsFrom('krb5p')).toEqual(['krb5p']);
  });

  it('checks POSIX IDs as the server does', () => {
    expect(posixIdProblem('')).toBeNull();
    expect(posixIdProblem(null)).toBeNull();
    expect(posixIdProblem('1000')).toBeNull();
    expect(posixIdProblem(2147483646)).toBeNull();
    expect(posixIdProblem('999')).toBe('warden.fileProtocols.posixRange');
    expect(posixIdProblem('2147483647')).toBe('warden.fileProtocols.posixRange');
    expect(posixIdProblem('65534')).toBe('warden.fileProtocols.posixNobody');
    expect(posixIdProblem('12.5')).toBe('warden.fileProtocols.posixInvalid');
    expect(posixIdProblem('-5')).toBe('warden.fileProtocols.posixInvalid');
  });

  it('refuses a private key and anything that is not a PEM certificate', () => {
    expect(certificateProblem('')).toBe('pemRequired');
    expect(certificateProblem(PEM)).toBeNull();
    expect(certificateProblem(PEM + KEY)).toBe('privateKey');
    expect(certificateProblem('-----BEGIN RSA PRIVATE KEY-----\nabc\n-----END RSA PRIVATE KEY-----')).toBe('privateKey');
    expect(certificateProblem('-----BEGIN ENCRYPTED PRIVATE KEY-----')).toBe('privateKey');
    expect(certificateProblem('hello')).toBe('notPem');
    expect(hasPrivateKey(PEM)).toBe(false);
  });

  it('reads a keytab file as base64 and refuses an empty or oversized one', async () => {
    const bytes = new Uint8Array([5, 2, 0, 0, 0, 0x50, 0xff]);
    expect(bytesToBase64(bytes)).toBe(Buffer.from(bytes).toString('base64'));
    const large = new Uint8Array(100_000).map((_, index) => index % 251);
    expect(bytesToBase64(large)).toBe(Buffer.from(large).toString('base64'));
    await expect(readKeytab(new File([bytes], 'nfs.keytab'))).resolves.toBe('BQIAAABQ/w==');
    await expect(readKeytab(new File([], 'empty.keytab'))).rejects.toMatchObject({ code: 'empty' });
    await expect(readKeytab({ size: 2 * 1024 * 1024 })).rejects.toMatchObject({ code: 'tooLarge' });
    await expect(readKeytab(null)).rejects.toMatchObject({ code: 'empty' });
  });

  it('builds mount commands for each method, port, version, and host', () => {
    expect(mountCommand({ method: 'tls', host: 'nfs.example.com', container: 'media' })).toBe(
      'sudo mkdir -p /mnt/media && sudo mount -t nfs -o vers=4.2,xprtsec=mtls nfs.example.com:/media /mnt/media',
    );
    expect(mountCommand({ method: 'kerberos', host: 'nfs.example.com', container: 'media', version: '3', flavor: 'krb5i', port: 12049 })).toContain(
      '-o vers=3,sec=krb5i,port=12049 nfs.example.com:/media',
    );
    expect(mountCommand({ method: 'kerberos', host: 'fd00::7', alsoTls: true })).toContain('-o vers=4.2,xprtsec=mtls,sec=krb5p [fd00::7]:/ /mnt/pepperx');
    expect(mountCommand({ method: 'tls', host: 'h', alsoKerberos: true, flavor: 'krb5' })).toContain('vers=4.2,xprtsec=mtls,sec=krb5 ');
  });

  it('mounts the named hosts, never a wildcard, else the management host', () => {
    expect(mountHosts({ nfsHostnames: ['*', 'nfs.example.com'] }, BASE)).toEqual(['nfs.example.com']);
    expect(mountHosts({ nfsHostnames: ['*'] }, 'https://warden.example.com:9000')).toEqual(['warden.example.com']);
    expect(mountHosts(null, 'not a url')).toEqual(['localhost']);
    expect(parseLines('kdc1.example.com\n kdc2.example.com:88 ,\n\n')).toEqual(['kdc1.example.com', 'kdc2.example.com:88']);
  });

  it('checks principals and mapping domains, and names the keytab principals clients need', () => {
    expect(principalProblem('alice')).toBeNull();
    expect(principalProblem('host/client.example')).toBeNull();
    expect(principalProblem('alice@CORP.EXAMPLE')).toBe('warden.kerberos.principalHasRealm');
    expect(principalProblem('al ice')).toBe('warden.kerberos.principalInvalid');
    expect(principalProblem(' ')).toBe('warden.form.required');
    expect(mappingDomainProblem('', { mappingRule: 'nameAtDomain' })).toBe('warden.kerberos.mappingDomainRequired');
    expect(mappingDomainProblem('', { mappingRule: 'explicit' })).toBeNull();
    expect(mappingDomainProblem('corp.example', { mappingRule: 'NameAtDomain' })).toBeNull();
    // mount runs as root, which gets a ticket of its own only with -n.
    expect(KERBEROS_CLIENT).toContain('sudo rpc.gssd -n\nsudo kinit ');
    expect(expectedPrincipals('CORP.EXAMPLE', { nfs: ['a.example', 'b.example'] })).toEqual(['nfs/a.example@CORP.EXAMPLE', 'nfs/b.example@CORP.EXAMPLE']);
    expect(expectedPrincipals('CORP.EXAMPLE', { nfs: ['a.example'], smb: ['f.example'] })).toEqual(['nfs/a.example@CORP.EXAMPLE', 'cifs/f.example@CORP.EXAMPLE']);
    expect(certificateExpired({ notAfterUtc: '2020-01-01T00:00:00Z' })).toBe(true);
    expect(certificateExpired({ notAfterUtc: '2999-01-01T00:00:00Z' })).toBe(false);
  });
});

describe('record form fields (FP9)', () => {
  const fields = [
    { name: 'kdcs', type: 'lines' },
    { name: 'posixUid', type: 'number', validate: posixIdProblem },
    { name: 'mappingRule', type: 'select', options: [{ value: 'explicit' }, { value: 'nameAtDomain' }] },
    { name: 'mappingDomain', type: 'text', sendEmpty: true, validate: mappingDomainProblem },
  ];

  it('edits a list one per line and sends it as an array', () => {
    const values = initialValues(fields, { kdcs: ['kdc1', 'kdc2:88'], posixUid: null, mappingRule: 'explicit' }, 'edit');
    expect(values.kdcs).toBe('kdc1\nkdc2:88');
    expect(values.posixUid).toBe('');
    expect(toBody(fields, { ...values, kdcs: 'kdc1\n\nkdc3, kdc4' }, 'edit')).toEqual({ kdcs: ['kdc1', 'kdc3', 'kdc4'], mappingRule: 'explicit', mappingDomain: '' });
  });

  it("runs each field's own check with the other values", () => {
    expect(validate(fields, { kdcs: '', posixUid: '65534', mappingRule: 'nameAtDomain', mappingDomain: '' }, 'create')).toEqual({
      posixUid: 'warden.fileProtocols.posixNobody',
      mappingDomain: 'warden.kerberos.mappingDomainRequired',
    });
    expect(validate(fields, { kdcs: '', posixUid: '', mappingRule: 'explicit', mappingDomain: '' }, 'create')).toEqual({});
  });
});

// ------------------------------------------------------------------------------------------- client

describe('API client (FP9 routes)', () => {
  it('calls the file-protocol, certificate, keytab, and principal routes with their bodies', async () => {
    const fetchImpl = vi.fn(async (url) => (url.includes('/certificates?') || url.includes('/principals?') ? reply(200, { objects: [{ id: 'x' }], totalRecords: 1, endOfResults: true }) : reply(200, {})));
    const api = new WardenApi({ baseUrl: BASE, getToken: () => 't', fetchImpl });
    await api.fileProtocols('ten_acme');
    await api.updateFileProtocols('ten_acme', { enabled: true, tls: 'allowed' });
    expect(await api.clientCertificates('ten_acme', 'crd_1')).toEqual([{ id: 'x' }]);
    await api.registerClientCertificate('ten_acme', 'crd_1', { certificatePem: PEM, name: 'laptop' });
    await api.updateClientCertificate('ten_acme', 'crd_1', 'ccr_1', { active: false });
    await api.removeClientCertificate('ten_acme', 'crd_1', 'ccr_1');
    await api.collection('kerberosRealms', 'ten_acme').create({ realm: 'CORP.EXAMPLE', kdcs: ['kdc1'], mappingRule: 'explicit' });
    await api.uploadKeytab('ten_acme', 'krb_1', 'BQI=');
    await api.removeKeytab('ten_acme', 'krb_1');
    expect(await api.principalMaps('ten_acme', 'krb_1')).toEqual([{ id: 'x' }]);
    await api.mapPrincipal('ten_acme', 'krb_1', { principal: 'alice', userId: 'usr_1' });
    await api.unmapPrincipal('ten_acme', 'krb_1', 'kpm_1');
    expect(fetchImpl.mock.calls.map(([url, init]) => `${init.method} ${url.replace(BASE, '').replace(/\?.*$/, '')} ${init.body || ''}`)).toEqual([
      `GET ${T}/file-protocols `,
      `PUT ${T}/file-protocols {"nfs":{"enabled":true,"tls":"allowed"}}`,
      `GET ${T}/credentials/crd_1/certificates `,
      `PUT ${T}/credentials/crd_1/certificates ${JSON.stringify({ certificatePem: PEM, name: 'laptop' })}`,
      `PUT ${T}/credentials/crd_1/certificates/ccr_1 {"active":false}`,
      `DELETE ${T}/credentials/crd_1/certificates/ccr_1 `,
      `PUT ${T}/kerberos-realms {"realm":"CORP.EXAMPLE","kdcs":["kdc1"],"mappingRule":"explicit"}`,
      `PUT ${T}/kerberos-realms/krb_1/keytab {"keytabBase64":"BQI="}`,
      `DELETE ${T}/kerberos-realms/krb_1/keytab `,
      `GET ${T}/kerberos-realms/krb_1/principals `,
      `PUT ${T}/kerberos-realms/krb_1/principals {"principal":"alice","userId":"usr_1"}`,
      `DELETE ${T}/kerberos-realms/krb_1/principals/kpm_1 `,
    ]);
  });

  it('has no update for a principal mapping', () => {
    const api = new WardenApi({ baseUrl: BASE, fetchImpl: vi.fn() });
    expect(api.collection('kerberosPrincipals', 'ten_acme', 'krb_1').has('update')).toBe(false);
    expect(api.collection('clientCertificates', 'ten_acme', 'crd_1').has('update')).toBe(true);
  });
});

// ------------------------------------------------------------------------------------------- pages

const TENANT_ADMIN = {
  principalType: 'User',
  principalId: 'usr_ta',
  userId: 'usr_ta',
  email: 'ta@acme.test',
  tenantId: 'ten_acme',
  tenantName: 'acme',
  isAdmin: false,
  isTenantAdmin: true,
  fullAccess: true,
  roles: [],
  permissions: [],
  expiresUtc: '2030-01-01T00:00:00Z',
};
const ACME = { id: 'ten_acme', name: 'acme', isProtected: false, active: true, createdUtc: '2026-12-09T00:00:00Z' };
const CREDENTIAL = { id: 'crd_1', tenantId: 'ten_acme', userId: 'usr_ta', name: 'nfs-client', accessKey: 'AK1', authMode: 'hybrid', posixUid: 100001, posixGid: 100000, active: true, createdUtc: '2026-12-09T00:00:00Z' };

function fileProtocols({ enabled = false, tls = 'off', kerberos = 'off', allowed = ['tls'], listening = true } = {}) {
  return {
    tenantId: 'ten_acme',
    nfs: { enabled, tls, kerberos, kerberosMinimumFlavor: 'krb5', kerberosFlavors: kerberos === 'off' ? [] : ['krb5', 'krb5i', 'krb5p'] },
    system: { nfsListening: listening, allowedNfsMethods: allowed, nfsHostnames: ['nfs.acme.test'], nfsPort: 2049 },
  };
}

function mockServer({ protocols = fileProtocols(), certificates = [] } = {}) {
  let current = protocols;
  return vi.fn(async (url, init = {}) => {
    const { pathname } = new URL(url);
    const method = init.method || 'GET';
    if (pathname === '/config.json') return reply(404);
    if (pathname === '/v1.0/api/health') return reply(200, { status: 'Healthy', product: 'Warden', version: '0.7.0', uptimeMs: 1 });
    if (pathname === '/v1.0/whoami') return reply(200, TENANT_ADMIN);
    if (pathname === T && method === 'GET') return reply(200, ACME);
    if (pathname === `${T}/file-protocols` && method === 'GET') return reply(200, current);
    if (pathname === `${T}/file-protocols/connect`) return reply(200, connectAnswer(current));
    if (pathname === `${T}/file-protocols` && method === 'PUT') {
      const { nfs } = JSON.parse(init.body);
      current = { ...current, nfs: { ...current.nfs, ...nfs } };
      return reply(200, current);
    }
    if (pathname === `${T}/kerberos-realms` && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    if (pathname === `${T}/credentials` && method === 'GET') return reply(200, { objects: [CREDENTIAL], totalRecords: 1 });
    if (pathname === `${T}/credentials/crd_1/certificates` && method === 'GET') return reply(200, { objects: certificates, totalRecords: certificates.length, endOfResults: true });
    if (pathname === `${T}/credentials/crd_1/certificates` && method === 'PUT') return reply(201, { id: 'ccr_new', ...JSON.parse(init.body) });
    if (pathname === `${T}/users` && method === 'GET') return reply(200, { objects: [], totalRecords: 0 });
    return reply(404, { error: 'NotFound', message: `No route matches ${method} ${pathname}` });
  });
}

function renderAt(path) {
  window.localStorage.setItem(SESSION_KEY, JSON.stringify({ token: 'tok', managementUrl: BASE, dataUrl: 'http://127.0.0.1:8000', principalType: 'User' }));
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

describe('Access > File protocols', () => {
  beforeEach(async () => {
    window.localStorage.clear();
    await i18n.changeLanguage('en');
  });

  it('disables a method the system does not allow and refuses NFS without a method', async () => {
    const fetchMock = mockServer();
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/access/file-protocols');

    const kerberos = await screen.findByLabelText('Kerberos');
    expect(within(kerberos).getByRole('option', { name: 'Allowed' })).toBeDisabled();
    expect(within(kerberos).getByRole('option', { name: 'Off' })).not.toBeDisabled();
    expect(screen.getAllByText(/The system does not allow Kerberos for NFS/).length).toBeGreaterThan(0);
    expect(within(screen.getByLabelText('Mutual TLS')).getByRole('option', { name: 'Required' })).not.toBeDisabled();
    expect(screen.getByText('nfs.acme.test')).toBeInTheDocument();
    expect(screen.getByLabelText('Weakest Kerberos flavor accepted')).toBeDisabled();

    fireEvent.click(screen.getByLabelText('NFS on for this tenant'));
    expect(await screen.findByText(/AUTH_SYS alone is never accepted\./, { selector: '[role="alert"]' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

    fireEvent.change(screen.getByLabelText('Mutual TLS'), { target: { value: 'allowed' } });
    expect(screen.queryByText(/AUTH_SYS alone is never accepted\./, { selector: '[role="alert"]' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      const put = fetchMock.mock.calls.find(([url, init]) => url.endsWith(`${T}/file-protocols`) && init.method === 'PUT');
      expect(JSON.parse(put[1].body)).toEqual({ nfs: { enabled: true, tls: 'allowed' } });
    });
    expect(await screen.findByText('Kerberos realms')).toBeInTheDocument();
  });

  it('warns when the NFS listener is off', async () => {
    vi.stubGlobal('fetch', mockServer({ protocols: fileProtocols({ listening: false }) }));
    renderAt('/dashboard/access/file-protocols');
    expect(await screen.findByText(/NFS listener is off \(dataPlane\.nfs\.enabled\)/)).toBeInTheDocument();
  });
});

describe('credential client certificates', () => {
  beforeEach(async () => {
    window.localStorage.clear();
    await i18n.changeLanguage('en');
  });

  it('lists certificates, refuses a private key in the browser, and registers a certificate', async () => {
    const existing = {
      id: 'ccr_1',
      name: 'laptop',
      thumbprint: 'a'.repeat(64),
      subject: 'CN=laptop',
      issuer: 'CN=Acme CA',
      notBeforeUtc: '2026-01-01T00:00:00Z',
      notAfterUtc: '2999-01-01T00:00:00Z',
      active: true,
      lastUsedUtc: null,
    };
    const fetchMock = mockServer({ certificates: [existing] });
    vi.stubGlobal('fetch', fetchMock);
    renderAt('/dashboard/access/credentials');

    fireEvent.click(await screen.findByRole('button', { name: 'Actions for nfs-client' }));
    fireEvent.click(within(await screen.findByRole('menu')).getByRole('menuitem', { name: 'Client certificates' }));
    expect(await screen.findByText('laptop')).toBeInTheDocument();
    expect(screen.getByText('CN=laptop')).toBeInTheDocument();
    expect(screen.getByText(/Never paste or upload a private key/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Register certificate' }));
    const pem = await screen.findByLabelText(/Certificate \(PEM\)/);
    fireEvent.change(pem, { target: { value: PEM + KEY } });
    fireEvent.submit(pem.closest('form'));
    expect(await screen.findByText(/This text holds a private key/)).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([, init]) => init.method === 'PUT' && String(init.body).includes('PRIVATE KEY'))).toBe(false);

    fireEvent.change(pem, { target: { value: PEM } });
    fireEvent.change(within(pem.closest('form')).getByLabelText('Name'), { target: { value: 'build-host' } });
    fireEvent.submit(pem.closest('form'));
    await waitFor(() => {
      const put = fetchMock.mock.calls.find(([url, init]) => url.endsWith(`${T}/credentials/crd_1/certificates`) && init.method === 'PUT');
      expect(JSON.parse(put[1].body)).toEqual({ name: 'build-host', certificatePem: PEM.trim() });
    });
  });

  it('shows and validates POSIX IDs in the credential form', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/access/credentials');
    fireEvent.click(await screen.findByText('nfs-client'));
    const uid = await screen.findByLabelText('POSIX user ID');
    expect(uid).toHaveValue(100001);
    fireEvent.change(uid, { target: { value: '65534' } });
    fireEvent.submit(uid.closest('form'));
    expect(await screen.findByText('65534 is the nobody ID and cannot be used.')).toBeInTheDocument();
  });
});

describe('Connect, NFS', () => {
  beforeEach(async () => {
    window.localStorage.clear();
    await i18n.changeLanguage('en');
  });

  it('explains a tenant with NFS off and shows no commands', async () => {
    vi.stubGlobal('fetch', mockServer());
    renderAt('/dashboard/data/connect');
    expect(await screen.findByText(/NFS is off for this tenant/)).toBeInTheDocument();
    // The NFS and the SMB card each have one.
    expect(screen.getAllByRole('link', { name: 'Open File protocols' })[0]).toHaveAttribute('href', '/dashboard/access/file-protocols');
    expect(screen.queryByText(/xprtsec=mtls/)).not.toBeInTheDocument();
  });

  it('shows the mutual TLS mount for the tenant host and hides Kerberos when it is off', async () => {
    vi.stubGlobal('fetch', mockServer({ protocols: fileProtocols({ enabled: true, tls: 'required' }) }));
    renderAt('/dashboard/data/connect');
    fireEvent.change(await screen.findByLabelText('Container'), { target: { value: 'media' } });
    expect(await screen.findByText(/vers=4\.2,xprtsec=mtls nfs\.acme\.test:\/media \/mnt\/media/)).toBeInTheDocument();
    expect(screen.getByText('Kerberos is off for this tenant.')).toBeInTheDocument();
  });

  it('shows the Kerberos mount for NFSv4 only, because Linux asks for an NFSv3 mount without the ticket', async () => {
    vi.stubGlobal('fetch', mockServer({ protocols: fileProtocols({ enabled: true, kerberos: 'allowed' }) }));
    renderAt('/dashboard/data/connect');
    fireEvent.change(await screen.findByLabelText('Container'), { target: { value: 'media' } });
    expect(await screen.findByText(/vers=4\.2,sec=krb5\w* nfs\.acme\.test:\/media/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('NFS version'), { target: { value: '3' } });
    expect(screen.queryByText(/sec=krb5/)).not.toBeInTheDocument();
    expect(screen.getByText(/Linux cannot mount NFSv3 with Kerberos/)).toBeInTheDocument();
  });
});
