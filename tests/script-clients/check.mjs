#!/usr/bin/env node
// BullMQ and node-redlock against PepperX. Both are built on Lua scripts (EVALSHA with an EVAL fallback).
//
// Run it against a real Redis first to confirm the expectations, then against PepperX. Exits 0 when every check passes.
//
//   cd tests/script-clients && npm ci
//   node check.mjs --port 6379 --db 12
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
  const worker = new Worker(name, handler, { connection, prefix, ...options });
  const events = new QueueEvents(name, { connection, prefix });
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
  "redlock: acquire, refuse, extend, release": async () => {
    const client = new Redis(connection);
    const locks = new Redlock([client], { retryCount: 0 });
    locks.on("error", () => {});
    try {
      const keys = [prefix + ":lock1", prefix + ":lock2"];
      let lock = await locks.acquire(keys, 5000);
      await rejects(locks.acquire([keys[1]], 5000), "a held lock is refused");
      lock = await lock.extend(10000);
      ok((await client.pttl(keys[0])) > 5000, "extended");
      await lock.release();
      deepStrictEqual(await client.exists(...keys), 0, "released");
    } finally {
      await client.quit();
    }
  },
  "redlock: a counter under contention": async () => {
    const client = new Redis(connection);
    const locks = new Redlock([client], { retryCount: -1, retryDelay: 10, retryJitter: 10 });
    locks.on("error", () => {});
    const key = prefix + ":counter";
    try {
      await Promise.all(Array.from({ length: 20 }, async () => {
        const lock = await locks.acquire([prefix + ":guard"], 10000);
        await client.set(key, Number((await client.get(key)) ?? 0) + 1);
        await lock.release();
      }));
      deepStrictEqual(await client.get(key), "20");
    } finally {
      await client.del(key);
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
