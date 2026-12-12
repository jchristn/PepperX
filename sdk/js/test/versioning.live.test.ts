/**
 * Live tests for object versioning (V16). They need a node with the versioning engine (V1 to V3), so they are
 * skipped unless `PEPPERX_VERSIONING=1` is set and the node at `PEPPERX_URL`/`PEPPERX_WS_URL` is reachable. Run them
 * once against a Durable node and once against a Memory node.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import {
  InvalidVersioningTransitionError,
  MethodNotAllowedError,
  NoSuchVersionError,
  PepperXClient,
  PepperXWebsocketClient,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';

const REST_URL = process.env.PEPPERX_URL ?? 'http://127.0.0.1:8000';
const WS_URL = process.env.PEPPERX_WS_URL ?? 'ws://127.0.0.1:8002/';
const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const ENABLED = process.env.PEPPERX_VERSIONING === '1';
const MISSING_VERSION = '0000000000000000000000000000000z';

const client = new PepperXClient(REST_URL, { timeoutMs: 30000 });
const encoder = new TextEncoder();
const decoder = new TextDecoder();
const containers: string[] = [];
let available = false;

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (!available) ctx.skip();
}

async function newContainer(): Promise<string> {
  const name = 'jsver' + Math.random().toString(36).slice(2, 16).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  await client.createContainer(name);
  return name;
}

beforeAll(async () => {
  if (!ENABLED) return;
  available = await client.health();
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

describe('versioning over REST', () => {
  it('keeps versions, leaves a delete marker, undeletes, and restores', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    expect(await client.getVersioning(c)).toBe('Unversioned');
    expect(await client.setVersioning(c, 'Enabled')).toBe('Enabled');
    expect((await client.readContainer(c))?.versioningState).toBe('Enabled');

    const first = await client.writeObject(c, 'doc.txt', 'one', { contentType: 'text/plain' });
    const second = await client.writeObject(c, 'doc.txt', 'two', { contentType: 'text/plain' });
    expect(first.versionId).not.toBe('null');
    expect(second.versionId).not.toBe(first.versionId);

    const page = await client.listVersions(c, { prefix: 'doc' });
    expect(page.versions.map((v) => v.versionId)).toEqual([second.versionId, first.versionId]);
    expect(page.versions[0].isLatest).toBe(true);

    const old = await client.readObject(c, 'doc.txt', { versionId: first.versionId });
    expect(decoder.decode(old!.data)).toBe('one');
    expect(old!.versionId).toBe(first.versionId);
    const oldMeta = await client.readObjectMetadata(c, 'doc.txt', { versionId: first.versionId });
    expect(oldMeta).toMatchObject({ versionId: first.versionId, isLatest: false });

    const deleted = await client.deleteObjectResult(c, 'doc.txt');
    expect(deleted?.deleteMarkerCreated).toBe(true);
    const markerId = deleted!.versionId!;
    expect(await client.readObject(c, 'doc.txt')).toBeNull();
    await expect(client.readObject(c, 'doc.txt', { versionId: markerId })).rejects.toBeInstanceOf(MethodNotAllowedError);
    expect((await client.readObjectMetadata(c, 'doc.txt', { versionId: markerId }))?.isDeleteMarker).toBe(true);
    expect(await client.objectExists(c, 'doc.txt', { versionId: markerId })).toBe(false);

    const undeleted = await client.deleteObjectResult(c, 'doc.txt', { versionId: markerId });
    expect(undeleted?.isDeleteMarker).toBe(true);
    expect(decoder.decode((await client.readObject(c, 'doc.txt'))!.data)).toBe('two');

    const restored = await client.restoreVersion(c, 'doc.txt', first.versionId);
    expect(restored.sourceVersionId).toBe(first.versionId);
    expect(decoder.decode((await client.readObject(c, 'doc.txt'))!.data)).toBe('one');

    const all: string[] = [];
    for await (const v of client.allVersions(c, { maxResults: 1 })) all.push(v.versionId);
    expect(all).toEqual([restored.versionId, second.versionId, first.versionId]);

    await expect(client.readObject(c, 'doc.txt', { versionId: MISSING_VERSION })).rejects.toBeInstanceOf(NoSuchVersionError);
    await expect(client.setVersioning(c, 'Unversioned')).rejects.toBeInstanceOf(InvalidVersioningTransitionError);
    expect(await client.setVersioning(c, 'Suspended')).toBe('Suspended');
  });

  it("keeps every version of a structured value and reads an older one's envelope by version ID", async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.setVersioning(c, 'Enabled');

    await client.writeValue(c, 'user:42', { Type: 'Hash', Value: { name: 'Ada' } });
    await client.writeValue(c, 'user:42', { Type: 'Hash', Value: { name: 'Ada Lovelace' } });

    // The version IDs come from the listing: newest first, the first write now noncurrent.
    const page = await client.listVersions(c, { prefix: 'user:42' });
    expect(page.versions).toHaveLength(2);
    expect(page.versions[0].isLatest).toBe(true);
    expect(page.versions[1].isLatest).toBe(false);
    expect(page.versions[1].valueType).toBe('Hash');
    const first = page.versions[1];
    expect(first.versionId).not.toBe('null');
    expect(first.versionId).not.toBe(page.versions[0].versionId);

    const old = await client.readObject(c, 'user:42', { versionId: first.versionId });
    expect(old!.versionId).toBe(first.versionId);
    expect(old!.valueType).toBe('Hash');
    expect(old!.contentType).toContain('application/vnd.pepperx.value+json');
    const envelope = JSON.parse(decoder.decode(old!.data));
    expect(envelope.Type).toBe('Hash');
    expect(envelope.Value).toEqual({ name: 'Ada' });

    const current = await client.readValue(c, 'user:42');
    expect(current!.valueType).toBe('Hash');
    expect(JSON.parse(decoder.decode((await client.readObject(c, 'user:42'))!.data)).Value).toEqual({ name: 'Ada Lovelace' });
  });

  it('reads and replaces retention', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const stored = await client.setRetention(c, {
      noncurrentVersionExpirationDays: 30,
      newerNoncurrentVersions: 5,
      expiredObjectDeleteMarkerCleanup: true,
    });
    expect(stored).toEqual({ noncurrentVersionExpirationDays: 30, newerNoncurrentVersions: 5, expiredObjectDeleteMarkerCleanup: true });
    expect(await client.getRetention(c)).toEqual(stored);
    expect(await client.setRetention(c, {})).toEqual({
      noncurrentVersionExpirationDays: null,
      newerNoncurrentVersions: null,
      expiredObjectDeleteMarkerCleanup: false,
    });
  });
});

describe('versioning over WebSockets', () => {
  it('lists a key, reads an old version, deletes, and restores', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const ws = new PepperXWebsocketClient(WS_URL, { WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      expect(await ws.setVersioning(c, 'Enabled')).toBe('Enabled');
      expect(await ws.getVersioning(c)).toBe('Enabled');
      const first = await ws.writeObject(c, 'k', encoder.encode('one'));
      await ws.writeObject(c, 'k', encoder.encode('two'));
      await ws.writeObject(c, 'other', encoder.encode('x'));

      const page = await ws.listVersions(c, {}, 'k');
      expect(page.versions.every((v) => v.key === 'k')).toBe(true);
      expect(page.versions).toHaveLength(2);

      expect(decoder.decode((await ws.readObject(c, 'k', { versionId: first.versionId }))!)).toBe('one');
      const deleted = await ws.deleteObjectResult(c, 'k');
      expect(deleted).toMatchObject({ deleted: true, deleteMarkerCreated: true });
      expect(await ws.readObject(c, 'k')).toBeNull();

      const restored = await ws.restoreVersion(c, 'k', first.versionId);
      expect(restored.sourceVersionId).toBe(first.versionId);
      expect(decoder.decode((await ws.readObject(c, 'k'))!)).toBe('one');

      const retention = await ws.setRetention(c, { noncurrentVersionExpirationDays: 7 });
      expect(retention.noncurrentVersionExpirationDays).toBe(7);
      expect((await ws.getRetention(c)).noncurrentVersionExpirationDays).toBe(7);
    } finally {
      await ws.close();
    }
  });
});
