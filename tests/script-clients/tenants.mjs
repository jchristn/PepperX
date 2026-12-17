#!/usr/bin/env node
// BullMQ for two tenants of PepperX.Warden at once, with the same queue name, key prefix, job IDs, and database number.
// Each tenant must see its own jobs only. Exits 0 when every check passes.
//
//   PEPPERX_RESP_PASSWORD_A=<token of tenant A> PEPPERX_RESP_PASSWORD_B=<token of tenant B> node tenants.mjs --port 6379

import { deepStrictEqual, rejects } from "node:assert";
import { Queue, QueueEvents, Worker } from "bullmq";
import Redis from "ioredis";

const at = process.argv.indexOf("--port");
const port = at < 0 ? 6379 : Number(process.argv[at + 1]);
const jobs = 100;

async function tenant(name, password) {
  const connection = { host: "127.0.0.1", port, db: 0, password, maxRetriesPerRequest: null };
  const seen = [];
  const queue = new Queue("orders", { connection });
  const events = new QueueEvents("orders", { connection });
  const worker = new Worker("orders", async (job) => { seen.push(job.data); return name + ":" + job.data.n; }, { connection, concurrency: 5 });
  worker.on("error", (e) => { throw e; });
  await Promise.all([queue.waitUntilReady(), events.waitUntilReady(), worker.waitUntilReady()]);
  return { name, connection, seen, queue, events, worker };
}

async function run(t) {
  const added = await t.queue.addBulk(Array.from({ length: jobs }, (_, n) => ({ name: "order", data: { owner: t.name, n }, opts: { jobId: "job-" + n } })));
  const results = await Promise.all(added.map((job) => job.waitUntilFinished(t.events, 30000)));
  deepStrictEqual(results, Array.from({ length: jobs }, (_, n) => t.name + ":" + n), t.name + " gets its own results");
  deepStrictEqual(t.seen.length, jobs, t.name + " does each job once");
  deepStrictEqual(t.seen.every((data) => data.owner === t.name), true, t.name + " sees no foreign job");
}

const tenants = await Promise.all([tenant("a", process.env.PEPPERX_RESP_PASSWORD_A), tenant("b", process.env.PEPPERX_RESP_PASSWORD_B)]);
await Promise.all(tenants.map(run));

// One tenant removes its queue; the other keeps its jobs.
const [a, b] = tenants;
await Promise.all(tenants.flatMap((t) => [t.worker.close(), t.events.close()]));
await a.queue.obliterate({ force: true });
deepStrictEqual(await a.queue.getCompletedCount(), 0);
deepStrictEqual(await b.queue.getCompletedCount(), jobs);

const client = new Redis(a.connection);
await rejects(client.call("PEPPERX.SCRIPTCONTEXT", "{}"), /NOPERM/);
await client.quit();
await b.queue.obliterate({ force: true });
await Promise.all(tenants.map((t) => t.queue.close()));
console.log("two tenants passed");
