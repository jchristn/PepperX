/**
 * Live tests for storage administration against `PEPPERX_URL` and `PEPPERX_WS_URL`. The one that drains a storage node
 * needs `PEPPERX_STORAGE_CLUSTER=1`: a Durable node with at least four storage nodes whose data may be lost.
 */

import { beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import {
  DataLossConfirmationRequiredError,
  NotSupportedInModeError,
  PolicyUnsatisfiableError,
} from '../src/index.js';
import type { StorageHealth, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const CLUSTER = process.env.PEPPERX_STORAGE_CLUSTER === '1';
const client = liveClient({ timeoutMs: 30000 });
let health: StorageHealth | null = null;

type Ctx = { skip: () => void };

/** The storage health, or a skip when no node serves node administration or it is not Durable. */
function durable(ctx: Ctx): void {
  if (!health || health.mode === 'Memory') ctx.skip();
}

const newName = (): string => 'js' + Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
const TOO_WIDE = { scheme: 'ErasureCoding', dataShards: 16, parityShards: 4 } as const;

beforeAll(async () => {
  const label = 'storage.live.test.ts';
  if ((await probeLive(client, label)) === null && (await probeNodeAdmin(client, label)) === null) {
    health = await client.storageHealth();
  }
});

describe('storage administration', () => {
  it('reads the cluster', async (ctx) => {
    if (!health) return ctx.skip();
    expect(health.summary).not.toBe('');
    expect((await client.enumerateCluster({ role: 'Controller' })).objects[0].controller).not.toBeNull();
    expect(await client.readStorageNode('stn_missing')).toBeNull();
    if (health.mode === 'Memory') {
      await expect(client.createProtectionPolicy({ name: 'x', copies: 1 })).rejects.toBeInstanceOf(NotSupportedInModeError);
      return;
    }
    const nodes: string[] = [];
    for await (const node of client.allStorageNodes({ maxResults: 1 })) nodes.push(node.id);
    expect(nodes.length).toBe(health.storageNodes.total);
    const volumes = [];
    for await (const volume of client.allStorageVolumes({ maxResults: 1, fullestFirst: true })) volumes.push(volume);
    expect(volumes.every((volume) => nodes.includes(volume.storageNodeId))).toBe(true);
    expect(await client.readStorageVolume(volumes[0].id)).toMatchObject({ id: volumes[0].id });
  });

  it('creates, assigns, changes, and deletes a policy', async (ctx) => {
    durable(ctx);
    const name = newName();
    const policy = await client.createProtectionPolicy({ name, scheme: 'Replication', copies: 1 });
    try {
      const container = await client.createContainer(name, undefined, { protectionPolicyId: policy.id });
      expect(container.protectionPolicyId).toBe(policy.id);
      await client.writeObject(name, 'a', 'one');
      const changed = await client.setContainerProtection(name, { reprotect: true });
      expect(changed.isInherited).toBe(true);
      if (changed.reprotectJobId) {
        const job = await client.waitForStorageJob(changed.reprotectJobId, { timeoutMs: 60000, pollIntervalMs: 200 });
        expect(job).toMatchObject({ kind: 'Reprotect', state: 'Completed' });
      }
      expect(await client.updateProtectionPolicy(policy.id, { chunkBytes: 65536 })).toMatchObject({ copies: 1, chunkBytes: 65536 });
      const refused = await client.createProtectionPolicy({ name: name + 'x', ...TOO_WIDE }).catch((e) => e);
      expect(refused).toBeInstanceOf(PolicyUnsatisfiableError);
      expect(refused).toMatchObject({ requiredDomains: 20, failureDomainLevel: 'Host' });
    } finally {
      await client.deleteContainer(name, true);
      expect(await client.deleteProtectionPolicy(policy.id)).toBe(true);
    }
    expect(await client.deleteProtectionPolicy(policy.id)).toBe(false);
  }, 90000);

  it('works over WebSockets', async (ctx) => {
    durable(ctx);
    const ws = liveWs({ WebSocketImpl: WS_IMPL });
    await ws.connect();
    try {
      expect((await ws.storageHealth()).status).toBeTruthy();
      const policy = await ws.createProtectionPolicy({ name: newName(), copies: 1 });
      expect((await ws.enumerateProtectionPolicies({ prefix: policy.name })).objects.map((p) => p.id)).toEqual([policy.id]);
      expect(await ws.deleteProtectionPolicy(policy.id)).toBe(true);
      expect(await ws.deleteProtectionPolicy(policy.id)).toBe(false);
      expect(await ws.readProtectionPolicy(policy.id)).toBeNull();
      await expect(ws.createProtectionPolicy({ name: policy.name, ...TOO_WIDE })).rejects.toBeInstanceOf(PolicyUnsatisfiableError);
    } finally {
      await ws.close();
    }
  });

  it('drains a storage node, takes it back, and plans a rebalance', async (ctx) => {
    if (!CLUSTER) return ctx.skip();
    durable(ctx);
    const node = (await client.enumerateStorageNodes({ state: 'Healthy' })).objects[0];
    const drain = await client.drainStorageNode(node.id);
    expect(drain).toMatchObject({ kind: 'Drain', storageNodeId: node.id });
    const done = await client.waitForStorageJob(drain.id, { timeoutMs: 60000, pollIntervalMs: 200 });
    expect(done.state).toBe('Completed');
    expect((await client.undrainStorageNode(node.id)).state).toBe('Healthy');
    await expect(client.retireStorageNode(node.id)).rejects.toMatchObject({ statusCode: 409 });

    let plan = await client.createRebalancePlan(5);
    for (let i = 0; i < 150 && plan.state === 'Planning'; i++) {
      await new Promise((resolve) => setTimeout(resolve, 200));
      plan = (await client.readRebalancePlan(plan.id)) ?? plan;
    }
    let moves = 0;
    for await (const _move of client.allRebalanceMoves(plan.id)) moves++;
    expect(moves).toBe(plan.totalMoves);
    if (plan.state === 'Ready') expect((await client.cancelRebalancePlan(plan.id)).state).toBe('Cancelled');

    await expect(client.purgeOrphanShards({ olderThanHours: 24 })).rejects.toBeInstanceOf(DataLossConfirmationRequiredError);
  }, 120000);
});
