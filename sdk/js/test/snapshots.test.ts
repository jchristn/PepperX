/**
 * Unit tests for snapshots and clones: every method of `sdk/fixtures/snapshots/snapshots.json` over a fake `fetch`, and
 * the five with a WebSocket operation over a scripted WebSocket; the object read, the error codes, and the statistics
 * section. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  CloneFailedError,
  CloneWaitTimeoutError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  cloneCreateToWire,
  createPepperXError,
  snapshotCreateToWire,
  snapshotQueryToString,
  snapshotRestoreToWire,
  snapshotRollbackToWire,
  snapshotScheduleToWire,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';
import { toObjectEvent, toStatistics } from '../src/mappers.js';

interface Call {
  Name: string;
  Id?: string;
  Container?: string;
  Snapshot?: string;
  Schedule?: string;
  Key?: string;
  VersionId?: string;
  Containers?: string[];
  Type?: string;
  Query?: boolean;
  Request?: Record<string, any>;
  Rest: { Method: string; Path: string };
  Websocket?: { Operation: string };
  Status: number;
  Returns?: string;
  Page?: boolean;
  MissingIsNull?: boolean;
  MissingIsFalse?: boolean;
}

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/snapshots/snapshots.json', import.meta.url), 'utf-8')) as {
  Calls: Call[];
  Records: Record<string, Record<string, any>>;
  ObjectRead: Record<string, any>;
  Errors: Record<string, any>[];
};
const CALLS = FIXTURE.Calls;
const WS_CALLS = CALLS.filter((call) => call.Websocket);
const NOT_FOUND = { Error: 'SnapshotNotFound', Message: 'No such snapshot.', StatusCode: 404 };

const camel = (name: string): string => name[0].toLowerCase() + name.slice(1);

function argumentsOf(call: Call): unknown[] {
  const args: unknown[] = [];
  if (call.Container) args.push(call.Container);
  if (call.Snapshot) args.push(call.Snapshot);
  if (call.Schedule) args.push(call.Schedule);
  if (call.Id) args.push(call.Id);
  if (call.Key) args.push(call.Key, call.VersionId);
  if (call.Type) args.push(Object.fromEntries(Object.entries(call.Request!).map(([name, value]) => [camel(name), value])));
  if (call.Containers) args.push(call.Containers);
  return args;
}

function invoke(client: PepperXClient | PepperXWebsocketClient, call: Call): Promise<any> {
  return (client as any)[camel(call.Name)](...argumentsOf(call));
}

function answerOf(call: Call): Record<string, any> | null {
  if (!call.Returns) return null;
  const record = FIXTURE.Records[call.Returns];
  return call.Page ? { Success: true, MaxResults: 25, EndOfResults: true, TotalRecords: 1, Objects: [record] } : record;
}

/** Every field of the wire record is on the model, under its camelCase name; `Tags` is a plain map. */
function checkRecord(value: Record<string, any>, record: Record<string, any>): void {
  expect(Object.keys(value).sort()).toEqual(Object.keys(record).map(camel).sort());
  for (const [name, expected] of Object.entries(record)) {
    const actual = value[camel(name)];
    if (actual instanceof Date) expect(actual, name).toEqual(new Date(expected));
    else if (Array.isArray(expected) && expected.length > 0 && typeof expected[0] === 'object') {
      expect(actual).toHaveLength(expected.length);
      expected.forEach((item, i) => checkRecord(actual[i], item));
    } else if (expected && typeof expected === 'object' && !Array.isArray(expected) && name !== 'Tags') {
      checkRecord(actual, expected);
    } else expect(actual, name).toEqual(expected);
  }
}

function checkResult(call: Call, result: any): void {
  if (!call.Returns) expect(result).toBe(true);
  else checkRecord(call.Page ? result.objects[0] : result, FIXTURE.Records[call.Returns]);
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

describe('snapshot calls', () => {
  it.each(CALLS.map((call) => [call.Name, call] as const))('%s over REST', async (_name, call) => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(answerOf(call), call.Status));
    checkResult(call, await invoke(client, call));
    expect(captured).toHaveLength(1);
    expect(captured[0]).toMatchObject({ method: call.Rest.Method, path: call.Rest.Path });
    if (call.Request && !call.Query) expect(captured[0].body).toMatchObject(call.Request);
    else expect(captured[0].body).toBeNull();
  });

  it.each(WS_CALLS.map((call) => [call.Name, call] as const))('%s over WebSockets', async (_name, call) => {
    const sent: any[] = [];
    const client = await websocketClient(sent, () => ({ Success: true, StatusCode: call.Status, Result: answerOf(call) }));
    checkResult(call, await invoke(client, call));
    expect([sent[0].Operation, sent[0].Container, sent[0].Snapshot]).toEqual([
      call.Websocket!.Operation,
      call.Container,
      call.Snapshot,
    ]);
    if (call.Request) expect(sent[0].Body).toMatchObject(call.Request);
  });

  it.each(CALLS.map((call) => [call.Name, call] as const))('%s of something missing', async (_name, call) => {
    const clients: (PepperXClient | PepperXWebsocketClient)[] = [restClient([], () => json(NOT_FOUND, 404))];
    if (call.Websocket) clients.push(await websocketClient([], () => failed(NOT_FOUND)));
    for (const client of clients) {
      if (call.MissingIsNull) expect(await invoke(client, call)).toBeNull();
      else if (call.MissingIsFalse) expect(await invoke(client, call)).toBe(false);
      else await expect(invoke(client, call)).rejects.toMatchObject({ statusCode: 404, errorType: 'SnapshotNotFound' });
    }
  });

  it('sends defaults and leaves out what is not set', () => {
    expect(snapshotCreateToWire()).toEqual({});
    expect(snapshotQueryToString()).toBe('maxResults=100');
    expect(snapshotQueryToString({ skip: 0, includeVersions: false })).toBe('maxResults=100');
    expect(snapshotRollbackToWire()).toEqual({ PreserveCurrent: true });
    expect(snapshotRestoreToWire()).toEqual({ Overwrite: true });
    expect(snapshotRestoreToWire({ all: true })).toEqual({ Overwrite: true, All: true });
    expect(snapshotRestoreToWire({ all: false, prefix: 'a/' })).toEqual({ Overwrite: true, Prefix: 'a/' });
    expect(cloneCreateToWire({ name: 'c' })).toEqual({ Name: 'c', KeepSnapshot: false, Wait: false });
    expect(snapshotScheduleToWire({ cron: '@daily' })).toEqual({ Cron: '@daily', Enabled: true });
  });
});

describe('snapshot object read', () => {
  const read = FIXTURE.ObjectRead;

  it('reads the payload and headers over REST', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => new Response(read.Rest.Body, { status: read.Rest.Status, headers: read.Rest.Headers }));
    const result = await client.readSnapshotObject(read.Container, read.Snapshot, read.Key, read.VersionId);
    expect(captured[0]).toMatchObject({ method: read.Rest.Method, path: read.Rest.Path, body: null });
    expect(new TextDecoder().decode(result!.data)).toBe(read.Rest.Body);
    expect(result).toMatchObject({
      contentType: 'text/plain',
      versionId: read.Rest.Headers['x-pepperx-version-id'],
      etag: read.Rest.Headers.ETag,
      notModified: false,
    });
    expect(await restClient([], () => json(NOT_FOUND, 404)).readSnapshotObject('c', 's', 'k')).toBeNull();
  });

  it('reads the payload over WebSockets', async () => {
    const sent: any[] = [];
    const client = await websocketClient(sent, () => ({
      Success: true,
      StatusCode: 200,
      Result: read.Websocket.Result,
      DataBase64: read.Websocket.DataBase64,
    }));
    const result = await client.readSnapshotObject(read.Container, read.Snapshot, read.Key, read.VersionId);
    expect(sent[0]).toMatchObject({
      Operation: read.Websocket.Operation,
      Container: read.Container,
      Snapshot: read.Snapshot,
      Key: read.Key,
      VersionId: read.VersionId,
    });
    expect(new TextDecoder().decode(result!.data)).toBe('hello');
    expect(result).toMatchObject({ sha256: read.Websocket.Result.Sha256, valueType: 'String', version: 3, versionId: read.VersionId });
    expect(await (await websocketClient([], () => failed(NOT_FOUND))).readSnapshotObject('c', 's', 'k')).toBeNull();
  });
});

describe('snapshot errors and statistics', () => {
  it.each(FIXTURE.Errors.map((error) => [error.Error, error] as const))('classifies %s', async (code, error) => {
    expect(createPepperXError(code, error.StatusCode, error.Message).errorType).toBe(code);
    for (const client of [restClient([], () => json(error, error.StatusCode)), await websocketClient([], () => failed(error))]) {
      const thrown = await client.createSnapshot('reports').catch((e) => e);
      expect(thrown).toBeInstanceOf(PepperXError);
      expect(thrown).toMatchObject({ errorType: code, statusCode: error.StatusCode, message: error.Message });
    }
  });

  it('maps the ContainerSnapshots section of the statistics', () => {
    const stats = toStatistics({
      ContainerSnapshots: {
        Applicable: true,
        SnapshotCount: 1,
        ReadySnapshots: 2,
        ExclusiveBytes: 3,
        ReferencedExtents: 4,
        ClonesCopying: 5,
        EnabledSchedules: 6,
      },
    });
    expect(stats.containerSnapshots).toEqual({
      applicable: true,
      snapshotCount: 1,
      readySnapshots: 2,
      exclusiveBytes: 3,
      referencedExtents: 4,
      clonesCopying: 5,
      enabledSchedules: 6,
    });
    expect(toStatistics({}).containerSnapshots).toBeNull();
    expect(toStatistics({ ContainerSnapshots: { Applicable: false } }).containerSnapshots?.applicable).toBe(false);
  });
});

describe('waiting for a clone', () => {
  const clone = (state: string, error: string | null = null) => ({ ...FIXTURE.Records.CloneRecord, State: state, Error: error });

  it('polls through Copying and resolves with the record once Ready', async () => {
    const states = ['Copying', 'Copying', 'Ready'];
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(clone(states[Math.min(captured.length - 1, 2)])));
    const record = await client.waitForClone('reports-dev', { pollMs: 5, timeoutMs: 30_000 });
    expect(record).toMatchObject({ state: 'Ready', containerName: 'reports-dev', percentComplete: 42.5 });
    expect(captured.map((r) => `${r.method} ${r.path}`)).toEqual(Array(3).fill('GET /v1.0/containers/reports-dev/clone'));
  });

  it('throws CloneFailedError with the record when the copy failed', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(captured.length === 1 ? clone('Copying') : clone('Failed', 'Disk full')));
    const thrown = await client.waitForClone('reports-dev', { pollMs: 5 }).catch((e) => e);
    expect(thrown).toBeInstanceOf(CloneFailedError);
    expect(thrown).toBeInstanceOf(PepperXError);
    expect(thrown).toMatchObject({ errorType: 'CloneFailed', cloneError: 'Disk full', clone: { state: 'Failed' } });
    expect(thrown.message).toMatch(/Disk full.*delete it/);
    expect(captured).toHaveLength(2);
  });

  it('throws CloneWaitTimeoutError naming the container and last state', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(clone('Copying')));
    const thrown = await client.waitForClone('reports-dev', { pollMs: 10, timeoutMs: 60 }).catch((e) => e);
    expect(thrown).toBeInstanceOf(CloneWaitTimeoutError);
    expect(thrown).toMatchObject({ container: 'reports-dev', timeoutMs: 60, clone: { state: 'Copying' } });
    expect(thrown.message).toMatch(/reports-dev.*Copying/);
    expect(captured.length).toBeGreaterThan(1);
    await expect(client.waitForClone('reports-dev', { pollMs: 0 })).rejects.toBeInstanceOf(RangeError);
  });

  it('throws NotFound when the container is missing or not a clone', async () => {
    const client = restClient([], () => json({ Error: 'NotFound', Message: 'No such container.', StatusCode: 404 }, 404));
    await expect(client.waitForClone('nope', { pollMs: 5 })).rejects.toMatchObject({ errorType: 'NotFound', statusCode: 404 });
  });

  it('a CloneFailed error carries the clone record from its Context', async () => {
    const error = { Error: 'CloneFailed', Message: 'The copy failed.', StatusCode: 409, Context: { Clone: clone('Failed', 'Disk full') } };
    const client = restClient([], () => json(error, 409));
    const thrown = await client.cloneSnapshot('reports', 'before-migration', { name: 'reports-dev', wait: true }).catch((e) => e);
    expect(thrown).toBeInstanceOf(CloneFailedError);
    expect(thrown).toMatchObject({ statusCode: 409, cloneError: 'Disk full', clone: { containerName: 'reports-dev' } });
    const bare = createPepperXError('CloneFailed', 409, 'x', JSON.stringify({ Error: 'CloneFailed' }));
    expect(bare).toBeInstanceOf(CloneFailedError);
    expect((bare as CloneFailedError).clone).toBeNull();
  });
});

describe('snapshot and clone events', () => {
  it('parses a snapshot event with its SnapshotId and Reason', () => {
    const event = toObjectEvent({
      EventType: 'SnapshotCreated',
      ContainerName: 'reports',
      Key: 'snp_a',
      SnapshotId: 'snp_a',
      Reason: 'before-migration',
      SizeBytes: 203,
    });
    expect(event).toMatchObject({ eventType: 'SnapshotCreated', snapshotId: 'snp_a', reason: 'before-migration', sizeBytes: 203 });
    expect(toObjectEvent({ EventType: 'Written', Key: 'k' })).toMatchObject({ snapshotId: null, reason: null });
  });

  it('delivers an event of an unknown type as its string', async () => {
    const received: any[] = [];
    let socketRef: { emit: (data: unknown) => void } | null = null;
    class PushSocket implements WebSocketLike {
      private readonly listeners = new Map<string, (event: any) => void>();
      constructor() {
        socketRef = { emit: (data) => this.listeners.get('message')?.({ data: JSON.stringify(data) }) };
        queueMicrotask(() => this.listeners.get('open')?.({}));
      }
      addEventListener(type: string, listener: (event: any) => void): void {
        this.listeners.set(type, listener);
      }
      send(): void {}
      close(): void {
        this.listeners.get('close')?.({});
      }
    }
    const client = new PepperXWebsocketClient('ws://test/', { WebSocketImpl: PushSocket });
    await client.connect();
    client.onNotification((n) => received.push(n));
    for (const type of ['EventFromTheFuture', 'CloneFailed']) {
      socketRef!.emit({ Type: 'Notification', SubscriptionId: 'sub_1', Event: { EventId: `evt_${type}`, EventType: type, SnapshotId: 'snp_a' } });
    }
    expect(received.map((n) => [n.event.eventType, n.event.eventId])).toEqual([
      ['EventFromTheFuture', 'evt_EventFromTheFuture'],
      ['CloneFailed', 'evt_CloneFailed'],
    ]);
  });
});
