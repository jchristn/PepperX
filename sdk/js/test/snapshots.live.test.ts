/**
 * Live tests for snapshots and clones against `PEPPERX_URL` and `PEPPERX_WS_URL`. They need a bare node (Warden does not
 * authorize snapshot routes yet); on a Memory node they check that snapshots are refused. When no node is reachable
 * every test is skipped.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { NotSupportedInModeError } from '../src/index.js';
import type { ServerMode, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const client = liveClient({ timeoutMs: 30000 });
const containers: string[] = [];
let mode: ServerMode | null = null;

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (mode === null) ctx.skip();
}

const text = (data: Uint8Array | undefined): string => new TextDecoder().decode(data);

function newName(): string {
  const name = 'jssnp' + Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  return name;
}

async function newContainer(): Promise<string> {
  const name = newName();
  await client.createContainer(name);
  return name;
}

beforeAll(async () => {
  const label = 'snapshots.live.test.ts';
  if ((await probeLive(client, label)) === null && (await probeNodeAdmin(client, label)) === null) mode = await client.mode();
});

afterAll(async () => {
  if (mode === null) return;
  for (const name of containers) {
    try {
      for (const snap of (await client.listSnapshots(name, { maxResults: 1000 })).objects) await client.deleteSnapshotById(snap.id);
    } catch {
      // No snapshots, or a Memory node.
    }
    try {
      await client.deleteContainer(name, true);
    } catch {
      // Never created, or already removed.
    }
  }
});

describe('snapshots', () => {
  it('takes, reads, rolls back to, restores from, and deletes a snapshot, or refuses in Memory mode', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.writeObject(c, 'doc', 'first');
    if (mode === 'Memory') {
      await expect(client.createSnapshot(c)).rejects.toBeInstanceOf(NotSupportedInModeError);
      return;
    }

    const snap = await client.createSnapshot(c, { name: 'v1', description: 'js sdk' });
    expect(snap.state).toBe('Ready');
    expect(snap.id.startsWith('snp_')).toBe(true);
    expect(snap.objectCount).toBe(1);
    await client.writeObject(c, 'doc', 'second');
    await client.writeObject(c, 'extra', 'x');

    expect((await client.listSnapshots(c)).objects.map((s) => s.id)).toEqual([snap.id]);
    expect((await client.listAllSnapshots({}, [c])).objects.map((s) => s.id)).toEqual([snap.id]);
    expect((await client.readSnapshot(c, 'v1'))!.id).toBe(snap.id);
    expect((await client.readSnapshotById(snap.id))!.name).toBe('v1');
    expect(await client.readSnapshot(c, 'nope')).toBeNull();

    expect((await client.listSnapshotObjects(c, 'v1')).objects.map((o) => o.key)).toEqual(['doc']);
    expect(text((await client.readSnapshotObject(c, 'v1', 'doc'))?.data)).toBe('first');
    expect(await client.readSnapshotObject(c, 'v1', 'extra')).toBeNull();
    expect((await client.readSnapshotObjectMetadata(c, 'v1', 'doc'))!.sizeBytes).toBe(5);
    expect((await client.readSnapshotSpace(c))!.snapshotCount).toBe(1);

    const rolled = await client.rollbackSnapshot(c, 'v1');
    expect([rolled.keysRestored, rolled.keysDeleted]).toEqual([1, 1]);
    expect(rolled.safetySnapshotId).not.toBeNull();
    expect(text((await client.readObject(c, 'doc'))?.data)).toBe('first');

    const target = newName();
    const restored = await client.restoreSnapshot(c, 'v1', { keys: ['doc'], targetContainer: target });
    expect(restored.keysRestored).toBe(1);
    expect(text((await client.readObject(target, 'doc'))?.data)).toBe('first');

    expect(await client.deleteSnapshot(c, 'v1')).toBe(true);
    expect(await client.deleteSnapshot(c, 'v1')).toBe(false);
    expect(await client.deleteSnapshotById(rolled.safetySnapshotId!)).toBe(true);
  });

  it('clones a snapshot and a live container, and keeps schedules', async (ctx) => {
    need(ctx);
    if (mode !== 'Durable') ctx.skip();
    const c = await newContainer();
    await client.writeObject(c, 'k', 'v');
    await client.createSnapshot(c, { name: 'base' });

    const fromSnapshot = newName();
    const clone = await client.cloneSnapshot(c, 'base', { name: fromSnapshot, wait: true });
    expect(clone.state).toBe('Ready');
    expect(text((await client.readObject(fromSnapshot, 'k'))?.data)).toBe('v');

    const fromLive = newName();
    await client.cloneContainer(c, { name: fromLive, wait: true });
    expect((await client.readClone(fromLive))!.sourceContainerName).toBe(c);
    expect(await client.readClone(c)).toBeNull();
    const lineage = await client.readLineage(c);
    expect(lineage!.clones.map((r) => r.containerName).sort()).toEqual([fromLive, fromSnapshot].sort());

    const schedule = await client.putSnapshotSchedule(c, 'nightly', { cron: '0 2 * * *', keepDaily: 7 });
    expect(schedule.name).toBe('nightly');
    expect((await client.listSnapshotSchedules(c)).objects.map((s) => s.name)).toEqual(['nightly']);
    expect((await client.readSnapshotSchedule(c, 'nightly'))!.keepDaily).toBe(7);
    expect(await client.deleteSnapshotSchedule(c, 'nightly')).toBe(true);
    expect(await client.readSnapshotSchedule(c, 'nightly')).toBeNull();
  });

  it('takes and reads snapshots over WebSockets', async (ctx) => {
    need(ctx);
    if (mode !== 'Durable') ctx.skip();
    const c = await newContainer();
    await client.writeObject(c, 'doc', 'first');
    const ws = liveWs({ WebSocketImpl: WS_IMPL, timeoutMs: 30000 });
    await ws.connect();
    try {
      const snap = await ws.createSnapshot(c, { name: 'ws' });
      expect(snap.state).toBe('Ready');
      expect((await ws.listSnapshots(c)).objects.map((s) => s.id)).toEqual([snap.id]);
      expect((await ws.readSnapshot(c, 'ws'))!.id).toBe(snap.id);
      expect(await ws.readSnapshot(c, 'nope')).toBeNull();
      expect((await ws.listSnapshotObjects(c, 'ws')).objects.map((o) => o.key)).toEqual(['doc']);
      expect(text((await ws.readSnapshotObject(c, 'ws', 'doc'))?.data)).toBe('first');
    } finally {
      await ws.close();
    }
  });
});
