/**
 * The node dashboard's S3 surfaces (S3_IMPROVEMENTS_PLAN.md S23): the per-object fields in the object detail and the
 * upload dialog, checksums in the Uploads view, the S3 settings, the S3 Connect snippets, and the analytics pieces
 * (304 as a success, the new operation names and error codes in the mock).
 */

import React from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import ApiClient from '../../utils/api.js';
import {
  buildContentHeaders,
  buildUserMetadata,
  checksumOf,
  decodeHeaderValue,
  encodeHeaderValue,
  hasObjectAttributes,
  userMetadataBytes,
  userMetadataOf,
} from '../../utils/objectAttributes.js';
import { isValidBaseDomain, parseBaseDomains, s3Update, toS3Draft, validateS3Draft } from '../../utils/s3Settings.js';
import { S3_SNIPPET_LANGUAGES, S3_SNIPPET_TOPICS, s3Endpoint, s3Snippets } from '../../utils/s3Snippets.js';
import { mockAnalyticsResponse } from '../../utils/analyticsMock.js';
import { toneForStatus } from '../Badges.jsx';
import { ObjectDetailBody } from '../ObjectModals.jsx';
import { UploadChecksum } from '../ObjectAttributes.jsx';
import S3Settings from '../S3Settings.jsx';
import { UploadModal } from '../../views/ObjectsView.jsx';
import UploadsView from '../../views/UploadsView.jsx';
import ClientsView from '../../views/ClientsView.jsx';

afterEach(() => {
  vi.unstubAllGlobals();
});

function renderWith(client, element, { path = '/', url = '/', extra = {} } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode: 'Memory', endpoint: 'http://127.0.0.1:8000', serverInfo: { Name: 'PepperX' }, mayDelete: () => true, ...extra }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path={path} element={element} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

const settingsWithS3 = (s3 = {}) => ({
  Mode: 'Memory',
  Protocols: [
    { Name: 'REST', Enabled: true, Hostname: '*', Port: 8000, Scheme: 'http' },
    { Name: 'S3', Enabled: true, Hostname: '*', Port: 8001, Scheme: 'http' },
    { Name: 'RESP', Enabled: true, Hostname: '*', Port: 6379, Scheme: 'redis' },
  ],
  S3: {
    Region: 'us-west-1',
    AllowAnonymous: true,
    BaseDomains: [],
    CorsOrigins: [],
    DefaultChecksumAlgorithm: 'Crc64Nvme',
    VerifyChunkSignatures: true,
    AttestEncryptionAtRest: false,
    MaxUserMetadataBytes: 2048,
    ...s3,
  },
});

// ------------------------------------------------------------------ object attributes (pure)

describe('object attribute rules', () => {
  it('encodes a non-ASCII value as one RFC 2047 word and decodes it back', () => {
    expect(encodeHeaderValue('plain ascii')).toBe('plain ascii');
    const encoded = encodeHeaderValue('café 東京');
    expect(encoded).toMatch(/^=\?UTF-8\?B\?[A-Za-z0-9+/=]+\?=$/);
    expect(decodeHeaderValue(encoded)).toBe('café 東京');
    expect(decodeHeaderValue('=?utf-8?q?caf=C3=A9_ok?=')).toBe('café ok');
    expect(decodeHeaderValue('=?x-unknown?B?AAAA?=')).toBe('=?x-unknown?B?AAAA?=');
    expect(decodeHeaderValue('=?UTF-8?B?not base64!?=')).toBe('=?UTF-8?B?not base64!?=');
  });

  it('builds user metadata as the server will store it and reports what it would refuse', () => {
    const ok = buildUserMetadata([{ name: 'Owner', value: 'ada' }, { name: '', value: '' }, { name: 'city', value: 'Zürich' }], 2048);
    expect(ok.errors).toEqual({});
    expect(ok.metadata).toEqual({ owner: 'ada', city: encodeHeaderValue('Zürich') });
    expect(ok.bytes).toBe(userMetadataBytes(ok.metadata));

    const bad = buildUserMetadata(
      [
        { name: '', value: 'orphan' },
        { name: 'has space', value: 'x' },
        { name: 'pepperx-ttl-seconds', value: '5' },
        { name: 'dup', value: '1' },
        { name: 'DUP', value: '2' },
        { name: 'ctl', value: 'a\u0001b' },
        { name: 'tab', value: 'a\tb' },
      ],
      2048,
    );
    expect(bad.errors[0].code).toBe('objectAttributes.errors.nameEmpty');
    expect(bad.errors[1].code).toBe('objectAttributes.errors.nameInvalid');
    expect(bad.errors[2].code).toBe('objectAttributes.errors.nameReserved');
    expect(bad.errors[3]).toBeUndefined();
    expect(bad.errors[4]).toEqual({ code: 'objectAttributes.errors.nameDuplicate', params: { name: 'dup' } });
    expect(bad.errors[5].code).toBe('objectAttributes.errors.control');
    expect(bad.errors[6]).toBeUndefined();

    const big = buildUserMetadata([{ name: 'a', value: 'x'.repeat(30) }], 20);
    expect(big.errors.total).toEqual({ code: 'objectAttributes.errors.tooLarge', params: { bytes: 31, max: 20 } });
  });

  it('checks content headers: ASCII only, no control characters, at most 8 KB', () => {
    const result = buildContentHeaders({
      contentDisposition: 'attachment; filename="r.pdf"',
      cacheControl: '  ',
      contentEncoding: 'gzip\u0007',
      contentLanguage: 'fr-FR',
      expiresHeader: 'x'.repeat(8193),
    });
    expect(result.headers).toEqual({ contentDisposition: 'attachment; filename="r.pdf"', contentLanguage: 'fr-FR' });
    expect(result.errors.contentEncoding.code).toBe('objectAttributes.errors.control');
    expect(result.errors.expiresHeader.code).toBe('objectAttributes.errors.headerTooLong');
    expect(buildContentHeaders({ contentDisposition: 'attachment; filename="é.pdf"' }).errors.contentDisposition.code).toBe('objectAttributes.errors.ascii');
  });

  it('names the checksum and metadata as S3 clients see them', () => {
    expect(checksumOf({ ChecksumAlgorithm: 'Crc64Nvme', ChecksumValue: 'abc=', ChecksumType: 'FullObject' })).toEqual({
      algorithm: 'CRC64NVME',
      value: 'abc=',
      type: 'FULL_OBJECT',
      header: 'x-amz-checksum-crc64nvme',
    });
    expect(checksumOf({ ChecksumAlgorithm: 'Sha256', ChecksumValue: 'q-3', ChecksumType: 'Composite' }).type).toBe('COMPOSITE');
    expect(checksumOf({})).toBeNull();
    expect(userMetadataOf({ UserMetadata: { b: 'x', a: encodeHeaderValue('ü') } })).toEqual([
      { name: 'a', s3Header: 'x-amz-meta-a', restHeader: 'x-pepperx-user-a', value: encodeHeaderValue('ü'), decoded: 'ü' },
      { name: 'b', s3Header: 'x-amz-meta-b', restHeader: 'x-pepperx-user-b', value: 'x', decoded: null },
    ]);
    expect(hasObjectAttributes({ SizeBytes: 3 })).toBe(false);
    expect(hasObjectAttributes({ PartCount: 3 })).toBe(true);
  });
});

// ------------------------------------------------------------------ API client

describe('writeObject with S3 fields', () => {
  it('sends the content headers and one x-pepperx-user header per entry', async () => {
    const fetchMock = vi.fn().mockResolvedValue({ ok: true, status: 200, headers: new Headers(), text: async () => '{}' });
    vi.stubGlobal('fetch', fetchMock);
    await new ApiClient('http://127.0.0.1:8000').writeObject('logs', 'a.txt', new Uint8Array([1]), {
      contentType: 'text/plain',
      contentDisposition: 'inline',
      cacheControl: 'max-age=60',
      contentEncoding: 'gzip',
      contentLanguage: 'en',
      expiresHeader: 'Wed, 21 Oct 2026 07:28:00 GMT',
      userMetadata: { Owner: 'ada' },
    });
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('http://127.0.0.1:8000/v1.0/containers/logs/object?key=a.txt');
    expect(init.method).toBe('PUT');
    expect(init.headers).toMatchObject({
      'Content-Type': 'text/plain',
      'Content-Disposition': 'inline',
      'Cache-Control': 'max-age=60',
      'Content-Encoding': 'gzip',
      'Content-Language': 'en',
      Expires: 'Wed, 21 Oct 2026 07:28:00 GMT',
      'x-pepperx-user-owner': 'ada',
    });
  });

  it('sends none of them when they are not given', async () => {
    const fetchMock = vi.fn().mockResolvedValue({ ok: true, status: 200, headers: new Headers(), text: async () => '{}' });
    vi.stubGlobal('fetch', fetchMock);
    await new ApiClient('http://127.0.0.1:8000').writeObject('logs', 'a.txt', new Uint8Array([1]), {});
    const headers = fetchMock.mock.calls[0][1].headers;
    expect(Object.keys(headers).some((name) => /^(content-disposition|cache-control|content-encoding|content-language|expires|x-pepperx-user-)/i.test(name))).toBe(false);
  });
});

// ------------------------------------------------------------------ object detail

describe('object detail (S23.1)', () => {
  const client = { objectUrl: () => '#', updateObjectExpiry: vi.fn() };

  it('shows the checksum, part count, content headers, and user metadata as x-amz-meta names', () => {
    renderWith(
      client,
      <ObjectDetailBody
        container="logs"
        detail={{
          Key: 'big.bin',
          ContainerName: 'logs',
          SizeBytes: 12,
          ExtentId: 'ext_1',
          Sha256: 'ab',
          CreatedUtc: '2026-12-01T00:00:00Z',
          ChecksumAlgorithm: 'Crc32c',
          ChecksumValue: 'AAAAAA==-3',
          ChecksumType: 'Composite',
          PartCount: 3,
          ContentDisposition: 'attachment; filename="big.bin"',
          CacheControl: 'max-age=60',
          UserMetadata: { mtime: '1700000000', city: encodeHeaderValue('Zürich') },
        }}
      />,
    );
    const section = screen.getByRole('region', { name: 'S3 attributes' });
    expect(within(section).getByText('CRC32C')).toBeInTheDocument();
    expect(within(section).getByText('COMPOSITE')).toBeInTheDocument();
    expect(within(section).getByText('AAAAAA==-3')).toBeInTheDocument();
    expect(within(section).getByText('3 parts (multipart upload)')).toBeInTheDocument();
    expect(within(section).getByText('Content-Disposition')).toBeInTheDocument();
    expect(within(section).getByText('attachment; filename="big.bin"')).toBeInTheDocument();
    expect(within(section).getByText('Cache-Control')).toBeInTheDocument();
    expect(within(section).getByText('x-amz-meta-mtime')).toBeInTheDocument();
    expect(within(section).getByText('x-pepperx-user-mtime')).toBeInTheDocument();
    expect(within(section).getByText('Zürich')).toBeInTheDocument();
    expect(within(section).getByText(encodeHeaderValue('Zürich'))).toBeInTheDocument();
  });

  it('says so in one line when the object has none of the fields', () => {
    renderWith(client, <ObjectDetailBody container="logs" detail={{ Key: 'k', ContainerName: 'logs', SizeBytes: 1, CreatedUtc: '2026-12-01T00:00:00Z' }} />);
    const section = screen.getByRole('region', { name: 'S3 attributes' });
    expect(within(section).getByText('No user metadata, content headers, or checksum.')).toBeInTheDocument();
    expect(within(section).getByText('Single part')).toBeInTheDocument();
  });
});

describe('object detail file attributes (FP1.6)', () => {
  const client = { objectUrl: () => '#', updateObjectExpiry: vi.fn() };
  const base = { Key: 'notes.txt', ContainerName: 'logs', SizeBytes: 1, CreatedUtc: '2026-12-01T00:00:00Z' };

  it('shows the object ID, mode, owner, group, and modified time read-only', () => {
    renderWith(
      client,
      <ObjectDetailBody
        container="logs"
        detail={{ ...base, FileAttributes: { ObjectId: 4182, Kind: 'File', Mode: '0640', Uid: 1001, Gid: 2002, ModifiedUtc: '2026-12-23T10:14:02Z' } }}
      />,
    );
    expect(screen.getByRole('heading', { name: 'File attributes' })).toBeInTheDocument();
    expect(screen.getByText('Object ID')).toBeInTheDocument();
    expect(screen.getByText('4182')).toBeInTheDocument();
    expect(screen.getByText('0640')).toBeInTheDocument();
    expect(screen.getByText('Owner (uid)').nextElementSibling).toHaveTextContent('1001');
    expect(screen.getByText('Group (gid)').nextElementSibling).toHaveTextContent('2002');
    expect(screen.getByText('Modified').nextElementSibling.textContent).not.toBe('');
    expect(screen.queryByRole('textbox', { name: 'Mode' })).toBeNull();
  });

  it('shows the link count, change counter, and ETag of a file written in place (FP4.7)', () => {
    renderWith(
      client,
      <ObjectDetailBody
        container="logs"
        detail={{
          ...base,
          Etag: '000000000000004e0000000000000007-0',
          FileAttributes: { ObjectId: 78, Kind: 'File', Mode: '0644', Uid: 0, Gid: 0, LinkCount: 2, ChangeCounter: 7 },
        }}
      />,
    );
    expect(screen.getByText('Links').nextElementSibling).toHaveTextContent('2');
    expect(screen.getByText('Change counter').nextElementSibling).toHaveTextContent('7');
    expect(screen.getByText('ETag')).toBeInTheDocument();
  });

  it('shows the times and the Windows attributes by name, and one it does not know as the server wrote it (FP4.9)', () => {
    const at = '2026-12-23T10:14:02Z';
    renderWith(
      client,
      <ObjectDetailBody
        container="logs"
        detail={{ ...base, FileAttributes: { ObjectId: 78, Kind: 'File', Mode: '0644', Uid: 0, Gid: 0, AccessedUtc: at, ModifiedUtc: at, ChangedUtc: at, BirthUtc: at, DosAttributes: ['ReadOnly', 'SomethingNew'] } }}
      />,
    );
    for (const label of ['Accessed', 'Last content or attribute change', 'First created']) {
      expect(screen.getByText(label).nextElementSibling, label).toHaveTextContent('2026');
    }
    expect(screen.getByText('Windows attributes').nextElementSibling).toHaveTextContent('Read-only, SomethingNew');
  });

  it('shows nothing when the metadata has no FileAttributes block', () => {
    renderWith(client, <ObjectDetailBody container="logs" detail={base} />);
    expect(screen.queryByRole('heading', { name: 'File attributes' })).toBeNull();
  });
});

// ------------------------------------------------------------------ upload dialog

describe('upload dialog (S23.2)', () => {
  function openDialog(limit = 2048) {
    const client = {
      writeObject: vi.fn().mockResolvedValue({}),
      serverSettings: vi.fn().mockResolvedValue(settingsWithS3({ MaxUserMetadataBytes: limit })),
    };
    const onUploaded = vi.fn();
    renderWith(client, <UploadModal open container="logs" onClose={() => {}} onUploaded={onUploaded} />);
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'report.pdf' } });
    fireEvent.click(screen.getByRole('button', { name: /S3 attributes \(content headers, user metadata\)/ }));
    return { client, onUploaded };
  }

  it('sends the content headers and user metadata through the REST write', async () => {
    const { client, onUploaded } = openDialog();
    await waitFor(() => expect(client.serverSettings).toHaveBeenCalled());
    fireEvent.change(screen.getByLabelText('Content-Disposition'), { target: { value: 'attachment; filename="report.pdf"' } });
    fireEvent.change(screen.getByLabelText('Cache-Control'), { target: { value: 'max-age=3600' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add user metadata' }));
    fireEvent.change(screen.getAllByLabelText('Name').at(-1), { target: { value: 'Owner' } });
    fireEvent.change(screen.getAllByLabelText('Value').at(-1), { target: { value: 'Ada Lovelace' } });
    fireEvent.click(screen.getByRole('button', { name: 'Upload object' }));
    await waitFor(() => expect(onUploaded).toHaveBeenCalled());
    const [container, key, , options] = client.writeObject.mock.calls[0];
    expect(container).toBe('logs');
    expect(key).toBe('report.pdf');
    expect(options).toMatchObject({
      contentDisposition: 'attachment; filename="report.pdf"',
      cacheControl: 'max-age=3600',
      userMetadata: { owner: 'Ada Lovelace' },
    });
    expect(options.contentEncoding).toBeUndefined();
  });

  it('blocks the upload and says why for a reserved name or metadata over the node limit', async () => {
    const { client } = openDialog(10);
    await waitFor(() => expect(screen.getByText(/of 10 bytes/)).toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: 'Add user metadata' }));
    fireEvent.change(screen.getAllByLabelText('Name').at(-1), { target: { value: 'pepperx-mine' } });
    expect(screen.getByText('Names beginning "pepperx-" are reserved for PepperX.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Upload object' })).toBeDisabled();

    fireEvent.change(screen.getAllByLabelText('Name').at(-1), { target: { value: 'owner' } });
    fireEvent.change(screen.getAllByLabelText('Value').at(-1), { target: { value: 'a long value' } });
    expect(screen.getByText('User metadata is 17 bytes; this controller allows 10.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Upload object' })).toBeDisabled();
    expect(client.writeObject).not.toHaveBeenCalled();
  });
});

// ------------------------------------------------------------------ uploads view

describe('uploads view checksums (S23.3)', () => {
  it('shows the algorithm and type per upload and each part checksum', async () => {
    const client = {
      enumerateContainers: vi.fn().mockResolvedValue({ items: [{ Id: 'c1', Name: 'logs' }] }),
      statistics: vi.fn().mockResolvedValue(null),
      containerMultipartUploads: vi.fn().mockResolvedValue({
        Uploads: [
          { UploadId: 'mpu_1', Key: 'with-crc', ChecksumAlgorithm: 'Crc32', ChecksumType: 'Composite', InitiatedUtc: '2026-12-01T00:00:00Z', ExpiresUtc: '2026-12-08T00:00:00Z' },
          { UploadId: 'mpu_2', Key: 'plain', InitiatedUtc: '2026-12-01T00:00:00Z', ExpiresUtc: '2026-12-08T00:00:00Z' },
        ],
      }),
      multipartUploadParts: vi.fn().mockResolvedValue({
        Parts: [{ PartNumber: 1, SizeBytes: 5, Md5: 'm', Sha256: 's', Checksum: 'crcvalue==', CreatedUtc: '2026-12-01T00:00:00Z' }],
      }),
    };
    renderWith(client, <UploadsView />, { url: '/uploads?container=logs', path: '/uploads' });
    const row = (await screen.findByText('with-crc')).closest('tr');
    expect(within(row).getByText('CRC32')).toBeInTheDocument();
    expect(within(row).getByText('COMPOSITE')).toBeInTheDocument();
    const plain = screen.getByText('plain').closest('tr');
    expect(within(plain).getByTitle('Started without a checksum algorithm')).toBeInTheDocument();

    fireEvent.click(row);
    expect(await screen.findByText('Checksum (CRC32)')).toBeInTheDocument();
    expect(screen.getByText('crcvalue==')).toBeInTheDocument();
  });

  it('renders a dash for an upload without an algorithm', () => {
    render(<UploadChecksum upload={{}} />);
    expect(screen.getByText('—')).toBeInTheDocument();
  });
});

// ------------------------------------------------------------------ settings

describe('S3 settings (S23.4)', () => {
  it('validates base domains, the checksum choice, and the metadata limit as the server does', () => {
    expect(isValidBaseDomain('*.S3.Example.com.')).toBe(true);
    for (const bad of ['http://s3.example.com', 's3.example.com:9000', 's3.example.com/path', '10.0.0.1', '167772161', 'bad_label.com', '-x.com', 'a..b']) {
      expect(isValidBaseDomain(bad)).toBe(false);
    }
    expect(parseBaseDomains('*.S3.example.com\ns3.example.com, other.test\n\n')).toEqual(['s3.example.com', 'other.test']);
    const draft = toS3Draft(settingsWithS3());
    expect(validateS3Draft(draft)).toEqual({});
    expect(validateS3Draft({ ...draft, BaseDomains: 'ok.test\nhttp://x' }).BaseDomains).toEqual({ code: 'settings.s3Errors.domain', params: { domain: 'http://x' } });
    expect(validateS3Draft({ ...draft, DefaultChecksumAlgorithm: 'Sha256' }).DefaultChecksumAlgorithm.code).toBe('settings.s3Errors.checksum');
    expect(validateS3Draft({ ...draft, MaxUserMetadataBytes: '9000' }).MaxUserMetadataBytes).toEqual({ code: 'settings.storageErrors.max', params: { max: 8192 } });
    expect(validateS3Draft({ ...draft, MaxUserMetadataBytes: '-1' }).MaxUserMetadataBytes.code).toBe('settings.storageErrors.min');
    expect(validateS3Draft({ ...draft, MaxUserMetadataBytes: '1.5' }).MaxUserMetadataBytes.code).toBe('settings.storageErrors.integer');
  });

  it('sends only what changed', () => {
    const settings = settingsWithS3({ BaseDomains: ['s3.example.com'] });
    const draft = toS3Draft(settings);
    expect(s3Update(settings, draft)).toEqual({});
    expect(s3Update(settings, { ...draft, BaseDomains: '*.S3.EXAMPLE.com' })).toEqual({});
    expect(s3Update(settings, { ...draft, BaseDomains: '', AttestEncryptionAtRest: true, MaxUserMetadataBytes: '4096' })).toEqual({
      S3BaseDomains: [],
      S3AttestEncryptionAtRest: true,
      MaxUserMetadataBytes: 4096,
    });
  });

  it('saves through the settings update and reports what applied live and what waits for a restart', async () => {
    const client = {
      updateServerSettings: vi.fn().mockResolvedValue({
        ...settingsWithS3({ BaseDomains: ['s3.example.com'], DefaultChecksumAlgorithm: 'None' }),
        AppliedLive: ['S3.DefaultChecksumAlgorithm'],
        RestartRequired: ['S3.BaseDomains'],
      }),
    };
    const onSaved = vi.fn();
    const notify = renderWith(client, <S3Settings settings={settingsWithS3()} onSaved={onSaved} />);
    expect(screen.getByText('Unsigned requests accepted')).toBeInTheDocument();
    const save = screen.getByRole('button', { name: 'Save' });
    expect(save).toBeDisabled();

    fireEvent.change(screen.getByLabelText(/Base domains/), { target: { value: 'http://bad' } });
    fireEvent.click(save);
    expect(await screen.findByText(/"http:\/\/bad" is not a domain name/)).toBeInTheDocument();
    expect(client.updateServerSettings).not.toHaveBeenCalled();

    fireEvent.change(screen.getByLabelText(/Base domains/), { target: { value: 's3.example.com' } });
    expect(screen.getByText(/my-bucket\.s3\.example\.com/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/Default checksum/), { target: { value: 'None' } });
    fireEvent.click(document.getElementById('s3-AttestEncryptionAtRest-input'));
    expect(screen.getByRole('alert')).toHaveTextContent('encrypted');
    fireEvent.click(document.getElementById('s3-AttestEncryptionAtRest-input'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalledWith({ S3BaseDomains: ['s3.example.com'], S3DefaultChecksumAlgorithm: 'None' }));
    expect(await screen.findByText('S3.BaseDomains')).toBeInTheDocument();
    expect(screen.getByText('S3.DefaultChecksumAlgorithm')).toBeInTheDocument();
    expect(notify).toHaveBeenCalledWith('S3 settings saved', 'success');
    expect(onSaved).toHaveBeenCalled();
  });

  it('shows nothing for a node without the S3 block', () => {
    const { container } = render(
      <AppContext.Provider value={{ client: {}, notify: vi.fn() }}>
        <S3Settings settings={{ Mode: 'Durable' }} />
      </AppContext.Provider>,
    );
    expect(container).toBeEmptyDOMElement();
  });
});

// ------------------------------------------------------------------ Connect snippets

describe('S3 Connect snippets (S23.5)', () => {
  it('uses path-style without base domains and virtual-hosted with them', () => {
    expect(s3Endpoint({ s3Url: 'http://10.0.0.5:8001/' })).toEqual({ endpoint: 'http://10.0.0.5:8001', virtualHosted: false, baseDomain: null });
    expect(s3Endpoint({ s3Url: 'https://node:8443', baseDomains: ['s3.example.com'] })).toEqual({ endpoint: 'https://s3.example.com:8443', virtualHosted: true, baseDomain: 's3.example.com' });

    const path = s3Snippets({ s3Url: 'http://10.0.0.5:8001', bucket: 'media' });
    expect(path.awsCli.configure).toContain('addressing_style path');
    expect(path.awsCli.configure).toContain('AWS_ENDPOINT_URL_S3=http://10.0.0.5:8001');
    expect(path.boto3.configure).toContain('"addressing_style": "path"');
    expect(path.jsV3.configure).toContain('forcePathStyle: true');
    expect(path.dotnet.configure).toContain('ForcePathStyle = true');
    expect(path.dotnet.presign).toContain('Protocol = Protocol.HTTP');

    const virtual = s3Snippets({ s3Url: 'https://node:8443', baseDomains: ['s3.example.com'], bucket: 'media' });
    expect(virtual.awsCli.configure).toContain('addressing_style virtual');
    expect(virtual.awsCli.configure).toContain('*.s3.example.com must resolve');
    expect(virtual.jsV3.configure).toContain("endpoint: 'https://s3.example.com:8443'");
    expect(virtual.jsV3.configure).toContain('forcePathStyle: false');
    expect(virtual.dotnet.presign).not.toContain('Protocol.HTTP');
  });

  it('follows the checksum default and the signing mode, and covers every topic in every language', () => {
    const none = s3Snippets({ defaultChecksum: 'None', allowAnonymous: false });
    expect(none.boto3.upload).toContain('S3.DefaultChecksumAlgorithm None');
    expect(none.awsCli.configure).toContain('S3.StaticAccessKey');
    const crc = s3Snippets();
    expect(crc.awsCli.upload).toContain('--checksum-algorithm CRC64NVME');
    expect(crc.awsCli.upload).toContain('--metadata owner=ada,source=ingest');
    expect(crc.boto3.presign).toContain('ResponseContentDisposition');
    expect(crc.jsV3.download).toContain("ChecksumMode: 'ENABLED'");
    expect(crc.awsCli.configure).toContain('any key pair works');
    for (const language of S3_SNIPPET_LANGUAGES) {
      for (const topic of S3_SNIPPET_TOPICS) expect(crc[language][topic].length).toBeGreaterThan(20);
    }
    expect(s3Snippets({ bucket: "it's" }).awsCli.download).toContain("'it'\\''s'");
  });

  it('adds an S3 card to the Connect page from the node settings', async () => {
    const client = {
      serverSettings: vi.fn().mockResolvedValue(settingsWithS3({ BaseDomains: ['s3.example.com'] })),
      enumerateContainers: vi.fn().mockResolvedValue({ items: [{ Id: 'c1', Name: 'media' }] }),
    };
    renderWith(client, <ClientsView />);
    expect(await screen.findByText('S3 client snippets')).toBeInTheDocument();
    expect(await screen.findByText('Virtual-hosted style, for example media.s3.example.com')).toBeInTheDocument();
    expect(screen.getByText('http://s3.example.com:8001')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Python (boto3)' }));
    expect(screen.getByText(/"addressing_style": "virtual"/)).toBeInTheDocument();
  });
});

// ------------------------------------------------------------------ analytics

describe('analytics (S23.6)', () => {
  it('shows 304 as a success and 412 and 409 as client errors', () => {
    expect(toneForStatus(304)).toBe('success');
    expect(toneForStatus('304')).toBe('success');
    expect(toneForStatus(301)).toBe('info');
    expect(toneForStatus(412)).toBe('warning');
    expect(toneForStatus(409)).toBe('warning');
  });

  it('the mock carries the new operation names, error codes, and 304', () => {
    const get = (path) => mockAnalyticsResponse('GET', `/v1.0/admin/analytics/${path}`, { mode: 'Durable' }).body;
    const operations = get('catalog').Operations.filter((entry) => entry.Protocol === 'S3').map((entry) => entry.Operation);
    expect(operations).toEqual(expect.arrayContaining(['PostObject', 'GetObjectAcl', 'GetBucketAcl', 'PutObjectAcl', 'GetBucketOwnershipControls', 'ListObjectVersions', 'GetBucketVersioning']));
    // S25.1: part reads are their own operations, and a refused request carries its operation's name.
    expect(operations).toEqual(expect.arrayContaining(['ObjectReadPart', 'ObjectExistsPart', 'CreateMultipartUpload', 'ObjectWriteTagging', 'UploadPart']));
    expect(operations).not.toEqual(expect.arrayContaining(['ObjectCreateMultipartUpload']));
    expect(operations).not.toEqual(expect.arrayContaining(['ObjectWriteTags']));
    expect(operations).not.toEqual(expect.arrayContaining(['ObjectUploadPart']));
    const kinds = get('breakdown?groupBy=errorKind&range=week').Rows.map((row) => row.Value);
    expect(kinds).toEqual(
      expect.arrayContaining([
        'PreconditionFailed',
        'BadDigest',
        'InvalidDigest',
        'MetadataTooLarge',
        'AccessControlListNotSupported',
        'InvalidStorageClass',
        'ConditionalRequestConflict',
        'SignatureDoesNotMatch',
      ]),
    );
    expect(get('breakdown?groupBy=statusCode').Rows.map((row) => row.Value)).toContain('304');
  });
});
