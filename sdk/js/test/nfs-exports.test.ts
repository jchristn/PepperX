/**
 * Unit tests for NFS export management: `sdk/fixtures/files/nfs-exports.json` over a fake `fetch`. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  NFS_MAX_ID,
  NotADirectoryError,
  PepperXClient,
  PepperXError,
  nfsExportQueryToWire,
  nfsExportRequestToWire,
  nfsExportToRequest,
  toNfsExport,
} from '../src/index.js';
import type { NfsExport, NfsExportQuery, NfsExportRequest } from '../src/index.js';

interface Call {
  Rest: { Method: string; Path: string };
  Request?: Record<string, unknown>;
  Response?: Record<string, any>;
  StatusCode?: number;
  Id?: string;
}

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/files/nfs-exports.json', import.meta.url), 'utf-8')) as {
  Create: Call;
  Enumerate: Call;
  Page: Record<string, any>;
  Read: Call;
  Update: Call;
  Delete: Call;
  Errors: { Exception: string; Body: Record<string, any> }[];
};

interface Captured {
  method: string;
  path: string;
  body: any;
}

function restClient(captured: Captured[], respond: (index: number) => Response): PepperXClient {
  const fetch = (async (input: string, init?: RequestInit) => {
    const url = new URL(input);
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : null;
    captured.push({ method: init?.method ?? 'GET', path: url.pathname + url.search, body });
    return respond(captured.length - 1);
  }) as unknown as typeof globalThis.fetch;
  return new PepperXClient('http://test', { fetch });
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

const empty = (status: number) => new Response(null, { status });

const line = (call: Call) => `${call.Rest.Method} ${call.Rest.Path}`;

const createRequest = (): NfsExportRequest => ({
  name: 'shop',
  containerName: 'shop',
  clientNetworks: ['10.0.4.0/24', 'fd00:4::/64'],
});

function expected(wire: Record<string, any>): NfsExport {
  return {
    id: wire.Id,
    name: wire.Name,
    containerName: wire.ContainerName,
    containerId: wire.ContainerId,
    path: wire.Path,
    objectId: wire.ObjectId,
    clientNetworks: wire.ClientNetworks,
    readOnly: wire.ReadOnly,
    squash: wire.Squash,
    anonymousUid: wire.AnonymousUid,
    anonymousGid: wire.AnonymousGid,
    requireTls: wire.RequireTls,
    lastClientAddress: wire.LastClientAddress,
    lastClientUtc: wire.LastClientUtc ? new Date(wire.LastClientUtc) : null,
    createdUtc: new Date(wire.CreatedUtc),
    lastUpdateUtc: new Date(wire.LastUpdateUtc),
    warnings: wire.Warnings ?? null,
  };
}

async function failure(promise: Promise<unknown>): Promise<any> {
  return promise.then(
    () => null,
    (e: unknown) => e,
  );
}

describe('NFS exports', () => {
  it('createNfsExport sends every field of the request and maps the export with its warnings', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.Create.Response, FIXTURE.Create.StatusCode));
    const created = await client.createNfsExport(createRequest());
    expect(`${captured[0].method} ${captured[0].path}`).toBe(line(FIXTURE.Create));
    expect(captured[0].body).toEqual(FIXTURE.Create.Request);
    expect(created).toEqual(expected(FIXTURE.Create.Response!));
    expect(created.warnings![0]).toContain('Nfs.Enabled');
  });

  it('fills the documented defaults and refuses an ID outside 0 to 4294967294', () => {
    const wire = nfsExportRequestToWire({ name: 'a', containerName: 'c', clientNetworks: ['10.0.0.1'] });
    expect(wire).toEqual({
      Name: 'a',
      ContainerName: 'c',
      Path: '',
      ClientNetworks: ['10.0.0.1'],
      ReadOnly: false,
      Squash: 'Root',
      AnonymousUid: 65534,
      AnonymousGid: 65534,
      RequireTls: false,
    });
    expect(nfsExportRequestToWire({ ...createRequest(), anonymousUid: 0, anonymousGid: NFS_MAX_ID })).toMatchObject({
      AnonymousUid: 0,
      AnonymousGid: 4294967294,
    });
    expect(() => nfsExportRequestToWire({ ...createRequest(), anonymousUid: -1 })).toThrow(RangeError);
    expect(() => nfsExportRequestToWire({ ...createRequest(), anonymousGid: NFS_MAX_ID + 1 })).toThrow(RangeError);
    expect(() => nfsExportRequestToWire({ ...createRequest(), anonymousUid: 1.5 })).toThrow(RangeError);
  });

  it('maps a sparse export with defaults', () => {
    expect(toNfsExport({ Id: 'nfx_x' })).toEqual({
      id: 'nfx_x',
      name: '',
      containerName: '',
      containerId: '',
      path: '',
      objectId: 0,
      clientNetworks: [],
      readOnly: false,
      squash: 'Root',
      anonymousUid: 65534,
      anonymousGid: 65534,
      requireTls: false,
      lastClientAddress: null,
      lastClientUtc: null,
      createdUtc: new Date(0),
      lastUpdateUtc: new Date(0),
      warnings: null,
    });
  });

  it('enumerateNfsExports sends its query and maps every field of the page', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.Page));
    const query: NfsExportQuery = { maxResults: 25, containerName: 'shop', prefix: 'shop' };
    const page = await client.enumerateNfsExports(query);
    expect(`${captured[0].method} ${captured[0].path}`).toBe(line(FIXTURE.Enumerate));
    expect(captured[0].body).toEqual(FIXTURE.Enumerate.Request);
    expect(page.totalRecords).toBe(2);
    expect(page.endOfResults).toBe(true);
    expect(page.objects).toEqual((FIXTURE.Page.Objects as Record<string, any>[]).map(expected));

    await client.enumerateNfsExports();
    expect(captured[1].body).toEqual({ MaxResults: 100, Skip: 0 });
    expect(nfsExportQueryToWire({ maxResults: 5000, continuationToken: 't' })).toEqual({
      MaxResults: 1000,
      Skip: 0,
      ContinuationToken: 't',
    });
  });

  it('allNfsExports follows tokens and keeps the query', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (index) =>
      json({
        MaxResults: 1,
        EndOfResults: index === 2,
        ContinuationToken: index < 2 ? `t${index}` : null,
        Objects: [{ Id: `nfx_${index}`, Name: `e${index}`, Squash: 'All' }],
      }),
    );
    const query: NfsExportQuery = { maxResults: 1, containerName: 'shop' };
    const ids: string[] = [];
    for await (const entry of client.allNfsExports(query)) ids.push(entry.id);
    expect(ids).toEqual(['nfx_0', 'nfx_1', 'nfx_2']);
    expect(captured.map((c) => `${c.body.ContainerName}:${c.body.ContinuationToken ?? ''}`)).toEqual([
      'shop:',
      'shop:t0',
      'shop:t1',
    ]);
    expect(query).toEqual({ maxResults: 1, containerName: 'shop' });
  });

  it('readNfsExport escapes the ID, maps the export, and resolves null on 404', async () => {
    const wire = FIXTURE.Page.Objects[1] as Record<string, any>;
    const captured: Captured[] = [];
    const client = restClient(captured, (index) => (index < 2 ? json(wire) : json(FIXTURE.Errors[1].Body, 404)));
    expect(await client.readNfsExport(wire.Id)).toEqual(expected(wire));
    expect(`${captured[0].method} ${captured[0].path}`).toBe(line(FIXTURE.Read));
    expect(captured[0].body).toBeNull();
    await client.readNfsExport('a b/c');
    expect(captured[1].path).toBe('/v1.0/admin/nfs/exports/a%20b%2Fc');
    expect(await client.readNfsExport('nfx_gone')).toBeNull();
    await expect(client.readNfsExport('')).rejects.toThrow(TypeError);
  });

  it('updateNfsExport sends the full replacement and maps the warnings; nfsExportToRequest copies every writable field', async () => {
    const current = toNfsExport(FIXTURE.Create.Response!);
    const request = nfsExportToRequest(current);
    expect(nfsExportRequestToWire(request)).toEqual(FIXTURE.Create.Request);
    request.clientNetworks.push('x');
    expect(current.clientNetworks).toHaveLength(2);

    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.Update.Response));
    const updated = await client.updateNfsExport(FIXTURE.Update.Id!, {
      ...nfsExportToRequest(current),
      clientNetworks: ['0.0.0.0/0'],
      squash: 'None',
      anonymousUid: 0,
      anonymousGid: NFS_MAX_ID,
    });
    expect(`${captured[0].method} ${captured[0].path}`).toBe(line(FIXTURE.Update));
    expect(captured[0].body).toEqual(FIXTURE.Update.Request);
    expect(updated).toEqual(expected(FIXTURE.Update.Response!));
    expect(updated.warnings).toHaveLength(2);
  });

  it('deleteNfsExport resolves true on 204 and false on 404, and throws for another refusal', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (index) =>
      index === 0 ? empty(204) : index === 1 ? json(FIXTURE.Errors[1].Body, 404) : json(FIXTURE.Errors[2].Body, 409),
    );
    expect(await client.deleteNfsExport('nfx_mz9k2a1b_T4qLw8ZpX2c')).toBe(true);
    expect(`${captured[0].method} ${captured[0].path}`).toBe(line(FIXTURE.Delete));
    expect(await client.deleteNfsExport('nfx_mz9k2a1b_T4qLw8ZpX2c')).toBe(false);
    const thrown = await failure(client.deleteNfsExport('nfx_x'));
    expect(thrown).toBeInstanceOf(PepperXError);
    expect(thrown.statusCode).toBe(409);
  });

  it('BadRequest (with Context.Field), NotFound, Conflict, and NotADirectory throw as classified', async () => {
    for (const error of FIXTURE.Errors) {
      const client = restClient([], () => json(error.Body, error.Body.StatusCode));
      const thrown = await failure(client.createNfsExport(createRequest()));
      expect(thrown, error.Exception).toBeInstanceOf(PepperXError);
      expect(thrown.errorType).toBe(error.Exception);
      expect(thrown.statusCode).toBe(error.Body.StatusCode);
      expect(thrown.message).toBe(error.Body.Message);
      if (error.Exception === 'NotADirectory') expect(thrown).toBeInstanceOf(NotADirectoryError);
      if (error.Exception === 'BadRequest') expect(JSON.parse(thrown.body as string).Context.Field).toBe('ClientNetworks');
    }
  });
});
