/**
 * Live tests for binary keys and the empty key (M24, T-SDK). They need a node whose server supports
 * M24 (`KeyBase64`, `?keyBase64=`, and `"Key": ""` on the command interface), so they are skipped
 * unless `PEPPERX_M24=1` is set and the node at `PEPPERX_URL`/`PEPPERX_WS_URL` is reachable. Run
 * them once against a Durable node and once against a Memory node.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { EMPTY_KEY_MESSAGE, PepperXClient, PepperXError, PepperXWebsocketClient, keyOf } from '../src/index.js';
import type { ObjectNotification, WebSocketLike } from '../src/index.js';

const REST_URL = process.env.PEPPERX_URL ?? 'http://127.0.0.1:8000';
const WS_URL = process.env.PEPPERX_WS_URL ?? 'ws://127.0.0.1:8002/';
const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const ENABLED = process.env.PEPPERX_M24 === '1';

const client = new PepperXClient(REST_URL, { timeoutMs: 30000 });
const encoder = new TextEncoder();
const containers: string[] = [];
let available = false;

/** Keys from the T-BIN nasty set (without the run prefix: each test has its own container). */
const NASTY: Uint8Array[] = [
  new Uint8Array([0x00, 0x61]),
  new Uint8Array([0x61, 0x00, 0x62]),
  new Uint8Array([0x80]),
  new Uint8Array([0xff]),
  new Uint8Array([0xef, 0xbf, 0xbd]),
  new Uint8Array([0xc0, 0x80]),
  new Uint8Array([0xed, 0xa0, 0x80]),
  new Uint8Array([0xe2, 0x82]),
  new Uint8Array([0xff, 0xff, 0xff, 0xff]),
];

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (!available) ctx.skip();
}

async function newContainer(): Promise<string> {
  const name = 'jsbin' + Math.random().toString(36).slice(2, 16).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  await client.createContainer(name);
  return name;
}

function hex(bytes: Uint8Array | null): string {
  return bytes ? Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('') : 'null';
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
      // Already removed.
    }
  }
});

describe.skipIf(!ENABLED)('binary keys and the empty key (live, PEPPERX_M24=1)', () => {
  it('writes, reads, lists, and deletes binary keys over REST', async (ctx) => {
    need(ctx);
    const name = await newContainer();
    for (const key of NASTY) {
      const written = await client.writeObject(name, key, encoder.encode(hex(key)));
      expect(hex(written.keyBytes)).toBe(hex(key));
    }
    // 0x80, 0xff, and the U+FFFD encoding are three keys, not one.
    for (const key of NASTY) {
      const read = await client.readObject(name, key);
      expect(new TextDecoder().decode(read!.data)).toBe(hex(key));
      const meta = await client.readObjectMetadata(name, key);
      expect(hex(meta!.keyBytes)).toBe(hex(key));
    }

    const listed = await client.enumerateObjects(name, { maxResults: 100 });
    expect(listed.objects.map((o) => hex(o.keyBytes)).sort()).toEqual(NASTY.map(hex).sort());
    const binary = listed.objects.find((o) => hex(o.keyBytes) === 'ff')!;
    expect(binary.key).toBeNull();
    const text = listed.objects.find((o) => hex(o.keyBytes) === 'efbfbd')!;
    expect(text.key).toBe('�');

    for (const o of listed.objects) expect(await client.deleteObject(name, keyOf(o))).toBe(true);
    expect((await client.enumerateObjects(name)).objects).toHaveLength(0);
  });

  it('reaches binary keys and the empty key through the command interface', async (ctx) => {
    need(ctx);
    const name = await newContainer();
    const ff = new Uint8Array([0xff]);
    expect((await client.executeCommand(name, ff, 'SET', 'binary')).asString()).toBe('OK');
    expect((await client.executeCommand(name, '', 'SET', 'empty')).asString()).toBe('OK');
    expect((await client.executeCommand(name, ff, 'GET')).asString()).toBe('binary');
    expect((await client.executeCommand(name, '', 'GET')).asString()).toBe('empty');
    expect((await client.executeCommand(name, new Uint8Array([0x80]), 'GET')).isNull).toBe(true);

    const scan = await client.executeCommand(name, null, 'SCAN', 0, 'COUNT', 1000);
    const keys = scan.asArray()[1].asArray().map((k) => hex(k.asBytes()));
    expect(keys.sort()).toEqual(['', 'ff']);

    // A binary key inside the arguments: RENAME to a binary destination.
    await client.executeCommand(name, '', 'RENAME', new Uint8Array([0x00, 0xfe]));
    expect((await client.executeCommand(name, new Uint8Array([0x00, 0xfe]), 'GET')).asString()).toBe('empty');
    expect((await client.executeCommand(name, '', 'EXISTS')).asInteger()).toBe(0);

    // The listing shows the empty key as "Key": "".
    await client.executeCommand(name, '', 'SET', 'again');
    const listed = await client.enumerateObjects(name);
    expect(listed.objects.some((o) => o.key === '')).toBe(true);

    // A transaction watching a binary key aborts after the key changes.
    const version = (await client.readObjectMetadata(name, ff))!.version;
    await client.executeCommand(name, ff, 'SET', 'changed');
    const tx = await client.executeTransaction(name, {
      watch: [{ key: ff, version }],
      commands: [{ key: ff, command: 'SET', arguments: ['lost'] }],
    });
    expect(tx.executed).toBe(false);
  });

  it('refuses the empty key on object routes and object operations', async (ctx) => {
    need(ctx);
    const name = await newContainer();
    const rest = await client.readObject(name, '').catch((e) => e);
    expect(rest).toBeInstanceOf(PepperXError);
    expect(rest.statusCode).toBe(400);
    expect(rest.message).toBe(EMPTY_KEY_MESSAGE);
    await expect(client.writeObject(name, new Uint8Array(), 'x')).rejects.toBeInstanceOf(PepperXError);

    const ws = new PepperXWebsocketClient(WS_URL, { WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      await expect(ws.writeObject(name, '', encoder.encode('x'))).rejects.toBeInstanceOf(PepperXError);
      expect((await ws.executeCommand(name, '', 'SET', 'ws')).asString()).toBe('OK');
      expect((await ws.executeCommand(name, '', 'GET')).asString()).toBe('ws');
    } finally {
      await ws.close();
    }
  });

  it('uses KeyBase64 over WebSockets, including subscription events', async (ctx) => {
    need(ctx);
    const name = await newContainer();
    const key = new Uint8Array([0x6b, 0xff, 0x00]);
    const ws = new PepperXWebsocketClient(WS_URL, { WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      const events: ObjectNotification[] = [];
      ws.onNotification((n) => events.push(n));
      await ws.subscribe({ containers: [name] });

      const written = await ws.writeObject(name, key, encoder.encode('v'));
      expect(hex(written.keyBytes)).toBe(hex(key));
      expect(new TextDecoder().decode((await ws.readObject(name, key))!)).toBe('v');
      expect((await ws.executeCommand(name, key, 'STRLEN')).asInteger()).toBe(1);
      expect(await ws.deleteObject(name, key)).toBe(true);

      const deadline = Date.now() + 10000;
      while (events.length < 2 && Date.now() < deadline) await new Promise((r) => setTimeout(r, 50));
      expect(events.length).toBeGreaterThanOrEqual(2);
      for (const n of events) {
        expect(n.event.key).toBeNull();
        expect(hex(n.event.keyBytes)).toBe(hex(key));
      }
    } finally {
      await ws.close();
    }
  });
});
