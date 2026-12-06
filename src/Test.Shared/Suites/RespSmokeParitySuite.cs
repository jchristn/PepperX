namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// A broad first parity pass over every core family through RESP dispatch (T-RPS smoke): one script per family
    /// against the pinned Redis and the current target, in RESP2 and RESP3. The per-family suites hold the
    /// detailed catalogs; this one keeps the dispatch path honest for every family at once.
    /// </summary>
    public static class RespSmokeParitySuite
    {
        private const string SuiteId = "RespSmokeParity";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                RedisParityRunner.Case(SuiteId, "Strings", "Strings through RESP dispatch", @"
SET {p}s hello
GET {p}s
APPEND {p}s world
STRLEN {p}s
GETRANGE {p}s 0 4
SETRANGE {p}s 20 x
GET {p}s
INCR {p}n
INCRBY {p}n 10
DECRBY {p}n 3
INCRBYFLOAT {p}n 1.5
GETDEL {p}n
MSET {p}a 1 {p}b 2
MGET {p}a {p}b {p}missing
MSETNX {p}a 1 {p}c 3
SETNX {p}a 9
GETSET {p}a 7
LCS {p}s {p}a
SET {p}k v NX GET
SET {p}k v XX EX 0
INCR {p}s
"),
                RedisParityRunner.Case(SuiteId, "Hashes", "Hashes through RESP dispatch", @"
HSET {p}h a 1 b 2 c 3
HGET {p}h a
@pairs HGETALL {p}h
HMGET {p}h a x c
HINCRBY {p}h a 5
HINCRBYFLOAT {p}h b 0.5
HDEL {p}h c
HLEN {p}h
@unordered HKEYS {p}h
HEXPIRE {p}h 100 FIELDS 1 a
@near=1 HTTL {p}h FIELDS 2 a b
HPERSIST {p}h FIELDS 1 a
HGET {p}missing a
GET {p}h
"),
                RedisParityRunner.Case(SuiteId, "Lists", "Lists through RESP dispatch", @"
RPUSH {p}l a b c d
LPUSH {p}l z
LRANGE {p}l 0 -1
LPOP {p}l 2
RPOP {p}l
LINDEX {p}l 0
LSET {p}l 0 q
LINSERT {p}l BEFORE q p
LPOS {p}l c
LLEN {p}l
LMOVE {p}l {p}l2 LEFT RIGHT
LMPOP 2 {p}none {p}l LEFT COUNT 5
EXISTS {p}l
"),
                RedisParityRunner.Case(SuiteId, "Sets", "Sets through RESP dispatch", @"
SADD {p}s a b c
SADD {p}t b c d
@unordered SMEMBERS {p}s
SISMEMBER {p}s a
SMISMEMBER {p}s a x
SCARD {p}s
@unordered SINTER {p}s {p}t
@unordered SUNION {p}s {p}t
@unordered SDIFF {p}s {p}t
SINTERCARD 2 {p}s {p}t
SINTERSTORE {p}u {p}s {p}t
SMOVE {p}s {p}t a
SREM {p}s b c
EXISTS {p}s
"),
                RedisParityRunner.Case(SuiteId, "SortedSets", "Sorted sets through RESP dispatch", @"
ZADD {p}z 1 a 2 b 3 c
ZSCORE {p}z b
ZINCRBY {p}z 2.5 a
ZRANGE {p}z 0 -1 WITHSCORES
ZREVRANGE {p}z 0 1
ZRANGEBYSCORE {p}z (1 +inf
ZRANK {p}z c WITHSCORE
ZCOUNT {p}z -inf +inf
ZPOPMIN {p}z
ZMSCORE {p}z a b x
ZUNIONSTORE {p}u 1 {p}z WEIGHTS 2
ZRANGE {p}u 0 -1 WITHSCORES
ZCARD {p}z
"),
                RedisParityRunner.Case(SuiteId, "Geo", "Geo through RESP dispatch", @"
GEOADD {p}g 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
GEODIST {p}g Palermo Catania km
GEOPOS {p}g Palermo missing
GEOHASH {p}g Palermo Catania
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 200 km ASC WITHCOORD WITHDIST
TYPE {p}g
"),
                RedisParityRunner.Case(SuiteId, "Streams", "Streams through RESP dispatch", @"
XADD {p}x 1-1 f v
XADD {p}x 2-1 f w
XLEN {p}x
XRANGE {p}x - +
XREVRANGE {p}x + - COUNT 1
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g c COUNT 1 STREAMS {p}x >
XPENDING {p}x g
XACK {p}x g 1-1
XREAD COUNT 5 STREAMS {p}x 0
XDEL {p}x 2-1
XTRIM {p}x MAXLEN 0
"),
                RedisParityRunner.Case(SuiteId, "Keys", "Keys and bits through RESP dispatch", @"
SET {p}a 1
EXPIRE {p}a 100
@near=1 TTL {p}a
TYPE {p}a
RENAME {p}a {p}b
EXISTS {p}a {p}b
COPY {p}b {p}c
OBJECT ENCODING {p}c
PERSIST {p}b
@unordered KEYS {p}*
SETBIT {p}bits 7 1
GETBIT {p}bits 7
BITCOUNT {p}bits
BITPOS {p}bits 1
PFADD {p}hll a b c
PFCOUNT {p}hll
DEL {p}a {p}b {p}c
UNLINK {p}bits
"),
                RedisParityRunner.Case(SuiteId, "Server", "Server commands", @"
PING
PING hi
ECHO x
SELECT 99
COMMAND COUNT x
COMMAND INFO get set nosuch
COMMAND GETKEYS set k v
COMMAND GETKEYSANDFLAGS lmove a b left right
COMMAND GETKEYS mset a 1 b 2
COMMAND GETKEYS zunionstore d 5 a
COMMAND GETKEYS ping
COMMAND GETKEYS nosuch
COMMAND DOCS get
CLIENT SETNAME 'a b'
CLIENT NO-EVICT maybe
CONFIG SET foo bar
CONFIG GET databases
NOSUCHCOMMAND a b
GET
")
            };

            return new TestSuiteDescriptor(SuiteId, "RESP parity smoke", cases);
        }
    }
}
