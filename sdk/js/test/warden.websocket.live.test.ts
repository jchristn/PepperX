/**
 * End-to-end tests for the WebSocket client through PepperX.Warden's WebSocket data port (W11.5).
 *
 * `beforeAll` starts a Memory-mode PepperX node and a PepperX.Warden in front of it (see `warden-harness.ts`) on free
 * ports, once for the file. The suite skips when `dotnet` is not on PATH or `PEPPERX_WARDEN_TESTS=0`.
 */

import WebSocket from 'ws';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import {
  HashValue,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  WardenManagementClient,
  type ObjectNotification,
  type PepperXAuthOptions,
  type WardenCredentialSecret,
  type WardenUser,
  type WebSocketLike,
} from '../src/index.js';
import { startWardenStack, wardenSkipReason, type WardenStack } from './warden-harness.js';

const PASSWORD = 'Tenant-Password-1!';
const WS_IMPL = WebSocket as unknown as new (url: string, ...args: any[]) => WebSocketLike;
let stack: WardenStack;
let admin: WardenManagementClient;
let counter = 0;

/** A unique lowercase name. */
function unique(prefix: string): string {
  counter += 1;
  return `${prefix}-${Date.now().toString(36)}-${counter}`;
}

interface Principal {
  tenantId: string;
  user: WardenUser;
  email: string;
  secret: WardenCredentialSecret;
}

/** A tenant with a TenantAdmin user and a credential scoped to TenantAdmin. */
async function newPrincipal(): Promise<Principal> {
  const tenant = await admin.tenants.create({ name: unique('tenant') });
  const scope = admin.tenant(tenant.id);
  const email = `${unique('user')}@warden.test`;
  const user = await scope.users.create({ email, password: PASSWORD, firstName: 'Web', lastName: 'Socket' });
  await scope.userRoleAssignments.create({ userId: user.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
  const secret = await scope.credentials.create({ userId: user.id, name: 'websocket', authMode: 'hybrid' });
  await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
  return { tenantId: tenant.id, user, email, secret };
}

function sessionAuth(p: Principal): PepperXAuthOptions {
  return { email: p.email, password: PASSWORD, tenantId: p.tenantId, tokenBaseUrl: stack.restUrl };
}

function accessKeyAuth(p: Principal, secretKey = p.secret.secretKey): PepperXAuthOptions {
  return { accessKey: p.secret.credential.accessKey, secretKey, tenantId: p.tenantId };
}

async function connected(auth: PepperXAuthOptions | undefined, tokenInQuery = false): Promise<PepperXWebsocketClient> {
  const ws = new PepperXWebsocketClient(stack.websocketUrl, { WebSocketImpl: WS_IMPL, auth, tokenInQuery, timeoutMs: 20000 });
  await ws.connect();
  return ws;
}

/** Resolves with the notifications received until `ms` passes, or as soon as `until` matches one. */
function collect(ws: PepperXWebsocketClient, ms: number, until?: (n: ObjectNotification) => boolean): Promise<ObjectNotification[]> {
  return new Promise((resolve) => {
    const seen: ObjectNotification[] = [];
    let done = false;
    const finish = (): void => {
      if (done) return;
      done = true;
      off();
      clearTimeout(timer);
      resolve(seen);
    };
    const off = ws.onNotification((n) => {
      seen.push(n);
      if (until?.(n)) finish();
    });
    const timer = setTimeout(finish, ms);
  });
}

/**
 * Wait until Warden routes WebSocket upgrades to the node. Warden reports ready, and routes REST, a moment before the
 * WebSocket endpoint's own health check marks the node healthy; until then an upgrade is 502.
 */
async function waitForWebsocketRoute(p: Principal): Promise<void> {
  const deadline = Date.now() + 30000;
  for (;;) {
    try {
      await (await connected(accessKeyAuth(p))).close();
      return;
    } catch (e) {
      if (Date.now() > deadline || !/502/.test(String(e))) throw e;
      await new Promise((r) => setTimeout(r, 250));
    }
  }
}

describe.skipIf(wardenSkipReason !== null)('WebSocket client through Warden (live, self-started Warden)', { timeout: 60000 }, () => {
  beforeAll(async () => {
    stack = await startWardenStack();
    admin = new WardenManagementClient(stack.managementUrl, { apiKey: stack.apiKey });
    await waitForWebsocketRoute(await newPrincipal());
  }, 600000);

  afterAll(async () => {
    await stack?.stop();
  }, 60000);

  it('refuses an upgrade without credentials or with bad ones', async () => {
    const p = await newPrincipal();
    await expect(connected(undefined)).rejects.toThrow(/WebSocket connection failed/);
    await expect(connected(accessKeyAuth(p, 'secret_wrong'))).rejects.toThrow(/WebSocket connection failed/);
    await expect(connected({ token: 'wt1.not-a-token' }, true)).rejects.toThrow(/WebSocket connection failed/);
  });

  it('works with a session in headers, a session in the access_token query parameter, and an access key', async () => {
    const p = await newPrincipal();
    const container = unique('photos');
    const clients = [await connected(sessionAuth(p)), await connected(sessionAuth(p), true), await connected(accessKeyAuth(p))];
    try {
      const [headers, query, accessKey] = clients;
      expect(headers.authenticator?.mode).toBe('sessionToken');
      expect(accessKey.authenticator?.mode).toBe('accessKey');
      for (const ws of clients) expect(await ws.health()).toBe(true);

      const created = await headers.createContainer(container);
      expect(created.name).toBe(container);
      expect(created.id.startsWith('wct_')).toBe(true);
      await query.writeObject(container, 'cats/1.txt', new TextEncoder().encode('meow'), { contentType: 'text/plain' });
      expect(new TextDecoder().decode((await accessKey.readObject(container, 'cats/1.txt'))!)).toBe('meow');
      expect((await headers.readObjectMetadata(container, 'cats/1.txt'))?.contentType).toBe('text/plain');

      await accessKey.writeValue(container, 'user:1', new HashValue({ fields: { name: 'Ada', visits: '42' } }));
      expect((await query.executeCommandRequest(container, { key: 'user:1', command: 'HINCRBY', arguments: ['visits', 1] })).asInteger()).toBe(43);

      const memory = await headers.memoryStatistics().catch((e) => e);
      expect(memory).toBeInstanceOf(PepperXError);
      expect(memory.statusCode).toBe(403);
      expect(memory.errorType).toBe('Forbidden');

      const missing = await headers.readObject(unique('nothere'), 'k').catch((e) => e);
      if (missing !== null) {
        expect(missing).toBeInstanceOf(PepperXError);
        expect(missing.statusCode).toBe(404);
      }

      expect(await accessKey.deleteObject(container, 'cats/1.txt')).toBe(true);
      expect(await accessKey.deleteObject(container, 'user:1')).toBe(true);
      await headers.deleteContainer(container);
    } finally {
      for (const ws of clients) await ws.close();
    }
  });

  it('delivers events for the tenant own containers only, under their frontend names', async () => {
    const a = await newPrincipal();
    const b = await newPrincipal();
    const container = unique('shared');
    const restA = new PepperXClient(stack.restUrl, { auth: accessKeyAuth(a) });
    const restB = new PepperXClient(stack.restUrl, { auth: accessKeyAuth(b) });
    await restA.createContainer(container);
    await restB.createContainer(container);

    const subscriber = await connected(sessionAuth(a));
    try {
      // No containers: the containers tenant A can read when it subscribes.
      await subscriber.subscribe({ eventTypes: ['Written'] });
      const events = collect(subscriber, 4000, (n) => n.event.key === 'from-a.txt');
      await restB.writeObject(container, 'from-b.txt', 'b', { contentType: 'text/plain' });
      await restA.writeObject(container, 'from-a.txt', 'a', { contentType: 'text/plain' });
      const seen = await events;
      expect(seen.map((n) => n.event.key)).toEqual(['from-a.txt']);
      expect(seen[0].event.containerName).toBe(container);

      // Naming the container: still tenant A's.
      await subscriber.unsubscribe();
      await subscriber.subscribe({ containers: [container], eventTypes: ['Deleted'] });
      const deletes = collect(subscriber, 4000, (n) => n.event.key === 'from-a.txt');
      await restB.deleteObject(container, 'from-b.txt');
      await restA.deleteObject(container, 'from-a.txt');
      expect((await deletes).map((n) => `${n.event.containerName}/${n.event.key}`)).toEqual([`${container}/from-a.txt`]);

      const missing = await subscriber.subscribe({ containers: [unique('nothere')] }).catch((e) => e);
      expect(missing).toBeInstanceOf(PepperXError);
      expect(missing.statusCode).toBe(404);
    } finally {
      await subscriber.close();
      await restA.deleteContainer(container);
      await restB.deleteContainer(container);
    }
  });
});
