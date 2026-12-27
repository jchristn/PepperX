/**
 * Unit tests for storage administration: every method of `sdk/fixtures/storage/storage.json` over a fake `fetch` and a
 * scripted WebSocket, the two error types, waiting for a job, and the all-pages helpers. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  PepperXClient,
  PepperXError,
  PepperXStorageClient,
  PepperXWebsocketClient,
  PolicyUnsatisfiableError,
  StorageUnavailableError,
  containerProtectionRequestToWire,
  createPepperXError,
  protectionPolicyRequestToWire,
  storageQueryToWire,
} from '../src/index.js';
import type { StorageVolumeQuery, WebSocketLike } from '../src/index.js';
import { settingsUpdateToWire, toContainer, toObjectEvent, toServerSettings } from '../src/mappers.js';

interface Call {
  Name: string;
  Id?: string;
  Container?: string;
  Type?: string;
  Request?: Record<string, any>;
  Query?: Record<string, any>;
  Rest: { Method: string; Path: string };
  Websocket: { Operation: string; Body?: Record<string, any> };
  Status: number;
  Returns?: string;
  Page?: boolean;
  Array?: boolean;
  MissingIsNull?: boolean;
  MissingIsFalse?: boolean;
}

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/storage/storage.json', import.meta.url), 'utf-8')) as {
  Calls: Call[];
  Records: Record<string, Record<string, any>>;
  PolicyUnsatisfiable: Record<string, any>;
};
const CALLS = FIXTURE.Calls;
const JOB = FIXTURE.Records.StorageJob;
const NOT_FOUND = { Error: 'NotFound', Message: 'No such thing.', StatusCode: 404 };

const camel = (name: string): string => name[0].toLowerCase() + name.slice(1);

function argumentsOf(call: Call): unknown[] {
  const args: unknown[] = [];
  if (call.Container) args.push(call.Container);
  if (call.Id) args.push(call.Id);
  if (call.Type) args.push(Object.fromEntries(Object.entries((call.Request ?? call.Query)!).map(([name, value]) => [camel(name), value])));
  else if (call.Request) args.push(call.Request.TolerancePercent);
  if (call.Rest.Path.includes('confirmDataLoss')) args.push({ confirmDataLoss: true });
  return args;
}

function invoke(client: PepperXStorageClient, call: Call): Promise<any> {
  return (client as any)[camel(call.Name)](...argumentsOf(call));
}

function answerOf(call: Call): Record<string, any> | Record<string, any>[] | null {
  if (!call.Returns) return null;
  const record = FIXTURE.Records[call.Returns];
  if (call.Array) return [record];
  return call.Page ? { Success: true, MaxResults: 25, EndOfResults: true, TotalRecords: 1, Objects: [record] } : record;
}

/** Every field of the wire record is on the model, under its camelCase name. */
function checkRecord(value: Record<string, any>, record: Record<string, any>): void {
  expect(Object.keys(value).sort()).toEqual(Object.keys(record).map(camel).sort());
  for (const [name, expected] of Object.entries(record)) {
    const actual = value[camel(name)];
    if (actual instanceof Date) expect(actual).toEqual(new Date(expected));
    else if (Array.isArray(expected) && expected.length > 0 && typeof expected[0] === 'object') {
      expect(actual, name).toHaveLength(expected.length);
      expected.forEach((item, index) => checkRecord(actual[index], item));
    }
    else if (expected && typeof expected === 'object' && !Array.isArray(expected) && !name.endsWith('Context') && name !== 'StorageSettings' && name !== 'Payload') {
      checkRecord(actual, expected);
    } else expect(actual, name).toEqual(expected);
  }
}

function checkResult(call: Call, result: any): void {
  if (!call.Returns) expect(result).toBe(true);
  else if (call.Array) {
    expect(result).toHaveLength(1);
    checkRecord(result[0], FIXTURE.Records[call.Returns]);
  } else checkRecord(call.Page ? result.objects[0] : result, FIXTURE.Records[call.Returns]);
}

interface Captured {
  method: string;
  path: string;
  body: any;
}

function restClient(captured: Captured[], respond: (request: Captured) => Response): PepperXClient {
  const fetch = (async (input: string, init?: RequestInit) => {
    const url = new URL(input);
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : null;
    const request = { method: init?.method ?? 'GET', path: url.pathname + url.search, body };
    captured.push(request);
    return respond(request);
  }) as unknown as typeof globalThis.fetch;
  return new PepperXClient('http://test', { fetch });
}

const json = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

/** A connected WebSocket client whose requests are answered in process. */
async function websocketClient(sent: any[], respond: (request: any) => Record<string, any>): Promise<PepperXWebsocketClient> {
  class FakeSocket implements WebSocketLike {
    private readonly listeners = new Map<string, (event: any) => void>();
    constructor() {
      queueMicrotask(() => this.listeners.get('open')?.({}));
    }
    addEventListener(type: string, listener: (event: any) => void): void {
      this.listeners.set(type, listener);
    }
    send(data: string): void {
      const request = JSON.parse(data);
      sent.push(request);
      const reply = { Type: 'Response', RequestId: request.RequestId, ...respond(request) };
      queueMicrotask(() => this.listeners.get('message')?.({ data: JSON.stringify(reply) }));
    }
    close(): void {
      this.listeners.get('close')?.({});
    }
  }
  const client = new PepperXWebsocketClient('ws://test/', { WebSocketImpl: FakeSocket });
  await client.connect();
  return client;
}

const failed = (error: Record<string, any>) => ({ Success: false, StatusCode: error.StatusCode, Error: error });

describe('storage calls', () => {
  it.each(CALLS.map((call) => [call.Name, call] as const))('%s over REST', async (_name, call) => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(answerOf(call), call.Status));
    checkResult(call, await invoke(client, call));
    expect(captured[0]).toMatchObject({ method: call.Rest.Method, path: call.Rest.Path });
    if (call.Request) expect(captured[0].body).toMatchObject(call.Request);
    else expect(captured[0].body).toBeNull();
  });

  it.each(CALLS.map((call) => [call.Name, call] as const))('%s over WebSockets', async (_name, call) => {
    const sent: any[] = [];
    const result = answerOf(call) ?? { Deleted: true };
    const client = await websocketClient(sent, () => ({ Success: true, StatusCode: call.Status, Result: result }));
    checkResult(call, await invoke(client, call));
    expect([sent[0].Operation, sent[0].Key, sent[0].Container]).toEqual([call.Websocket.Operation, call.Id, call.Container]);
    const body = call.Websocket.Body ?? call.Request;
    if (body) expect(sent[0].Body).toMatchObject(body);
    else expect(sent[0].Body).toBeUndefined();
  });

  it.each(CALLS.map((call) => [call.Name, call] as const))('%s of something missing', async (_name, call) => {
    const clients = [restClient([], () => json(NOT_FOUND, 404)), await websocketClient([], () => failed(NOT_FOUND))];
    for (const client of clients) {
      if (call.MissingIsNull) expect(await invoke(client, call)).toBeNull();
      else if (call.MissingIsFalse) expect(await invoke(client, call)).toBe(false);
      else await expect(invoke(client, call)).rejects.toMatchObject({ statusCode: 404, errorType: 'NotFound' });
    }
  });

  it('leaves out what is not set and refuses an empty identifier', async () => {
    expect(protectionPolicyRequestToWire({ copies: 2 })).toEqual({ Copies: 2 });
    expect(containerProtectionRequestToWire({})).toEqual({ PolicyId: null, Volatile: false, Reprotect: false });
    expect(storageQueryToWire()).not.toHaveProperty('State');
    await expect(restClient([], () => json({})).readStorageNode('')).rejects.toThrow(TypeError);
  });

  it('sends and maps the protection of a container', async () => {
    const captured: Captured[] = [];
    const sent: any[] = [];
    const wire = { Name: 'c', ProtectionPolicyId: 'pol_x', Volatile: true };
    const options = { protectionPolicyId: 'pol_x', volatile: true };
    const clients = [
      restClient(captured, () => json(wire, 201)),
      await websocketClient(sent, () => ({ Success: true, StatusCode: 201, Result: wire })),
    ];
    for (const client of clients) expect(await client.createContainer('c', undefined, options)).toMatchObject(options);
    expect(captured[0].body).toEqual(wire);
    expect(sent[0].Body).toEqual(wire);
    expect(toContainer({ Name: 'c' })).toMatchObject({ protectionPolicyId: null, volatile: false });
  });
});

describe('storage errors', () => {
  it('carries the numbers of PolicyUnsatisfiable', async () => {
    const body = FIXTURE.PolicyUnsatisfiable;
    for (const client of [restClient([], () => json(body, 409)), await websocketClient([], () => failed(body))]) {
      const error = await client.drainStorageNode('stn_x').catch((e) => e);
      expect(error).toBeInstanceOf(PolicyUnsatisfiableError);
      expect(error).toMatchObject({ policyName: 'archive', failureDomainLevel: 'Host', requiredDomains: 6, availableDomains: 5 });
    }
    expect(createPepperXError('PolicyUnsatisfiable', 409, 'x', 'not json')).toMatchObject({ requiredDomains: null });
  });

  it('maps StorageUnavailable from its code only', () => {
    expect(createPepperXError('StorageUnavailable', 503, 'x')).toBeInstanceOf(StorageUnavailableError);
    for (const code of [null, 'BackendUnavailable']) {
      const error = createPepperXError(code, 503, 'x');
      expect(error).not.toBeInstanceOf(StorageUnavailableError);
      expect(error.errorType).toBe('InternalError');
    }
  });
});

describe('waiting and paging', () => {
  const jobs = (...states: string[]) =>
    restClient([], () => json({ ...JOB, State: states.length > 1 ? states.shift() : states[0] }));

  it.each(['Completed', 'Failed', 'Cancelled'])('waits until a job is %s', async (end) => {
    const seen: string[] = [];
    const job = await jobs('Queued', 'Running', end).waitForStorageJob(JOB.Id, {
      pollIntervalMs: 1,
      onProgress: (j) => seen.push(j.state),
    });
    expect(job.state).toBe(end);
    expect(seen).toEqual(['Queued', 'Running', end]);
  });

  it('times out with a TimeoutError and rejects for a missing job', async () => {
    const client = jobs('Running');
    await expect(client.waitForStorageJob(JOB.Id, { timeoutMs: 20, pollIntervalMs: 5 })).rejects.toMatchObject({
      name: 'TimeoutError',
    });
    await expect(client.waitForStorageJob(JOB.Id, { pollIntervalMs: 0 })).rejects.toThrow(RangeError);
    await expect(restClient([], () => json(NOT_FOUND, 404)).waitForStorageJob(JOB.Id)).rejects.toBeInstanceOf(PepperXError);
  });

  it.each([true, false])('follows every page (with tokens: %s)', async (tokens) => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => {
      const n = captured.length;
      return json({
        EndOfResults: n === 3,
        ContinuationToken: tokens && n < 3 ? `t${n}` : null,
        Objects: [{ Id: `vol_${n}a` }, { Id: `vol_${n}b` }],
      });
    });
    const query: StorageVolumeQuery = { maxResults: 2, skip: 1, fullestFirst: !tokens };
    const ids: string[] = [];
    for await (const volume of client.allStorageVolumes(query)) ids.push(volume.id);
    expect(ids).toEqual(['vol_1a', 'vol_1b', 'vol_2a', 'vol_2b', 'vol_3a', 'vol_3b']);
    expect(captured.map((c) => [c.body.Skip, c.body.ContinuationToken])).toEqual(
      tokens ? [[1, undefined], [0, 't1'], [0, 't2']] : [[1, undefined], [3, undefined], [5, undefined]],
    );
    expect(query).toEqual({ maxResults: 2, skip: 1, fullestFirst: !tokens });
  });
});

describe('distributed storage settings', () => {
  it('reads the Distributed block and sends only the fields that are set', () => {
    const settings = toServerSettings({ Distributed: { Seeds: ['storage-1'], ClusterKeySet: true, RepairConcurrency: 9 } });
    expect(settings.distributed).toMatchObject({ seeds: ['storage-1'], clusterKeySet: true, repairConcurrency: 9, inProcessVolumes: [] });
    expect(settingsUpdateToWire({ distributedRepairConcurrency: 8, distributedScrubIntervalHours: 24 })).toEqual({
      DistributedRepairConcurrency: 8,
      DistributedScrubIntervalHours: 24,
    });
  });
});

describe('Renamed events (events-renamed.json)', () => {
  const EVENTS = JSON.parse(readFileSync(new URL('../../fixtures/objects/events-renamed.json', import.meta.url), 'utf-8')) as {
    Events: Array<{
      Name: string;
      Event: Record<string, any>;
      ExpectedKeyHex: string;
      ExpectedPreviousKey: string | null;
      ExpectedPreviousKeyHex: string | null;
    }>;
  };
  const hex = (bytes: Uint8Array | null): string | null => (bytes == null ? null : Buffer.from(bytes).toString('hex'));

  it.each(EVENTS.Events.map((item) => [item.Name, item] as const))('%s', (_name, item) => {
    const event = toObjectEvent(item.Event);
    expect(event.eventType).toBe(item.Event.EventType);
    expect(hex(event.keyBytes)).toBe(item.ExpectedKeyHex);
    expect(event.objectId).toBe(item.Event.ObjectId ?? null);
    expect(event.previousKey).toBe(item.ExpectedPreviousKey);
    expect(hex(event.previousKeyBytes)).toBe(item.ExpectedPreviousKeyHex);
  });
});
