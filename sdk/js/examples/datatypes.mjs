/**
 * A data-types walkthrough of the PepperX JavaScript SDK against a live node, in either mode.
 *
 * Build the SDK first (`npm run build`), then:
 *   node examples/datatypes.mjs
 *
 * Point it at a node with PEPPERX_URL and PEPPERX_WS_URL.
 */

import WebSocket from 'ws';

import {
  NotSupportedInModeError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  SortedSetValue,
  formatKey,
  keyOf,
} from '../dist/index.js';

const REST_URL = process.env.PEPPERX_URL ?? 'http://127.0.0.1:8000';
const WS_URL = process.env.PEPPERX_WS_URL ?? 'ws://127.0.0.1:8002/';

const container = `jstypes${Math.random().toString(36).slice(2, 12)}`;

const step = (message) => console.log(`> ${message}`);
const detail = (message) => console.log(`    ${message}`);

async function leaderboard(client) {
  step('Leaderboard: a sorted set');
  await client.sortedSetAdd(container, 'leaderboard', { ada: 120, grace: 99.5, linus: 87 });
  await client.sortedSetIncrementBy(container, 'leaderboard', 'grace', 30);
  for (const [rank, entry] of (await client.sortedSetRange(container, 'leaderboard', 0, 2, true)).entries()) {
    detail(`#${rank + 1} ${entry.member} (${entry.score})`);
  }
  const board = await client.readValueAs(container, 'leaderboard', 'SortedSet');
  detail(`read back as a ${board.type} envelope with ${board.count} members`);
}

async function session(client) {
  step('Session: a hash with field expiry');
  await client.hashSet(container, 'session:42', { user: 'ada', cart: 3, token: 'abc123' });
  await client.hashIncrementBy(container, 'session:42', 'cart', 1);
  await client.executeCommand(container, 'session:42', 'HEXPIRE', 1800, 'FIELDS', 1, 'token');
  const value = await client.readValueAs(container, 'session:42', 'Hash');
  detail(`fields: ${JSON.stringify(value.fields)}`);
  detail(`token expires ${value.fieldExpiresUtc.token?.toISOString()}`);
}

async function jobs(client) {
  step('Job queue: a list');
  await client.listPush(container, 'jobs', ['resize:1', 'resize:2', 'resize:3']);
  detail(`took ${await client.listPop(container, 'jobs')}, ${await client.listLength(container, 'jobs')} left`);
}

async function events(client) {
  step('Event stream with a consumer group');
  await client.streamCreateGroup(container, 'events', 'workers');
  await client.streamAdd(container, 'events', { kind: 'signup', user: 'ada' });
  await client.streamAdd(container, 'events', { kind: 'order', user: 'grace' });
  const delivered = await client.streamReadGroup(container, 'events', 'workers', 'worker-1', 10);
  for (const entry of delivered) detail(`${entry.id} ${JSON.stringify(entry.fieldMap())}`);
  detail(`acknowledged ${await client.streamAck(container, 'events', 'workers', ...delivered.map((e) => e.id))}`);
}

async function transfer(client) {
  step('Atomic transfer: a transaction with watch');
  await client.executeCommand(container, 'balance:ada', 'SET', 100);
  await client.executeCommand(container, 'balance:grace', 'SET', 20);
  const before = await client.readValue(container, 'balance:ada');
  const result = await client.executeTransaction(container, {
    watch: [{ key: 'balance:ada', version: before.version }],
    commands: [
      { key: 'balance:ada', command: 'DECRBY', arguments: [30] },
      { key: 'balance:grace', command: 'INCRBY', arguments: [30] },
    ],
  });
  detail(`executed ${result.executed}: ada ${result.replies[0].asInteger()}, grace ${result.replies[1].asInteger()}`);
  const stale = await client.executeTransaction(container, {
    watch: [{ key: 'balance:ada', version: before.version }],
    commands: [{ key: 'balance:ada', command: 'DECRBY', arguments: [30] }],
  });
  detail(`retry with the old version executed: ${stale.executed}`);
}

async function document(client) {
  step('JSON document');
  await client.jsonSet(container, 'profile:ada', { name: 'Ada', langs: ['en', 'fr'], visits: 1 });
  await client.executeCommand(container, 'profile:ada', 'JSON.NUMINCRBY', '$.visits', 1);
  detail(JSON.stringify(await client.jsonGet(container, 'profile:ada')));
}

async function bloom(client) {
  step('Bloom filter');
  await client.bloomReserve(container, 'seen', 0.01, 10000);
  await client.bloomAdd(container, 'seen', 'user:1');
  detail(`user:1 seen ${await client.bloomExists(container, 'seen', 'user:1')}, user:2 seen ${await client.bloomExists(container, 'seen', 'user:2')}`);
}

async function timeSeries(client) {
  step('Time series');
  await client.timeSeriesCreate(container, 'temp:lab', { retentionMs: 86400000, labels: { room: 'lab' } });
  const start = 1733400000000;
  for (let i = 0; i < 6; i++) await client.timeSeriesAdd(container, 'temp:lab', 20 + i, start + i * 30000);
  for (const sample of await client.timeSeriesRange(container, 'temp:lab', '-', '+', { aggregation: 'avg', bucketMs: 60000 })) {
    detail(`${new Date(sample.timestamp).toISOString()} avg ${sample.value}`);
  }
}

async function vectors(client) {
  step('Vector similarity');
  await client.vectorAdd(container, 'docs', 'doc:cats', [0.9, 0.1, 0.0], { topic: 'cats' });
  await client.vectorAdd(container, 'docs', 'doc:dogs', [0.8, 0.3, 0.1], { topic: 'dogs' });
  await client.vectorAdd(container, 'docs', 'doc:cars', [0.0, 0.2, 0.9], { topic: 'cars' });
  for (const match of await client.vectorSimilar(container, 'docs', [1, 0, 0], 2)) {
    detail(`${match.element} ${match.score.toFixed(3)}`);
  }
}

async function envelopes(client) {
  step('Writing an envelope directly');
  await client.writeValue(container, 'podium', new SortedSetValue({ entries: [{ member: 'gold', score: 1 }, { member: 'silver', score: 2 }] }));
  const page = await client.readValue(container, 'podium', { offset: 1, count: 1 });
  detail(`page of ${page.memberCount}: ${JSON.stringify(page.value.entries)}`);
}

async function backups(client, mode) {
  step('Backups');
  try {
    const backup = await client.createBackup({ name: 'walkthrough', container });
    detail(`backup ${backup.id}: ${backup.state}, ${backup.objectCount} objects`);
    const restored = await client.restoreBackup(backup.id, { targetContainer: `${container}r` });
    detail(`restored ${restored.objectsRestored} objects (${restored.structuredRestored} structured) into ${container}r`);
    await client.deleteBackup(backup.id);
    await client.deleteContainer(`${container}r`, true);
  } catch (error) {
    if (!(error instanceof NotSupportedInModeError)) throw error;
    detail(`skipped in ${mode} mode: ${error.message}`);
  }
}

async function snapshots(client, mode) {
  step('Snapshots and clones');
  try {
    const snap = await client.createSnapshot(container, { name: 'walkthrough' });
    detail(`snapshot ${snap.id}: ${snap.state}, ${snap.objectCount} objects as of ${snap.asOfUtc?.toISOString()}`);
    await client.cloneSnapshot(container, snap.name, { name: `${container}c` });
    const clone = await client.waitForClone(`${container}c`, { pollMs: 500, timeoutMs: 300_000 });
    detail(`clone ${clone.containerName}: ${clone.state}, ${clone.copiedObjects} objects copied`);
    await client.deleteContainer(`${container}c`, true);
    await client.deleteSnapshot(container, snap.name);
  } catch (error) {
    if (!(error instanceof NotSupportedInModeError)) throw error;
    detail(`skipped in ${mode} mode: ${error.message}`);
  }
}

async function websocket() {
  step('The same surface over WebSockets');
  const ws = new PepperXWebsocketClient(WS_URL, { WebSocketImpl: WebSocket });
  await ws.connect();
  try {
    await ws.hashSet(container, 'ws:hash', { via: 'websocket' });
    detail(JSON.stringify(await ws.hashGetAll(container, 'ws:hash')));
  } finally {
    await ws.close();
  }
}

async function binaryKeys(client) {
  step('Binary keys and the empty key');
  const raw = new Uint8Array([0xff, 0x00, 0x61]);
  await client.executeCommand(container, raw, 'SET', 'binary');
  await client.executeCommand(container, '', 'SET', 'empty');
  detail(`GET ${formatKey(raw)} -> ${(await client.executeCommand(container, raw, 'GET')).asString()}`);
  detail(`GET "" -> ${(await client.executeCommand(container, '', 'GET')).asString()}`);

  await client.writeObject(container, new Uint8Array([0x80]), 'object at byte 0x80');
  const page = await client.enumerateObjects(container, { maxResults: 1000 });
  for (const o of page.objects.filter((o) => o.key === null || o.key === '')) {
    detail(`listed ${formatKey(o)} (key ${o.key === null ? 'null, bytes in keyBytes' : '""'})`);
  }

  try {
    await client.readObject(container, '');
  } catch (error) {
    if (!(error instanceof PepperXError)) throw error;
    detail(`object route refused the empty key: ${error.message}`);
  }
  for (const o of page.objects.filter((o) => o.key === null)) await client.deleteObject(container, keyOf(o));
  await client.executeCommand(container, '', 'DEL');
}

async function main() {
  console.log('PepperX JavaScript SDK: data types');
  console.log(`  REST      : ${REST_URL}`);
  console.log(`  WebSockets: ${WS_URL}`);
  console.log();

  const client = new PepperXClient(REST_URL);
  try {
    const mode = await client.mode();
    step(`Node is in ${mode} mode`);
    await client.createContainer(container);
    try {
      await leaderboard(client);
      await session(client);
      await jobs(client);
      await events(client);
      await transfer(client);
      await document(client);
      await bloom(client);
      await timeSeries(client);
      await vectors(client);
      await envelopes(client);
      await binaryKeys(client);
      await backups(client, mode);
      await snapshots(client, mode);
      await websocket();
    } finally {
      await client.deleteContainer(container, true);
    }
    console.log();
    console.log('Walkthrough complete.');
    return 0;
  } catch (error) {
    console.log();
    if (error instanceof PepperXError) {
      console.log(`PepperX returned an error: ${error.errorType} (${error.statusCode}) ${error.message}`);
    } else {
      console.log(`Failed: ${error.message}`);
      console.log('Is a PepperX node running? Set PEPPERX_URL to point at one.');
    }
    return 1;
  }
}

process.exit(await main());
