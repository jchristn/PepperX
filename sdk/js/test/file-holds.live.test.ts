/**
 * Live tests for the open files and locks of NFS and SMB clients against `PEPPERX_URL` and `PEPPERX_WS_URL`: list,
 * release one, release a client, and refuse, over REST and WebSockets. They need a bare node that serves node
 * administration. The file is opened through the internal state routes, which the SDK does not offer, so NFS and SMB may
 * be off.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import type { PepperXFileHoldClient, WebSocketLike } from '../src/index.js';
import { REST_URL, liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const client = liveClient({ timeoutMs: 30000 });
const newName = (): string => 'js' + Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
const container = newName();
const clientId = 'sdk-' + newName();
let ready = false;

beforeAll(async () => {
  const label = 'file-holds.live.test.ts';
  if ((await probeLive(client, label)) !== null || (await probeNodeAdmin(client, label)) !== null) return;
  await client.createContainer(container);
  await client.writeFileByPath(container, 'a.txt', 'abc');
  ready = true;
});

afterAll(async () => {
  if (ready) await client.deleteContainer(container, true).catch(() => undefined);
});

async function post(path: string, body: unknown): Promise<void> {
  const response = await fetch(`${REST_URL}/v1.0/containers/${container}/fs/state/${path}`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify(body),
  });
  expect(response.status, await response.text()).toBe(201);
}

async function open(): Promise<void> {
  const file = await client.resolvePath(container, 'a.txt');
  await post('clients', { ClientId: clientId, Protocol: 'Sdk' });
  await post('opens', { ObjectId: file!.object!.objectId, ClientId: clientId, Access: 'Read', Deny: 'Write' });
}

async function exercise(holds: PepperXFileHoldClient): Promise<void> {
  const query = { containers: [container], clientId, kind: 'Open', protocol: 'Nfs' } as const;
  await open();
  const page = await holds.enumerateFileHolds({ ...query, containers: [container] });
  expect(page.objects).toHaveLength(1);
  expect(page.objects[0]).toMatchObject({ container, path: 'a.txt', access: 'Read', deny: 'Write', instanceLive: true });
  const id = page.objects[0].id;
  const released = await holds.releaseFileHolds({ id, reason: 'SDK test' });
  expect(released).toMatchObject({ released: 1, pending: 0, failed: 0, items: [{ outcome: 'Released', hold: { id } }] });
  await expect(holds.releaseFileHolds({ id })).rejects.toMatchObject({ statusCode: 404 });
  await expect(holds.releaseFileHolds({ id, clientId })).rejects.toMatchObject({ statusCode: 400 });
  await expect(holds.releaseFileHolds({ clientId: '0'.repeat(32) })).rejects.toMatchObject({ statusCode: 400 });
  await open();
  expect(await holds.releaseFileHolds({ clientId, containers: [container] })).toMatchObject({ released: 1 });
  const left: string[] = [];
  for await (const hold of holds.allFileHolds({ containers: [container] })) left.push(hold.id);
  expect(left).toEqual([]);
}

describe('Open files and locks', () => {
  it('lists and releases over REST', async (ctx) => {
    if (!ready) return ctx.skip();
    await exercise(client);
  });

  it('lists and releases over WebSockets', async (ctx) => {
    if (!ready) return ctx.skip();
    const ws = liveWs({ WebSocketImpl: WS_IMPL });
    await ws.connect();
    try {
      await exercise(ws);
    } finally {
      ws.close();
    }
  });
});
