/**
 * Live tests for data types, the command interface, transactions, backups, and server mode.
 *
 * Point them at a node with `PEPPERX_URL` and `PEPPERX_WS_URL`, once per mode (Durable and Memory);
 * when no node is reachable every test is skipped.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket from 'ws';

import {
  BloomFilterValue,
  CommandError,
  CommandNotAllowedError,
  CountMinSketchValue,
  CuckooFilterValue,
  DataLossConfirmationRequiredError,
  HashValue,
  InvalidValueEnvelopeError,
  JsonValue,
  ListValue,
  NotSupportedInModeError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  SetValue,
  SortedSetValue,
  StreamEntry,
  StreamValue,
  TDigestValue,
  TimeSeriesValue,
  TopKValue,
  VectorSetValue,
} from '../src/index.js';
import type { ObjectNotification, ServerMode, WebSocketLike } from '../src/index.js';
import { liveClient, liveWs, probeLive, probeNodeAdmin } from './live.js';

const WS_IMPL = WebSocket as unknown as new (url: string) => WebSocketLike;

const client = liveClient({ timeoutMs: 30000 });

let available = false;
/** Why the node-admin tests skip (the server is not a bare node), or null when they run. */
let adminReason: string | null = null;
let mode: ServerMode = 'Durable';
const containers: string[] = [];
const backups: string[] = [];

type Ctx = { skip: () => void };

function need(ctx: Ctx): void {
  if (!available) ctx.skip();
}

/** Statistics, memory, settings, restart, and the node's health fields: a bare node only (not through Warden). */
function needAdmin(ctx: Ctx): void {
  need(ctx);
  if (adminReason !== null) ctx.skip();
}

async function newContainer(): Promise<string> {
  const name = 'jsdt' + Math.random().toString(36).slice(2, 16).replace(/[^a-z0-9]/g, 'x');
  containers.push(name);
  await client.createContainer(name);
  return name;
}

async function wsClient(timeoutMs = 30000): Promise<PepperXWebsocketClient> {
  const ws = liveWs({ WebSocketImpl: WS_IMPL, timeoutMs });
  await ws.connect();
  return ws;
}

async function waitFor(condition: () => boolean, timeoutMs = 10000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (!condition()) {
    if (Date.now() > deadline) throw new Error('Timed out waiting for a condition.');
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
}

beforeAll(async () => {
  available = (await probeLive(client, 'datatypes.test.ts')) === null;
  if (!available) return;
  adminReason = await probeNodeAdmin(client, 'datatypes.test.ts node-admin tests');
  mode = await client.mode();
});

afterAll(async () => {
  if (!available) return;
  for (const id of backups) {
    try {
      await client.deleteBackup(id);
    } catch {
      // Already removed.
    }
  }
  for (const name of containers) {
    try {
      await client.deleteContainer(name, true);
    } catch {
      // Already removed by the test itself.
    }
  }
});

describe('server mode', () => {
  it('reports the mode in health and statistics', async (ctx) => {
    needAdmin(ctx);
    const info = await client.healthInfo();
    expect(info.status).toBe('Healthy');
    expect(['Durable', 'Memory']).toContain(info.mode);
    const stats = await client.statistics();
    expect(stats.mode).toBe(info.mode);
    if (info.mode === 'Memory') {
      expect(stats.memory).not.toBeNull();
      expect(stats.memory!.maxMemoryBytes).toBeGreaterThan(0);
      expect(stats.backups?.applicable).toBe(false);
    } else {
      expect(stats.memory).toBeNull();
    }
  });

  it('refuses a Memory-mode restart without confirmation', async (ctx) => {
    needAdmin(ctx);
    if (mode !== 'Memory') ctx.skip(); // restart on a Durable node would stop it
    await expect(client.restart(false)).rejects.toBeInstanceOf(DataLossConfirmationRequiredError);
  });

  it('reads memory statistics and top keys, or Applicable false in Durable mode', async (ctx) => {
    needAdmin(ctx);
    if (mode === 'Memory') {
      const c = await newContainer();
      await client.hashSet(c, 'big', { a: 'x'.repeat(1000) });
      const memory = await client.memoryStatistics();
      expect(memory.applicable).toBe(true);
      expect(memory.usedBytes).toBeGreaterThan(0);
      const top = await client.topKeys(10, c);
      expect(top.applicable).toBe(true);
      expect(top.keys.some((k) => k.key === 'big' && k.bytes >= 1000)).toBe(true);
      const big = top.keys.find((k) => k.key === 'big')!;
      expect([big.containerName, big.valueType, big.memberCount]).toEqual([c, 'Hash', 1]);
      expect((await client.topKeys(10, c, 'List')).keys).toEqual([]);
      expect(memory.keysByType.Hash).toBeGreaterThan(0);
      expect(memory.lockStripes).toBeGreaterThan(0);
      const usage = memory.containers.find((u) => u.name === c)!;
      expect([usage.keys, usage.accountedBytes > 0]).toEqual([1, true]);
      const stats = await client.statistics();
      expect(stats.keysByType.Hash).toBeGreaterThan(0);
      expect(stats.snapshots?.applicable).toBe(false);
    } else {
      const memory = await client.memoryStatistics();
      expect([memory.applicable, memory.mode]).toEqual([false, 'Durable']);
      const top = await client.topKeys(10);
      expect([top.applicable, top.keys.length]).toEqual([false, 0]);
      await expect(client.updateMemory({ evictionSampleSize: 5 })).rejects.toBeInstanceOf(NotSupportedInModeError);
      expect((await client.statistics()).snapshots?.applicable).toBe(true);
    }
  });

  it('changes the memory policy live in Memory mode', async (ctx) => {
    needAdmin(ctx);
    if (mode !== 'Memory') ctx.skip(); // the Durable refusal is covered above
    const before = await client.memoryStatistics();
    try {
      const after = await client.updateMemory({ evictionPolicy: 'allkeys-lru', evictionSampleSize: 7 });
      expect([after.evictionPolicy, after.evictionSampleSize]).toEqual(['allkeys-lru', 7]);
      const bad = await client.updateMemory({ evictionSampleSize: 1000 }).catch((e: unknown) => e);
      expect((bad as PepperXError).statusCode).toBe(400);
    } finally {
      await client.updateMemory({ evictionPolicy: before.evictionPolicy, evictionSampleSize: before.evictionSampleSize });
    }
  });

  it('reads the settings blocks and reports AppliedLive, RestartRequired, and the mode warning', async (ctx) => {
    needAdmin(ctx);
    const settings = await client.readSettings();
    expect(settings.mode).toBe(mode);
    expect(settings.protocols.some((p) => p.name === 'REST' && p.port > 0)).toBe(true);
    expect(settings.memory.lockStripes).toBeGreaterThan(0);
    expect(settings.structuredValues.maxRenderMembers).toBeGreaterThan(0);
    expect(settings.respDataTypes.maxTransactionCommands).toBeGreaterThan(0);
    expect([settings.appliedLive, settings.restartRequired, settings.warnings]).toEqual([[], [], []]);
    const other: ServerMode = mode === 'Memory' ? 'Durable' : 'Memory';
    try {
      const updated = await client.updateSettings({
        maxRenderMembers: settings.structuredValues.maxRenderMembers,
        memoryLockStripes: settings.memory.lockStripes,
      });
      expect(updated.appliedLive).toContain('Storage.MaxRenderMembers');
      expect(updated.restartRequired).toContain('Storage.Memory.LockStripes');
      expect(updated.warnings).toEqual([]);
      const switched = await client.updateSettings({ mode: other });
      expect(switched.mode).toBe(other);
      expect(switched.restartRequired).toContain('Mode');
      expect(switched.warnings).toHaveLength(1);
    } finally {
      const back = await client.updateSettings({ mode });
      expect([back.mode, back.warnings]).toEqual([mode, []]);
    }
    const bad = await client.updateSettings({ memoryEvictionPolicy: 'sometimes' }).catch((e: unknown) => e);
    expect((bad as PepperXError).statusCode).toBe(400);
  });
});

describe('typed values over REST', () => {
  it('writes and reads each core type', async (ctx) => {
    need(ctx);
    const c = await newContainer();

    const hashWrite = await client.writeValue(c, 'hash', new HashValue({ fields: { name: 'Ada', visits: '42' } }), {
      labels: ['session'],
      tags: { team: 'js' },
    });
    expect(hashWrite.valueType).toBe('Hash');
    expect(hashWrite.memberCount).toBe(2);
    const hash = await client.readValueAs(c, 'hash', 'Hash');
    expect(hash).toBeInstanceOf(HashValue);
    expect(hash!.fields).toEqual({ name: 'Ada', visits: '42' });
    const meta = await client.readObjectMetadata(c, 'hash');
    expect(meta!.valueType).toBe('Hash');
    expect(meta!.labels).toEqual(['session']);
    expect(meta!.version).toBeGreaterThan(0);

    await client.writeValue(c, 'list', new ListValue({ items: ['a', 'b', 'a'] }));
    expect((await client.readValueAs(c, 'list', 'List'))!.items).toEqual(['a', 'b', 'a']);

    await client.writeValue(c, 'set', new SetValue({ encoding: 'Base64', members: ['/w==', 'YQ=='] }));
    const set = await client.readValueAs(c, 'set', 'Set');
    expect(set!.encoding).toBe('Base64');
    expect(set!.members).toEqual(['YQ==', '/w==']);

    await client.writeValue(c, 'zset', new SortedSetValue({ entries: [{ member: 'top', score: Infinity }, { member: 'ada', score: 120 }] }));
    const zset = await client.readValueAs(c, 'zset', 'SortedSet');
    expect(zset!.entries).toEqual([
      { member: 'ada', score: 120 },
      { member: 'top', score: Infinity },
    ]);

    const stream = new StreamValue({
      entries: [new StreamEntry('1-0', ['temp', '21.5']), new StreamEntry('2-0', ['temp', '21.7'])],
      groups: [{ name: 'workers', lastDeliveredId: '1-0', entriesRead: 1, consumers: [], pending: 0 }],
    });
    await client.writeValue(c, 'stream', stream);
    const readStream = await client.readValueAs(c, 'stream', 'Stream');
    expect(readStream!.entries.map((e) => e.id)).toEqual(['1-0', '2-0']);
    expect(readStream!.groups[0].name).toBe('workers');
    expect(readStream!.lastId).toBe('2-0');

    await expect(client.readValueAs(c, 'list', 'Hash')).rejects.toBeInstanceOf(TypeError);
    expect(await client.readValue(c, 'missing')).toBeNull();
  });

  it('pages through members', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const fields: Record<string, string> = {};
    for (let i = 0; i < 25; i++) fields[`f${String(i).padStart(2, '0')}`] = String(i);
    await client.writeValue(c, 'h', new HashValue({ fields }));

    const page = await client.readValue(c, 'h', { offset: 5, count: 5 });
    expect(page!.memberCount).toBe(25);
    expect(Object.keys((page!.value as HashValue).fields)).toEqual(['f05', 'f06', 'f07', 'f08', 'f09']);

    const seen: string[] = [];
    let pages = 0;
    for await (const p of client.readValuePages(c, 'h', 10)) {
      pages++;
      seen.push(...Object.keys((p.value as HashValue).fields));
    }
    expect(pages).toBe(3);
    expect(seen.length).toBe(25);
  });

  it('reads each Redis 8 type and writes sketches back', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.jsonSet(c, 'doc', { name: 'Ada', langs: ['en', 'fr'] });
    await client.bloomReserve(c, 'bloom', 0.01, 1000);
    await client.bloomAdd(c, 'bloom', 'alpha');
    await client.executeCommand(c, 'cuckoo', 'CF.ADD', 'x');
    await client.executeCommand(c, 'cms', 'CMS.INITBYDIM', 10, 3);
    await client.executeCommand(c, 'topk', 'TOPK.RESERVE', 3);
    await client.executeCommand(c, 'td', 'TDIGEST.CREATE');
    await client.timeSeriesCreate(c, 'ts', { retentionMs: 0, labels: { sensor: 't1' } });
    await client.timeSeriesAdd(c, 'ts', 21.5, 1000);
    await client.vectorAdd(c, 'vec', 'doc:1', [1, 0, 0], { year: 1999 });

    expect((await client.readValueAs(c, 'doc', 'Json'))).toBeInstanceOf(JsonValue);
    expect((await client.readValueAs(c, 'doc', 'Json'))!.document).toEqual({ name: 'Ada', langs: ['en', 'fr'] });
    const bloom = await client.readValueAs(c, 'bloom', 'BloomFilter');
    expect(bloom).toBeInstanceOf(BloomFilterValue);
    expect(bloom!.capacity).toBe(1000);
    expect(await client.readValueAs(c, 'cuckoo', 'CuckooFilter')).toBeInstanceOf(CuckooFilterValue);
    expect((await client.readValueAs(c, 'cms', 'CountMinSketch'))!.width).toBe(10);
    expect(await client.readValueAs(c, 'cms', 'CountMinSketch')).toBeInstanceOf(CountMinSketchValue);
    expect((await client.readValueAs(c, 'topk', 'TopK'))!.k).toBe(3);
    expect(await client.readValueAs(c, 'topk', 'TopK')).toBeInstanceOf(TopKValue);
    expect(await client.readValueAs(c, 'td', 'TDigest')).toBeInstanceOf(TDigestValue);
    const ts = await client.readValueAs(c, 'ts', 'TimeSeries');
    expect(ts).toBeInstanceOf(TimeSeriesValue);
    expect(ts!.labels).toEqual({ sensor: 't1' });
    expect(ts!.samples).toEqual([{ timestamp: 1000, value: 21.5 }]);
    const vec = await client.readValueAs(c, 'vec', 'VectorSet');
    expect(vec).toBeInstanceOf(VectorSetValue);
    expect(vec!.elements[0].attributes).toEqual({ year: 1999 });

    await client.writeValue(c, 'bloom-copy', bloom!);
    expect(await client.bloomExists(c, 'bloom-copy', 'alpha')).toBe(true);

    await client.writeValue(c, 'ts-copy', new TimeSeriesValue({ labels: { sensor: 't2' }, samples: [{ timestamp: 5, value: 1.5 }] }));
    expect(await client.timeSeriesRange(c, 'ts-copy')).toEqual([{ timestamp: 5, value: 1.5 }]);
    await client.writeValue(c, 'vec-copy', new VectorSetValue({ quantization: 'NOQUANT', elements: [{ element: 'e', vector: [0, 1], attributes: null }] }));
    expect((await client.vectorSimilar(c, 'vec-copy', [0, 1], 1))[0].element).toBe('e');
    await client.writeValue(c, 'doc-copy', new JsonValue({ document: { a: [1, 2] } }));
    expect(await client.jsonGet(c, 'doc-copy')).toEqual({ a: [1, 2] });
  });

  it('replaces across types and deletes on an empty envelope', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.writeObject(c, 'k', new TextEncoder().encode('plain'));
    const asHash = await client.writeValue(c, 'k', { Type: 'Hash', Value: { a: '1' } });
    expect(asHash.valueType).toBe('Hash');
    expect(await client.keyType(c, 'k')).toBe('hash');
    await client.writeObject(c, 'k', new TextEncoder().encode('again'));
    const read = await client.readValue(c, 'k');
    expect(read!.valueType).toBe('String');
    expect(new TextDecoder().decode(read!.data!)).toBe('again');

    await client.setAdd(c, 'gone', ['x']);
    const deleted = await client.writeValue(c, 'gone', new SetValue({ members: [] }));
    expect(deleted.deleted).toBe(true);
    expect(await client.objectExists(c, 'gone')).toBe(false);
  });

  it('reports envelope errors with a JSON path', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const error = await client
      .writeValue(c, 'bad', { Type: 'SortedSet', Value: [{ Member: 'a', Score: 'x' }] })
      .catch((e: unknown) => e);
    expect(error).toBeInstanceOf(InvalidValueEnvelopeError);
    expect((error as InvalidValueEnvelopeError).jsonPath).toBe('$.Value[0].Score');
    expect((error as InvalidValueEnvelopeError).statusCode).toBe(400);
    const unknown = await client.writeValue(c, 'bad', { Type: 'Nope', Value: [] }).catch((e: unknown) => e);
    expect((unknown as InvalidValueEnvelopeError).jsonPath).toBe('$.Type');
  });

  it('filters enumeration by value type', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.hashSet(c, 'h', { a: 1 });
    await client.setAdd(c, 's', ['m']);
    await client.writeObject(c, 'str', new TextEncoder().encode('x'));
    const page = await client.enumerateObjects(c, { valueTypes: ['Hash', 'Set'] });
    expect(page.objects.map((o) => o.key).sort()).toEqual(['h', 's']);
  });
});

describe('command interface', () => {
  it('runs a command for each family with typed replies', async (ctx) => {
    need(ctx);
    const c = await newContainer();

    expect(await client.increment(c, 'counter', 5)).toBe(5);
    expect((await client.executeCommand(c, 'counter', 'GET')).asInteger()).toBe(5);

    expect(await client.hashSet(c, 'session', { user: 'ada', visits: 1 })).toBe(2);
    expect(await client.hashIncrementBy(c, 'session', 'visits', 2)).toBe(3);
    expect(await client.hashGet(c, 'session', 'user')).toBe('ada');
    expect(await client.hashGet(c, 'session', 'nope')).toBeNull();
    expect(await client.hashGetAll(c, 'session')).toEqual({ user: 'ada', visits: '3' });
    expect(await client.hashDelete(c, 'session', 'user')).toBe(1);

    expect(await client.listPush(c, 'jobs', ['j1', 'j2'])).toBe(2);
    expect(await client.listPush(c, 'jobs', ['j0'], true)).toBe(3);
    expect(await client.listRange(c, 'jobs')).toEqual(['j0', 'j1', 'j2']);
    expect(await client.listPop(c, 'jobs')).toBe('j0');
    expect(await client.listLength(c, 'jobs')).toBe(2);

    expect(await client.setAdd(c, 'tags', ['a', 'b', 'a'])).toBe(2);
    expect(await client.setIsMember(c, 'tags', 'a')).toBe(true);
    expect(await client.setRemove(c, 'tags', ['a'])).toBe(1);
    expect(await client.setMembers(c, 'tags')).toEqual(['b']);

    expect(await client.sortedSetAdd(c, 'board', { ada: 120, grace: 99.5 })).toBe(2);
    expect(await client.sortedSetIncrementBy(c, 'board', 'grace', 30)).toBe(129.5);
    expect(await client.sortedSetRange(c, 'board', 0, -1, true)).toEqual([
      { member: 'grace', score: 129.5 },
      { member: 'ada', score: 120 },
    ]);
    expect(await client.sortedSetScore(c, 'board', 'ada')).toBe(120);
    expect(await client.sortedSetScore(c, 'board', 'nobody')).toBeNull();
    expect(await client.sortedSetRank(c, 'board', 'grace', true)).toBe(0);

    await client.streamCreateGroup(c, 'events', 'workers', '$', true);
    const id = await client.streamAdd(c, 'events', { kind: 'signup', user: 'ada' });
    expect(id).toMatch(/^\d+-\d+$/);
    expect(await client.streamLength(c, 'events')).toBe(1);
    expect((await client.streamRange(c, 'events'))[0].fieldMap()).toEqual({ kind: 'signup', user: 'ada' });
    const delivered = await client.streamReadGroup(c, 'events', 'workers', 'w1', 10);
    expect(delivered.map((e) => e.id)).toEqual([id]);
    expect(await client.streamAck(c, 'events', 'workers', id)).toBe(1);
    expect(await client.streamReadGroup(c, 'events', 'workers', 'w1', 10)).toEqual([]);

    expect(await client.jsonSet(c, 'doc', { n: 1, tags: ['x'] })).toBe(true);
    expect(await client.jsonGet(c, 'doc')).toEqual({ n: 1, tags: ['x'] });
    expect(await client.jsonGet(c, 'doc', '$.tags')).toEqual([['x']]);
    expect(await client.jsonGet(c, 'nodoc')).toBeNull();

    expect(await client.bloomAdd(c, 'seen', 'u1')).toBe(true);
    expect(await client.bloomExists(c, 'seen', 'u1')).toBe(true);
    expect(await client.bloomExists(c, 'seen', 'u2')).toBe(false);

    await client.timeSeriesCreate(c, 'temp', { labels: { room: 'lab' } });
    await client.timeSeriesAdd(c, 'temp', 20, 60000);
    await client.timeSeriesAdd(c, 'temp', 22, 90000);
    expect(await client.timeSeriesRange(c, 'temp', '-', '+', { aggregation: 'avg', bucketMs: 60000 })).toEqual([{ timestamp: 60000, value: 21 }]);

    expect(await client.vectorAdd(c, 'vecs', 'a', [1, 0, 0])).toBe(true);
    await client.vectorAdd(c, 'vecs', 'b', [0, 1, 0]);
    const similar = await client.vectorSimilar(c, 'vecs', [1, 0, 0], 2);
    expect(similar[0].element).toBe('a');
    expect(similar[0].score).toBeCloseTo(1, 3);
    expect((await client.vectorSimilar(c, 'vecs', 'a', 2)).length).toBe(2);
  });

  it('passes base64 arguments and decodes base64 replies', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.executeCommandRequest(c, { key: 'bin', command: 'SADD', arguments: ['/w==', 'YQ=='], argumentEncoding: 'Base64' });
    const reply = await client.executeCommand(c, 'bin', 'SMEMBERS');
    expect(reply.replyEncoding).toBe('Base64');
    // SMEMBERS order is unspecified, as in Redis.
    const bytes = reply.asArray().map((r) => r.asBytes()![0]).sort((a, b) => a - b);
    expect(bytes).toEqual([97, 255]);
  });

  it('surfaces command errors with the Redis text', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.hashSet(c, 'h', { a: 1 });
    const wrong = await client.listPush(c, 'h', ['x']).catch((e: unknown) => e);
    expect(wrong).toBeInstanceOf(CommandError);
    expect((wrong as CommandError).redisMessage).toBe('WRONGTYPE Operation against a key holding the wrong kind of value');
    const blocked = await client.executeCommand(c, 'l', 'BLPOP', 0).catch((e: unknown) => e);
    expect(blocked).toBeInstanceOf(CommandNotAllowedError);
    expect((blocked as PepperXError).statusCode).toBe(400);
  });

  it('commits, aborts on a watched version, and reports runtime errors in place', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.executeCommand(c, 'stock', 'SET', 10);
    const before = await client.readValue(c, 'stock');

    const committed = await client.executeTransaction(c, {
      watch: [{ key: 'stock', version: before!.version }],
      commands: [
        { key: 'stock', command: 'DECRBY', arguments: [1] },
        { key: 'orders', command: 'RPUSH', arguments: ['order-1'] },
        { key: 'stock', command: 'LPUSH', arguments: ['x'] },
      ],
    });
    expect(committed.executed).toBe(true);
    expect(committed.replies![0].asInteger()).toBe(9);
    expect(committed.replies![1].asInteger()).toBe(1);
    expect(committed.replies![2].isError).toBe(true);
    expect(committed.replies![2].errorMessage).toMatch(/^WRONGTYPE/);

    const aborted = await client.executeTransaction(c, {
      watch: [{ key: 'stock', version: before!.version }],
      commands: [{ key: 'stock', command: 'DECRBY', arguments: [1] }],
    });
    expect(aborted).toEqual({ executed: false, replies: null });
    expect((await client.executeCommand(c, 'stock', 'GET')).asInteger()).toBe(9);

    const parse = await client
      .executeTransaction(c, { commands: [{ key: 'stock', command: 'INCR', arguments: [1, 2] }] })
      .catch((e: unknown) => e);
    expect(parse).toBeInstanceOf(CommandError);
    expect((parse as CommandError).redisMessage).toMatch(/^EXECABORT/);
  });

  it('runs the search wrappers', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.executeCommand(c, null, 'FT.CREATE', 'idx', 'ON', 'HASH', 'PREFIX', 1, 'doc:', 'SCHEMA', 'title', 'TEXT', 'NOSTEM', 'SORTABLE', 'city', 'TAG', 'SEPARATOR', ';');
    await client.hashSet(c, 'doc:1', { title: 'hello world' });
    expect(await client.listIndexes(c)).toContain('idx');
    expect((await client.indexInfo(c, 'idx')).isNull).toBe(false);
    const info = await client.searchIndexInfo(c, 'idx');
    expect([info.indexName, info.keyType, info.prefixes, info.attributes.length]).toEqual(['idx', 'HASH', ['doc:'], 2]);
    expect(info.attribute('title')!.hasFlag('NOSTEM') && info.attribute('title')!.sortable).toBe(true);
    expect(info.attribute('city')!.option('SEPARATOR')).toBe(';');
    const rest = await client.readIndexInfo(c, 'idx');
    expect([rest!.indexName, rest!.attributes.length]).toEqual(['idx', 2]);
    expect(await client.readIndexInfo(c, 'missing')).toBeNull();
    await expect(client.searchIndexInfo(c, 'missing')).rejects.toBeInstanceOf(CommandError);
    expect((await client.searchIndex(c, 'idx', 'hello')).isNull).toBe(false);
    expect((await client.aggregateIndex(c, 'idx', '*')).isNull).toBe(false);
  });
});

describe('backups', () => {
  it('creates, lists, reads, restores, and deletes a backup, or refuses in Memory mode', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.hashSet(c, 'h', { a: 1 });
    await client.writeObject(c, 's', new TextEncoder().encode('x'));

    if (mode === 'Memory') {
      await expect(client.createBackup({ container: c })).rejects.toBeInstanceOf(NotSupportedInModeError);
      await expect(client.listBackups()).rejects.toBeInstanceOf(NotSupportedInModeError);
      return;
    }

    const backup = await client.createBackup({ name: 'js-sdk', container: c });
    backups.push(backup.id);
    expect(backup.state).toBe('Completed');
    expect(backup.scope).toBe('Container');
    expect(backup.objectCount).toBe(2);

    const listed = await client.listBackups(1000, null, c);
    expect(listed.objects.map((b) => b.id)).toContain(backup.id);
    expect((await client.readBackup(backup.id))!.name).toBe('js-sdk');
    expect(await client.readBackup('bkp_doesnotexist')).toBeNull();

    const target = c + 'r';
    containers.push(target);
    const restored = await client.restoreBackup(backup.id, { targetContainer: target });
    expect(restored.objectsRestored).toBe(2);
    expect(restored.structuredRestored).toBe(1);
    expect(await client.hashGetAll(target, 'h')).toEqual({ a: '1' });

    const started = await client.createBackup({ container: c }, true);
    backups.push(started.id);
    expect(['Creating', 'Completed']).toContain(started.state);

    expect(await client.deleteBackup(backup.id)).toBe(true);
    expect(await client.deleteBackup(backup.id)).toBe(false);
  });
});

describe('typed values over WebSockets', () => {
  it('reads and writes values and runs commands and transactions', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const ws = await wsClient();
    try {
      if (adminReason === null) {
        // The node's own health fields; PepperX.Warden answers health itself.
        expect((await ws.healthInfo()).mode).toBe(mode);
        expect(await ws.mode()).toBe(mode);
      }

      const write = await ws.writeValue(c, 'l', new ListValue({ items: ['x', 'y', 'z'] }), { labels: ['ws'] });
      expect(write.valueType).toBe('List');
      const page = await ws.readValue(c, 'l', { offset: 1, count: 1 });
      expect(page!.memberCount).toBe(3);
      expect((page!.value as ListValue).items).toEqual(['y']);
      expect((await ws.readValueAs(c, 'l', 'List'))!.items).toEqual(['x', 'y', 'z']);

      await ws.writeObject(c, 's', new TextEncoder().encode('plain'));
      const str = await ws.readValue(c, 's');
      expect(str!.valueType).toBe('String');
      expect(new TextDecoder().decode(str!.data!)).toBe('plain');
      expect(await ws.readValue(c, 'missing')).toBeNull();

      expect(await ws.hashSet(c, 'h', { a: 1, b: 2 })).toBe(2);
      expect(await ws.hashGetAll(c, 'h')).toEqual({ a: '1', b: '2' });
      const result = await ws.executeTransaction(c, { commands: [{ key: 'n', command: 'INCR' }, { key: 'n', command: 'INCRBY', arguments: [4] }] });
      expect(result.replies!.map((r) => r.asInteger())).toEqual([1, 5]);

      await expect(ws.listPush(c, 'h', ['x'])).rejects.toBeInstanceOf(CommandError);
      const bad = await ws.writeValue(c, 'bad', { Type: 'SortedSet', Value: [{ Member: 'a', Score: 'x' }] }).catch((e: unknown) => e);
      expect((bad as InvalidValueEnvelopeError).jsonPath).toBe('$.Value[0].Score');
    } finally {
      await ws.close();
    }
  });

  it('delivers Modified events for structured changes', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    const ws = await wsClient();
    const received: ObjectNotification[] = [];
    ws.onNotification((n) => received.push(n));
    try {
      await ws.subscribe({ containers: [c] });
      await client.hashSet(c, 'h', { a: 1 });
      await waitFor(() => received.some((n) => n.event.eventType === 'Modified'));
      const modified = received.find((n) => n.event.eventType === 'Modified')!;
      expect(modified.event.valueType).toBe('Hash');
      expect(modified.event.command).toBe('hset');
      expect(modified.event.version).toBeGreaterThan(0);
    } finally {
      await ws.close();
    }
  });

  it('runs backups over WebSockets, or refuses them in Memory mode', async (ctx) => {
    need(ctx);
    const c = await newContainer();
    await client.hashSet(c, 'h', { a: 1 });
    const ws = await wsClient();
    try {
      if (mode === 'Memory') {
        await expect(ws.createBackup({ container: c })).rejects.toBeInstanceOf(NotSupportedInModeError);
        return;
      }
      const backup = await ws.createBackup({ container: c, name: 'js-ws' });
      backups.push(backup.id);
      expect(backup.state).toBe('Completed');
      expect((await ws.listBackups(1000, null, c)).objects.map((b) => b.id)).toContain(backup.id);
      expect((await ws.readBackup(backup.id))!.id).toBe(backup.id);
      const target = c + 'w';
      containers.push(target);
      const restored = await ws.restoreBackup(backup.id, { targetContainer: target });
      expect(restored.backupId).toBe(backup.id);
      expect(await ws.deleteBackup(backup.id)).toBe(true);
    } finally {
      await ws.close();
    }
  });

  it('reads memory statistics with the Memory operation', async (ctx) => {
    needAdmin(ctx);
    const ws = await wsClient(3000);
    try {
      const stats = await ws.memoryStatistics();
      if (mode === 'Durable') {
        expect(stats.applicable).toBe(false);
        return;
      }
      expect(stats.applicable).toBe(true);
      expect(stats.maxMemoryBytes).toBeGreaterThan(0);
    } finally {
      await ws.close();
    }
  });

  it('reads top keys and changes memory settings with MemoryTopKeys and MemoryUpdate', async (ctx) => {
    needAdmin(ctx);
    const c = await newContainer();
    const ws = await wsClient();
    try {
      await ws.hashSet(c, 'big', { a: 'x'.repeat(2048) });
      const top = await ws.topKeys(5, c, 'Hash');
      if (mode === 'Durable') {
        expect([top.applicable, top.keys.length]).toEqual([false, 0]);
        await expect(ws.updateMemory({ evictionSampleSize: 5 })).rejects.toBeInstanceOf(NotSupportedInModeError);
        return;
      }
      expect(top.applicable).toBe(true);
      expect(top.keys.some((k) => k.key === 'big' && k.bytes >= 2048)).toBe(true);
      expect((await ws.topKeys(5, c, 'Stream')).keys).toEqual([]);
      const before = await ws.memoryStatistics();
      try {
        const after = await ws.updateMemory({ activeExpirySampleSize: 25 });
        expect(after.activeExpirySampleSize).toBe(25);
      } finally {
        await ws.updateMemory({ activeExpirySampleSize: before.activeExpirySampleSize });
      }
    } finally {
      await ws.close();
    }
  });
});
