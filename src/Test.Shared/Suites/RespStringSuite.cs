namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-STR: the string family over RESP (per target). Parity scripts against the pinned Redis for every reply that
    /// is deterministic; RESP and REST byte parity, the size ceiling on a server with a small limit, and contention
    /// cases (two Durable nodes, or many connections to the Memory server) as normal cases.
    /// </summary>
    public static class RespStringSuite
    {
        private const string SuiteId = "RespStrings";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(P("T-STR-01", "Existing string cases, grouped: GET, SET, SETNX, SETEX, PSETEX, GETEX, GETSET, GETDEL, MGET, MSET, STRLEN, INCR family", @"
GET {p}missing
SET {p}a hello
GET {p}a
SETNX {p}a other
SETNX {p}b other
GET {p}b
SETEX {p}c 100 v
@near=1 TTL {p}c
PSETEX {p}d 100000 v
@near=1000 PTTL {p}d
SETEX {p}c 0 v
SETEX {p}c -5 v
SETEX {p}c abc v
PSETEX {p}c 0 v
GETEX {p}a
GETEX {p}a EX 100
@near=1 TTL {p}a
GETEX {p}a PX 50000
@near=1000 PTTL {p}a
GETEX {p}a EXAT 4102444800
@near=1 TTL {p}a
EXPIRETIME {p}a
GETEX {p}a PXAT 4102444800123
PEXPIRETIME {p}a
GETEX {p}a PERSIST
TTL {p}a
GETEX {p}a EX 0
GETEX {p}a EX 10 PX 10
GETEX {p}a PERSIST EX 10
GETEX {p}a FOO
GETEX {p}missing EX 10
GETSET {p}a world
GETSET {p}new v
GETDEL {p}a
GETDEL {p}a
EXISTS {p}a
MSET {p}m1 1 {p}m2 2 {p}m3 3
MGET {p}m1 {p}m2 {p}m3 {p}m4
MSET {p}m1
MSET {p}m1 1 {p}m2
STRLEN {p}m1
STRLEN {p}missing
INCR {p}i
INCRBY {p}i 41
DECR {p}i
DECRBY {p}i 10
INCRBY {p}i -5
DECRBY {p}i -5
GET {p}i
OBJECT ENCODING {p}i
INCRBYFLOAT {p}f 1.5
INCRBYFLOAT {p}f -0.25
GET {p}f
SET {p}big 12345678901234567890
OBJECT ENCODING {p}big
SET {p}e 9223372036854775807
INCR {p}e
DECR {p}e
"));

            cases.Add(P("T-STR-02", "APPEND creates a missing key", @"
APPEND {p}k abc
GET {p}k
STRLEN {p}k
TYPE {p}k
"));
            cases.Add(P("T-STR-03", "APPEND extends an existing value", @"
SET {p}k hello
APPEND {p}k "" world""
APPEND {p}k """"
GET {p}k
OBJECT ENCODING {p}k
"));
            cases.Add(P("T-STR-04", "APPEND to an integer value", @"
SET {p}k 10
OBJECT ENCODING {p}k
APPEND {p}k 5
GET {p}k
INCR {p}k
APPEND {p}k x
INCR {p}k
"));
            cases.Add(P("T-STR-05", "APPEND keeps the TTL and binary bytes", @"
SET {p}k ""a\x00b"" EX 100
APPEND {p}k ""\xff\r\n""
GET {p}k
STRLEN {p}k
@near=1 TTL {p}k
APPEND {p}k
"));

            cases.Add(P("T-STR-06", "GETRANGE with positive indexes", @"
SET {p}k ""This is a string""
GETRANGE {p}k 0 3
GETRANGE {p}k 5 6
GETRANGE {p}k 0 0
GETRANGE {p}k 10 100
GETRANGE {p}k 0 9223372036854775807
"));
            cases.Add(P("T-STR-07", "GETRANGE with negative indexes", @"
SET {p}k ""This is a string""
GETRANGE {p}k -3 -1
GETRANGE {p}k 0 -1
GETRANGE {p}k -100 -1
GETRANGE {p}k -100 -50
GETRANGE {p}k -1 -3
GETRANGE {p}k 3 -100
GETRANGE {p}k -9223372036854775808 9223372036854775807
"));
            cases.Add(P("T-STR-08", "GETRANGE out of range, reversed, and on a missing key", @"
SET {p}k hello
GETRANGE {p}k 10 20
GETRANGE {p}k 3 1
GETRANGE {p}missing 0 -1
GETRANGE {p}k a 1
GETRANGE {p}k 0 1.5
GETRANGE {p}k 0
SET {p}e """"
GETRANGE {p}e 0 -1
GETRANGE {p}e -1 0
"));
            cases.Add(P("T-STR-09", "GETRANGE on an integer value", @"
SET {p}k 1234567
GETRANGE {p}k 0 2
GETRANGE {p}k -2 -1
SET {p}n -42
GETRANGE {p}n 0 0
"));
            cases.Add(P("T-STR-10", "SUBSTR matches GETRANGE", @"
SET {p}k ""Hello World""
SUBSTR {p}k 0 4
SUBSTR {p}k -5 -1
SUBSTR {p}k 20 30
SUBSTR {p}missing 0 -1
SUBSTR {p}k 0
SUBSTR {p}k x y
"));

            cases.Add(P("T-STR-11", "SETRANGE pads with zero bytes", @"
SETRANGE {p}k 5 abc
GET {p}k
STRLEN {p}k
SET {p}h hi
SETRANGE {p}h 4 x
GET {p}h
"));
            cases.Add(P("T-STR-12", "SETRANGE with an empty value on a missing key creates nothing", @"
SETRANGE {p}k 0 """"
EXISTS {p}k
SETRANGE {p}k 100 """"
EXISTS {p}k
SET {p}e abc
SETRANGE {p}e 10 """"
GET {p}e
"));
            cases.Add(P("T-STR-13", "SETRANGE offset ceiling and negative offsets", @"
SETRANGE {p}k 536870912 x
SETRANGE {p}k 536870911 """"
SETRANGE {p}k -1 x
SETRANGE {p}k abc x
SETRANGE {p}k 9223372036854775807 x
EXISTS {p}k
"));
            cases.Add(P("T-STR-14", "SETRANGE overwrites inside a value", @"
SET {p}k ""Hello World""
SETRANGE {p}k 6 Redis
GET {p}k
SETRANGE {p}k 0 J
GET {p}k
SETRANGE {p}k 10 ""!!!""
GET {p}k
"));
            cases.Add(P("T-STR-15", "SETRANGE on an integer value and with TTL", @"
SET {p}k 12345 EX 100
SETRANGE {p}k 1 x
GET {p}k
@near=1 TTL {p}k
OBJECT ENCODING {p}k
"));

            cases.Add(P("T-STR-16", "MSETNX sets every key when none exist", @"
MSETNX {p}a 1 {p}b 2 {p}c 3
MGET {p}a {p}b {p}c
"));
            cases.Add(P("T-STR-17", "MSETNX sets nothing when any key exists", @"
SET {p}b old
MSETNX {p}a 1 {p}b 2 {p}c 3
MGET {p}a {p}b {p}c
HSET {p}h f v
MSETNX {p}a 1 {p}h 2
EXISTS {p}a
"));
            cases.Add(P("T-STR-18", "MSETNX with a repeated key and wrong arity", @"
MSETNX {p}a 1 {p}a 2
GET {p}a
MSETNX {p}x
MSETNX {p}x 1 {p}y
EXISTS {p}x
"));

            cases.Add(P("T-STR-19", "LCS of two strings", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2
LCS {p}k1 {p}missing
LCS {p}missing {p}k2
LCS {p}k1 {p}k1
"));
            cases.Add(P("T-STR-20", "LCS LEN", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2 LEN
LCS {p}k1 {p}missing LEN
"));
            cases.Add(P("T-STR-21", "LCS IDX", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2 IDX
LCS {p}k1 {p}missing IDX
"));
            cases.Add(P("T-STR-22", "LCS IDX MINMATCHLEN", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2 IDX MINMATCHLEN 4
LCS {p}k1 {p}k2 IDX MINMATCHLEN 0
LCS {p}k1 {p}k2 IDX MINMATCHLEN -3
LCS {p}k1 {p}k2 IDX MINMATCHLEN x
"));
            cases.Add(P("T-STR-23", "LCS IDX WITHMATCHLEN", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2 IDX WITHMATCHLEN
LCS {p}k1 {p}k2 IDX MINMATCHLEN 2 WITHMATCHLEN
LCS {p}k1 {p}k2 WITHMATCHLEN IDX MINMATCHLEN 5
"));
            cases.Add(P("T-STR-24", "LCS option errors and wrong type", @"
MSET {p}k1 ohmytext {p}k2 mynewtext
LCS {p}k1 {p}k2 LEN IDX
LCS {p}k1 {p}k2 FOO
LCS {p}k1 {p}k2 MINMATCHLEN
RPUSH {p}l a
LCS {p}k1 {p}l
LCS {p}l {p}k1
"));

            cases.Add(P("T-STR-25", "INCR on a non-integer value", @"
SET {p}k abc
INCR {p}k
DECR {p}k
INCRBY {p}k 1
SET {p}s "" 1""
INCR {p}s
SET {p}z 01
INCR {p}z
SET {p}f 1.5
INCR {p}f
SET {p}plus +1
INCR {p}plus
"));
            cases.Add(P("T-STR-26", "INCR and DECR overflow", @"
SET {p}k 9223372036854775807
INCR {p}k
INCRBY {p}k 1
SET {p}m -9223372036854775808
DECR {p}m
DECRBY {p}m 1
INCRBY {p}m -1
GET {p}k
GET {p}m
"));
            cases.Add(P("T-STR-27", "INCRBY and DECRBY with bad increments", @"
INCRBY {p}k abc
INCRBY {p}k 1.5
INCRBY {p}k 9223372036854775808
DECRBY {p}k -9223372036854775808
DECRBY {p}k abc
EXISTS {p}k
"));
            cases.Add(P("T-STR-28", "INCR on values out of the integer range and wrong arity", @"
SET {p}k 9223372036854775808
INCR {p}k
SET {p}n -9223372036854775809
DECR {p}n
INCR
INCRBY {p}k
"));

            cases.Add(P("T-STR-29", "INCRBYFLOAT formatting", @"
SET {p}k 10.50
INCRBYFLOAT {p}k 0.5
INCRBYFLOAT {p}k 1.0e3
INCRBYFLOAT {p}k -1011
INCRBYFLOAT {p}k 2.5e-3
INCRBYFLOAT {p}k 3
SET {p}i 5
INCRBYFLOAT {p}i 0
INCRBYFLOAT {p}i -5
GET {p}i
INCRBYFLOAT {p}new 3.0e2
INCRBYFLOAT {p}new 0x10
INCRBYFLOAT {p}new """"
INCRBYFLOAT {p}new "" 1""
SET {p}s abc
INCRBYFLOAT {p}s 1
"));
            cases.Add(P("T-STR-30", "inf and nan are refused", @"
INCRBYFLOAT {p}k inf
INCRBYFLOAT {p}k -inf
INCRBYFLOAT {p}k nan
INCRBYFLOAT {p}k +inf
SET {p}i inf
INCRBYFLOAT {p}i 1
SET {p}n nan
INCRBYFLOAT {p}n 1
SET {p}m 1.5e308
INCRBYFLOAT {p}m -1.5e308
EXISTS {p}k
"));

            cases.Add(P("T-STR-31", "SET NX", @"
SET {p}k v NX
SET {p}k w NX
GET {p}k
SET {p}k w nx
"));
            cases.Add(P("T-STR-32", "SET XX", @"
SET {p}k v XX
EXISTS {p}k
SET {p}k v
SET {p}k w XX
GET {p}k
"));
            cases.Add(P("T-STR-33", "SET EX, PX, EXAT, PXAT", @"
SET {p}a v EX 100
@near=1 TTL {p}a
SET {p}b v PX 100000
@near=1000 PTTL {p}b
SET {p}c v EXAT 4102444800
EXPIRETIME {p}c
SET {p}d v PXAT 4102444800123
PEXPIRETIME {p}d
SET {p}e v
TTL {p}e
SET {p}a v
TTL {p}a
"));
            cases.Add(P("T-STR-34", "SET KEEPTTL", @"
SET {p}k v EX 100
SET {p}k w KEEPTTL
@near=1 TTL {p}k
GET {p}k
SET {p}k x
TTL {p}k
SET {p}n v KEEPTTL
TTL {p}n
"));
            cases.Add(P("T-STR-35", "SET GET", @"
SET {p}k v GET
SET {p}k w GET
GET {p}k
HSET {p}h f v
SET {p}h v GET
TYPE {p}h
SET {p}h v
TYPE {p}h
"));
            cases.Add(P("T-STR-36", "SET NX GET", @"
SET {p}k v NX GET
SET {p}k w NX GET
GET {p}k
"));
            cases.Add(P("T-STR-37", "SET XX GET with an expiry", @"
SET {p}k v XX GET
SET {p}k v
SET {p}k w XX GET EX 100
@near=1 TTL {p}k
SET {p}k x GET KEEPTTL XX
@near=1 TTL {p}k
GET {p}k
"));
            cases.Add(P("T-STR-38", "SET with conflicting conditions", @"
SET {p}k v NX XX
SET {p}k v XX NX
SET {p}k v IFEQ a NX
SET {p}k v IFEQ a XX
SET {p}k v IFEQ a IFNE b
EXISTS {p}k
"));
            cases.Add(P("T-STR-39", "SET with conflicting expiries", @"
SET {p}k v EX 10 PX 100
SET {p}k v EX 10 KEEPTTL
SET {p}k v PX 10 EXAT 4102444800
SET {p}k v KEEPTTL PXAT 4102444800000
SET {p}k v EX 10 EX 10
SET {p}k v PERSIST
EXISTS {p}k
"));
            cases.Add(P("T-STR-40", "SET with invalid expire times", @"
SET {p}k v EX 0
SET {p}k v EX -1
SET {p}k v PX 0
SET {p}k v EX abc
SET {p}k v EX 1.5
SET {p}k v EX 9223372036854775807
SET {p}k v PX 9223372036854775807
SET {p}k v EXAT 0
SET {p}k v PXAT -1
EXISTS {p}k
"));
            cases.Add(P("T-STR-41", "SET with missing arguments and unknown options", @"
SET {p}k v EX
SET {p}k v PX
SET {p}k v FOO
SET {p}k v GET GET
SET {p}k v NX NX
SET {p}k
SET {p}k v IFEQ
GET {p}k
"));
            cases.Add(P("T-STR-42", "SET IFEQ and IFNE", @"
SET {p}k v IFEQ v
EXISTS {p}k
SET {p}k v IFNE v
GET {p}k
SET {p}k w IFEQ x
SET {p}k w IFEQ v
GET {p}k
SET {p}k x IFNE w
SET {p}k x IFNE y GET
GET {p}k
SET {p}k y IFEQ x GET EX 100
@near=1 TTL {p}k
RPUSH {p}l a
SET {p}l v IFEQ a
SET {p}l v IFNE a
TYPE {p}l
"));

            cases.Add(P("T-STR-43", "WRONGTYPE from every string command on a structured key", @"
HSET {p}h f v
GET {p}h
GETEX {p}h
GETEX {p}h EX 10
GETDEL {p}h
STRLEN {p}h
APPEND {p}h x
GETRANGE {p}h 0 -1
SUBSTR {p}h 0 -1
SETRANGE {p}h 0 x
INCR {p}h
DECR {p}h
INCRBY {p}h 1
DECRBY {p}h 1
INCRBYFLOAT {p}h 1
INCREX {p}h BYINT 1
SET {p}s abc
LCS {p}h {p}s
LCS {p}s {p}h
DIGEST {p}h
DELEX {p}h IFEQ v
SET {p}h v NX
SETNX {p}h v
MSETNX {p}h v {p}other v
MGET {p}h {p}s
SET {p}h v GET
SET {p}h v IFEQ v
GETSET {p}h v
TYPE {p}h
HGET {p}h f
SETEX {p}h 100 v
TYPE {p}h
"));

            cases.Add(P("T-STR-44", "SET replaces a hash", @"
HSET {p}k f v
EXPIRE {p}k 100
SET {p}k v
TYPE {p}k
GET {p}k
TTL {p}k
"));
            cases.Add(P("T-STR-45", "SET replaces a list", @"
RPUSH {p}k a b c
SET {p}k v
TYPE {p}k
GET {p}k
LLEN {p}k
"));
            cases.Add(P("T-STR-46", "SET replaces a set", @"
SADD {p}k a b c
SET {p}k v GET
SET {p}k v
TYPE {p}k
SCARD {p}k
"));
            cases.Add(P("T-STR-47", "SET replaces a sorted set", @"
ZADD {p}k 1 a 2 b
SET {p}k v XX
TYPE {p}k
GET {p}k
"));
            cases.Add(P("T-STR-48", "SET replaces a stream", @"
XADD {p}k 1-1 f v
SET {p}k v
TYPE {p}k
XLEN {p}k
MSET {p}k2 x
XADD {p}k3 1-1 f v
MSET {p}k3 y
TYPE {p}k3
"));

            cases.Add(P("T-STR-49", "Binary-safe values and keys", @"
SET {p}k ""\x00\x01\x02\xff\xfe\r\n\t""
GET {p}k
STRLEN {p}k
APPEND {p}k ""\x00""
GETRANGE {p}k 6 8
SET ""{p}\xc3\xa9 key\t\r\n"" ""\x80""
GET ""{p}\xc3\xa9 key\t\r\n""
EXISTS ""{p}\xc3\xa9 key\t\r\n""
MGET {p}k ""{p}\xc3\xa9 key\t\r\n""
SETRANGE {p}k 1 ""\xc3\x28""
GET {p}k
DEL ""{p}\xc3\xa9 key\t\r\n""
"));
            cases.Add(P("T-STR-71", "INCRBYFLOAT adds decimals and long integers exactly", @"
INCRBYFLOAT {p}a 0.1
INCRBYFLOAT {p}a 0.2
SET {p}b 10
INCRBYFLOAT {p}b 0.1
INCRBYFLOAT {p}b -10
INCRBYFLOAT {p}c 9223372036854775797
INCRBYFLOAT {p}c 10
INCRBYFLOAT {p}d 1e-300
SET {p}e 999999999999999999999
INCRBYFLOAT {p}e 1
GET {p}c
"));
            cases.Add(P("T-STR-50", "Empty values", @"
SET {p}k """"
GET {p}k
STRLEN {p}k
EXISTS {p}k
APPEND {p}k """"
GETRANGE {p}k 0 -1
INCR {p}k
INCRBYFLOAT {p}k 1
OBJECT ENCODING {p}k
MSET {p}a """" {p}b """"
MGET {p}a {p}b
GETSET {p}a x
"));
            // The empty key (D40, M24-03): database 13 under the parity runner's cross-run lock. Since 0.7.0 PepperX refuses
            // the empty key (F15), so the script carries a known incompatibility and the case is listed as skipped.
            cases.Add(RedisParityRunner.Case(SuiteId, "T-STR-51", "T-STR-51: The empty key", EmptyKeySuite.StringScript("T-STR-51")));

            cases.Add(P("T-STR-52", "Size boundary: offsets and lengths beyond proto-max-bulk-len are refused", @"
SETRANGE {p}k 536870912 x
SETRANGE {p}k 536870911 xx
SETBIT {p}k 4294967296 1
EXISTS {p}k
SET {p}s a
SETRANGE {p}s 536870912 x
GET {p}s
"));
            cases.Add(SizeCeilingCase());

            cases.Add(P("T-STR-54", "MGET across types", @"
SET {p}s v
HSET {p}h f v
RPUSH {p}l a
SADD {p}t a
ZADD {p}z 1 a
XADD {p}x 1-1 f v
PFADD {p}p a
MGET {p}s {p}h {p}l {p}t {p}z {p}x {p}missing {p}s
@len MGET {p}p
"));

            cases.Add(RestParityCase());

            cases.Add(Contention("T-STR-56", "APPEND from two nodes keeps every append", async (n, ct) =>
            {
                string k = n.Key("a");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    for (int j = 0; j < 8; j++) RespFamilyCases.Ok(await n.Run(i, ct, "APPEND", k, "x" + (i % 10).ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(512L, RespFamilyCases.Int(await n.Run(0, ct, "STRLEN", k)), "every append landed");
                string? v = RespFamilyCases.Bulk(await n.Run(1, ct, "GET", k));
                Check.True(v != null && v.Length == 512, "value length");
                int[] counts = new int[10];
                for (int c = 0; c < v!.Length; c += 2)
                {
                    Check.Equal('x', v[c], "append units are whole");
                    counts[v[c + 1] - '0']++;
                }
                for (int d = 0; d < 10; d++) Check.Equal(d < 2 ? 32 : 24, counts[d], "appends of digit " + d);
            }));
            cases.Add(Contention("T-STR-57", "SETRANGE from two nodes at disjoint offsets", async (n, ct) =>
            {
                string k = n.Key("r");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    for (int j = 0; j < 4; j++)
                    {
                        int offset = (i * 4 + j) * 4;
                        RespFamilyCases.Ok(await n.Run(i, ct, "SETRANGE", k, offset.ToString(CultureInfo.InvariantCulture), (i * 4 + j).ToString("D4", CultureInfo.InvariantCulture)));
                    }
                });
                string? v = RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k));
                Check.True(v != null && v.Length == 512, "value length");
                for (int s = 0; s < 128; s++) Check.Equal(s.ToString("D4", CultureInfo.InvariantCulture), v!.Substring(s * 4, 4), "slot " + s);
            }));

            AddKeyLockCases(cases);

            return new TestSuiteDescriptor(SuiteId, "RESP strings (T-STR)", cases);
        }

        private static void AddKeyLockCases(List<TestCaseDescriptor> cases)
        {
            // Each read-modify-write string command once under contention: two Durable nodes inside the key lock, or
            // many connections to the Memory server under the key stripe.
            cases.Add(Contention("T-STR-58", "Key lock: INCR", async (n, ct) =>
            {
                string k = n.Key("i");
                await RespFamilyCases.Parallel(32, async i => { for (int j = 0; j < 10; j++) RespFamilyCases.Ok(await n.Run(i, ct, "INCR", k)); });
                Check.Equal("320", RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k)), "INCR total");
            }));
            cases.Add(Contention("T-STR-59", "Key lock: DECR", async (n, ct) =>
            {
                string k = n.Key("d");
                await RespFamilyCases.Parallel(32, async i => { for (int j = 0; j < 10; j++) RespFamilyCases.Ok(await n.Run(i, ct, "DECR", k)); });
                Check.Equal("-320", RespFamilyCases.Bulk(await n.Run(1, ct, "GET", k)), "DECR total");
            }));
            cases.Add(Contention("T-STR-60", "Key lock: INCRBY and DECRBY", async (n, ct) =>
            {
                string k = n.Key("b");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    for (int j = 0; j < 5; j++)
                    {
                        RespFamilyCases.Ok(await n.Run(i, ct, "INCRBY", k, "7"));
                        RespFamilyCases.Ok(await n.Run(i, ct, "DECRBY", k, "3"));
                    }
                });
                Check.Equal("640", RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k)), "INCRBY and DECRBY total");
            }));
            cases.Add(Contention("T-STR-61", "Key lock: INCRBYFLOAT", async (n, ct) =>
            {
                string k = n.Key("f");
                await RespFamilyCases.Parallel(32, async i => { for (int j = 0; j < 8; j++) RespFamilyCases.Ok(await n.Run(i, ct, "INCRBYFLOAT", k, "0.25")); });
                Check.Equal("64", RespFamilyCases.Bulk(await n.Run(1, ct, "GET", k)), "INCRBYFLOAT total");
            }));
            cases.Add(Contention("T-STR-62", "Key lock: INCREX", async (n, ct) =>
            {
                string k = n.Key("x");
                await RespFamilyCases.Parallel(32, async i => { for (int j = 0; j < 8; j++) RespFamilyCases.Ok(await n.Run(i, ct, "INCREX", k, "BYINT", "2")); });
                Check.Equal("512", RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k)), "INCREX total");
            }));
            cases.Add(Contention("T-STR-63", "Key lock: APPEND", async (n, ct) =>
            {
                string k = n.Key("a");
                await RespFamilyCases.Parallel(32, async i => { for (int j = 0; j < 10; j++) RespFamilyCases.Ok(await n.Run(i, ct, "APPEND", k, "ab")); });
                Check.Equal(640L, RespFamilyCases.Int(await n.Run(1, ct, "STRLEN", k)), "APPEND total");
            }));
            cases.Add(Contention("T-STR-64", "Key lock: SETRANGE growing one value", async (n, ct) =>
            {
                string k = n.Key("r");
                await RespFamilyCases.Parallel(32, async i => { RespFamilyCases.Ok(await n.Run(i, ct, "SETRANGE", k, (i * 2).ToString(CultureInfo.InvariantCulture), "zz")); });
                Check.Equal(new string('z', 64), RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k)), "every range written");
            }));
            cases.Add(Contention("T-STR-65", "Key lock: SETNX and SET NX have one winner", async (n, ct) =>
            {
                string a = n.Key("a");
                string b = n.Key("b");
                ConcurrentBag<string> setnx = new ConcurrentBag<string>();
                ConcurrentBag<string> setNx = new ConcurrentBag<string>();
                await RespFamilyCases.Parallel(32, async i =>
                {
                    setnx.Add(await n.Run(i, ct, "SETNX", a, i.ToString(CultureInfo.InvariantCulture)));
                    setNx.Add(await n.Run(i, ct, "SET", b, i.ToString(CultureInfo.InvariantCulture), "NX"));
                });
                Check.Equal(1, Count(setnx, ":1\r\n"), "one SETNX wins");
                Check.Equal(1, Count(setNx, "+OK\r\n"), "one SET NX wins");
            }));
            cases.Add(Contention("T-STR-66", "Key lock: GETSET hands every value on exactly once", async (n, ct) =>
            {
                string k = n.Key("g");
                RespFamilyCases.Ok(await n.Run(0, ct, "SET", k, "start"));
                ConcurrentBag<string> seen = new ConcurrentBag<string>();
                await RespFamilyCases.Parallel(32, async i =>
                {
                    string? old = RespFamilyCases.Bulk(await n.Run(i, ct, "GETSET", k, "v" + i.ToString(CultureInfo.InvariantCulture)));
                    if (old != null) seen.Add(old);
                });
                seen.Add(RespFamilyCases.Bulk(await n.Run(0, ct, "GET", k))!);
                Check.Equal(33, new HashSet<string>(seen, StringComparer.Ordinal).Count, "every value seen once");
            }));
            cases.Add(Contention("T-STR-67", "Key lock: GETDEL returns the value to one caller", async (n, ct) =>
            {
                ConcurrentBag<string> got = new ConcurrentBag<string>();
                for (int r = 0; r < 8; r++)
                {
                    string k = n.Key("d" + r.ToString(CultureInfo.InvariantCulture));
                    RespFamilyCases.Ok(await n.Run(0, ct, "SET", k, "v"));
                    await RespFamilyCases.Parallel(16, async i =>
                    {
                        string? v = RespFamilyCases.Bulk(await n.Run(i, ct, "GETDEL", k));
                        if (v != null) got.Add(k);
                    });
                }
                Check.Equal(8, got.Count, "each key deleted once");
            }));
            cases.Add(Contention("T-STR-68", "Key lock: SET GET swaps every value exactly once", async (n, ct) =>
            {
                string k = n.Key("s");
                ConcurrentBag<string> seen = new ConcurrentBag<string>();
                await RespFamilyCases.Parallel(32, async i =>
                {
                    string? old = RespFamilyCases.Bulk(await n.Run(i, ct, "SET", k, "v" + i.ToString(CultureInfo.InvariantCulture), "GET"));
                    seen.Add(old ?? "(nil)");
                });
                seen.Add(RespFamilyCases.Bulk(await n.Run(1, ct, "GET", k))!);
                Check.Equal(33, new HashSet<string>(seen, StringComparer.Ordinal).Count, "each value seen once");
            }));
            cases.Add(Contention("T-STR-69", "Key lock: GETEX and SET IFEQ compare-and-set", async (n, ct) =>
            {
                string k = n.Key("c");
                RespFamilyCases.Ok(await n.Run(0, ct, "SET", k, "0"));
                ConcurrentBag<string> wins = new ConcurrentBag<string>();
                await RespFamilyCases.Parallel(16, async i => { RespFamilyCases.Ok(await n.Run(i, ct, "GETEX", k, "EX", (1000 + i).ToString(CultureInfo.InvariantCulture))); });
                Check.True(RespFamilyCases.Int(await n.Run(0, ct, "TTL", k)) > 900, "GETEX set a TTL");
                await RespFamilyCases.Parallel(16, async i =>
                {
                    string r = await n.Run(i, ct, "SET", k, "w" + i.ToString(CultureInfo.InvariantCulture), "IFEQ", "0");
                    if (r == "+OK\r\n") wins.Add(r);
                });
                Check.Equal(1, wins.Count, "one IFEQ wins");
                long ttl = RespFamilyCases.Int(await n.Run(0, ct, "TTL", k));
                Check.True(ttl == -1, "SET IFEQ without an expiry option clears the TTL: " + ttl);
            }));
            cases.Add(Contention("T-STR-70", "Key lock: MSETNX and MSET write all keys together", async (n, ct) =>
            {
                string a = n.Key("m1");
                string b = n.Key("m2");
                ConcurrentBag<string> msetnx = new ConcurrentBag<string>();
                await RespFamilyCases.Parallel(32, async i =>
                {
                    string v = i.ToString(CultureInfo.InvariantCulture);
                    msetnx.Add(await n.Run(i, ct, "MSETNX", a, v, b, v));
                });
                Check.Equal(1, Count(msetnx, ":1\r\n"), "one MSETNX wins");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    string v = "s" + i.ToString(CultureInfo.InvariantCulture);
                    RespFamilyCases.Ok(await n.Run(i, ct, "MSET", a, v, b, v));
                });
                List<string> both = RespFamilyCases.Bulks(await n.Run(0, ct, "MGET", a, b));
                Check.Equal(both[0], both[1], "MSET wrote both keys together");
            }));
        }

        private static TestCaseDescriptor SizeCeilingCase()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, "T-STR-53", "T-STR-53: Size boundary: a value at the configured ceiling is accepted and one byte more is refused", async ct =>
            {
                // A private server with a 4 KiB object ceiling, so the boundary is reached in milliseconds.
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
                {
                    s.Storage.MaxObjectBytes = 4096;
                    s.Storage.Memory.MaxObjectBytes = 4096;
                }, ct).ConfigureAwait(false))
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    string tooLong = "-ERR string exceeds maximum allowed size (proto-max-bulk-len)\r\n";
                    string full = new string('a', 4096);
                    Check.Equal("+OK\r\n", await px.CommandAsync("SET", "k", full), "SET at the ceiling");
                    Check.Equal(tooLong, await px.CommandAsync("APPEND", "k", "b"), "APPEND past the ceiling");
                    Check.Equal(tooLong, await px.CommandAsync("SETRANGE", "k", "4096", "b"), "SETRANGE past the ceiling");
                    Check.Equal(":4096\r\n", await px.CommandAsync("SETRANGE", "k", "4095", "b"), "SETRANGE at the ceiling");
                    Check.Equal(":4096\r\n", await px.CommandAsync("STRLEN", "k"), "value unchanged");
                    Check.Equal(":0\r\n", await px.CommandAsync("SETBIT", "k", "32767", "0"), "SETBIT inside the ceiling");
                    Check.Equal(tooLong, await px.CommandAsync("SETBIT", "k", "32768", "1"), "SETBIT past the ceiling");
                    Check.Equal(":4095\r\n", await px.CommandAsync("APPEND", "j", new string('c', 4095)), "APPEND below the ceiling");
                    Check.Equal(":4096\r\n", await px.CommandAsync("APPEND", "j", "c"), "APPEND to the ceiling");
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor RestParityCase()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, "T-STR-55", "T-STR-55: RESP and REST agree on bytes and MD5", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-";
                byte[] value = new byte[3000];
                for (int i = 0; i < value.Length; i++) value[i] = (byte)((i * 37 + 11) % 256);
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9");
                    try
                    {
                        // RESP write, REST read.
                        Check.Equal("+OK\r\n", await px.CommandAsync(new byte[][] { RespFamilyCases.Latin1("SET"), RespFamilyCases.Latin1(prefix + "a"), value }), "SET");
                        HttpResponseMessage get = await server.Client.GetAsync("/v1.0/containers/resp9/object?key=" + prefix + "a", ct);
                        Check.Equal(200, (int)get.StatusCode, "REST GET status");
                        byte[] body = await get.Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(Convert.ToHexString(value), Convert.ToHexString(body), "REST bytes equal RESP bytes");
                        Check.Equal(Convert.ToHexString(MD5.HashData(value)), Convert.ToHexString(MD5.HashData(body)), "MD5");

                        // REST write, RESP read.
                        ByteArrayContent content = new ByteArrayContent(value);
                        HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/resp9/object?key=" + prefix + "b", content, ct);
                        Check.True((int)put.StatusCode / 100 == 2, "REST PUT status " + (int)put.StatusCode);
                        string wire = await px.CommandAsync("GET", prefix + "b");
                        string? got = RespFamilyCases.Bulk(wire);
                        Check.True(got != null, "RESP GET");
                        Check.Equal(Convert.ToHexString(value), Convert.ToHexString(Encoding.Latin1.GetBytes(got!)), "RESP bytes equal REST bytes");

                        // An in-place RESP edit is visible to REST.
                        await px.CommandAsync("APPEND", prefix + "b", "tail");
                        byte[] after = await (await server.Client.GetAsync("/v1.0/containers/resp9/object?key=" + prefix + "b", ct)).Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(3004, after.Length, "REST sees the APPEND");
                        Check.Equal("tail", Encoding.ASCII.GetString(after, 3000, 4), "appended bytes");
                    }
                    finally
                    {
                        await px.CommandAsync("DEL", prefix + "a", prefix + "b");
                    }
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RespFamilyCases.Parity(SuiteId, id, name, script);
        }

        private static TestCaseDescriptor Contention(string id, string name, Func<ContentionNodes, CancellationToken, Task> body)
        {
            return RespFamilyCases.Contention(SuiteId, id, name, 32, body);
        }

        private static int Count(IEnumerable<string> replies, string expected)
        {
            int count = 0;
            foreach (string r in replies)
            {
                if (r == expected) count++;
            }
            return count;
        }
    }
}
