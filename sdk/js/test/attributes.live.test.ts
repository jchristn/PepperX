/**
 * Live tests for object attributes, conditional writes, and conditional reads (S24) over REST and WebSockets. They
 * run against the node at `PEPPERX_URL`/`PEPPERX_WS_URL` and skip when it is unreachable or needs credentials (see
 * `live.ts`). The per-version case also needs `PEPPERX_VERSIONING=1`.
 */

import { gzipSync } from 'node:zlib';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { PepperXError, PreconditionFailedError } from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const VERSIONING = process.env.PEPPERX_VERSIONING === '1';

const client = liveClient({ timeoutMs: 30000 });
const encoder = new TextEncoder();
const decoder = new TextDecoder();
const containers: string[] = [];
let available = false;

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (!available) ctx.skip();
}

async function newContainer(): Promise<string> {
  const name = 'jsattr' + Math.random().toString(36).slice(2, 16).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  await client.createContainer(name);
  return name;
}

async function failure(promise: Promise<unknown>): Promise<unknown> {
  return promise.then(
    () => null,
    (e: unknown) => e,
  );
}

const ATTRIBUTES = {
  userMetadata: { owner: 'ada', mtime: '1765530000' },
  contentDisposition: 'attachment; filename="q4.pdf"',
  contentLanguage: 'en-US',
  cacheControl: 'max-age=3600',
  expiresHeader: 'Thu, 31 Dec 2026 23:59:59 GMT',
};

beforeAll(async () => {
  available = (await probeLive(client, 'attributes.live.test.ts')) === null;
});

afterAll(async () => {
  if (!available) return;
  for (const name of containers) {
    try {
      await client.deleteContainer(name, true);
    } catch {
      // Best effort.
    }
  }
});

describe('object attributes over REST', () => {
  it('round-trips user metadata and content headers through the raw PUT', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    await client.writeObject(container, 'report.pdf', 'pdf-bytes', { contentType: 'application/pdf', ...ATTRIBUTES });

    const read = await client.readObject(container, 'report.pdf');
    expect(decoder.decode(read!.data)).toBe('pdf-bytes');
    expect(read!.notModified).toBe(false);
    expect(read!.userMetadata).toEqual(ATTRIBUTES.userMetadata);
    expect(read!.contentDisposition).toBe(ATTRIBUTES.contentDisposition);
    expect(read!.contentLanguage).toBe(ATTRIBUTES.contentLanguage);
    expect(read!.cacheControl).toBe(ATTRIBUTES.cacheControl);
    expect(read!.expiresHeader).toBe(ATTRIBUTES.expiresHeader);
    expect(read!.expiresUtc).toBeNull();

    const metadata = await client.readObjectMetadata(container, 'report.pdf');
    expect(metadata!.userMetadata).toEqual(ATTRIBUTES.userMetadata);
    expect(metadata!.contentDisposition).toBe(ATTRIBUTES.contentDisposition);
    expect(metadata!.expiresHeader).toBe(ATTRIBUTES.expiresHeader);
    expect([metadata!.checksumAlgorithm, metadata!.checksumType, metadata!.partCount]).toEqual(['Crc64Nvme', 'FullObject', null]);
    expect(metadata!.checksumValue).toBeTruthy();

    // Every write replaces them: an overwrite without them leaves none.
    await client.writeObject(container, 'report.pdf', 'pdf-bytes-2');
    const after = await client.readObjectMetadata(container, 'report.pdf');
    expect([after!.userMetadata, after!.contentDisposition, after!.cacheControl]).toEqual([{}, null, null]);
  });

  it('sends a non-ASCII value through the JSON POST, which the metadata route returns exactly', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    const written = await client.writeObject(container, 'json1', '{}', {
      contentType: 'application/json',
      userMetadata: { note: 'café' },
      contentDisposition: 'inline',
    });
    expect(written.sizeBytes).toBe(2);
    const metadata = await client.readObjectMetadata(container, 'json1');
    expect(metadata!.userMetadata).toEqual({ note: 'café' });
    expect(metadata!.contentDisposition).toBe('inline');
    // REST GET sends header values as US-ASCII: the server replaces a non-ASCII character with '?'.
    const read = await client.readObject(container, 'json1');
    expect(decoder.decode(read!.data)).toBe('{}');
    expect(read!.userMetadata.note).not.toBe('café');
  });

  it('refuses the attributes on a structured value with 400', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    const error = await failure(
      client.writeObject(container, 'h', JSON.stringify({ Type: 'Hash', Value: { a: '1' } }), {
        contentType: 'application/vnd.pepperx.value+json',
        contentDisposition: 'inline',
      }),
    );
    expect(error).toBeInstanceOf(PepperXError);
    expect([(error as PepperXError).statusCode, (error as PepperXError).errorType]).toEqual([400, 'BadRequest']);
  });

  it('keeps each version its own attributes', async (ctx) => {
    need(ctx);
    if (!VERSIONING) ctx.skip();
    const container = await newContainer();
    await client.setVersioning(container, 'Enabled');
    const first = await client.writeObject(container, 'doc', 'v1', { userMetadata: { rev: '1' }, contentLanguage: 'en' });
    await client.writeObject(container, 'doc', 'v2', { userMetadata: { rev: '2' }, contentLanguage: 'de' });
    const old = await client.readObject(container, 'doc', { versionId: first.versionId });
    expect([old!.userMetadata, old!.contentLanguage]).toEqual([{ rev: '1' }, 'en']);
    const oldMetadata = await client.readObjectMetadata(container, 'doc', { versionId: first.versionId });
    expect(oldMetadata!.userMetadata).toEqual({ rev: '1' });
    const current = await client.readObject(container, 'doc');
    expect([current!.userMetadata, current!.contentLanguage]).toEqual([{ rev: '2' }, 'de']);
    const restored = await client.restoreVersion(container, 'doc', first.versionId);
    const now = await client.readObjectMetadata(container, 'doc', { versionId: restored.versionId });
    expect(now!.userMetadata).toEqual({ rev: '1' });
  });

  it('returns a Content-Encoding: identity body exactly; fetch decodes a gzip body, WebSockets do not', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    const plain = encoder.encode('not compressed, labelled identity');
    await client.writeObject(container, 'identity.bin', plain, { contentEncoding: 'identity' });
    const identity = await client.readObject(container, 'identity.bin');
    expect(Array.from(identity!.data)).toEqual(Array.from(plain));
    expect(identity!.contentEncoding).toBe('identity');

    const original = encoder.encode('hello hello hello hello');
    const gzipped = new Uint8Array(gzipSync(original));
    await client.writeObject(container, 'gzip.bin', gzipped, { contentEncoding: 'gzip', contentType: 'text/plain' });
    const metadata = await client.readObjectMetadata(container, 'gzip.bin');
    expect([metadata!.contentEncoding, metadata!.sizeBytes]).toEqual(['gzip', gzipped.length]);
    // fetch (undici) decodes gzip on the way in: the REST read returns the decoded bytes.
    const rest = await client.readObject(container, 'gzip.bin');
    expect(decoder.decode(rest!.data)).toBe('hello hello hello hello');
    expect(rest!.contentEncoding).toBe('gzip');

    const ws = liveWs({ WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      const stored = await ws.readObjectResult(container, 'gzip.bin');
      expect(Array.from(stored!.data)).toEqual(Array.from(gzipped));
      expect(stored!.contentEncoding).toBe('gzip');
    } finally {
      await ws.close();
    }
  });
});

describe('conditional writes over REST', () => {
  it('works as a lock and as compare and swap, with typed errors', async (ctx) => {
    need(ctx);
    const container = await newContainer();

    await client.writeObject(container, 'lock', 'worker-1', { ifNoneMatch: '*' });
    const held = await failure(client.writeObject(container, 'lock', 'worker-2', { ifNoneMatch: '*' }));
    expect(held).toBeInstanceOf(PreconditionFailedError);
    expect([(held as PepperXError).statusCode, (held as PepperXError).errorType]).toEqual([412, 'PreconditionFailed']);
    expect(decoder.decode((await client.readObject(container, 'lock'))!.data)).toBe('worker-1');

    const current = await client.readObject(container, 'lock');
    const etag = current!.etag!;
    await client.writeObject(container, 'lock', 'worker-1 renewed', { ifMatch: etag });
    const stale = await failure(client.writeObject(container, 'lock', 'lost update', { ifMatch: etag }));
    expect(stale).toBeInstanceOf(PreconditionFailedError);
    // Unquoted ETags compare too.
    const renewed = (await client.readObject(container, 'lock'))!.etag!;
    await client.writeObject(container, 'lock', 'worker-1 again', { ifMatch: renewed.replace(/"/g, '') });
    await client.writeObject(container, 'lock', 'any value', { ifMatch: '*' });

    const missing = await failure(client.writeObject(container, 'no-such-key', 'x', { ifMatch: etag }));
    expect(missing).toBeInstanceOf(PepperXError);
    expect(missing).not.toBeInstanceOf(PreconditionFailedError);
    expect([(missing as PepperXError).statusCode, (missing as PepperXError).errorType]).toEqual([404, 'NotFound']);
    expect(await client.readObject(container, 'no-such-key')).toBeNull();

    // A non-ASCII attribute moves the write to the JSON POST; the condition still applies.
    const json = await failure(client.writeObject(container, 'lock', 'x', { ifNoneMatch: '*', userMetadata: { note: 'café' } }));
    expect(json).toBeInstanceOf(PreconditionFailedError);
    await client.writeObject(container, 'fresh', 'x', { ifNoneMatch: '*', userMetadata: { note: 'café' } });
    expect((await client.readObjectMetadata(container, 'fresh'))!.userMetadata).toEqual({ note: 'café' });
  });

  it('applies to structured values', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    await client.writeValue(container, 'h', { Type: 'Hash', Value: { a: '1' } }, { ifNoneMatch: '*' });
    const again = await failure(client.writeValue(container, 'h', { Type: 'Hash', Value: { a: '2' } }, { ifNoneMatch: '*' }));
    expect(again).toBeInstanceOf(PreconditionFailedError);
    await client.writeValue(container, 'h', { Type: 'Hash', Value: { a: '3' } }, { ifMatch: '*' });
  });
});

describe('conditional reads over REST', () => {
  it('answers notModified, 412, or the object', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    await client.writeObject(container, 'k', 'payload');
    const first = await client.readObject(container, 'k');
    const etag = first!.etag!;

    const cached = await client.readObject(container, 'k', { ifNoneMatch: etag });
    expect(cached!.notModified).toBe(true);
    expect(cached!.data.length).toBe(0);
    expect(cached!.etag).toBe(etag);
    expect(cached!.versionId).toBe('null');
    expect(cached!.lastModifiedUtc?.getTime()).toBe(first!.lastModifiedUtc?.getTime());

    const changed = await client.readObject(container, 'k', { ifNoneMatch: '"0123456789abcdef0123456789abcdef"' });
    expect([changed!.notModified, decoder.decode(changed!.data)]).toEqual([false, 'payload']);

    const unchangedSince = await client.readObject(container, 'k', { ifModifiedSince: first!.lastModifiedUtc! });
    expect(unchangedSince!.notModified).toBe(true);
    const modifiedSince = await client.readObject(container, 'k', { ifModifiedSince: new Date(Date.now() - 3600000) });
    expect(modifiedSince!.notModified).toBe(false);

    expect(await failure(client.readObject(container, 'k', { ifMatch: '"0123456789abcdef0123456789abcdef"' }))).toBeInstanceOf(
      PreconditionFailedError,
    );
    expect(await failure(client.readObject(container, 'k', { ifUnmodifiedSince: new Date(Date.now() - 3600000) }))).toBeInstanceOf(
      PreconditionFailedError,
    );
    expect((await client.readObject(container, 'k', { ifMatch: etag }))!.notModified).toBe(false);
    expect(await client.readObject(container, 'missing', { ifNoneMatch: etag })).toBeNull();
  });
});

describe('object attributes over WebSockets', () => {
  it('round-trips the fields exactly, non-ASCII too, and refuses conditions', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    const ws = liveWs({ WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      const fields = {
        userMetadata: { origin: 'ws', note: 'café' },
        contentDisposition: 'inline; filename="ws.txt"',
        contentEncoding: 'identity',
        contentLanguage: 'de',
        cacheControl: 'no-store',
        expiresHeader: 'Fri, 01 Jan 2027 00:00:00 GMT',
      };
      await ws.writeObject(container, 'ws.txt', encoder.encode('ws-bytes'), { contentType: 'text/plain', ...fields });
      const read = await ws.readObjectResult(container, 'ws.txt');
      expect(decoder.decode(read!.data)).toBe('ws-bytes');
      expect(read!.notModified).toBe(false);
      expect(read!.userMetadata).toEqual(fields.userMetadata);
      expect([read!.contentDisposition, read!.contentEncoding, read!.contentLanguage, read!.cacheControl, read!.expiresHeader]).toEqual([
        fields.contentDisposition,
        fields.contentEncoding,
        fields.contentLanguage,
        fields.cacheControl,
        fields.expiresHeader,
      ]);
      const metadata = await ws.readObjectMetadata(container, 'ws.txt');
      expect(metadata!.userMetadata).toEqual(fields.userMetadata);
      expect(metadata!.checksumAlgorithm).toBe('Crc64Nvme');

      // The same fields read over REST: one object, whichever protocol wrote it.
      const rest = await client.readObject(container, 'ws.txt');
      expect([rest!.userMetadata.origin, rest!.contentLanguage]).toEqual(['ws', 'de']);

      await expect(ws.writeObject(container, 'ws.txt', encoder.encode('x'), { ifMatch: '*' })).rejects.toThrow(TypeError);
    } finally {
      await ws.close();
    }
  });
});
