/**
 * Live tests for the node filesystem API over REST and WebSockets. They run against the node at
 * `PEPPERX_URL`/`PEPPERX_WS_URL` and skip when it is unreachable or needs credentials (see `live.ts`).
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { IsADirectoryError, StaleObjectError } from '../src/index.js';
import type { PepperXClient, PepperXWebsocketClient, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;

const client = liveClient({ timeoutMs: 30000 });
const decoder = new TextDecoder();
const containers: string[] = [];
let available = false;

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (!available) ctx.skip();
}

async function newContainer(): Promise<string> {
  const name = 'jsfiles' + Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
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

beforeAll(async () => {
  available = (await probeLive(client, 'files.live.test.ts')) === null;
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

async function exercise(c: PepperXClient | PepperXWebsocketClient, container: string): Promise<void> {
  const folder = await c.createDirectories(container, 'reports/2026');
  expect(folder.kind).toBe('Directory');

  await c.writeFileByPath(container, 'reports/2026/q1.csv', 'id,qty\n1,3\n');
  const found = await c.resolvePath(container, 'reports/2026/q1.csv');
  expect(found).not.toBeNull();
  const id = found!.object.objectId;
  expect(found!.object.sizeBytes).toBe(11);

  const written = await c.writeFile(container, id, 11, '2,9\n');
  expect(written.sizeBytes).toBe(15);

  const part = await c.readFile(container, id, 7, 100);
  expect(decoder.decode(part!.data)).toBe('1,3\n2,9\n');
  expect(part!.eof).toBe(true);

  const updated = await c.updateFileAttributes(container, id, { mode: '0640' });
  expect(updated.fileAttributes?.mode).toBe('0640');

  for (let i = 0; i < 5; i++) {
    await c.createEntry(container, folder.objectId, { name: `n${i}.txt`, kind: 'File' });
  }
  const names: string[] = [];
  for await (const entry of c.allEntries(container, folder.objectId, { maxResults: 2 })) names.push(entry.name ?? '');
  expect(names.sort()).toEqual(['n0.txt', 'n1.txt', 'n2.txt', 'n3.txt', 'n4.txt', 'q1.csv']);

  await c.createDirectories(container, 'archive');
  const renamed = await c.renamePath(container, 'reports/2026', 'archive/2026');
  expect(renamed.objectId).toBe(folder.objectId);
  const moved = await c.readFileByPath(container, 'archive/2026/q1.csv');
  expect(decoder.decode(moved!.data)).toBe('id,qty\n1,3\n2,9\n');
  expect(await c.resolvePath(container, 'reports/2026/q1.csv')).toBeNull();

  expect(await failure(c.readFile(container, folder.objectId, 0, 10))).toBeInstanceOf(IsADirectoryError);

  expect(await c.removeEntry(container, folder.objectId, 'q1.csv', 'File')).toBe(true);
  expect(await c.removeEntry(container, folder.objectId, 'q1.csv', 'File')).toBe(false);
  expect(await c.readFileObject(container, id)).toBeNull();
  expect(await failure(c.updateFileAttributes(container, id, { mode: '0600' }))).toBeInstanceOf(StaleObjectError);
}

describe('filesystem API', () => {
  it('creates, writes, reads, lists, renames, and removes over REST', async (ctx) => {
    need(ctx);
    await exercise(client, await newContainer());
  });

  it('does the same over WebSockets', async (ctx) => {
    need(ctx);
    const container = await newContainer();
    const ws = liveWs({ WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      await exercise(ws, container);
    } finally {
      await ws.close();
    }
  });
});
