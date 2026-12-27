/**
 * Object attributes, conditional writes, and conditional reads (S24) without a node: the shared fixtures in
 * `sdk/fixtures/objects` through an injected fetch and an in-process WebSocket server, and the requests the SDK sends.
 * `attributes.live.test.ts` runs the same calls against a node.
 */

import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket, { WebSocketServer } from 'ws';

import {
  ConditionalWriteConflictError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  PreconditionFailedError,
  createPepperXError,
  isHeaderSafe,
  toObjectMetadata,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';

const FIXTURES = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures', 'objects');

function fixture(name: string): any {
  return JSON.parse(readFileSync(join(FIXTURES, name), 'utf8'));
}

/** A canned exchange (`{StatusCode, Headers, BodyText|Body}`) as a fetch Response. */
function exchange(name: string): Response {
  const data = fixture(name);
  const status: number = data.StatusCode;
  const body = status === 304 ? null : data.Body !== undefined ? JSON.stringify(data.Body) : (data.BodyText ?? '');
  return new Response(body, { status, headers: data.Headers ?? {} });
}

interface Sent {
  method: string;
  url: URL;
  headers: Record<string, string>;
  body: unknown;
}

function cannedClient(respond: (request: Sent) => Response): { client: PepperXClient; sent: Sent[] } {
  const sent: Sent[] = [];
  const fetchImpl = (async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const headers: Record<string, string> = {};
    for (const [name, value] of Object.entries((init.headers as Record<string, string>) ?? {})) headers[name.toLowerCase()] = value;
    const request: Sent = { method: init.method ?? 'GET', url: new URL(String(input)), headers, body: init.body };
    sent.push(request);
    return respond(request);
  }) as typeof fetch;
  return { client: new PepperXClient('http://test', { fetch: fetchImpl }), sent };
}

const WRITE_RESULT = { ExtentId: 'ext_1', Key: 'report.pdf', ContainerId: 'ctr_1', SizeBytes: 9, Sha256: 'ab', ValueType: 'String', Version: 1, VersionId: 'null' };
const created = (): Response => new Response(JSON.stringify(WRITE_RESULT), { status: 201, headers: { 'content-type': 'application/json' } });

async function failure(promise: Promise<unknown>): Promise<unknown> {
  return promise.then(
    () => null,
    (e: unknown) => e,
  );
}

describe('object metadata fixtures', () => {
  it('parses the user metadata, content headers, and checksum', () => {
    const m = toObjectMetadata(fixture('metadata-attributes.json'));
    expect(m.userMetadata).toEqual({ mtime: '1765530000', owner: 'ada' });
    expect(m.contentDisposition).toBe('attachment; filename="q4.pdf"');
    expect(m.contentEncoding).toBeNull();
    expect(m.contentLanguage).toBe('en-US');
    expect(m.cacheControl).toBe('max-age=3600');
    expect(m.expiresHeader).toBe('Thu, 31 Dec 2026 23:59:59 GMT');
    expect(m.expiresUtc).toBeNull();
    expect([m.checksumAlgorithm, m.checksumValue, m.checksumType, m.partCount]).toEqual(['Crc64Nvme', 'B3VxqOi6MiI=', 'FullObject', null]);
    expect(m.etag).toBeNull();
  });

  it('parses a multipart object: composite checksum, part count, and S3 ETag', () => {
    const m = toObjectMetadata(fixture('metadata-multipart.json'));
    expect(m.userMetadata).toEqual({ camera: 'front' });
    expect([m.checksumAlgorithm, m.checksumValue, m.checksumType, m.partCount]).toEqual(['Crc32', '4fn9rQ==-2', 'Composite', 2]);
    expect(m.etag).toBe('30dcfd3901d1c613b7fb532281748544-2');
    expect(m.contentDisposition).toBeNull();
  });

  it('carries a non-ASCII user metadata value exactly', () => {
    const m = toObjectMetadata(fixture('metadata-non-ascii.json'));
    expect(m.userMetadata).toEqual({ note: 'café' });
    expect(m.contentDisposition).toBe('inline');
  });

  it('defaults the new fields when a server sends none', () => {
    const m = toObjectMetadata({ Key: 'k' });
    expect([m.userMetadata, m.contentDisposition, m.checksumAlgorithm, m.checksumType, m.partCount]).toEqual([{}, null, null, null, null]);
    expect(toObjectMetadata({ Key: 'k', ChecksumAlgorithm: 'Md5Future' }).checksumAlgorithm).toBe('Md5Future');
    expect(m.fileAttributes).toBeNull();
  });

  it('parses the FileAttributes block', () => {
    const a = toObjectMetadata(fixture('metadata-file-attributes.json')).fileAttributes;
    expect(a).not.toBeNull();
    expect([a!.objectId, a!.kind, a!.mode, a!.uid, a!.gid, a!.linkCount, a!.changeCounter]).toEqual([4182, 'File', '0644', 1000, 1000, 1, 43]);
    expect(a!.birthUtc!.toISOString()).toBe('2026-12-22T08:00:11.000Z');
    expect(a!.modifiedUtc).toBeInstanceOf(Date);
    expect(a!.accessedUtc).toBeInstanceOf(Date);
    expect(a!.changedUtc).toBeInstanceOf(Date);
    expect(a!.dosAttributes).toEqual(['Archive']);
  });

  it('parses the FileAttributes of a write result', async () => {
    const withAttributes = { ...WRITE_RESULT, FileAttributes: { ObjectId: 4182, Kind: 'File', Mode: '0640', LinkCount: 2 } };
    const { client } = cannedClient(() => new Response(JSON.stringify(withAttributes), { status: 201 }));
    const written = await client.writeObject('fixtures', 'report.pdf', 'pdf-bytes');
    expect(written.fileAttributes!.mode).toBe('0640');
    expect(written.fileAttributes!.linkCount).toBe(2);
    const without = cannedClient(() => created()).client;
    expect((await without.writeObject('fixtures', 'report.pdf', 'pdf-bytes')).fileAttributes).toBeNull();
  });
});

describe('metadata updates', () => {
  it('sends fileAttributes with only the fields set, in the wire shape', async () => {
    const { client, sent } = cannedClient(() => new Response(JSON.stringify(WRITE_RESULT), { status: 200, headers: { 'content-type': 'application/json' } }));
    await client.updateObjectMetadata('fixtures', 'report.pdf', {
      fileAttributes: { mode: '0640', gid: 2000, modifiedUtc: new Date(Date.UTC(2026, 11, 23, 10, 0, 0)), dosAttributes: ['ReadOnly'] },
    });
    expect(sent[0]!.method).toBe('PUT');
    expect(sent[0]!.url.pathname).toBe('/v1.0/containers/fixtures/object/metadata');
    const body = JSON.parse(String(sent[0]!.body));
    expect(body.FileAttributes).toEqual({ Mode: '0640', Gid: 2000, ModifiedUtc: '2026-12-23T10:00:00.000Z', DosAttributes: ['ReadOnly'] });
    expect(body.Labels).toBeUndefined();

    await client.updateObjectMetadata('fixtures', 'report.pdf', { labels: ['a'] });
    expect(JSON.parse(String(sent[1]!.body)).FileAttributes).toBeUndefined();
  });
});

describe('REST reads', () => {
  it('maps the attribute headers of a read', async () => {
    const { client } = cannedClient(() => exchange('read-attributes.json'));
    const read = await client.readObject('fixtures', 'report.pdf');
    expect(new TextDecoder().decode(read!.data)).toBe('pdf-bytes');
    expect(read!.notModified).toBe(false);
    expect(read!.userMetadata).toEqual({ mtime: '1765530000', owner: 'ada' });
    expect(read!.contentDisposition).toBe('attachment; filename="q4.pdf"');
    expect(read!.contentLanguage).toBe('en-US');
    expect(read!.cacheControl).toBe('max-age=3600');
    expect(read!.expiresHeader).toBe('Thu, 31 Dec 2026 23:59:59 GMT');
    expect(read!.contentEncoding).toBeNull();
    expect(read!.expiresUtc).toBeNull();
    expect(read!.etag).toBe('"ccddd5b3b30a96131e643da414673113"');
  });

  it('decodes RFC 2047 encoded user metadata values of a read', async () => {
    const { client } = cannedClient(() => exchange('read-rfc2047.json'));
    const read = await client.readObject('fixtures', 'accent');
    expect(read!.userMetadata).toEqual({
      title: 'café ☕ 東京',
      q: 'café au lait',
      split: 'café ☕',
      bad: '=?UTF-8?B?not base64!?=',
      plain: 'ascii ok',
    });
  });

  it('sends the conditional read headers as HTTP dates', async () => {
    const { client, sent } = cannedClient(() => exchange('read-attributes.json'));
    await client.readObject('fixtures', 'report.pdf', {
      versionId: 'null',
      ifMatch: '"a"',
      ifNoneMatch: '"b"',
      ifModifiedSince: new Date(Date.UTC(2026, 11, 13, 2, 26, 1)),
      ifUnmodifiedSince: '2026-12-13T02:26:01Z',
    });
    expect(sent[0].url.searchParams.get('versionId')).toBe('null');
    expect(sent[0].headers['if-match']).toBe('"a"');
    expect(sent[0].headers['if-none-match']).toBe('"b"');
    expect(sent[0].headers['if-modified-since']).toBe('Sun, 13 Dec 2026 02:26:01 GMT');
    expect(sent[0].headers['if-unmodified-since']).toBe('Sun, 13 Dec 2026 02:26:01 GMT');

    await client.readObject('fixtures', 'report.pdf');
    expect(Object.keys(sent[1].headers).filter((h) => h.startsWith('if-'))).toEqual([]);
  });

  it('turns 304 into a not-modified result, never null or an error', async () => {
    const { client } = cannedClient(() => exchange('read-not-modified.json'));
    const read = await client.readObject('fixtures', 'report.pdf', { ifNoneMatch: '"ccddd5b3b30a96131e643da414673113"' });
    expect(read).not.toBeNull();
    expect(read!.notModified).toBe(true);
    expect(read!.data.length).toBe(0);
    expect(read!.etag).toBe('"ccddd5b3b30a96131e643da414673113"');
    expect(read!.versionId).toBe('null');
    expect(read!.lastModifiedUtc?.toISOString()).toBe('2026-12-13T02:26:01.000Z');
    expect(read!.userMetadata).toEqual({});
  });

  it('throws PreconditionFailedError for a 412 read', async () => {
    const { client } = cannedClient(() => exchange('read-precondition-failed.json'));
    const error = await failure(client.readObject('fixtures', 'report.pdf', { ifMatch: '"nope"' }));
    expect(error).toBeInstanceOf(PreconditionFailedError);
    expect(error).toBeInstanceOf(PepperXError);
    expect((error as PepperXError).errorType).toBe('PreconditionFailed');
    expect((error as PepperXError).statusCode).toBe(412);
    expect((error as PepperXError).message).toContain('If-Match');
  });

  it('still resolves null for a missing key with conditions', async () => {
    const { client } = cannedClient(() => new Response(JSON.stringify({ Error: 'NotFound', Message: 'm', StatusCode: 404 }), { status: 404 }));
    expect(await client.readObject('fixtures', 'gone', { ifNoneMatch: '*' })).toBeNull();
  });
});

describe('REST writes', () => {
  it('sends the attributes and conditions as headers on the raw PUT', async () => {
    const { client, sent } = cannedClient(() => created());
    await client.writeObject('fixtures', 'report.pdf', 'pdf-bytes', {
      contentType: 'application/pdf',
      userMetadata: { Owner: 'ada', mtime: '1765530000' },
      contentDisposition: 'attachment; filename="q4.pdf"',
      contentEncoding: 'identity',
      contentLanguage: 'en-US',
      cacheControl: 'max-age=3600',
      expiresHeader: 'Thu, 31 Dec 2026 23:59:59 GMT',
      ifMatch: '"ccddd5b3b30a96131e643da414673113"',
    });
    const request = sent[0];
    expect(request.method).toBe('PUT');
    expect(request.body).toBe('pdf-bytes');
    expect(request.headers['content-type']).toBe('application/pdf');
    expect(request.headers['x-pepperx-user-owner']).toBe('ada');
    expect(request.headers['x-pepperx-user-mtime']).toBe('1765530000');
    expect(request.headers['content-disposition']).toBe('attachment; filename="q4.pdf"');
    expect(request.headers['content-encoding']).toBe('identity');
    expect(request.headers['content-language']).toBe('en-US');
    expect(request.headers['cache-control']).toBe('max-age=3600');
    expect(request.headers['expires']).toBe('Thu, 31 Dec 2026 23:59:59 GMT');
    expect(request.headers['if-match']).toBe('"ccddd5b3b30a96131e643da414673113"');
    expect(request.headers['if-none-match']).toBeUndefined();

    await client.writeObject('fixtures', 'lock', 'x', { ifNoneMatch: '*' });
    expect(sent[1].headers['if-none-match']).toBe('*');
    expect(sent[1].headers['if-match']).toBeUndefined();
  });

  it('falls back to the JSON POST for a non-ASCII value, with the conditions as headers', async () => {
    const { client, sent } = cannedClient(() => created());
    await client.writeObject('fixtures', 'json1', new Uint8Array([123, 125]), {
      contentType: 'application/json',
      labels: ['l'],
      ttlSeconds: 60,
      userMetadata: { note: 'café' },
      contentDisposition: 'inline',
      ifNoneMatch: '*',
    });
    const request = sent[0];
    expect(request.method).toBe('POST');
    expect(request.headers['content-type']).toBe('application/json');
    expect(request.headers['if-none-match']).toBe('*');
    expect(request.headers['x-pepperx-user-note']).toBeUndefined();
    expect(JSON.parse(String(request.body))).toEqual({
      ContentType: 'application/json',
      DataBase64: 'e30=',
      Labels: ['l'],
      TtlSeconds: 60,
      UserMetadata: { note: 'café' },
      ContentDisposition: 'inline',
    });
  });

  it('buffers a stream for the JSON POST fallback', async () => {
    const { client, sent } = cannedClient(() => created());
    const stream = new Blob(['stream-bytes']).stream();
    await client.writeObject('fixtures', 'k', stream, { contentLanguage: 'français' });
    expect(sent[0].method).toBe('POST');
    const body = JSON.parse(String(sent[0].body));
    expect(Buffer.from(body.DataBase64, 'base64').toString()).toBe('stream-bytes');
    expect(body.ContentLanguage).toBe('français');
  });

  it('keeps the raw PUT when every value is printable US-ASCII or tab', () => {
    expect(isHeaderSafe('max-age=3600\tpublic')).toBe(true);
    expect(isHeaderSafe('café')).toBe(false);
    expect(isHeaderSafe('line\nbreak')).toBe(false);
  });

  it('refuses ifNoneMatch other than * and conditions with noOverwrite, locally', async () => {
    const { client, sent } = cannedClient(() => created());
    await expect(client.writeObject('c', 'k', 'x', { ifNoneMatch: '"etag"' })).rejects.toThrow(TypeError);
    await expect(client.writeObject('c', 'k', 'x', { ifNoneMatch: '*', noOverwrite: true })).rejects.toThrow(/not both/);
    await expect(client.writeObject('c', 'k', 'x', { ifMatch: '"e"', noOverwrite: true })).rejects.toThrow(/not both/);
    await expect(client.writeValue('c', 'k', { Type: 'Hash', Value: { a: '1' } }, { ifNoneMatch: 'x' })).rejects.toThrow(TypeError);
    expect(sent.length).toBe(0);
  });

  it('maps the write exchanges to typed errors', async () => {
    let next = 'write-precondition-failed.json';
    const { client } = cannedClient(() => exchange(next));

    const precondition = await failure(client.writeObject('fixtures', 'report.pdf', 'x', { ifNoneMatch: '*' }));
    expect(precondition).toBeInstanceOf(PreconditionFailedError);
    expect([(precondition as PepperXError).errorType, (precondition as PepperXError).statusCode]).toEqual(['PreconditionFailed', 412]);

    next = 'write-if-match-missing.json';
    const missing = await failure(client.writeObject('fixtures', 'no-such-key', 'x', { ifMatch: '"e"' }));
    expect(missing).toBeInstanceOf(PepperXError);
    expect([(missing as PepperXError).errorType, (missing as PepperXError).statusCode]).toEqual(['NotFound', 404]);

    next = 'write-conflict.json';
    const conflict = await failure(client.writeObject('fixtures', 'report.pdf', 'x', { ifMatch: '"e"' }));
    expect(conflict).toBeInstanceOf(ConditionalWriteConflictError);
    expect(conflict).toBeInstanceOf(PepperXError);
    expect([(conflict as PepperXError).errorType, (conflict as PepperXError).statusCode]).toEqual(['Conflict', 409]);
    expect((conflict as Error).message).toContain('retry');

    const valueConflict = await failure(client.writeValue('fixtures', 'h', { Type: 'Hash', Value: { a: '1' } }, { ifMatch: '*' }));
    expect(valueConflict).toBeInstanceOf(ConditionalWriteConflictError);

    // A 409 without a condition stays the plain Conflict error.
    const plain = await failure(client.writeObject('fixtures', 'report.pdf', 'x', { noOverwrite: true }));
    expect(plain).toBeInstanceOf(PepperXError);
    expect(plain).not.toBeInstanceOf(ConditionalWriteConflictError);
    expect((plain as PepperXError).errorType).toBe('Conflict');

    next = 'write-if-none-match-etag.json';
    const notImplemented = await failure(client.writeObject('fixtures', 'report.pdf', 'x'));
    expect([(notImplemented as PepperXError).errorType, (notImplemented as PepperXError).statusCode]).toEqual(['NotImplemented', 501]);
  });

  it('routes 412 to PreconditionFailedError from the code and from the status alone', () => {
    expect(createPepperXError('PreconditionFailed', 412, 'm')).toBeInstanceOf(PreconditionFailedError);
    expect(createPepperXError(null, 412, 'm')).toBeInstanceOf(PreconditionFailedError);
    expect(createPepperXError('SomethingNew', 412, 'm')).toBeInstanceOf(PreconditionFailedError);
  });
});

describe('WebSocket attributes', () => {
  let server: WebSocketServer;
  let url = '';
  const received: any[] = [];

  beforeAll(async () => {
    server = new WebSocketServer({ host: '127.0.0.1', port: 0 });
    server.on('connection', (socket) => {
      socket.on('message', (raw) => {
        const request = JSON.parse(String(raw));
        received.push(request);
        const reply =
          request.Operation === 'ObjectRead'
            ? { ...fixture('ws-read-attributes.json'), RequestId: request.RequestId }
            : request.Operation === 'ObjectUpdateMetadata' && request.Key === 'missing'
              ? {
                  RequestId: request.RequestId,
                  Type: 'Response',
                  Success: false,
                  StatusCode: 404,
                  Error: { Error: 'NoSuchVersion', Message: 'No such version.' },
                }
              : request.Operation === 'ObjectUpdateMetadata'
                ? { ...fixture('ws-update-metadata.json'), RequestId: request.RequestId }
                : { RequestId: request.RequestId, Type: 'Response', Success: true, StatusCode: 201, Result: WRITE_RESULT };
        socket.send(JSON.stringify(reply));
      });
    });
    await new Promise<void>((resolve) => server.on('listening', () => resolve()));
    const address = server.address();
    url = `ws://127.0.0.1:${typeof address === 'object' && address ? address.port : 0}/`;
  });

  afterAll(async () => {
    await new Promise<void>((resolve) => server.close(() => resolve()));
  });

  it('maps ObjectRead and sends the attributes in the ObjectWrite body', async () => {
    const ws = new PepperXWebsocketClient(url, { WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike });
    await ws.connect();
    try {
      const read = await ws.readObjectResult('c', 'ws.txt');
      expect(new TextDecoder().decode(read!.data)).toBe('ws-bytes');
      expect(read!.notModified).toBe(false);
      expect(read!.userMetadata).toEqual({ origin: 'ws', note: 'café' });
      expect(read!.contentDisposition).toBe('inline; filename="ws.txt"');
      expect(read!.contentEncoding).toBe('identity');
      expect(read!.contentLanguage).toBe('de');
      expect(read!.cacheControl).toBe('no-store');
      expect(read!.expiresHeader).toBe('Fri, 01 Jan 2027 00:00:00 GMT');

      await ws.writeObject('c', 'ws.txt', new TextEncoder().encode('ws-bytes'), {
        contentType: 'text/plain',
        userMetadata: { origin: 'ws', note: 'café' },
        contentDisposition: 'inline',
        contentEncoding: 'identity',
        contentLanguage: 'de',
        cacheControl: 'no-store',
        expiresHeader: 'Fri, 01 Jan 2027 00:00:00 GMT',
      });
      const body = received.at(-1).Body;
      expect(received.at(-1).Operation).toBe('ObjectWrite');
      expect(body.UserMetadata).toEqual({ origin: 'ws', note: 'café' });
      expect([body.ContentDisposition, body.ContentEncoding, body.ContentLanguage, body.CacheControl, body.ExpiresHeader]).toEqual([
        'inline',
        'identity',
        'de',
        'no-store',
        'Fri, 01 Jan 2027 00:00:00 GMT',
      ]);

      const count = received.length;
      await expect(ws.writeObject('c', 'k', new Uint8Array(), { ifMatch: '"e"' })).rejects.toThrow(TypeError);
      await expect(ws.writeObject('c', 'k', new Uint8Array(), { ifNoneMatch: '*' })).rejects.toThrow(/no conditions/);
      await expect(ws.writeValue('c', 'k', { Type: 'Hash', Value: { a: '1' } }, { ifNoneMatch: '*' })).rejects.toThrow(TypeError);
      expect(received.length).toBe(count);
    } finally {
      await ws.close();
    }
  });

  it('sends ObjectUpdateMetadata with the body, Key or KeyBase64, and VersionId, and maps ws-update-metadata.json', async () => {
    const ws = new PepperXWebsocketClient(url, { WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike });
    await ws.connect();
    try {
      const result = await ws.updateObjectMetadata('c', 'report.pdf', {
        labels: ['final'],
        tags: { owner: 'ops' },
        metadataObject: { pages: 3 },
        fileAttributes: { mode: '0640', gid: 2000, modifiedUtc: new Date('2026-12-22T08:00:00Z'), dosAttributes: ['ReadOnly'] },
      });
      let sent = received.at(-1);
      expect(sent.Operation).toBe('ObjectUpdateMetadata');
      expect(sent.Container).toBe('c');
      expect(sent.Key).toBe('report.pdf');
      expect(sent.VersionId).toBeUndefined();
      expect(sent.Body.Labels).toEqual(['final']);
      expect(sent.Body.Tags).toEqual({ owner: 'ops' });
      expect(sent.Body.Object).toEqual({ pages: 3 });
      expect(sent.Body.ClearObject).toBe(false);
      expect(Object.keys(sent.Body.FileAttributes).sort()).toEqual(['DosAttributes', 'Gid', 'Mode', 'ModifiedUtc']);
      expect(sent.Body.FileAttributes.Mode).toBe('0640');
      expect(sent.Body.FileAttributes.Gid).toBe(2000);
      expect(new Date(sent.Body.FileAttributes.ModifiedUtc).toISOString()).toBe('2026-12-22T08:00:00.000Z');
      expect(result.key).toBe('report.pdf');
      expect(result.extentId).toBe('ext_mxm1q2r3_9hTxuX7phRJ');
      expect(result.replaced).toBe(true);
      expect(result.version).toBe(9);
      expect(result.versionId).toBe('null');

      await ws.updateObjectMetadata('c', new Uint8Array([0xff, 0x00, 0x41]), { clearObject: true, tags: {}, versionId: 'v1' });
      sent = received.at(-1);
      expect(sent.Key).toBeUndefined();
      expect(sent.KeyBase64).toBe('/wBB');
      expect(sent.VersionId).toBe('v1');
      expect(sent.Body).toEqual({ ClearObject: true, Tags: {} });

      await expect(ws.updateObjectMetadata('c', 'missing', { labels: [], versionId: 'v9' })).rejects.toMatchObject({
        errorType: 'NoSuchVersion',
        statusCode: 404,
      });
    } finally {
      await ws.close();
    }
  });
});
