/**
 * Live test for NFS export management over REST. It runs against the node at `PEPPERX_URL` and skips when it is
 * unreachable, needs credentials, or is not a bare node serving node administration (see `live.ts`).
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { PepperXError, nfsExportToRequest } from '../src/index.js';
import { liveClient, probeLive, probeNodeAdmin } from './live.js';

const client = liveClient({ timeoutMs: 30000 });
const label = 'nfs-exports.live.test.ts';
const suffix = Math.random().toString(36).slice(2, 14).replace(/[^a-z0-9]/g, 'x');
const container = 'jsnfs' + suffix;
const name = 'jsnfs-' + suffix;
let available = false;
let leftover: string | null = null;

beforeAll(async () => {
  available = (await probeLive(client, label)) === null && (await probeNodeAdmin(client, label)) === null;
  if (available) await client.createContainer(container);
});

afterAll(async () => {
  if (!available) return;
  try {
    if (leftover) await client.deleteNfsExport(leftover);
    await client.deleteContainer(container, true);
  } catch {
    // Best effort.
  }
});

describe('NFS exports (live)', () => {
  it('creates, lists by container, reads, replaces, and deletes an export; an invalid CIDR is 400', async (ctx) => {
    if (!available) ctx.skip();
    const created = await client.createNfsExport({ name, containerName: container, clientNetworks: ['10.0.4.0/24'] });
    leftover = created.id;
    expect(created.id.startsWith('nfx_')).toBe(true);
    expect(created).toMatchObject({ name, containerName: container, path: '', objectId: 0, squash: 'Root', anonymousUid: 65534 });

    const read = await client.readNfsExport(created.id);
    expect(read?.clientNetworks).toEqual(['10.0.4.0/24']);

    const page = await client.enumerateNfsExports({ containerName: container });
    expect(page.objects.map((e) => e.id)).toEqual([created.id]);
    const byPrefix: string[] = [];
    for await (const entry of client.allNfsExports({ prefix: name, maxResults: 1 })) byPrefix.push(entry.id);
    expect(byPrefix).toEqual([created.id]);

    const updated = await client.updateNfsExport(created.id, {
      ...nfsExportToRequest(read!),
      readOnly: true,
      squash: 'All',
      clientNetworks: ['10.0.4.0/24', 'fd00:4::/64'],
    });
    expect(updated).toMatchObject({ readOnly: true, squash: 'All' });
    expect(updated.clientNetworks).toHaveLength(2);

    const refused = await client
      .createNfsExport({ name: name + '-bad', containerName: container, clientNetworks: ['10.0.4.0/33'] })
      .then(
        () => null,
        (e: unknown) => e,
      );
    expect(refused).toBeInstanceOf(PepperXError);
    expect((refused as PepperXError).statusCode).toBe(400);

    expect(await client.deleteNfsExport(created.id)).toBe(true);
    leftover = null;
    expect(await client.deleteNfsExport(created.id)).toBe(false);
    expect(await client.readNfsExport(created.id)).toBeNull();
  });
});
