/**
 * Unit tests for SMB shares and accounts: every method of `sdk/fixtures/files/smb.json` over a fake `fetch` and a
 * scripted WebSocket, the refusal of an account from `Smb.Accounts`, the wire forms, the all-pages helpers, and the
 * Smb settings. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  PepperXClient,
  PepperXError,
  PepperXSmbClient,
  PepperXWebsocketClient,
  smbAccountQueryToWire,
  smbAccountRequestToWire,
  smbShareQueryToWire,
  smbShareRequestToWire,
} from '../src/index.js';
import type { SmbShareQuery, WebSocketLike } from '../src/index.js';
import { settingsUpdateToWire, toServerSettings } from '../src/mappers.js';

interface Call {
  Name: string;
  Id?: string;
  Password?: string;
  Type?: string;
  Request?: Record<string, any>;
  Rest: { Method: string; Path: string };
  Websocket: { Operation: string; Body?: Record<string, any> };
  Status: number;
  Returns?: string;
  Page?: boolean;
  MissingIsNull?: boolean;
  MissingIsFalse?: boolean;
}

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/files/smb.json', import.meta.url), 'utf-8')) as {
  Calls: Call[];
  Records: Record<string, Record<string, any>>;
  SettingsAccount: Record<string, any>;
  Settings: Record<string, any>;
  SettingsUpdate: Record<string, any>;
};
const CALLS = FIXTURE.Calls;
const NOT_FOUND = { Error: 'NotFound', Message: 'No such thing.', StatusCode: 404 };

const camel = (name: string): string => name[0].toLowerCase() + name.slice(1);

function argumentsOf(call: Call): unknown[] {
  const args: unknown[] = [];
  if (call.Id) args.push(call.Id);
  if (call.Type) args.push(Object.fromEntries(Object.entries(call.Request!).map(([name, value]) => [camel(name), value])));
  if (call.Password) args.push(call.Password);
  return args;
}

function invoke(client: PepperXSmbClient, call: Call): Promise<any> {
  return (client as any)[camel(call.Name)](...argumentsOf(call));
}

function answerOf(call: Call): Record<string, any> | null {
  if (!call.Returns) return null;
  const record = FIXTURE.Records[call.Returns];
  return call.Page ? { Success: true, MaxResults: 25, EndOfResults: true, TotalRecords: 1, Objects: [record] } : record;
}

/** Every field of the wire record is on the model, under its camelCase name; fields the wire leaves out are null. */
function checkRecord(value: Record<string, any>, record: Record<string, any>): void {
  for (const name of Object.keys(value)) {
    const wire = Object.keys(record).find((key) => camel(key) === name);
    if (wire === undefined) expect(value[name], name).toBeNull();
  }
  for (const [name, expected] of Object.entries(record)) {
    const actual = value[camel(name)];
    if (actual instanceof Date) expect(actual).toEqual(new Date(expected));
    else expect(actual, name).toEqual(expected);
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

describe('SMB calls', () => {
  it.each(CALLS.map((call) => [call.Name, call] as const))('%s over REST', async (_name, call) => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(answerOf(call), call.Status));
    checkResult(call, await invoke(client, call));
    expect(captured[0]).toMatchObject({ method: call.Rest.Method, path: call.Rest.Path });
    if (!call.Request) expect(captured[0].body).toBeNull();
    else if (call.Type?.endsWith('Query')) expect(captured[0].body).toMatchObject(call.Request);
    else expect(captured[0].body).toEqual(call.Request);
  });

  it.each(CALLS.map((call) => [call.Name, call] as const))('%s over WebSockets', async (_name, call) => {
    const sent: any[] = [];
    const result = answerOf(call) ?? { Deleted: true };
    const client = await websocketClient(sent, () => ({ Success: true, StatusCode: call.Status, Result: result }));
    checkResult(call, await invoke(client, call));
    expect([sent[0].Operation, sent[0].Key, sent[0].Container]).toEqual([call.Websocket.Operation, call.Id, undefined]);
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

  it('refuses changing an account from Smb.Accounts with 409 Conflict', async () => {
    const body = FIXTURE.SettingsAccount;
    for (const client of [restClient([], () => json(body, 409)), await websocketClient([], () => failed(body))]) {
      for (const attempt of [client.deleteSmbAccount('backup'), client.generateSmbAccountPassword('backup'), client.updateSmbAccount('backup', { uid: 1 })]) {
        const error = await attempt.catch((e) => e);
        expect(error).toBeInstanceOf(PepperXError);
        expect(error).toMatchObject({ statusCode: 409, errorType: 'Conflict', message: body.Message });
      }
    }
  });
});

describe('SMB wire forms', () => {
  it('sends the share defaults, and only the account fields that are set', () => {
    expect(smbShareRequestToWire({ containerName: 'shop', clientNetworks: ['10.0.4.0/24'] })).toEqual({
      ContainerName: 'shop',
      ClientNetworks: ['10.0.4.0/24'],
      ReadOnly: false,
      GuestAccess: 'ReadWrite',
      Encryption: 'Preferred',
      WriteThroughAlways: false,
    });
    expect(smbShareRequestToWire({ containerName: 'shop', clientNetworks: [], accounts: null })).not.toHaveProperty('Accounts');
    expect(smbAccountRequestToWire({ name: 'bob' })).toEqual({ Name: 'bob' });
    expect(smbShareQueryToWire()).not.toHaveProperty('Container');
    expect(smbAccountQueryToWire({ source: 'Settings' })).toMatchObject({ Source: 'Settings' });
  });

  it('refuses an empty identifier before anything is sent', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json({}));
    await expect(client.readSmbShare('')).rejects.toThrow(TypeError);
    await expect(client.deleteSmbAccount('')).rejects.toThrow(TypeError);
    await expect(client.setSmbAccountPassword('', 'x')).rejects.toThrow(TypeError);
    expect(captured).toHaveLength(0);
  });

  it('follows every page and keeps the query', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => {
      const n = captured.length;
      return json({ EndOfResults: n === 3, ContinuationToken: n < 3 ? `t${n}` : null, Objects: [{ Id: `shr_${n}` }] });
    });
    const query: SmbShareQuery = { maxResults: 1, container: 'shop' };
    const ids: string[] = [];
    for await (const share of client.allSmbShares(query)) ids.push(share.id);
    expect(ids).toEqual(['shr_1', 'shr_2', 'shr_3']);
    expect(captured.map((c) => [c.body.Container, c.body.ContinuationToken])).toEqual([
      ['shop', undefined],
      ['shop', 't1'],
      ['shop', 't2'],
    ]);
    expect(query).toEqual({ maxResults: 1, container: 'shop' });

    const accounts = restClient([], () => json({ EndOfResults: true, Objects: [{ Name: 'backup', Source: 'Settings' }] }));
    const names: string[] = [];
    for await (const account of accounts.allSmbAccounts({ source: 'Settings' })) names.push(`${account.name}:${account.source}`);
    expect(names).toEqual(['backup:Settings']);
  });
});

describe('SMB settings', () => {
  it('reads the Smb block and the SMB protocol, and sends the Smb fields of an update', () => {
    const settings = toServerSettings(FIXTURE.Settings);
    expect(settings.protocols.find((p) => p.name === 'SMB')).toMatchObject({ scheme: 'smb', port: 445, publicPort: 10445, enabled: true, running: false });
    expect(Object.keys(settings.smb).sort()).toEqual(Object.keys(FIXTURE.Settings.Smb).map(camel).sort());
    for (const [name, value] of Object.entries(FIXTURE.Settings.Smb)) expect((settings.smb as any)[camel(name)], name).toEqual(value);
    expect(toServerSettings({}).smb).toMatchObject({ enabled: false, port: 445, serverName: null, accounts: [] });
    const update = Object.fromEntries(Object.entries(FIXTURE.SettingsUpdate).map(([name, value]) => [camel(name), value]));
    expect(settingsUpdateToWire(update)).toEqual(FIXTURE.SettingsUpdate);
  });
});
