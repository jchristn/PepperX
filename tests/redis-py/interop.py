#!/usr/bin/env python3
"""redis-py interop check for PepperX (M20-07, T-RIO).

Drives every data-type family through redis-py's own command helpers, under RESP2 and RESP3, and checks each
reply against the value Redis gives. Run it against a real Redis first to confirm the expectations, then against
PepperX. Exits 0 when every check passes and 1 on any mismatch.

    python3 -m pip install "redis>=6"
    python3 tests/redis-py/interop.py --port 6379
    python3 tests/redis-py/interop.py --port 6391 --db 13      # the reference Redis of docker/compose.test.yaml

Through PepperX.Warden, authenticate with a credential: AUTH <access key> <secret key>. The secret comes from the
environment, never the command line:

    PEPPERX_RESP_USER=<access key> PEPPERX_RESP_PASSWORD=<secret key> python3 tests/redis-py/interop.py --port 6379

Every key starts with a fresh random prefix and is deleted at the end; the script never runs FLUSHDB, FLUSHALL, or
CONFIG SET. Families the server does not implement yet (it answers "unknown command") are reported as SKIP and do
not fail the run unless --strict is given.
"""

import argparse
import os
import sys
import time
import traceback
import uuid

try:
    import redis
    from redis.commands.search.field import NumericField, TagField, TextField
    from redis.commands.search.index_definition import IndexDefinition, IndexType
    from redis.commands.search.query import Query
except ImportError as exc:  # pragma: no cover
    print("redis-py 6 or later is required: python3 -m pip install 'redis>=6' (" + str(exc) + ")", file=sys.stderr)
    sys.exit(2)


def auth():
    """AUTH arguments from PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD (for PepperX.Warden); none when unset."""
    password = os.environ.get("PEPPERX_RESP_PASSWORD")
    if not password:
        return {}
    return {"username": os.environ.get("PEPPERX_RESP_USER") or None, "password": password}


class Mismatch(Exception):
    """A reply differed from the expected value."""


class Skip(Exception):
    """The server does not implement the family."""


def eq(label, actual, expected):
    if actual != expected:
        raise Mismatch("%s: expected %r, got %r" % (label, expected, actual))


def near(label, actual, expected, tolerance):
    if actual is None or abs(float(actual) - float(expected)) > tolerance:
        raise Mismatch("%s: expected %r within %r, got %r" % (label, expected, tolerance, actual))


def pairs(reply):
    """Member and score pairs as lists (redis-py gives tuples under RESP2 and lists under RESP3)."""
    return [list(item) for item in reply]


def hits(result):
    """The total of an FT.SEARCH result (an object under RESP2, a dict under RESP3)."""
    if isinstance(result, dict):
        return result.get("total_results", result.get(b"total_results"))
    return result.total


def truthy(label, value):
    if not value:
        raise Mismatch("%s: expected a true value, got %r" % (label, value))


class Run:
    def __init__(self, args, protocol):
        self.args = args
        self.protocol = protocol
        self.prefix = "rpy" + uuid.uuid4().hex[:10] + ":"
        self.family = ""
        self.index = None
        self.search_client = None
        self.r = redis.Redis(host=args.host, port=args.port, db=args.db, protocol=protocol, decode_responses=True,
                             socket_timeout=30, **auth())
        self.raw = redis.Redis(host=args.host, port=args.port, db=args.db, protocol=protocol, decode_responses=False,
                               socket_timeout=30, **auth())

    def k(self, name):
        # Each family has its own keys, so one family's leftovers never meet another's commands.
        return self.prefix + self.family + ":" + name

    def cleanup(self):
        clients = [self.r]
        if self.search_client is not None:
            clients.append(self.search_client)
            try:
                self.search_client.ft(self.index).dropindex(delete_documents=False)
            except Exception:
                pass
        for client in clients:
            try:
                for key in client.scan_iter(match=self.prefix + "*", count=1000):
                    client.delete(key)
            except Exception:  # cleanup is best effort
                pass

    # ------------------------------------------------------------------------------------------------------------
    # Families
    # ------------------------------------------------------------------------------------------------------------

    def strings(self):
        r, k = self.r, self.k
        eq("SET", r.set(k("s"), "hello"), True)
        eq("GET", r.get(k("s")), "hello")
        eq("APPEND", r.append(k("s"), " world"), 11)
        eq("GETRANGE", r.getrange(k("s"), 0, 4), "hello")
        eq("SETRANGE", r.setrange(k("s"), 6, "WORLD"), 11)
        eq("STRLEN", r.strlen(k("s")), 11)
        eq("SET NX on existing", r.set(k("s"), "x", nx=True), None)
        eq("INCR", r.incr(k("n")), 1)
        eq("INCRBY", r.incrby(k("n"), 41), 42)
        eq("DECRBY", r.decrby(k("n"), 2), 40)
        eq("INCRBYFLOAT", r.incrbyfloat(k("n"), 1.5), 41.5)
        eq("MSET", r.mset({k("a"): "1", k("b"): "2"}), True)
        eq("MGET", r.mget([k("a"), k("b"), k("missing")]), ["1", "2", None])
        eq("MSETNX", r.msetnx({k("a"): "9", k("c"): "3"}), False)
        eq("GETDEL", r.getdel(k("b")), "2")
        eq("GETSET", r.getset(k("a"), "new"), "1")
        eq("SET GET", r.set(k("a"), "newer", get=True), "new")
        eq("SET EX", r.set(k("e"), "v", ex=100), True)
        near("TTL", r.ttl(k("e")), 100, 2)
        eq("GETEX PERSIST", r.getex(k("e"), persist=True), "v")
        eq("TTL after PERSIST", r.ttl(k("e")), -1)
        eq("LCS", r.lcs(k("s"), k("s")), "hello WORLD")
        eq("SET binary", self.raw.set(k("bin"), b"\x00\xff\x10"), True)
        eq("GET binary", self.raw.get(k("bin")), b"\x00\xff\x10")
        eq("INCR on text", self.error(lambda: r.incr(k("s"))), "value is not an integer or out of range")

    def bits(self):
        r, k = self.r, self.k
        eq("SETBIT", r.setbit(k("b"), 7, 1), 0)
        eq("GETBIT", r.getbit(k("b"), 7), 1)
        eq("BITCOUNT", r.bitcount(k("b")), 1)
        eq("BITPOS", r.bitpos(k("b"), 1), 7)
        r.set(k("b2"), "\xff")
        eq("BITOP AND", r.bitop("AND", k("dest"), k("b"), k("b2")), 2)
        eq("BITFIELD", r.bitfield(k("bf")).set("u8", 0, 200).incrby("u8", 0, 100).get("u8", 0).execute(), [0, 44, 44])
        eq("BITFIELD SAT", r.bitfield(k("bf2"), default_overflow="SAT").incrby("i8", 0, 200).execute(), [127])

    def hyperloglog(self):
        r, k = self.r, self.k
        eq("PFADD", r.pfadd(k("h"), "a", "b", "c", "a"), 1)
        eq("PFCOUNT", r.pfcount(k("h")), 3)
        r.pfadd(k("h2"), "c", "d")
        eq("PFMERGE", r.pfmerge(k("m"), k("h"), k("h2")), True)
        eq("PFCOUNT merged", r.pfcount(k("m")), 4)

    def keys(self):
        r, k = self.r, self.k
        r.set(k("x"), "1")
        eq("EXISTS", r.exists(k("x"), k("nope")), 1)
        eq("TYPE", r.type(k("x")), "string")
        eq("RENAME", r.rename(k("x"), k("y")), True)
        eq("RENAMENX", r.renamenx(k("y"), k("y2")), True)
        eq("COPY", r.copy(k("y2"), k("z")), True)
        eq("EXPIRE", r.expire(k("z"), 1000), True)
        near("PTTL", r.pttl(k("z")), 1000000, 3000)
        truthy("EXPIRETIME", r.expiretime(k("z")) > int(time.time()))
        eq("PERSIST", r.persist(k("z")), True)
        eq("TOUCH", r.touch(k("z"), k("y2")), 2)
        eq("KEYS", sorted(r.keys(k("*"))), sorted([k("y2"), k("z")]))
        eq("SCAN", sorted(r.scan_iter(match=k("*"), count=10)), sorted([k("y2"), k("z")]))
        eq("DEL", r.delete(k("y2"), k("z")), 2)
        eq("UNLINK", r.unlink(k("gone")), 0)
        r.rpush(k("sort"), 3, 1, 2)
        eq("SORT", r.sort(k("sort")), ["1", "2", "3"])
        eq("SORT DESC ALPHA", r.sort(k("sort"), desc=True, alpha=True), ["3", "2", "1"])
        eq("OBJECT ENCODING", r.object("encoding", k("sort")), "listpack")

    def hashes(self):
        r, k = self.r, self.k
        eq("HSET", r.hset(k("h"), mapping={"a": "1", "b": "2", "c": "3"}), 3)
        eq("HGET", r.hget(k("h"), "a"), "1")
        eq("HGETALL", r.hgetall(k("h")), {"a": "1", "b": "2", "c": "3"})
        eq("HMGET", r.hmget(k("h"), ["a", "zz"]), ["1", None])
        eq("HINCRBY", r.hincrby(k("h"), "a", 5), 6)
        eq("HINCRBYFLOAT", r.hincrbyfloat(k("h"), "a", 0.5), 6.5)
        eq("HLEN", r.hlen(k("h")), 3)
        eq("HKEYS", sorted(r.hkeys(k("h"))), ["a", "b", "c"])
        eq("HDEL", r.hdel(k("h"), "c"), 1)
        eq("HEXISTS", r.hexists(k("h"), "c"), False)
        eq("HSETNX", r.hsetnx(k("h"), "b", "x"), False)
        eq("HSTRLEN", r.hstrlen(k("h"), "a"), 3)
        eq("HSCAN", dict(r.hscan_iter(k("h"))), {"a": "6.5", "b": "2"})
        # Hash field expiration (Redis 7.4 and 8.0).
        eq("HEXPIRE", r.hexpire(k("h"), 100, "a", "nope"), [1, -2])
        near("HTTL", r.httl(k("h"), "a")[0], 100, 2)
        eq("HPERSIST", r.hpersist(k("h"), "a"), [1])
        eq("HTTL persisted", r.httl(k("h"), "a"), [-1])
        eq("HGETDEL", r.hgetdel(k("h"), "b"), ["2"])
        eq("HSETEX", r.hsetex(k("h"), mapping={"t": "v"}, ex=100), 1)
        eq("HGETEX PERSIST", r.hgetex(k("h"), "t", persist=True), ["v"])

    def lists(self):
        r, k = self.r, self.k
        eq("RPUSH", r.rpush(k("l"), "a", "b", "c"), 3)
        eq("LPUSH", r.lpush(k("l"), "z"), 4)
        eq("LRANGE", r.lrange(k("l"), 0, -1), ["z", "a", "b", "c"])
        eq("LINDEX", r.lindex(k("l"), -1), "c")
        eq("LSET", r.lset(k("l"), 1, "A"), True)
        eq("LINSERT", r.linsert(k("l"), "BEFORE", "b", "ab"), 5)
        eq("LPOS", r.lpos(k("l"), "b"), 3)
        eq("LREM", r.lrem(k("l"), 0, "ab"), 1)
        eq("LPOP", r.lpop(k("l")), "z")
        eq("RPOP count", r.rpop(k("l"), 2), ["c", "b"])
        eq("LMOVE", r.lmove(k("l"), k("l2"), "LEFT", "RIGHT"), "A")
        eq("LLEN", r.llen(k("l2")), 1)
        r.rpush(k("l3"), 1, 2, 3, 4)
        eq("LTRIM", r.ltrim(k("l3"), 1, 2), True)
        eq("LMPOP", r.lmpop(2, k("empty"), k("l3"), direction="LEFT", count=5), [k("l3"), ["2", "3"]])
        self.blocking(lambda: r.blpop([k("l4")], timeout=0.2), None, "BLPOP timeout")

    def sets(self):
        r, k = self.r, self.k
        eq("SADD", r.sadd(k("s"), "a", "b", "c"), 3)
        eq("SMEMBERS", r.smembers(k("s")), {"a", "b", "c"})
        eq("SISMEMBER", r.sismember(k("s"), "a"), True)
        eq("SMISMEMBER", r.smismember(k("s"), ["a", "x"]), [1, 0])
        r.sadd(k("t"), "b", "c", "d")
        eq("SINTER", r.sinter([k("s"), k("t")]), {"b", "c"})
        eq("SUNION", r.sunion([k("s"), k("t")]), {"a", "b", "c", "d"})
        eq("SDIFF", r.sdiff([k("s"), k("t")]), {"a"})
        eq("SINTERCARD", r.sintercard(2, [k("s"), k("t")]), 2)
        eq("SINTERSTORE", r.sinterstore(k("u"), [k("s"), k("t")]), 2)
        eq("SMOVE", r.smove(k("s"), k("t"), "a"), True)
        eq("SREM", r.srem(k("t"), "a", "zz"), 1)
        eq("SCARD", r.scard(k("t")), 3)
        eq("SSCAN", set(r.sscan_iter(k("t"))), {"b", "c", "d"})
        r.sadd(k("ints"), 3, 1, 2)
        eq("SMEMBERS intset", r.smembers(k("ints")), {"1", "2", "3"})

    def sorted_sets(self):
        r, k = self.r, self.k
        eq("ZADD", r.zadd(k("z"), {"a": 1, "b": 2, "c": 3}), 3)
        eq("ZSCORE", r.zscore(k("z"), "b"), 2.0)
        eq("ZINCRBY", r.zincrby(k("z"), 2.5, "a"), 3.5)
        eq("ZRANGE", r.zrange(k("z"), 0, -1), ["b", "c", "a"])
        eq("ZRANGE WITHSCORES", pairs(r.zrange(k("z"), 0, 0, withscores=True)), [["b", 2.0]])
        eq("ZRANGEBYSCORE", r.zrangebyscore(k("z"), 2, 3), ["b", "c"])
        eq("ZREVRANGE", r.zrevrange(k("z"), 0, 0), ["a"])
        eq("ZRANK", r.zrank(k("z"), "c"), 1)
        eq("ZCOUNT", r.zcount(k("z"), "-inf", "+inf"), 3)
        eq("ZMSCORE", r.zmscore(k("z"), ["a", "x"]), [3.5, None])
        eq("ZPOPMIN", pairs(r.zpopmin(k("z"), 1)), [["b", 2.0]])
        r.zadd(k("z2"), {"c": 10, "d": 1})
        eq("ZUNIONSTORE", r.zunionstore(k("u"), [k("z"), k("z2")]), 3)
        eq("ZUNION", pairs(r.zunion([k("z"), k("z2")], withscores=True)), [["d", 1.0], ["a", 3.5], ["c", 13.0]])
        eq("ZINTER", r.zinter([k("z"), k("z2")]), ["c"])
        eq("ZDIFF", r.zdiff([k("z"), k("z2")]), ["a"])
        r.zadd(k("lex"), {"a": 0, "b": 0, "c": 0})
        eq("ZRANGEBYLEX", r.zrangebylex(k("lex"), "[b", "+"), ["b", "c"])
        eq("ZLEXCOUNT", r.zlexcount(k("lex"), "-", "+"), 3)
        eq("ZREM", r.zrem(k("z"), "a"), 1)
        eq("ZCARD", r.zcard(k("z")), 1)
        eq("ZMPOP", r.zmpop(1, [k("z2")], min=True), [k("z2"), [["d", "1"]]] if self.protocol == 2 else [k("z2"), [["d", 1.0]]])
        self.blocking(lambda: r.bzpopmin([k("nothing")], timeout=0.2), None, "BZPOPMIN timeout")

    def geo(self):
        r, k = self.r, self.k
        eq("GEOADD", r.geoadd(k("g"), [13.361389, 38.115556, "Palermo", 15.087269, 37.502669, "Catania"]), 2)
        near("GEODIST", r.geodist(k("g"), "Palermo", "Catania", unit="km"), 166.2742, 0.001)
        pos = r.geopos(k("g"), "Palermo")[0]
        near("GEOPOS lon", pos[0], 13.361389, 0.00001)
        near("GEOPOS lat", pos[1], 38.115556, 0.00001)
        eq("GEOHASH", r.geohash(k("g"), "Palermo"), ["sqc8b49rny0"])
        eq("GEOSEARCH", r.geosearch(k("g"), longitude=15, latitude=37, radius=200, unit="km", sort="ASC"), ["Catania", "Palermo"])
        eq("GEORADIUS", r.georadius(k("g"), 15, 37, 100, unit="km"), ["Catania"])
        eq("TYPE geo", r.type(k("g")), "zset")

    def streams(self):
        r, k = self.r, self.k
        eq("XADD", r.xadd(k("x"), {"f": "1"}, id="1-1"), "1-1")
        eq("XADD 2", r.xadd(k("x"), {"f": "2"}, id="1-2"), "1-2")
        auto = r.xadd(k("x"), {"f": "3"})
        truthy("XADD *", "-" in auto)
        eq("XLEN", r.xlen(k("x")), 3)
        eq("XRANGE", r.xrange(k("x"), "-", "1-2"), [("1-1", {"f": "1"}), ("1-2", {"f": "2"})])
        eq("XREVRANGE", r.xrevrange(k("x"), "1-2", "-", count=1), [("1-2", {"f": "2"})])
        eq("XREAD", self.xread_ids(r.xread({k("x"): "1-1"}, count=1)), ["1-2"])
        eq("XGROUP CREATE", r.xgroup_create(k("x"), "g", id="0"), True)
        eq("XREADGROUP", self.xread_ids(r.xreadgroup("g", "c1", {k("x"): ">"}, count=2)), ["1-1", "1-2"])
        eq("XPENDING", r.xpending(k("x"), "g")["pending"], 2)
        eq("XACK", r.xack(k("x"), "g", "1-1"), 1)
        eq("XCLAIM", [e[0] for e in r.xclaim(k("x"), "g", "c2", 0, ["1-2"])], ["1-2"])
        eq("XINFO GROUPS", r.xinfo_groups(k("x"))[0]["name"], "g")
        eq("XDEL", r.xdel(k("x"), "1-1"), 1)
        eq("XTRIM", r.xtrim(k("x"), maxlen=1, approximate=False), 1)
        eq("XLEN trimmed", r.xlen(k("x")), 1)

    def transactions(self):
        r, k = self.r, self.k
        with r.pipeline(transaction=True) as p:
            p.set(k("t"), "1").incr(k("t")).get(k("t"))
            eq("MULTI/EXEC", p.execute(), [True, 2, "2"])
        with r.pipeline(transaction=False) as p:
            for i in range(50):
                p.rpush(k("pl"), i)
            p.llen(k("pl"))
            eq("pipeline", p.execute()[-1], 50)

        def watched(pipe):
            value = int(pipe.get(k("w")) or 0)
            pipe.multi()
            pipe.set(k("w"), value + 1)
        r.set(k("w"), "5")
        eq("WATCH transaction", r.transaction(watched, k("w")), [True])
        eq("WATCH result", r.get(k("w")), "6")

    def pubsub(self):
        r, k = self.r, self.k
        channel = k("chan")
        ps = r.pubsub()
        try:
            ps.subscribe(channel)
            first = ps.get_message(timeout=5)
            truthy("SUBSCRIBE confirmation", first and first["type"] == "subscribe")
            eq("PUBLISH", r.publish(channel, "hello"), 1)
            message = None
            deadline = time.time() + 5
            while message is None and time.time() < deadline:
                message = ps.get_message(ignore_subscribe_messages=True, timeout=1)
            eq("message", message and message["data"], "hello")
        finally:
            ps.close()

    def json(self):
        r, k = self.r, self.k
        j = r.json()
        eq("JSON.SET", j.set(k("j"), "$", {"a": 1, "b": [1, 2], "c": {"d": "x"}}), True)
        eq("JSON.GET", j.get(k("j")), {"a": 1, "b": [1, 2], "c": {"d": "x"}})
        eq("JSON.GET path", j.get(k("j"), "$.c.d"), ["x"])
        eq("JSON.NUMINCRBY", j.numincrby(k("j"), "$.a", 2), [3])
        eq("JSON.ARRAPPEND", j.arrappend(k("j"), "$.b", 3), [3])
        eq("JSON.ARRLEN", j.arrlen(k("j"), "$.b"), [3])
        eq("JSON.STRAPPEND", j.strappend(k("j"), "y", "$.c.d"), [2])
        eq("JSON.TYPE", j.type(k("j"), "$.b"), ["array"] if self.protocol == 2 else [["array"]])
        eq("JSON.OBJKEYS", j.objkeys(k("j"), "$"), [["a", "b", "c"]])
        eq("JSON.DEL", j.delete(k("j"), "$.a"), 1)
        eq("JSON.MGET", j.mget([k("j"), k("none")], "$.c.d"), [["xy"], None])
        eq("TYPE json", r.type(k("j")), "ReJSON-RL")

    def bloom(self):
        b = self.r.bf()
        k = self.k
        eq("BF.RESERVE", b.create(k("bf"), 0.01, 1000), True)
        eq("BF.ADD", b.add(k("bf"), "a"), 1)
        eq("BF.MADD", b.madd(k("bf"), "b", "a"), [1, 0])
        eq("BF.EXISTS", b.exists(k("bf"), "a"), 1)
        eq("BF.MEXISTS", b.mexists(k("bf"), "a", "zz"), [1, 0])
        eq("BF.CARD", b.card(k("bf")), 2)
        eq("TYPE bloom", self.r.type(k("bf")), "MBbloom--")

    def cuckoo(self):
        c = self.r.cf()
        k = self.k
        eq("CF.RESERVE", c.create(k("cf"), 1000), True)
        eq("CF.ADD", c.add(k("cf"), "a"), 1)
        eq("CF.ADDNX", c.addnx(k("cf"), "a"), 0)
        eq("CF.COUNT", c.count(k("cf"), "a"), 1)
        eq("CF.DEL", c.delete(k("cf"), "a"), 1)
        eq("CF.EXISTS", c.exists(k("cf"), "a"), 0)
        eq("TYPE cuckoo", self.r.type(k("cf")), "MBbloomCF")

    def countmin(self):
        c = self.r.cms()
        k = self.k
        eq("CMS.INITBYDIM", c.initbydim(k("cms"), 2000, 5), True)
        eq("CMS.INCRBY", c.incrby(k("cms"), ["a", "b"], [3, 1]), [3, 1])
        eq("CMS.QUERY", c.query(k("cms"), "a", "zz"), [3, 0])
        info = c.info(k("cms"))
        eq("CMS.INFO", info["count"] if isinstance(info, dict) else info.count, 4)
        eq("TYPE cms", self.r.type(k("cms")), "CMSk-TYPE")

    def topk(self):
        t = self.r.topk()
        k = self.k
        eq("TOPK.RESERVE", t.reserve(k("tk"), 2, 1000, 7, 0.9), True)
        t.add(k("tk"), "a", "a", "a", "b", "b", "c")
        eq("TOPK.QUERY", t.query(k("tk"), "a", "c"), [1, 0])
        eq("TOPK.LIST", t.list(k("tk")), ["a", "b"])
        eq("TYPE topk", self.r.type(k("tk")), "TopK-TYPE")

    def tdigest(self):
        t = self.r.tdigest()
        k = self.k
        eq("TDIGEST.CREATE", t.create(k("td"), 100), True)
        eq("TDIGEST.ADD", t.add(k("td"), [1, 2, 3, 4, 5]), "OK")
        eq("TDIGEST.MIN", t.min(k("td")), 1.0)
        eq("TDIGEST.MAX", t.max(k("td")), 5.0)
        eq("TDIGEST.QUANTILE", t.quantile(k("td"), 0.5), [3.0])
        eq("TDIGEST.RANK", t.rank(k("td"), 3), [2])
        eq("TYPE tdigest", self.r.type(k("td")), "TDIS-TYPE")

    def timeseries(self):
        ts = self.r.ts()
        k = self.k
        label = self.prefix.rstrip(":")
        eq("TS.CREATE", ts.create(k("ts"), labels={"run": label, "kind": "a"}), True)
        eq("TS.ADD", ts.add(k("ts"), 1000, 1.5), 1000)
        ts.madd([(k("ts"), 2000, 2.5), (k("ts"), 3000, 3.5)])
        eq("TS.GET", ts.get(k("ts")), (3000, 3.5) if self.protocol == 2 else [3000, 3.5])
        eq("TS.RANGE", [list(x) for x in ts.range(k("ts"), "-", "+")], [[1000, 1.5], [2000, 2.5], [3000, 3.5]])
        eq("TS.RANGE AGGREGATION", [list(x) for x in ts.range(k("ts"), 0, 3000, aggregation_type="sum", bucket_size_msec=2000)], [[0, 1.5], [2000, 6.0]])
        eq("TS.INCRBY", ts.incrby(k("ts"), 1, timestamp=3000), 3000)
        ts.create(k("ts2"), labels={"run": label, "kind": "b"})
        ts.add(k("ts2"), 1000, 7)
        eq("TS.QUERYINDEX", sorted(ts.queryindex(["run=" + label])), sorted([k("ts"), k("ts2")]))
        eq("TS.MGET", len(ts.mget(["run=" + label])), 2)
        eq("TYPE timeseries", self.r.type(k("ts")), "TSDB-TYPE")

    def vectorsets(self):
        v = self.r.vset()
        k = self.k
        eq("VADD", v.vadd(k("v"), [1.0, 0.0, 0.0], "a"), 1)
        v.vadd(k("v"), [0.0, 1.0, 0.0], "b")
        v.vadd(k("v"), [0.9, 0.1, 0.0], "c")
        eq("VCARD", v.vcard(k("v")), 3)
        eq("VDIM", v.vdim(k("v")), 3)
        eq("VSIM", v.vsim(k("v"), [1.0, 0.0, 0.0], count=2), ["a", "c"])
        eq("VSETATTR", v.vsetattr(k("v"), "a", {"color": "red"}), 1)
        eq("VGETATTR", v.vgetattr(k("v"), "a"), {"color": "red"})
        eq("VREM", v.vrem(k("v"), "b"), 1)
        eq("TYPE vectorset", self.r.type(k("v")), "vectorset")

    def search(self):
        # Redis creates indexes in database 0 only, so the Query Engine check always uses database 0.
        r = redis.Redis(host=self.args.host, port=self.args.port, db=0, protocol=self.protocol, decode_responses=True,
                        socket_timeout=30, **auth())
        k = self.k
        self.index = k("idx")
        idx = r.ft(self.index)
        try:
            idx.create_index([TextField("title"), NumericField("price"), TagField("tag")],
                             definition=IndexDefinition(prefix=[k("doc:")], index_type=IndexType.HASH))
        except redis.ResponseError as exc:
            if "unknown command" in str(exc).lower():
                raise Skip("FT.CREATE: " + str(exc))
            raise
        self.search_client = r
        r.hset(k("doc:1"), mapping={"title": "red apple", "price": 3, "tag": "fruit"})
        r.hset(k("doc:2"), mapping={"title": "green apple", "price": 5, "tag": "fruit"})
        r.hset(k("doc:3"), mapping={"title": "red car", "price": 900, "tag": "vehicle"})
        deadline = time.time() + 10
        total = None
        while time.time() < deadline:
            total = hits(idx.search(Query("apple")))
            if total == 2:
                break
            time.sleep(0.2)
        eq("FT.SEARCH text", total, 2)
        eq("FT.SEARCH numeric", hits(idx.search(Query("@price:[0 4]"))), 1)
        eq("FT.SEARCH tag", hits(idx.search(Query("@tag:{vehicle}"))), 1)

    # ------------------------------------------------------------------------------------------------------------
    # Helpers
    # ------------------------------------------------------------------------------------------------------------

    def error(self, call):
        try:
            call()
        except redis.ResponseError as exc:
            return str(exc)
        raise Mismatch("expected an error")

    def blocking(self, call, expected, label):
        try:
            eq(label, call(), expected)
        except redis.ResponseError as exc:
            if "unknown command" in str(exc).lower():
                print("    note: %s not implemented (%s)" % (label, exc))
                return
            raise

    @staticmethod
    def xread_ids(reply):
        # RESP2: [[stream, [(id, fields), ...]]]; RESP3: {stream: [[(id, fields), ...]]}.
        if isinstance(reply, dict):
            entries = list(reply.values())[0][0]
        else:
            entries = reply[0][1]
        return [e[0] for e in entries]


FAMILIES = [
    "strings", "bits", "hyperloglog", "keys", "hashes", "lists", "sets", "sorted_sets", "geo", "streams",
    "transactions", "pubsub", "json", "bloom", "cuckoo", "countmin", "topk", "tdigest", "timeseries", "vectorsets",
    "search",
]


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    parser.add_argument("--db", type=int, default=0)
    parser.add_argument("--protocol", choices=["2", "3", "both"], default="both")
    parser.add_argument("--only", help="comma-separated families to run")
    parser.add_argument("--strict", action="store_true", help="treat SKIP (unknown command) as a failure")
    parser.add_argument("--verbose", action="store_true", help="print a stack trace for unexpected errors")
    args = parser.parse_args()

    protocols = [2, 3] if args.protocol == "both" else [int(args.protocol)]
    families = args.only.split(",") if args.only else FAMILIES
    failures = 0
    skips = 0
    for protocol in protocols:
        run = Run(args, protocol)
        try:
            run.r.ping()
        except Exception as exc:
            print("cannot reach %s:%d: %s" % (args.host, args.port, exc), file=sys.stderr)
            return 2
        print("RESP%d against %s:%d db %d (prefix %s)" % (protocol, args.host, args.port, args.db, run.prefix))
        try:
            for family in families:
                started = time.time()
                run.family = family
                try:
                    getattr(run, family)()
                    print("  PASS  %-12s %6.0f ms" % (family, (time.time() - started) * 1000))
                except Skip as exc:
                    skips += 1
                    print("  SKIP  %-12s %s" % (family, exc))
                except Mismatch as exc:
                    failures += 1
                    print("  FAIL  %-12s %s" % (family, exc))
                except redis.ResponseError as exc:
                    if "unknown command" in str(exc).lower():
                        skips += 1
                        print("  SKIP  %-12s not implemented by this server: %s" % (family, str(exc).split(",")[0]))
                    else:
                        failures += 1
                        print("  FAIL  %-12s ResponseError: %s" % (family, exc))
                except Exception as exc:  # an unexpected error is a mismatch too
                    failures += 1
                    print("  FAIL  %-12s %s: %s" % (family, type(exc).__name__, exc))
                    if args.verbose:
                        traceback.print_exc()
        finally:
            run.cleanup()

    print("%d failed, %d skipped" % (failures, skips))
    if failures or (args.strict and skips):
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
