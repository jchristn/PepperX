/**
 * Unit tests for the open files and locks of NFS and SMB clients: every call of `sdk/fixtures/files/file-holds.json`
 * over a fake `fetch`, a scripted WebSocket, and Warden's management client, the refusals, the wire forms, and the
 * all-pages helpers. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  PepperXClient,
  PepperXError,
  PepperXFileHoldClient,
  PepperXWebsocketClient,
  WardenError,
  WardenManagementClient,
  fileHoldQueryToWire,
  fileHoldReleaseRequestToWire,
} from '../src/index.js';
import type { FileHoldQuery, WebSocketLike } from '../src/index.js';

interface Call {
  Case: string;
  Name: string;
  Request: Record<string, any>;
  Rest: { Method: string; Path: string };
  Websocket: { Operation: string };
  Status: number;
  Answer: Record<string, any>;
}

interface WardenCall {
  Case: string;
  Method: 'list' | 'enumerate' | 'release';
  Request: Record<string, any>;
  Rest: { Method: string; Path: string; Query?: Record<string, string> };
  Status: number;
  Answer: Record<string, any>;
}

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/files/file-holds.json', import.meta.url), 'utf-8')) as {
  Calls: Call[];
  Refusals: { Case: string; Request: Record<string, any>; Status: number; Error: Record<string, any> }[];
  WardenCalls: WardenCall[];
};

const camel = (name: string): string => name[0].toLowerCase() + name.slice(1);

/** The SDK's form of an object of the fixture: camelCase names, values as they are. */
const camelKeys = (value: Record<string, any>): any =>
  Object.fromEntries(Object.entries(value).map(([name, field]) => [camel(name), field]));

/** Every field of the wire form is on the model, under its camelCase name; fields the wire leaves out are null. */
function check(value: any, wire: any, absent: null | undefined, name = ''): void {
  if (Array.isArray(wire)) {
    expect(value, name).toHaveLength(wire.length);
    wire.forEach((item, index) => check(value[index], item, absent, name));
  } else if (value instanceof Date) {
    expect(value, name).toEqual(new Date(wire));
  } else if (wire !== null && typeof wire === 'object') {
    const names = Object.keys(wire).map(camel);
    for (const field of Object.keys(value)) if (!names.includes(field)) expect(value[field], field).toBe(absent);
    for (const [field, expected] of Object.entries(wire)) check(value[camel(field)], expected, absent, field);
  } else {
    expect(value, name).toBe(wire);
  }
}

function checkResult(result: any, answer: Record<string, any>, absent: null | undefined): void {
  const objects = answer.Objects ?? answer.objects;
  if (!objects) return check(result, answer, absent);
  expect(result.totalRecords).toBe(53);
  check(result.objects, objects, absent);
}

interface Captured {
  method: string;
  url: URL;
  body: any;
}

function fake(captured: Captured[], respond: (request: Captured) => Response): typeof globalThis.fetch {
  return (async (input: string, init?: RequestInit) => {
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : null;
    const request = { method: init?.method ?? 'GET', url: new URL(String(input)), body };
    captured.push(request);
    return respond(request);
  }) as unknown as typeof globalThis.fetch;
}

const restClient = (captured: Captured[], respond: (request: Captured) => Response) =>
  new PepperXClient('http://test', { fetch: fake(captured, respond) });

const wardenHolds = (captured: Captured[], respond: (request: Captured) => Response) =>
  new WardenManagementClient('http://test', { apiKey: 'k', fetch: fake(captured, respond) }).tenant('ten_1').fileProtocols.holds;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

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

const invoke = (client: PepperXFileHoldClient, call: Call): Promise<any> => (client as any)[camel(call.Name)](camelKeys(call.Request));

describe('Open files and locks', () => {
  it.each(FIXTURE.Calls.map((call) => [call.Case, call] as const))('%s over REST', async (_name, call) => {
    const captured: Captured[] = [];
    checkResult(await invoke(restClient(captured, () => json(call.Answer, call.Status)), call), call.Answer, null);
    expect([captured[0].method, captured[0].url.pathname]).toEqual([call.Rest.Method, call.Rest.Path]);
    expect(captured[0].body).toEqual(call.Request);
  });

  it.each(FIXTURE.Calls.map((call) => [call.Case, call] as const))('%s over WebSockets', async (_name, call) => {
    const sent: any[] = [];
    const client = await websocketClient(sent, () => ({ Success: true, StatusCode: call.Status, Result: call.Answer }));
    checkResult(await invoke(client, call), call.Answer, null);
    expect(sent[0].Operation).toBe(call.Websocket.Operation);
    expect(sent[0].Key ?? null).toBeNull();
    expect(sent[0].Body).toEqual(call.Request);
    client.close();
  });

  it.each(FIXTURE.WardenCalls.map((call) => [call.Case, call] as const))('%s through Warden', async (_name, call) => {
    const captured: Captured[] = [];
    const holds = wardenHolds(captured, () => json(call.Answer, call.Status));
    const { containers, ...rest } = call.Request;
    const request = call.Method === 'list' ? { ...rest, container: containers[0] } : call.Request;
    checkResult(await (holds as any)[call.Method](request), call.Answer, undefined);
    expect([captured[0].method, captured[0].url.pathname]).toEqual([call.Rest.Method, call.Rest.Path]);
    if (call.Rest.Query) expect(Object.fromEntries(captured[0].url.searchParams)).toEqual(call.Rest.Query);
    else expect(captured[0].body).toEqual(call.Request);
  });

  it.each(FIXTURE.Refusals.map((refusal) => [refusal.Case, refusal] as const))('throws a refused release: %s', async (_name, refusal) => {
    const expected = { statusCode: refusal.Status, message: refusal.Error.Message };
    const request = camelKeys(refusal.Request);
    const rest = restClient([], () => json(refusal.Error, refusal.Status)).releaseFileHolds(request);
    await expect(rest).rejects.toMatchObject(expected);
    await expect(rest).rejects.toBeInstanceOf(PepperXError);
    const websocket = await websocketClient([], () => ({ Success: false, StatusCode: refusal.Status, Error: refusal.Error }));
    await expect(websocket.releaseFileHolds(request)).rejects.toMatchObject(expected);
    websocket.close();
    const body = { error: refusal.Error.Error, message: refusal.Error.Message };
    const warden = wardenHolds([], () => json(body, refusal.Status)).release(request);
    await expect(warden).rejects.toBeInstanceOf(WardenError);
    await expect(warden).rejects.toMatchObject({ statusCode: refusal.Status });
  });

  it('maps fields the server leaves out to null', async () => {
    const page = await restClient([], () => json(FIXTURE.Calls[0].Answer)).enumerateFileHolds();
    expect(page.objects[2]).toMatchObject({
      clientName: null, container: null, objectId: null, path: null, owner: null, lastSeenUtc: null, expiresUtc: null, ranges: [],
    });
    expect(page.objects[0].ranges[0]).toEqual({ offset: 0, length: 0, exclusive: true });
  });

  it('leaves out what is not set, but sends an empty container list', async () => {
    expect(fileHoldReleaseRequestToWire({ id: 'a' })).toEqual({ Id: 'a' });
    expect(fileHoldReleaseRequestToWire({ clientId: 'c', containers: [] })).toEqual({ ClientId: 'c', Containers: [] });
    expect(fileHoldQueryToWire()).not.toHaveProperty('Kind');
    const captured: Captured[] = [];
    await wardenHolds(captured, () => json({ released: 0 })).release({ clientId: 'c', containers: [] });
    expect(captured[0].body).toEqual({ clientId: 'c', containers: [] });
  });

  it('follows tokens through every page and keeps the query', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => {
      const n = captured.length;
      return json({ EndOfResults: n === 3, ContinuationToken: n < 3 ? `t${n}` : null, Objects: [{ Id: `h${n}` }] });
    });
    const query: FileHoldQuery = { maxResults: 1, kind: 'Lock' };
    const ids: string[] = [];
    for await (const hold of client.allFileHolds(query)) ids.push(hold.id);
    expect(ids).toEqual(['h1', 'h2', 'h3']);
    expect(captured.map((c) => [c.body.Kind, c.body.ContinuationToken ?? null])).toEqual([['Lock', null], ['Lock', 't1'], ['Lock', 't2']]);
    expect(query).toEqual({ maxResults: 1, kind: 'Lock' });

    const sent: Captured[] = [];
    const holds = wardenHolds(sent, () =>
      json({ endOfResults: sent.length === 2, continuationToken: sent.length === 1 ? 't1' : undefined, objects: [{ id: `w${sent.length}` }] }));
    const found: string[] = [];
    for await (const hold of holds.all({ clientId: 'c' })) found.push(hold.id);
    expect(found).toEqual(['w1', 'w2']);
    expect(sent.map((c) => c.body)).toEqual([{ clientId: 'c' }, { clientId: 'c', continuationToken: 't1' }]);
  });
});
