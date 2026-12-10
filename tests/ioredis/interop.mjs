#!/usr/bin/env node
// ioredis interop check for PepperX (M20-07, T-RIO).
//
// Drives every data-type family through ioredis (RESP2, which is all ioredis speaks), including pipelines and
// multi, and checks each reply against the value Redis gives. Run it against a real Redis first to confirm the
// expectations, then against PepperX. Exits 0 when every check passes and 1 on any mismatch.
//
//   cd tests/ioredis && npm install
//   node interop.mjs --port 6379
//   node interop.mjs --port 6391 --db 13        # the reference Redis of docker/compose.test.yaml
//
// Through PepperX.Warden, authenticate with a credential (AUTH <access key> <secret key>); the secret comes from the
// environment, never the command line:
//
//   PEPPERX_RESP_USER=<access key> PEPPERX_RESP_PASSWORD=<secret key> node interop.mjs --port 6379
//
// Every key starts with a fresh random prefix and is deleted at the end; the script never runs FLUSHDB, FLUSHALL,
// or CONFIG SET. Families the server does not implement yet (it answers "unknown command") are reported as SKIP and
// do not fail the run unless --strict is given.

import Redis from "ioredis";
import { randomBytes } from "node:crypto";
import { isDeepStrictEqual } from "node:util";

function parseArgs(argv) {
  const args = { host: "127.0.0.1", port: 6379, db: 0, strict: false, only: null };
  for (let i = 2; i < argv.length; i++) {
    const a = argv[i];
    if (a === "--host") args.host = argv[++i];
    else if (a === "--port") args.port = Number(argv[++i]);
    else if (a === "--db") args.db = Number(argv[++i]);
    else if (a === "--only") args.only = argv[++i].split(",");
    else if (a === "--strict") args.strict = true;
    else if (a === "-h" || a === "--help") {
      console.log("usage: node interop.mjs [--host h] [--port p] [--db n] [--only a,b] [--strict]");
      process.exit(0);
    } else {
      console.error("unknown option " + a);
      process.exit(2);
    }
  }
  return args;
}

// AUTH options from PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD (for PepperX.Warden); none when unset.
const auth = process.env.PEPPERX_RESP_PASSWORD
  ? { username: process.env.PEPPERX_RESP_USER || undefined, password: process.env.PEPPERX_RESP_PASSWORD }
  : {};

class Mismatch extends Error {}
class Skip extends Error {}

function eq(label, actual, expected) {
  if (!isDeepStrictEqual(actual, expected)) {
    throw new Mismatch(`${label}: expected ${JSON.stringify(expected)}, got ${JSON.stringify(actual)}`);
  }
}

function near(label, actual, expected, tolerance) {
  if (actual === null || actual === undefined || Math.abs(Number(actual) - Number(expected)) > tolerance) {
    throw new Mismatch(`${label}: expected ${expected} within ${tolerance}, got ${JSON.stringify(actual)}`);
  }
}

function truthy(label, value) {
  if (!value) throw new Mismatch(`${label}: expected a true value, got ${JSON.stringify(value)}`);
}

async function errorOf(promise) {
  try {
    await promise;
  } catch (err) {
    return err.message;
  }
  throw new Mismatch("expected an error");
}

const args = parseArgs(process.argv);
const prefix = "ior" + randomBytes(5).toString("hex") + ":";
let family = "";
const k = (name) => prefix + family + ":" + name;

const r = new Redis({ host: args.host, port: args.port, db: args.db, maxRetriesPerRequest: 1, lazyConnect: true, ...auth });

const families = {
  async strings() {
    eq("SET", await r.set(k("s"), "hello"), "OK");
    eq("GET", await r.get(k("s")), "hello");
    eq("APPEND", await r.append(k("s"), " world"), 11);
    eq("GETRANGE", await r.getrange(k("s"), 0, 4), "hello");
    eq("SET NX on existing", await r.set(k("s"), "x", "NX"), null);
    eq("INCR", await r.incr(k("n")), 1);
    eq("INCRBY", await r.incrby(k("n"), 41), 42);
    eq("INCRBYFLOAT", await r.incrbyfloat(k("n"), "1.5"), "43.5");
    eq("MSET", await r.mset(k("a"), "1", k("b"), "2"), "OK");
    eq("MGET", await r.mget(k("a"), k("b"), k("missing")), ["1", "2", null]);
    eq("GETDEL", await r.getdel(k("b")), "2");
    eq("SET EX", await r.set(k("e"), "v", "EX", 100), "OK");
    near("TTL", await r.ttl(k("e")), 100, 2);
    eq("binary", await (await r.set(k("bin"), Buffer.from([0, 255, 16])), r.getBuffer(k("bin"))), Buffer.from([0, 255, 16]));
    eq("INCR on text", await errorOf(r.incr(k("s"))), "ERR value is not an integer or out of range");
  },

  async bits() {
    eq("SETBIT", await r.setbit(k("b"), 7, 1), 0);
    eq("GETBIT", await r.getbit(k("b"), 7), 1);
    eq("BITCOUNT", await r.bitcount(k("b")), 1);
    eq("BITPOS", await r.bitpos(k("b"), 1), 7);
    eq("BITFIELD", await r.bitfield(k("bf"), "SET", "u8", 0, 200, "INCRBY", "u8", 0, 100, "GET", "u8", 0), [0, 44, 44]);
  },

  async hyperloglog() {
    eq("PFADD", await r.pfadd(k("h"), "a", "b", "c", "a"), 1);
    eq("PFCOUNT", await r.pfcount(k("h")), 3);
    await r.pfadd(k("h2"), "c", "d");
    eq("PFMERGE", await r.pfmerge(k("m"), k("h"), k("h2")), "OK");
    eq("PFCOUNT merged", await r.pfcount(k("m")), 4);
  },

  async keys() {
    await r.set(k("x"), "1");
    eq("EXISTS", await r.exists(k("x"), k("nope")), 1);
    eq("TYPE", await r.type(k("x")), "string");
    eq("RENAME", await r.rename(k("x"), k("y")), "OK");
    eq("COPY", await r.copy(k("y"), k("z")), 1);
    eq("EXPIRE", await r.expire(k("z"), 1000), 1);
    near("PTTL", await r.pttl(k("z")), 1000000, 3000);
    eq("PERSIST", await r.persist(k("z")), 1);
    eq("KEYS", (await r.keys(k("*"))).sort(), [k("y"), k("z")].sort());
    const scanned = [];
    await new Promise((resolve, reject) => {
      const stream = r.scanStream({ match: k("*"), count: 10 });
      stream.on("data", (keys) => scanned.push(...keys));
      stream.on("end", resolve);
      stream.on("error", reject);
    });
    eq("scanStream", [...new Set(scanned)].sort(), [k("y"), k("z")].sort());
    eq("DEL", await r.del(k("y"), k("z")), 2);
    await r.rpush(k("sort"), 3, 1, 2);
    eq("SORT", await r.sort(k("sort")), ["1", "2", "3"]);
  },

  async hashes() {
    eq("HSET", await r.hset(k("h"), { a: "1", b: "2", c: "3" }), 3);
    eq("HGET", await r.hget(k("h"), "a"), "1");
    eq("HGETALL", await r.hgetall(k("h")), { a: "1", b: "2", c: "3" });
    eq("HMGET", await r.hmget(k("h"), "a", "zz"), ["1", null]);
    eq("HINCRBY", await r.hincrby(k("h"), "a", 5), 6);
    eq("HDEL", await r.hdel(k("h"), "c"), 1);
    eq("HLEN", await r.hlen(k("h")), 2);
    eq("HEXPIRE", await r.call("HEXPIRE", k("h"), 100, "FIELDS", 2, "a", "nope"), [1, -2]);
    near("HTTL", (await r.call("HTTL", k("h"), "FIELDS", 1, "a"))[0], 100, 2);
    eq("HPERSIST", await r.call("HPERSIST", k("h"), "FIELDS", 1, "a"), [1]);
    eq("HGETDEL", await r.call("HGETDEL", k("h"), "FIELDS", 1, "b"), ["2"]);
  },

  async lists() {
    eq("RPUSH", await r.rpush(k("l"), "a", "b", "c"), 3);
    eq("LPUSH", await r.lpush(k("l"), "z"), 4);
    eq("LRANGE", await r.lrange(k("l"), 0, -1), ["z", "a", "b", "c"]);
    eq("LINDEX", await r.lindex(k("l"), -1), "c");
    eq("LSET", await r.lset(k("l"), 1, "A"), "OK");
    eq("LPOS", await r.lpos(k("l"), "b"), 2);
    eq("LPOP", await r.lpop(k("l")), "z");
    eq("RPOP count", await r.rpop(k("l"), 2), ["c", "b"]);
    eq("LMOVE", await r.lmove(k("l"), k("l2"), "LEFT", "RIGHT"), "A");
    eq("LLEN", await r.llen(k("l2")), 1);
    eq("LMPOP", await r.lmpop(2, k("empty"), k("l2"), "LEFT"), [k("l2"), ["A"]]);
  },

  async sets() {
    eq("SADD", await r.sadd(k("s"), "a", "b", "c"), 3);
    eq("SMEMBERS", (await r.smembers(k("s"))).sort(), ["a", "b", "c"]);
    eq("SISMEMBER", await r.sismember(k("s"), "a"), 1);
    await r.sadd(k("t"), "b", "c", "d");
    eq("SINTER", (await r.sinter(k("s"), k("t"))).sort(), ["b", "c"]);
    eq("SUNION", (await r.sunion(k("s"), k("t"))).sort(), ["a", "b", "c", "d"]);
    eq("SDIFF", await r.sdiff(k("s"), k("t")), ["a"]);
    eq("SINTERCARD", await r.sintercard(2, k("s"), k("t")), 2);
    eq("SMOVE", await r.smove(k("s"), k("t"), "a"), 1);
    eq("SCARD", await r.scard(k("t")), 4);
  },

  async sorted_sets() {
    eq("ZADD", await r.zadd(k("z"), 1, "a", 2, "b", 3, "c"), 3);
    eq("ZSCORE", await r.zscore(k("z"), "b"), "2");
    eq("ZINCRBY", await r.zincrby(k("z"), "2.5", "a"), "3.5");
    eq("ZRANGE", await r.zrange(k("z"), 0, -1), ["b", "c", "a"]);
    eq("ZRANGE WITHSCORES", await r.zrange(k("z"), 0, 0, "WITHSCORES"), ["b", "2"]);
    eq("ZRANGE BYSCORE", await r.zrange(k("z"), "(2", "+inf", "BYSCORE"), ["c", "a"]);
    eq("ZRANK", await r.zrank(k("z"), "c"), 1);
    eq("ZPOPMAX", await r.zpopmax(k("z")), ["a", "3.5"]);
    await r.zadd(k("z2"), 10, "c", 1, "d");
    eq("ZUNIONSTORE", await r.zunionstore(k("u"), 2, k("z"), k("z2")), 3);
    eq("ZRANGE union", await r.zrange(k("u"), 0, -1, "WITHSCORES"), ["d", "1", "b", "2", "c", "13"]);
    await r.zadd(k("lex"), 0, "a", 0, "b", 0, "c");
    eq("ZRANGEBYLEX", await r.zrangebylex(k("lex"), "[b", "+"), ["b", "c"]);
  },

  async geo() {
    eq("GEOADD", await r.geoadd(k("g"), 13.361389, 38.115556, "Palermo", 15.087269, 37.502669, "Catania"), 2);
    near("GEODIST", await r.geodist(k("g"), "Palermo", "Catania", "km"), 166.2742, 0.001);
    eq("GEOHASH", await r.geohash(k("g"), "Palermo"), ["sqc8b49rny0"]);
    eq("GEOSEARCH", await r.geosearch(k("g"), "FROMLONLAT", 15, 37, "BYRADIUS", 200, "km", "ASC"), ["Catania", "Palermo"]);
  },

  async streams() {
    eq("XADD", await r.xadd(k("x"), "1-1", "f", "1"), "1-1");
    eq("XADD 2", await r.xadd(k("x"), "1-2", "f", "2"), "1-2");
    eq("XLEN", await r.xlen(k("x")), 2);
    eq("XRANGE", await r.xrange(k("x"), "-", "+"), [["1-1", ["f", "1"]], ["1-2", ["f", "2"]]]);
    eq("XGROUP CREATE", await r.xgroup("CREATE", k("x"), "g", "0"), "OK");
    eq("XREADGROUP", await r.xreadgroup("GROUP", "g", "c1", "COUNT", 1, "STREAMS", k("x"), ">"), [[k("x"), [["1-1", ["f", "1"]]]]]);
    eq("XPENDING", (await r.xpending(k("x"), "g"))[0], 1);
    eq("XACK", await r.xack(k("x"), "g", "1-1"), 1);
    eq("XTRIM", await r.xtrim(k("x"), "MAXLEN", 1), 1);
  },

  async pipelines() {
    const pipe = r.pipeline();
    for (let i = 0; i < 100; i++) pipe.rpush(k("pl"), i);
    pipe.llen(k("pl"));
    pipe.lrange(k("pl"), 0, 2);
    const results = await pipe.exec();
    eq("pipeline errors", results.filter(([err]) => err).length, 0);
    eq("pipeline LLEN", results[100][1], 100);
    eq("pipeline LRANGE", results[101][1], ["0", "1", "2"]);
  },

  async multi() {
    const results = await r.multi().set(k("t"), "1").incr(k("t")).get(k("t")).exec();
    eq("MULTI/EXEC", results, [[null, "OK"], [null, 2], [null, "2"]]);
    await r.set(k("w"), "5");
    await r.watch(k("w"));
    const value = Number(await r.get(k("w")));
    eq("WATCH transaction", await r.multi().set(k("w"), value + 1).exec(), [[null, "OK"]]);
    eq("WATCH result", await r.get(k("w")), "6");
  },

  async pubsub() {
    const sub = new Redis({ host: args.host, port: args.port, db: args.db, maxRetriesPerRequest: 1, ...auth });
    try {
      const channel = k("chan");
      const received = new Promise((resolve) => sub.on("message", (ch, message) => resolve([ch, message])));
      await sub.subscribe(channel);
      eq("PUBLISH", await r.publish(channel, "hello"), 1);
      const timeout = new Promise((_, reject) => setTimeout(() => reject(new Mismatch("no message within 5 s")), 5000));
      eq("message", await Promise.race([received, timeout]), [channel, "hello"]);
    } finally {
      sub.disconnect();
    }
  },

  async json() {
    eq("JSON.SET", await r.call("JSON.SET", k("j"), "$", JSON.stringify({ a: 1, b: [1, 2] })), "OK");
    eq("JSON.GET", JSON.parse(await r.call("JSON.GET", k("j"))), { a: 1, b: [1, 2] });
    eq("JSON.NUMINCRBY", await r.call("JSON.NUMINCRBY", k("j"), "$.a", 2), "[3]");
    eq("JSON.ARRAPPEND", await r.call("JSON.ARRAPPEND", k("j"), "$.b", 3), [3]);
    eq("JSON.TYPE", await r.call("JSON.TYPE", k("j"), "$.b"), ["array"]);
    eq("TYPE json", await r.type(k("j")), "ReJSON-RL");
  },

  async bloom() {
    eq("BF.RESERVE", await r.call("BF.RESERVE", k("bf"), 0.01, 1000), "OK");
    eq("BF.MADD", await r.call("BF.MADD", k("bf"), "a", "b", "a"), [1, 1, 0]);
    eq("BF.EXISTS", await r.call("BF.EXISTS", k("bf"), "a"), 1);
    eq("BF.CARD", await r.call("BF.CARD", k("bf")), 2);
    eq("TYPE bloom", await r.type(k("bf")), "MBbloom--");
  },

  async cuckoo() {
    eq("CF.ADD", await r.call("CF.ADD", k("cf"), "a"), 1);
    eq("CF.COUNT", await r.call("CF.COUNT", k("cf"), "a"), 1);
    eq("CF.DEL", await r.call("CF.DEL", k("cf"), "a"), 1);
    eq("TYPE cuckoo", await r.type(k("cf")), "MBbloomCF");
  },

  async countmin() {
    eq("CMS.INITBYDIM", await r.call("CMS.INITBYDIM", k("cms"), 2000, 5), "OK");
    eq("CMS.INCRBY", await r.call("CMS.INCRBY", k("cms"), "a", 3, "b", 1), [3, 1]);
    eq("CMS.QUERY", await r.call("CMS.QUERY", k("cms"), "a", "zz"), [3, 0]);
  },

  async topk() {
    eq("TOPK.RESERVE", await r.call("TOPK.RESERVE", k("tk"), 2, 1000, 7, 0.9), "OK");
    await r.call("TOPK.ADD", k("tk"), "a", "a", "a", "b", "b", "c");
    eq("TOPK.LIST", await r.call("TOPK.LIST", k("tk")), ["a", "b"]);
  },

  async tdigest() {
    eq("TDIGEST.CREATE", await r.call("TDIGEST.CREATE", k("td")), "OK");
    eq("TDIGEST.ADD", await r.call("TDIGEST.ADD", k("td"), 1, 2, 3, 4, 5), "OK");
    eq("TDIGEST.QUANTILE", await r.call("TDIGEST.QUANTILE", k("td"), 0.5), ["3"]);
    eq("TDIGEST.MAX", await r.call("TDIGEST.MAX", k("td")), "5");
  },

  async timeseries() {
    const label = prefix.replace(":", "");
    eq("TS.CREATE", await r.call("TS.CREATE", k("ts"), "LABELS", "run", label), "OK");
    eq("TS.ADD", await r.call("TS.ADD", k("ts"), 1000, 1.5), 1000);
    await r.call("TS.MADD", k("ts"), 2000, 2.5, k("ts"), 3000, 3.5);
    eq("TS.RANGE", await r.call("TS.RANGE", k("ts"), "-", "+"), [[1000, "1.5"], [2000, "2.5"], [3000, "3.5"]]);
    eq("TS.QUERYINDEX", await r.call("TS.QUERYINDEX", "run=" + label), [k("ts")]);
    eq("TYPE timeseries", await r.type(k("ts")), "TSDB-TYPE");
  },

  async vectorsets() {
    eq("VADD", await r.call("VADD", k("v"), "VALUES", 3, 1, 0, 0, "a"), 1);
    await r.call("VADD", k("v"), "VALUES", 3, 0, 1, 0, "b");
    await r.call("VADD", k("v"), "VALUES", 3, 0.9, 0.1, 0, "c");
    eq("VCARD", await r.call("VCARD", k("v")), 3);
    eq("VSIM", await r.call("VSIM", k("v"), "VALUES", 3, 1, 0, 0, "COUNT", 2), ["a", "c"]);
    eq("TYPE vectorset", await r.type(k("v")), "vectorset");
  },

  async search() {
    // Redis creates indexes in database 0 only.
    const s = new Redis({ host: args.host, port: args.port, db: 0, maxRetriesPerRequest: 1, ...auth });
    const index = k("idx");
    try {
      try {
        await s.call("FT.CREATE", index, "ON", "HASH", "PREFIX", 1, k("doc:"), "SCHEMA", "title", "TEXT", "price", "NUMERIC");
      } catch (err) {
        if (/unknown command/i.test(err.message)) throw new Skip("FT.CREATE: " + err.message.split(",")[0]);
        throw err;
      }
      await s.hset(k("doc:1"), { title: "red apple", price: 3 });
      await s.hset(k("doc:2"), { title: "green apple", price: 5 });
      let total = 0;
      for (let i = 0; i < 50 && total !== 2; i++) {
        total = (await s.call("FT.SEARCH", index, "apple", "NOCONTENT"))[0];
        if (total !== 2) await new Promise((res) => setTimeout(res, 200));
      }
      eq("FT.SEARCH", total, 2);
      eq("FT.SEARCH numeric", (await s.call("FT.SEARCH", index, "@price:[0 4]", "NOCONTENT"))[0], 1);
    } finally {
      try { await s.call("FT.DROPINDEX", index); } catch { /* best effort */ }
      for (const key of await s.keys(prefix + "*")) await s.del(key);
      s.disconnect();
    }
  },
};

async function main() {
  try {
    await r.connect();
    await r.ping();
  } catch (err) {
    console.error(`cannot reach ${args.host}:${args.port}: ${err.message}`);
    process.exit(2);
  }
  console.log(`RESP2 (ioredis) against ${args.host}:${args.port} db ${args.db} (prefix ${prefix})`);
  let failures = 0;
  let skips = 0;
  const names = args.only ?? Object.keys(families);
  try {
    for (const name of names) {
      family = name;
      const started = Date.now();
      try {
        await families[name]();
        console.log(`  PASS  ${name.padEnd(12)} ${String(Date.now() - started).padStart(6)} ms`);
      } catch (err) {
        if (err instanceof Skip || /unknown command/i.test(err.message)) {
          skips++;
          console.log(`  SKIP  ${name.padEnd(12)} not implemented by this server: ${err.message.split(",")[0]}`);
        } else {
          failures++;
          console.log(`  FAIL  ${name.padEnd(12)} ${err.message}`);
        }
      }
    }
  } finally {
    for (const key of await r.keys(prefix + "*")) await r.del(key);
    r.disconnect();
  }
  console.log(`${failures} failed, ${skips} skipped`);
  process.exit(failures > 0 || (args.strict && skips > 0) ? 1 : 0);
}

main();
