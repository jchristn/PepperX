/**
 * Tests for the PepperX JavaScript SDK.
 *
 * These exercise a live node. Point them at one with `PEPPERX_URL` and `PEPPERX_WS_URL`; when no
 * node is reachable, or it requires authentication and no `PEPPERX_TOKEN`/`PEPPERX_EMAIL` is set (see `live.ts`),
 * the tests skip rather than fail.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { PepperXClient, PepperXError, PepperXWebsocketClient } from '../src/index.js';
import type { ObjectNotification, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';


const client = liveClient({ timeoutMs: 30000 });

let available = false;
let adminReason: string | null = null;
const containers: string[] = [];

function newContainer(): string {
  const name = 'js' + Math.random().toString(36).slice(2, 18).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  return name;
}

const encoder = new TextEncoder();
const decoder = new TextDecoder();

async function waitFor(condition: () => boolean, timeoutMs = 10000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (!condition()) {
    if (Date.now() > deadline) throw new Error('Timed out waiting for a condition.');
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
}

beforeAll(async () => {
  available = (await probeLive(client, 'sdk.test.ts')) === null;
  if (available) adminReason = await probeNodeAdmin(client, 'sdk.test.ts node-admin tests');
});

afterAll(async () => {
  if (!available) return;
  for (const name of containers) {
    try {
      await client.deleteContainer(name, true);
    } catch {
      // Already removed by the test itself.
    }
  }
});

describe('PepperXClient', () => {
  it('reports health', async (ctx) => {
    if (!available) ctx.skip();
    expect(await client.health()).toBe(true);
  });

  it('creates, reads, tags, and deletes a container', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    const created = await client.createContainer(name, { team: 'js' });
    expect(created.name).toBe(name);
    expect(created.tags.team).toBe('js');

    expect(await client.containerExists(name)).toBe(true);
    const read = await client.readContainer(name);
    expect(read?.id).toBe(created.id);

    const updated = await client.updateContainerTags(name, { tier: 'gold' });
    expect(updated.tags).toEqual({ tier: 'gold' });

    const page = await client.enumerateContainers({ maxResults: 1000 });
    expect(page.totalRecords).toBeGreaterThanOrEqual(1);

    await client.deleteContainer(name);
    expect(await client.containerExists(name)).toBe(false);
    expect(await client.readContainer(name)).toBeNull();
  });

  it('round-trips an object with metadata', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    const written = await client.writeObject(name, 'a/b/c.txt', encoder.encode('js-payload'), {
      contentType: 'text/plain',
      labels: ['sdk', 'js'],
      tags: { lang: 'typescript' },
      metadataObject: { nested: { value: 1 } },
    });
    expect(written.extentId).toBeTruthy();
    expect(written.sizeBytes).toBe(10);

    const read = await client.readObject(name, 'a/b/c.txt');
    expect(read).not.toBeNull();
    expect(decoder.decode(read!.data)).toBe('js-payload');
    expect(read!.sha256).toBe(written.sha256);
    // S12.5: REST reads send the ETag (the content MD5, quoted) and Last-Modified.
    expect(read!.etag).toMatch(/^"[0-9a-f]{32}"$/);
    expect(read!.lastModifiedUtc).toBeInstanceOf(Date);
    expect(Math.abs(read!.lastModifiedUtc!.getTime() - Date.now())).toBeLessThan(5 * 60 * 1000);

    const metadata = await client.readObjectMetadata(name, 'a/b/c.txt');
    expect(metadata!.labels.sort()).toEqual(['js', 'sdk']);
    expect(metadata!.tags.lang).toBe('typescript');
    expect(metadata!.metadataObject).toEqual({ nested: { value: 1 } });

    expect(await client.objectExists(name, 'a/b/c.txt')).toBe(true);
    expect(await client.deleteObject(name, 'a/b/c.txt')).toBe(true);
    expect(await client.readObject(name, 'a/b/c.txt')).toBeNull();
  });

  it('preserves binary payloads', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    const payload = new Uint8Array(1024);
    for (let i = 0; i < payload.length; i++) payload[i] = i % 256;

    await client.writeObject(name, 'binary.bin', payload);
    const read = await client.readObject(name, 'binary.bin');
    expect(read!.data).toEqual(payload);
  });

  it('streams an object out without buffering', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    const payload = new Uint8Array(64 * 1024).fill(7);
    await client.writeObject(name, 'streamed.bin', payload);

    const stream = await client.openObject(name, 'streamed.bin');
    expect(stream).not.toBeNull();

    const chunks: Uint8Array[] = [];
    const reader = stream!.getReader();
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      if (value) chunks.push(value);
    }

    const total = chunks.reduce((sum, chunk) => sum + chunk.length, 0);
    expect(total).toBe(payload.length);
  });

  it('updates metadata while preserving the payload', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    await client.writeObject(name, 'k', encoder.encode('keep-me'), { labels: ['before'] });
    await client.updateObjectMetadata(name, 'k', { labels: ['after'], tags: { t: 'v' } });

    const metadata = await client.readObjectMetadata(name, 'k');
    expect(metadata!.labels).toEqual(['after']);
    expect(metadata!.tags).toEqual({ t: 'v' });

    const read = await client.readObject(name, 'k');
    expect(decoder.decode(read!.data)).toBe('keep-me');
  });

  it('filters by labels and tags with AND semantics', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    await client.writeObject(name, 'match', encoder.encode('a'), {
      labels: ['red', 'blue'],
      tags: { tier: 'gold' },
    });
    await client.writeObject(name, 'partial', encoder.encode('b'), { labels: ['red'] });
    await client.writeObject(name, 'other', encoder.encode('c'), {
      labels: ['red', 'blue'],
      tags: { tier: 'silver' },
    });

    const found = await client.enumerateObjects(name, {
      labels: ['red', 'blue'],
      tags: { tier: 'gold' },
    });
    expect(found.totalRecords).toBe(1);
    expect(found.objects[0].key).toBe('match');
  });

  it('surfaces typed errors', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    await expect(client.createContainer(name)).rejects.toBeInstanceOf(PepperXError);

    try {
      await client.createContainer(name);
    } catch (error) {
      const typed = error as PepperXError;
      expect(typed.errorType).toBe('Conflict');
      expect(typed.statusCode).toBe(409);
    }

    await client.writeObject(name, 'once', encoder.encode('first'));
    try {
      await client.writeObject(name, 'once', encoder.encode('second'), { noOverwrite: true });
      throw new Error('expected a conflict');
    } catch (error) {
      expect((error as PepperXError).errorType).toBe('Conflict');
    }
  });

  it('writes an object with a time-to-live', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    const before = Date.now();
    const written = await client.writeObject(name, 'ttl', encoder.encode('short-lived'), {
      ttlSeconds: 600,
    });
    expect(written.expiresUtc).not.toBeNull();
    const delta = written.expiresUtc!.getTime() - before;
    expect(delta).toBeGreaterThan(590 * 1000);
    expect(delta).toBeLessThan(610 * 1000);

    const read = await client.readObject(name, 'ttl');
    expect(read!.expiresUtc).not.toBeNull();
    expect(Math.abs(read!.expiresUtc!.getTime() - written.expiresUtc!.getTime())).toBeLessThan(1000);

    const absolute = new Date(Date.now() + 3600 * 1000);
    const pinned = await client.writeObject(name, 'abs', encoder.encode('x'), { expiresUtc: absolute });
    expect(Math.abs(pinned.expiresUtc!.getTime() - absolute.getTime())).toBeLessThan(1000);

    const forever = await client.writeObject(name, 'forever', encoder.encode('x'));
    expect(forever.expiresUtc).toBeNull();
    expect((await client.readObject(name, 'forever'))!.expiresUtc).toBeNull();

    try {
      await client.writeObject(name, 'both', encoder.encode('x'), { ttlSeconds: 60, noExpiry: true });
      throw new Error('expected a bad request');
    } catch (error) {
      expect((error as PepperXError).statusCode).toBe(400);
    }
  });

  it('reports expiry in object metadata', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);

    const written = await client.writeObject(name, 'm', encoder.encode('x'), { ttlSeconds: 300 });
    const metadata = await client.readObjectMetadata(name, 'm');
    expect(metadata!.expiresUtc).not.toBeNull();
    expect(Math.abs(metadata!.expiresUtc!.getTime() - written.expiresUtc!.getTime())).toBeLessThan(1000);

    // A metadata update keeps the expiry.
    await client.updateObjectMetadata(name, 'm', { labels: ['kept'] });
    const updated = await client.readObjectMetadata(name, 'm');
    expect(updated!.expiresUtc!.getTime()).toBe(metadata!.expiresUtc!.getTime());
  });

  it('updates, conditionally updates, clears, and expires an object', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    await client.createContainer(name);
    await client.writeObject(name, 'k', encoder.encode('expiring'));

    const set = await client.updateExpiry(name, 'k', { ttlSeconds: 600 });
    expect(set!.applied).toBe(true);
    expect(set!.previousExpiresUtc).toBeNull();
    expect(set!.expiresUtc).not.toBeNull();
    expect(set!.key).toBe('k');
    expect(set!.containerName).toBe(name);

    const notMet = await client.updateExpiry(name, 'k', { ttlSeconds: 60, condition: 'IfNoExpiry' });
    expect(notMet!.applied).toBe(false);
    expect(notMet!.expiresUtc!.getTime()).toBe(set!.expiresUtc!.getTime());

    const greater = await client.updateExpiry(name, 'k', { ttlSeconds: 60, condition: 'IfGreater' });
    expect(greater!.applied).toBe(false);

    const later = new Date(Date.now() + 7200 * 1000);
    const extended = await client.updateExpiry(name, 'k', { expiresUtc: later, condition: 'IfGreater' });
    expect(extended!.applied).toBe(true);
    expect(Math.abs(extended!.expiresUtc!.getTime() - later.getTime())).toBeLessThan(1000);

    const cleared = await client.updateExpiry(name, 'k');
    expect(cleared!.applied).toBe(true);
    expect(cleared!.expiresUtc).toBeNull();
    expect((await client.readObjectMetadata(name, 'k'))!.expiresUtc).toBeNull();

    const expired = await client.updateExpiry(name, 'k', { ttlSeconds: 0 });
    expect(expired!.applied).toBe(true);
    expect(await client.readObject(name, 'k')).toBeNull();
    expect(await client.objectExists(name, 'k')).toBe(false);

    // An expired or missing object cannot be revived.
    expect(await client.updateExpiry(name, 'k', { ttlSeconds: 600 })).toBeNull();
    expect(await client.updateExpiry(name, 'missing', { ttlSeconds: 600 })).toBeNull();
  });

  it('applies a container default time-to-live', async (ctx) => {
    if (!available) ctx.skip();

    const name = newContainer();
    const created = await client.createContainer(name, undefined, { defaultTtlSeconds: 3600 });
    expect(created.defaultTtlSeconds).toBe(3600);
    expect((await client.readContainer(name))!.defaultTtlSeconds).toBe(3600);

    const defaulted = await client.writeObject(name, 'd', encoder.encode('x'));
    expect(defaulted.expiresUtc).not.toBeNull();
    const delta = defaulted.expiresUtc!.getTime() - Date.now();
    expect(delta).toBeGreaterThan(3500 * 1000);

    const exempt = await client.writeObject(name, 'n', encoder.encode('x'), { noExpiry: true });
    expect(exempt.expiresUtc).toBeNull();

    const changed = await client.setContainerDefaultTtl(name, 60);
    expect(changed.defaultTtlSeconds).toBe(60);

    const cleared = await client.setContainerDefaultTtl(name, null);
    expect(cleared.defaultTtlSeconds).toBeNull();
    const plain = await client.writeObject(name, 'p', encoder.encode('x'));
    expect(plain.expiresUtc).toBeNull();
  });

  it('reads statistics and nodes', async (ctx) => {
    if (!available || adminReason !== null) ctx.skip();

    const stats = await client.statistics();
    expect(stats.containerCount).toBeGreaterThanOrEqual(0);
    expect((await client.nodes()).length).toBeGreaterThanOrEqual(1);
  });
});

describe('PepperXWebsocketClient', () => {
  it('round-trips an object over one connection', async (ctx) => {
    if (!available) ctx.skip();

    const ws = liveWs({
      WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike,
    });
    await ws.connect();

    try {
      expect(await ws.health()).toBe(true);

      const name = newContainer();
      await ws.createContainer(name);

      await ws.writeObject(name, 'ws-key', encoder.encode('ws-payload'), {
        contentType: 'text/plain',
        labels: ['ws'],
      });

      const payload = await ws.readObject(name, 'ws-key');
      expect(decoder.decode(payload!)).toBe('ws-payload');

      const metadata = await ws.readObjectMetadata(name, 'ws-key');
      expect(metadata!.labels).toEqual(['ws']);

      expect(await ws.deleteObject(name, 'ws-key')).toBe(true);
      expect(await ws.readObject(name, 'ws-key')).toBeNull();
    } finally {
      await ws.close();
    }
  });

  it('correlates concurrent operations', async (ctx) => {
    if (!available) ctx.skip();

    const ws = liveWs({
      WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike,
    });
    await ws.connect();

    try {
      const results = await Promise.all(Array.from({ length: 16 }, () => ws.health()));
      expect(results.every(Boolean)).toBe(true);
    } finally {
      await ws.close();
    }
  });

  it('updates expiry and reports it on reads', async (ctx) => {
    if (!available) ctx.skip();

    const ws = liveWs({
      WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike,
    });
    await ws.connect();

    try {
      const name = newContainer();
      const created = await ws.createContainer(name, undefined, { defaultTtlSeconds: 900 });
      expect(created.defaultTtlSeconds).toBe(900);

      const written = await ws.writeObject(name, 'k', encoder.encode('ws-ttl'), { ttlSeconds: 600 });
      expect(written.expiresUtc).not.toBeNull();

      const read = await ws.readObjectResult(name, 'k');
      expect(decoder.decode(read!.data)).toBe('ws-ttl');
      expect(read!.expiresUtc!.getTime()).toBe(written.expiresUtc!.getTime());

      const metadata = await ws.readObjectMetadata(name, 'k');
      expect(metadata!.expiresUtc!.getTime()).toBe(written.expiresUtc!.getTime());

      const notMet = await ws.updateExpiry(name, 'k', { ttlSeconds: 60, condition: 'IfNoExpiry' });
      expect(notMet!.applied).toBe(false);

      const cleared = await ws.updateExpiry(name, 'k');
      expect(cleared!.applied).toBe(true);
      expect(cleared!.expiresUtc).toBeNull();

      await ws.updateExpiry(name, 'k', { ttlSeconds: 0 });
      expect(await ws.readObject(name, 'k')).toBeNull();
      expect(await ws.updateExpiry(name, 'k', { ttlSeconds: 60 })).toBeNull();
    } finally {
      await ws.close();
    }
  });

  it('delivers change notifications to subscribers', async (ctx) => {
    if (!available) ctx.skip();

    const ws = liveWs({
      WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike,
    });
    await ws.connect();

    try {
      const name = newContainer();
      await client.createContainer(name);

      const received: ObjectNotification[] = [];
      ws.onNotification(() => {
        throw new Error('a failing listener must not break the connection');
      });
      ws.onNotification((notification) => received.push(notification));

      const subscriptionId = await ws.subscribe({ containers: [name] });
      expect(subscriptionId).toMatch(/^sub_/);

      const written = await client.writeObject(name, 'watched', encoder.encode('event'), {
        ttlSeconds: 600,
      });
      await waitFor(() => received.some((n) => n.event.eventType === 'Written'));

      const write = received.find((n) => n.event.eventType === 'Written')!;
      expect(write.subscriptionId).toBe(subscriptionId);
      expect(write.event.containerName).toBe(name);
      expect(write.event.key).toBe('watched');
      expect(write.event.extentId).toBe(written.extentId);
      expect(write.event.sizeBytes).toBe(5);
      expect(write.event.expiresUtc).toBeInstanceOf(Date);
      expect(write.event.eventId).toMatch(/^evt_/);

      // Replies still correlate while notifications flow.
      expect(await ws.health()).toBe(true);

      await client.updateExpiry(name, 'watched');
      await waitFor(() => received.some((n) => n.event.eventType === 'ExpiryChanged'));
      const expiry = received.find((n) => n.event.eventType === 'ExpiryChanged')!;
      expect(expiry.event.expiresUtc).toBeNull();

      await client.deleteObject(name, 'watched');
      await waitFor(() => received.some((n) => n.event.eventType === 'Deleted'));

      expect(await ws.unsubscribe(subscriptionId)).toBe(1);
      expect(await ws.unsubscribe(subscriptionId)).toBe(0);

      const count = received.length;
      await client.writeObject(name, 'after', encoder.encode('quiet'));
      await new Promise((resolve) => setTimeout(resolve, 1000));
      expect(received.length).toBe(count);
    } finally {
      await ws.close();
    }
  });

  it('filters notifications and ends every subscription at once', async (ctx) => {
    if (!available) ctx.skip();

    const ws = liveWs({
      WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike,
    });
    await ws.connect();

    try {
      const name = newContainer();
      await client.createContainer(name);

      const received: ObjectNotification[] = [];
      const remove = ws.onNotification((notification) => received.push(notification));

      await ws.subscribe({ containers: [name], keyPrefix: 'logs/', eventTypes: ['Deleted'] });
      await ws.subscribe({ containers: [name], eventTypes: ['MetadataUpdated'] });

      await client.writeObject(name, 'logs/a', encoder.encode('x'));
      await client.writeObject(name, 'other', encoder.encode('x'));
      await client.updateObjectMetadata(name, 'other', { labels: ['changed'] });
      await client.deleteObject(name, 'other');
      await client.deleteObject(name, 'logs/a');

      await waitFor(() => received.length >= 2);
      await new Promise((resolve) => setTimeout(resolve, 500));
      expect(received.map((n) => `${n.event.eventType}:${n.event.key}`).sort()).toEqual([
        'Deleted:logs/a',
        'MetadataUpdated:other',
      ]);

      expect(await ws.unsubscribe()).toBe(2);
      remove();
    } finally {
      await ws.close();
    }
  });
});
