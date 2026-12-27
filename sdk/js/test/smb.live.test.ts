/**
 * Live tests for SMB shares and accounts against `PEPPERX_URL` and `PEPPERX_WS_URL`: create, read, list, change, set
 * and generate a password, refuse, and delete, over REST and WebSockets. They need a bare node that serves node
 * administration; SMB itself may be off.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import { PepperXError } from '../src/index.js';
import type { ServerSettings, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;
const client = liveClient({ timeoutMs: 30000 });
const newName = (): string => 'js' + Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
let settings: ServerSettings | null = null;
const containers: string[] = [];

beforeAll(async () => {
  const label = 'smb.live.test.ts';
  if ((await probeLive(client, label)) === null && (await probeNodeAdmin(client, label)) === null) {
    settings = await client.readSettings();
  }
});

afterAll(async () => {
  for (const container of containers) await client.deleteContainer(container, true).catch(() => undefined);
});

async function newContainer(): Promise<string> {
  const name = newName();
  await client.createContainer(name);
  containers.push(name);
  return name;
}

describe('SMB shares and accounts', () => {
  it('shows the Smb block and the SMB protocol', (ctx) => {
    if (!settings) return ctx.skip();
    const smb = settings.protocols.find((p) => p.name === 'SMB');
    expect(smb).toMatchObject({ scheme: 'smb', enabled: settings.smb.enabled, port: settings.smb.port });
    expect(settings.smb.minAccountPasswordLength).toBeGreaterThanOrEqual(8);
  });

  it('creates, changes, and deletes an account and a share over REST', async (ctx) => {
    if (!settings) return ctx.skip();
    const container = await newContainer();
    const account = newName();
    const password = 'p'.repeat(Math.max(12, settings.smb.minAccountPasswordLength));
    try {
      const created = await client.createSmbAccount({ name: account, uid: 1000, gid: 1001, groups: [2000], password });
      expect(created).toMatchObject({ name: account, hasPassword: true, source: 'Api', groups: [2000] });
      expect(await client.readSmbAccount(account.toUpperCase())).toMatchObject({ gid: 1001 });
      expect(await client.updateSmbAccount(account, { uid: 1002, gid: 1003 })).toMatchObject({ uid: 1002, hasPassword: true });
      expect((await client.setSmbAccountPassword(account, password + 'x')).password).toBeNull();
      expect((await client.generateSmbAccountPassword(account)).password).toBeTruthy();
      await expect(client.setSmbAccountPassword(account, 'short')).rejects.toMatchObject({ statusCode: 400 });
      const names: string[] = [];
      for await (const item of client.allSmbAccounts({ prefix: account, source: 'Api' })) names.push(item.name);
      expect(names).toEqual([account]);

      const share = await client.createSmbShare({ name: container, containerName: container, clientNetworks: ['127.0.0.0/8'], accounts: [account] });
      expect(share.id).toMatch(/^shr_/);
      expect(share).toMatchObject({ containerName: container, encryption: 'Preferred', guestAccess: 'ReadWrite' });
      expect(await client.readSmbShare(share.id)).toMatchObject({ accounts: [account] });
      const changed = await client.updateSmbShare(share.id, {
        name: container,
        containerName: container,
        clientNetworks: ['127.0.0.0/8'],
        readOnly: true,
        guestAccess: 'ReadOnly',
      });
      expect(changed).toMatchObject({ readOnly: true, accounts: null });
      if (!settings.smb.allowGuest) expect(changed.warnings?.length).toBeGreaterThan(0);
      expect((await client.enumerateSmbShares({ container })).objects).toHaveLength(1);
      await expect(
        client.createSmbShare({ name: container.toUpperCase(), containerName: container, clientNetworks: ['127.0.0.0/8'] }),
      ).rejects.toMatchObject({ statusCode: 409 });

      expect(await client.deleteSmbShare(share.id)).toBe(true);
      expect(await client.deleteSmbShare(share.id)).toBe(false);
      expect(await client.readSmbShare(share.id)).toBeNull();
      expect(await client.deleteSmbAccount(account)).toBe(true);
      expect(await client.deleteSmbAccount(account)).toBe(false);
      expect(await client.readSmbAccount(account)).toBeNull();
    } finally {
      await client.deleteSmbAccount(account).catch(() => undefined);
    }
  });

  it('does the same over WebSockets', async (ctx) => {
    if (!settings) return ctx.skip();
    const container = await newContainer();
    const account = newName();
    const ws = liveWs({ WebSocketImpl: WS_IMPL });
    await ws.connect();
    try {
      expect(await ws.createSmbAccount({ name: account })).toMatchObject({ hasPassword: false, uid: 65534 });
      expect((await ws.generateSmbAccountPassword(account)).password).toBeTruthy();
      expect(await ws.readSmbAccount(account)).toMatchObject({ hasPassword: true });
      expect((await ws.updateSmbAccount(account, { groups: [5, 6] })).groups).toEqual([5, 6]);
      expect((await ws.setSmbAccountPassword(account, 'correct horse battery staple')).password).toBeNull();
      expect((await ws.enumerateSmbAccounts({ prefix: account })).totalRecords).toBe(1);

      const share = await ws.createSmbShare({ containerName: container, clientNetworks: ['10.0.0.0/8'] });
      expect(share.name).toBe(container);
      const changed = await ws.updateSmbShare(share.id, { containerName: container, clientNetworks: ['10.0.0.0/8'], writeThroughAlways: true });
      expect(changed.writeThroughAlways).toBe(true);
      expect(await ws.readSmbShare(share.id)).toMatchObject({ id: share.id });
      const ids: string[] = [];
      for await (const item of ws.allSmbShares({ container, maxResults: 1 })) ids.push(item.id);
      expect(ids).toEqual([share.id]);
      const missing = await ws
        .createSmbShare({ name: container + 'x', containerName: container, path: 'no/such/folder', clientNetworks: ['10.0.0.0/8'] })
        .catch((e) => e);
      expect(missing).toBeInstanceOf(PepperXError);
      expect(missing.statusCode).toBe(404);
      expect(await ws.deleteSmbShare(share.id)).toBe(true);
      expect(await ws.deleteSmbShare(share.id)).toBe(false);
      expect(await ws.readSmbShare(share.id)).toBeNull();
      expect(await ws.deleteSmbAccount(account)).toBe(true);
      expect(await ws.readSmbAccount(account)).toBeNull();
    } finally {
      await ws.close();
      await client.deleteSmbAccount(account).catch(() => undefined);
    }
  });
});
