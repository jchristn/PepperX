/**
 * Unit tests for settings for the whole cluster, over the exchanges of `sdk/fixtures/settings/cluster-settings.json`
 * and a fake `fetch`. No controller is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { NotSupportedInModeError, PepperXClient, PepperXError } from '../src/index.js';
import type { ClusterSettings } from '../src/index.js';

interface Exchange {
  Method: string;
  Path: string;
  Name: string;
  Body?: Record<string, unknown>;
  StatusCode: number;
  Response: Record<string, any>;
}

const FIXTURE = JSON.parse(
  readFileSync(new URL('../../fixtures/settings/cluster-settings.json', import.meta.url), 'utf-8'),
) as Record<string, Exchange>;

interface Captured {
  method: string;
  path: string;
  body: unknown;
}

/** A client that gets the answer of one exchange, and what it sent. */
function clientFor(exchange: Pick<Exchange, 'StatusCode' | 'Response'>): { client: PepperXClient; sent: Captured[] } {
  const sent: Captured[] = [];
  const fetch = (async (input: string, init?: RequestInit) => {
    const url = new URL(input);
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    sent.push({ method: init?.method ?? 'GET', path: url.pathname + url.search, body });
    return new Response(JSON.stringify(exchange.Response), {
      status: exchange.StatusCode,
      headers: { 'content-type': 'application/json' },
    });
  }) as unknown as typeof globalThis.fetch;
  return { client: new PepperXClient('http://test', { fetch }), sent };
}

const requestOf = (exchange: Exchange): Captured => ({ method: exchange.Method, path: exchange.Path, body: exchange.Body });

function checkCluster(cluster: ClusterSettings | null): void {
  expect(cluster).toMatchObject({ revision: 7, updatedUtc: new Date('2026-12-19T10:15:00Z'), updatedBy: 'nod_1' });
  expect(cluster!.settings).toEqual(FIXTURE.Read.Response.Settings);
  expect(cluster!.controllers.map((c) => c.state)).toEqual(['Applied', 'Pending', 'Failed', 'Offline', 'Rehearsing']);
  expect(cluster!.controllers[0]).toEqual({
    nodeId: 'nod_1',
    hostname: 'controller-1',
    state: 'Applied',
    restartRequired: ['RequestHistory.RetentionDays'],
    error: null,
  });
  expect(cluster!.controllers[2].error).toBe('DistributedRepairConcurrency: 8 is out of range.');
  expect(cluster!.storageNodes).toEqual([
    { storageNodeId: 'stn_1', hostname: 'storage-1', state: 'Applied', error: null },
    { storageNodeId: 'stn_2', hostname: 'storage-2', state: 'Failed', error: 'It does not answer.' },
  ]);
}

describe('settings for the whole cluster (unit)', () => {
  it('updates with scope=cluster and only the fields that are set', async () => {
    const { client, sent } = clientFor(FIXTURE.Update);
    const settings = await client.updateClusterSettings({ logMinimumSeverity: 'Info', distributedRepairConcurrency: 8 });
    expect(sent).toEqual([requestOf(FIXTURE.Update)]);
    expect(settings.distributed.repairConcurrency).toBe(8);
    expect(settings.setForCluster).toEqual(Object.keys(FIXTURE.Read.Response.Settings));
    checkCluster(settings.cluster);
  });

  it('reads every field, and passes a new state through', async () => {
    const { client, sent } = clientFor(FIXTURE.Read);
    checkCluster(await client.readClusterSettings());
    expect(sent).toEqual([requestOf(FIXTURE.Read)]);
  });

  it('reads a cluster without settings, and a server without the fields', async () => {
    const cluster = await clientFor(FIXTURE.ReadNothingSet).client.readClusterSettings();
    expect(cluster).toMatchObject({ revision: 0, settings: {}, updatedUtc: null, updatedBy: null, storageNodes: [] });
    expect(cluster.controllers).toHaveLength(1);
    const settings = await clientFor({ StatusCode: 200, Response: { Mode: 'Durable' } }).client.readSettings();
    expect([settings.setForCluster, settings.cluster]).toEqual([[], null]);
  });

  it('releases by the name of the server or of the field', async () => {
    const { client, sent } = clientFor(FIXTURE.Release);
    const left = await client.releaseClusterSetting(FIXTURE.Release.Name);
    expect(left).toMatchObject({ revision: 8, settings: { LogMinimumSeverity: 'Info' } });
    await client.releaseClusterSetting('distributedRepairConcurrency');
    expect(sent).toEqual([requestOf(FIXTURE.Release), requestOf(FIXTURE.Release)]);
    await client.releaseClusterSetting('a/b?c');
    expect(sent[2].path).toBe('/v1.0/admin/settings/cluster/a%2Fb%3Fc');
    await expect(client.releaseClusterSetting('')).rejects.toThrow('name is required');
    expect(sent).toHaveLength(3);
  });

  it('gives null for a setting that is not set', async () => {
    const { client, sent } = clientFor(FIXTURE.ReleaseNotSet);
    expect(await client.releaseClusterSetting(FIXTURE.ReleaseNotSet.Name)).toBeNull();
    expect(sent).toEqual([requestOf(FIXTURE.ReleaseNotSet)]);
  });

  it('throws Conflict for a local change, and NotSupportedInMode in Memory mode', async () => {
    const { client, sent } = clientFor(FIXTURE.LocalConflict);
    const conflict = await client.updateSettings({ distributedRepairConcurrency: 9 }).catch((e: unknown) => e);
    expect(conflict).toBeInstanceOf(PepperXError);
    expect(conflict).toMatchObject({ errorType: 'Conflict', statusCode: 409 });
    expect((conflict as PepperXError).message).toContain('DistributedRepairConcurrency');
    expect(sent[0].path).toBe(FIXTURE.LocalConflict.Path);

    const memory = clientFor(FIXTURE.MemoryMode).client;
    await expect(memory.updateClusterSettings({})).rejects.toBeInstanceOf(NotSupportedInModeError);
    await expect(memory.readClusterSettings()).rejects.toBeInstanceOf(NotSupportedInModeError);
    await expect(memory.releaseClusterSetting('logMinimumSeverity')).rejects.toBeInstanceOf(NotSupportedInModeError);
  });
});
