#!/usr/bin/env node
// ioredis defineCommand, BullMQ, and node-redlock against PepperX. All are built on Lua scripts (EVALSHA with an EVAL fallback).
//
// Run it against a real Redis first to confirm the expectations, then against PepperX. Exits 0 when every check passes.
//
//   cd tests/script-clients && npm ci
//   node check.mjs --port 6379 --db 12
//
// With --peer host:port, the second half of every check (workers, events, the other owner of a lock) connects there: the
// other node of a Durable cluster. tests/script-matrix runs it that way. Without it, everything uses one address.
//
// Through PepperX.Warden, set PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD in the environment.
//
// Every key starts with a fresh random prefix and is deleted at the end.

import { randomBytes } from "node:crypto";
import { deepStrictEqual, ok, rejects } from "node:assert";
import { FlowProducer, Queue, QueueEvents, Worker } from "bullmq";
import Redis from "ioredis";
import redlockModule from "redlock";

const Redlock = redlockModule.default ?? redlockModule;
const option = (name, fallback) => {
  const at = process.argv.indexOf("--" + name);
  return at < 0 ? fallback : process.argv[at + 1];
};
const connection = {
  host: option("host", "127.0.0.1"),
  port: Number(option("port", "6379")),
  db: Number(option("db", "0")),
  username: process.env.PEPPERX_RESP_USER || undefined,
  password: process.env.PEPPERX_RESP_PASSWORD || undefined,
  maxRetriesPerRequest: null,
};
const peerAddress = option("peer", connection.host + ":" + connection.port);
const peer = {
  ...connection,
  host: peerAddress.slice(0, peerAddress.lastIndexOf(":")),
  port: Number(peerAddress.slice(peerAddress.lastIndexOf(":") + 1)),
};
const prefix = "sc" + randomBytes(4).toString("hex");
const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function until(what, condition, ms = 20000) {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    if (await condition()) return;
    await pause(25);
  }
  throw new Error("timed out: " + what);
}

async function withQueue(name, handler, options, body) {
  const queue = new Queue(name, { connection, prefix });
  const worker = new Worker(name, handler, { connection: peer, prefix, ...options });
  const events = new QueueEvents(name, { connection: peer, prefix });
  worker.on("error", (e) => { throw e; });
  await Promise.all([queue.waitUntilReady(), worker.waitUntilReady(), events.waitUntilReady()]);
  try {
    await body(queue, worker, events);
  } finally {
    await worker.close();
    await events.close();
    await queue.obliterate({ force: true });
    await queue.close();
  }
}

const checks = {
  "ioredis: defineCommand, on both connections and in a transaction": async () => {
    const clients = [new Redis({ ...connection, keyPrefix: prefix + ":" }), new Redis({ ...peer, keyPrefix: prefix + ":" })];
    try {
      for (const client of clients) {
        client.defineCommand("addUpTo", { numberOfKeys: 1, lua: "local n = redis.call('incrby', KEYS[1], ARGV[1]) if n > tonumber(ARGV[2]) then redis.call('decrby', KEYS[1], ARGV[1]) return {err = 'LIMIT over ' .. ARGV[2]} end return n" });
        client.defineCommand("echoAll", { lua: "return {KEYS[1], ARGV[1], #KEYS, #ARGV, false, 3.9}" });
        client.defineCommand("readOnly", { numberOfKeys: 1, readOnly: true, lua: "return redis.call('get', KEYS[1])" });
      }
      const [first, second] = clients;
      deepStrictEqual(await first.addUpTo("n", 5, 20), 5);
      deepStrictEqual(await second.addUpTo("n", 5, 20), 10);
      await rejects(second.addUpTo("n", 50, 20), /LIMIT over 20/);
      deepStrictEqual(await first.readOnly("n"), "10", "the refused call changed nothing");
      deepStrictEqual(await second.echoAll(1, "k", "v"), [prefix + ":k", "v", 1, 1, null, 3]);
      deepStrictEqual((await first.echoAllBuffer(1, "k", Buffer.from([0, 255])))[1], Buffer.from([0, 255]), "binary arguments");
      deepStrictEqual(await second.multi().addUpTo("n", 1, 20).addUpTo("n", 1, 20).exec(), [[null, 11], [null, 12]], "in MULTI");
      await first.script("FLUSH");
      deepStrictEqual(await second.pipeline().addUpTo("n", 1, 20).addUpTo("n", 1, 20).exec(), [[null, 13], [null, 14]], "in a pipeline after SCRIPT FLUSH on the other connection");
      deepStrictEqual((await Promise.all(Array.from({ length: 200 }, (_, i) => clients[i % 2].addUpTo("many", 1, 1000)))).sort((a, b) => a - b), Array.from({ length: 200 }, (_, i) => i + 1), "200 concurrent calls");
    } finally {
      await Promise.all(clients.map((client) => client.quit()));
    }
  },
  "redlock: acquire, refuse, extend, release": async () => {
    const client = new Redis(connection);
    const other = new Redis(peer);
    const locks = new Redlock([client], { retryCount: 0 });
    const others = new Redlock([other], { retryCount: 0 });
    locks.on("error", () => {});
    others.on("error", () => {});
    try {
      const keys = [prefix + ":lock1", prefix + ":lock2"];
      let lock = await locks.acquire(keys, 5000);
      await rejects(others.acquire([keys[1]], 5000), "a held lock is refused");
      lock = await lock.extend(10000);
      ok((await other.pttl(keys[0])) > 5000, "extended");
      await lock.release();
      deepStrictEqual(await other.exists(...keys), 0, "released");
      await (await others.acquire(keys, 5000)).release();
    } finally {
      await other.quit();
      await client.quit();
    }
  },
  "redlock: a counter under contention": async () => {
    const client = new Redis(connection);
    const other = new Redis(peer);
    const owners = [client, other].map((c) => new Redlock([c], { retryCount: -1, retryDelay: 10, retryJitter: 10 }));
    owners.forEach((locks) => locks.on("error", () => {}));
    const key = prefix + ":counter";
    try {
      await Promise.all(Array.from({ length: 20 }, async (_, i) => {
        const lock = await owners[i % 2].acquire([prefix + ":guard"], 10000);
        await [client, other][i % 2].set(key, Number((await [client, other][i % 2].get(key)) ?? 0) + 1);
        await lock.release();
      }));
      deepStrictEqual(await client.get(key), "20");
    } finally {
      await client.del(key);
      await other.quit();
      await client.quit();
    }
  },
  "bullmq: 200 jobs, each done once": async () => {
    const seen = new Map();
    await withQueue("basic", async (job) => { seen.set(job.data.n, (seen.get(job.data.n) ?? 0) + 1); return job.data.n * 2; }, { concurrency: 10 }, async (queue, worker, events) => {
      const first = await queue.add("double", { n: -1 });
      deepStrictEqual(await first.waitUntilFinished(events, 10000), -2, "the result");
      await queue.addBulk(Array.from({ length: 200 }, (_, n) => ({ name: "double", data: { n } })));
      await until("200 jobs", async () => (await queue.getCompletedCount()) === 201);
      deepStrictEqual([...seen.values()].every((count) => count === 1) && seen.size === 201, true, "each once");
    });
  },
  "bullmq: retries, failure, and progress": async () => {
    let tries = 0;
    await withQueue("retry", async (job) => {
      await job.updateProgress(50);
      if (job.name === "bad") throw new Error("always");
      if (++tries < 3) throw new Error("not yet");
      return "done";
    }, {}, async (queue, worker, events) => {
      const job = await queue.add("flaky", {}, { attempts: 3, backoff: { type: "fixed", delay: 50 } });
      deepStrictEqual(await job.waitUntilFinished(events, 10000), "done");
      const bad = await queue.add("bad", {}, { attempts: 1 });
      await rejects(bad.waitUntilFinished(events, 10000), /always/);
      deepStrictEqual(await bad.getState(), "failed");
      deepStrictEqual((await queue.getJob(job.id)).progress, 50);
    });
  },
  "bullmq: delay, priority, pause, and deduplication": async () => {
    const order = [];
    await withQueue("order", async (job) => { order.push(job.data.n); }, { concurrency: 1, autorun: true }, async (queue, worker, events) => {
      await queue.pause();
      await queue.add("p", { n: 3 }, { priority: 3 });
      await queue.add("p", { n: 1 }, { priority: 1 });
      await queue.add("p", { n: 2 }, { priority: 2 });
      await queue.add("same", { n: 9 }, { jobId: "only", priority: 9 });
      await queue.add("same", { n: 9 }, { jobId: "only", priority: 9 });
      await queue.resume();
      await until("priorities", async () => order.length === 4);
      deepStrictEqual(order, [1, 2, 3, 9]);
      const start = Date.now();
      const late = await queue.add("late", { n: 4 }, { delay: 500 });
      await late.waitUntilFinished(events, 10000);
      ok(Date.now() - start >= 450, "delayed");
    });
  },
  "bullmq: rate limit": async () => {
    let done = 0;
    await withQueue("rate", async () => { done++; }, { concurrency: 5, limiter: { max: 5, duration: 500 } }, async (queue) => {
      const start = Date.now();
      await queue.addBulk(Array.from({ length: 15 }, () => ({ name: "r", data: {} })));
      await until("15 jobs", async () => done === 15);
      ok(Date.now() - start >= 800, "limited: " + (Date.now() - start) + " ms");
    });
  },
  "bullmq: repeated jobs": async () => {
    const seen = [];
    await withQueue("repeat", async (job) => { seen.push(job.name + job.data.n); }, {}, async (queue) => {
      await queue.upsertJobScheduler("limited", { every: 200, limit: 3 }, { name: "limited", data: { n: 1 } });
      await until("3 runs", async () => seen.filter((s) => s === "limited1").length === 3);
      await queue.upsertJobScheduler("steady", { every: 200 }, { name: "steady", data: { n: 1 } });
      await until("2 runs", async () => seen.filter((s) => s === "steady1").length >= 2);
      await queue.upsertJobScheduler("steady", { every: 100 }, { name: "steady", data: { n: 2 } });
      await until("2 runs after the update", async () => seen.filter((s) => s === "steady2").length >= 2);
      deepStrictEqual(await queue.getJobSchedulersCount() >= 1, true, "listed");
      deepStrictEqual(await queue.removeJobScheduler("steady"), true, "removed");
      await pause(300);
      const count = seen.length;
      await pause(700);
      deepStrictEqual(seen.length, count, "no run after the removal");
      deepStrictEqual(seen.filter((s) => s === "limited1").length, 3, "the limit holds");
    });
  },
  "bullmq: a failed child": async () => {
    await withQueue("flowfail", async (job) => {
      if (job.name === "bad") throw new Error("child failed");
      return job.name;
    }, { concurrency: 4 }, async (queue, worker, events) => {
      const flows = new FlowProducer({ connection, prefix });
      const failing = await flows.add({ name: "parent", queueName: "flowfail", children: [{ name: "bad", data: {}, queueName: "flowfail", opts: { failParentOnFailure: true } }] });
      await rejects(failing.job.waitUntilFinished(events, 10000), /child .* failed/);
      const ignoring = await flows.add({ name: "parent", queueName: "flowfail", children: [{ name: "bad", data: {}, queueName: "flowfail", opts: { ignoreDependencyOnFailure: true } }, { name: "good", data: {}, queueName: "flowfail" }] });
      deepStrictEqual(await ignoring.job.waitUntilFinished(events, 10000), "parent");
      await flows.close();
    });
  },
  "bullmq: parent and children": async () => {
    await withQueue("flow", async (job) => {
      if (job.name === "child") return job.data.n;
      return Object.values(await job.getChildrenValues()).reduce((a, b) => a + b, 0);
    }, { concurrency: 4 }, async (queue, worker, events) => {
      const flows = new FlowProducer({ connection, prefix });
      const tree = await flows.add({ name: "parent", queueName: "flow", children: [1, 2, 3].map((n) => ({ name: "child", data: { n }, queueName: "flow" })) });
      deepStrictEqual(await tree.job.waitUntilFinished(events, 10000), 6);
      await flows.close();
    });
  },
};

let failed = 0;
for (const [name, check] of Object.entries(checks)) {
  try {
    await check();
    console.log("  PASS  " + name);
  } catch (e) {
    failed++;
    console.log("  FAIL  " + name + ": " + (e.stack ?? e));
  }
}
const left = new Redis(connection);
const keys = await left.keys(prefix + "*");
if (keys.length > 0) await left.del(...keys);
await left.quit();
console.log(Object.keys(checks).length - failed + " passed, " + failed + " failed");
process.exit(failed === 0 ? 0 : 1);
