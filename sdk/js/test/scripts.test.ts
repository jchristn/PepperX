/**
 * Lua script helpers: the requests they send, checked against `sdk/fixtures/scripts` without a node, and live tests that need a
 * node with `Resp.Scripting.AllowOnCommandInterface` on (they turn it on through the settings API and put it back).
 */

import { readFileSync } from 'node:fs';
import WebSocket from 'ws';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { CommandError, CommandNotAllowedError, PepperXClient, scriptSha1, type WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

interface Exchange {
  Request: unknown;
  StatusCode: number;
  Body: unknown;
}

interface ScriptCase {
  Name: string;
  Helper: 'Eval' | 'EvalSha' | 'FCall';
  Script?: string;
  Sha1?: string;
  Function?: string;
  Keys: string[];
  Arguments: (string | number)[];
  ReadOnly: boolean;
  Error?: string;
  Exchanges: Exchange[];
}

const cases: ScriptCase[] = JSON.parse(readFileSync(new URL('../../fixtures/scripts/scripts.json', import.meta.url), 'utf-8')).Cases;

describe('script helpers', () => {
  for (const one of cases) {
    it(one.Name, async () => {
      const left = [...one.Exchanges];
      const answer = (async (url: string, init: RequestInit) => {
        const exchange = left.shift()!;
        expect(String(url)).toBe('http://127.0.0.1:8000/v1.0/containers/box/command');
        expect(JSON.parse(String(init.body))).toEqual(exchange.Request);
        return new Response(JSON.stringify(exchange.Body), { status: exchange.StatusCode, headers: { 'Content-Type': 'application/json' } });
      }) as unknown as typeof fetch;
      const client = new PepperXClient('http://127.0.0.1:8000', { fetch: answer });
      const options = { readOnly: one.ReadOnly };
      const call = () =>
        one.Helper === 'Eval'
          ? client.eval('box', one.Script!, one.Keys, one.Arguments, options)
          : one.Helper === 'EvalSha'
            ? client.evalSha('box', one.Sha1!, one.Keys, one.Arguments, options)
            : client.fcall('box', one.Function!, one.Keys, one.Arguments, options);
      if (one.Error) {
        const error = await call().catch((e: unknown) => e);
        expect(error).toBeInstanceOf(CommandError);
        expect((error as CommandError).errorCode).toBe(one.Error);
        expect((error as CommandError).isNoScript).toBe(one.Error === 'NOSCRIPT');
      } else {
        expect((await call()).raw).toEqual((one.Exchanges[one.Exchanges.length - 1].Body as { Reply: unknown }).Reply);
      }
      expect(left).toEqual([]);
    });
  }
});

describe('scripts on a node', () => {
  const client = liveClient();
  const container = 'jsscripts' + Math.random().toString(36).slice(2, 10);
  let reason: string | null = 'not probed';
  let before = false;

  beforeAll(async () => {
    reason = (await probeLive(client, 'scripts.test.ts')) ?? (await probeNodeAdmin(client, 'scripts.test.ts'));
    if (reason !== null) return;
    before = (await client.readSettings()).scripting.allowOnCommandInterface;
  });

  afterAll(async () => {
    if (reason !== null) return;
    await client.updateSettings({ scriptingAllowOnCommandInterface: before });
    await client.deleteContainer(container, true).catch(() => undefined);
  });

  it('are refused until the setting is on, then run over REST and WebSockets', async (ctx) => {
    if (reason !== null) ctx.skip();
    await client.createContainer(container);
    await client.updateSettings({ scriptingAllowOnCommandInterface: false });
    await expect(client.eval(container, 'return 1')).rejects.toBeInstanceOf(CommandNotAllowedError);
    const updated = await client.updateSettings({ scriptingAllowOnCommandInterface: true });
    expect(updated.scripting.allowOnCommandInterface).toBe(true);
    expect(updated.appliedLive).toContain('Resp.Scripting.AllowOnCommandInterface');

    const ws = liveWs({ WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike });
    await ws.connect();
    try {
      for (const one of [client, ws]) {
        const script = `redis.call('incrby', KEYS[1], ARGV[1]) return {redis.call('get', KEYS[1]), 'é'} -- ${container} ${one === client ? 'rest' : 'ws'}`;
        await client.deleteObject(container, 'n');
        await expect(one.evalSha(container, await scriptSha1(script), ['n'], [2])).rejects.toMatchObject({ isNoScript: true });
        expect((await one.eval(container, script, ['n'], [2])).raw).toEqual(['2', 'é']);
        expect((await one.evalSha(container, await scriptSha1(script), ['n'], [2])).raw).toEqual(['4', 'é']);
        const binary = await one.eval(container, 'return ARGV[1]', [], [new Uint8Array([255, 0, 65])]);
        expect([...binary.asBytes()!]).toEqual([255, 0, 65]);
        await expect(one.eval(container, script, ['n'], [2], { readOnly: true })).rejects.toBeInstanceOf(CommandError);
        await expect(one.fcall(container, 'nosuchfunction')).rejects.toThrow('ERR Function not found');
      }
    } finally {
      ws.close();
    }
  });
});
