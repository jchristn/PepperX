/**
 * Live test for settings for the whole cluster against `PEPPERX_URL`. It needs a Durable controller. It sets the value
 * that the controller already has, and releases it again.
 */

import { beforeAll, describe, expect, it } from 'vitest';

import type { ServerSettings } from '../src/index.js';
import { liveClient, probeLive, probeNodeAdmin } from './live.js';

const NAME = 'DistributedRepairConcurrency';
const client = liveClient({ timeoutMs: 30000 });
let before: ServerSettings | null = null;

beforeAll(async () => {
  const label = 'cluster-settings.live.test.ts';
  if ((await probeLive(client, label)) !== null || (await probeNodeAdmin(client, label)) !== null) return;
  if ((await client.mode()) === 'Durable') before = await client.readSettings();
});

describe('settings for the whole cluster', () => {
  it('sets, reads, refuses a local change, and releases', async (ctx) => {
    if (!before || before.setForCluster.includes(NAME)) return ctx.skip();
    const value = before.distributed.repairConcurrency;
    const { revision } = await client.readClusterSettings();
    try {
      const updated = await client.updateClusterSettings({ distributedRepairConcurrency: value });
      expect(updated.setForCluster).toContain(NAME);
      expect(updated.cluster!.revision).toBeGreaterThan(revision);

      const cluster = await client.readClusterSettings();
      expect(cluster.settings[NAME]).toBe(value);
      expect(cluster.updatedUtc).toBeInstanceOf(Date);
      expect(cluster.updatedBy).toBe(before.nodeId);
      expect(cluster.controllers.find((c) => c.nodeId === before!.nodeId)).toMatchObject({ state: 'Applied', error: null });

      const other = value === 1 ? 2 : 1;
      await expect(client.updateSettings({ distributedRepairConcurrency: other })).rejects.toMatchObject({
        errorType: 'Conflict',
        statusCode: 409,
      });
    } finally {
      const left = await client.releaseClusterSetting(NAME);
      expect(left!.settings).not.toHaveProperty(NAME);
    }
    expect(await client.releaseClusterSetting(NAME)).toBeNull();
    const after = await client.readSettings();
    expect(after.setForCluster).not.toContain(NAME);
    expect(after.distributed.repairConcurrency).toBe(value);
  }, 60000);
});
