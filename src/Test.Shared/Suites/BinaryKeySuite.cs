namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared.Suites.Search;
    using Touchstone.Core;

    /// <summary>
    /// T-BIN-11 to T-BIN-60 (V020_PLAN.md Appendix A, M24-02): binary keys over RESP, compared byte for byte with
    /// Redis 8.12.1 in RESP2 and RESP3 for every family. Every key starts with the run's <c>{p}</c> and then holds
    /// bytes from the "nasty key set" (a control byte, lone continuation bytes, <c>\xff</c>, the U+FFFD encoding, an
    /// overlong and a surrogate encoding, a truncated sequence, valid two- to four-byte characters, and whitespace).
    /// Since 0.7.0 a key is a file path (archive/FILE_PROTOCOLS_PLAN.md F15) and cannot hold NUL, so the scripts that wrote keys
    /// holding NUL use <c>\x1f</c> in its place; T-BIN-13 checks that NUL keys are refused. T-BIN-45B (NOGROUP errors for
    /// missing keys) and T-BIN-60 (COMMAND GETKEYS) still name NUL keys: F15 refuses a key at write, and neither case writes
    /// one, so PepperX answers exactly as Redis does in both modes (FP3.12 ran both against redis:8.12.1, RESP2 and RESP3).
    /// Memory mode is binary-correct after M24-02; Durable mode after M24-04, which stores keys as <c>bytea</c>.
    /// T-BIN-94 (M24-13) runs the differential fuzzer with its binary key alphabet over every fixed seed.
    /// </summary>
    public static class BinaryKeySuite
    {
        #region Public-Members

        /// <summary>
        /// Base suite identifier (the Memory target appends "Memory").
        /// </summary>
        public static string BaseId => _BaseId;

        #endregion

        #region Private-Members

        private static readonly string _BaseId = "BinaryKeys";

        // The nasty key set, in script notation, every key after the run's prefix. Since 0.7.0 a key cannot hold NUL (F15),
        // so the control byte \x1f stands where the set had NUL; T-BIN-13 checks that the NUL forms (_NulTails) are refused.
        private static readonly string[] _Nasty = new string[]
        {
            "\"{p}\\x1fk\"", "\"{p}k\\x1fk\"", "\"{p}k\\x1f\"", "\"{p}\\x80\"", "\"{p}\\xff\"", "\"{p}\\xef\\xbf\\xbd\"", "\"{p}\\xc0\\x80\"",
            "\"{p}\\xed\\xa0\\x80\"", "\"{p}\\xe2\\x82\"", "\"{p}\\xc3\\xa9\"", "\"{p}\\xe2\\x82\\xac\"", "\"{p}\\xf0\\x9f\\x98\\x80\"",
            "\"{p}\\r\\n\\t \"", "\"{p}\\xff\\xff\\xff\\xff\\xff\\xff\""
        };

        // The same keys as bytes after the prefix (for the direct SCAN checks).
        private static readonly byte[][] _NastyBytes = new byte[][]
        {
            new byte[] { 0x1F, 0x6B }, new byte[] { 0x6B, 0x1F, 0x6B }, new byte[] { 0x6B, 0x1F }, new byte[] { 0x80 }, new byte[] { 0xFF },
            new byte[] { 0xEF, 0xBF, 0xBD }, new byte[] { 0xC0, 0x80 }, new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0xE2, 0x82 },
            new byte[] { 0xC3, 0xA9 }, new byte[] { 0xE2, 0x82, 0xAC }, new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, new byte[] { 0x0D, 0x0A, 0x09, 0x20 },
            new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }
        };

        // Keys holding NUL at the start, middle, and end, after the prefix: refused since 0.7.0 (F15, T-BIN-13).
        private static readonly byte[][] _NulTails = new byte[][]
        {
            new byte[] { 0x00, 0x6B }, new byte[] { 0x6B, 0x00, 0x6B }, new byte[] { 0x6B, 0x00 }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            List<TestCaseDescriptor> cases = Cases(target);
            return TestTarget.Retarget(new TestSuiteDescriptor(_BaseId, "Binary keys (T-BIN-11 to T-BIN-60, T-BIN-94)", cases), target);
        }

        #endregion

        #region Private-Methods

        private static List<TestCaseDescriptor> Cases(TestTargetEnum target)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-BIN-11 to T-BIN-20: identity.
            cases.Add(P("T-BIN-11", "\\xff, \\x80, and \\xef\\xbf\\xbd are three keys", @"
SET ""{p}\xff"" a
SET ""{p}\x80"" b
SET ""{p}\xef\xbf\xbd"" c
GET ""{p}\xff""
GET ""{p}\x80""
GET ""{p}\xef\xbf\xbd""
EXISTS ""{p}\xff"" ""{p}\x80"" ""{p}\xef\xbf\xbd"" ""{p}\xfe""
@unordered KEYS {p}*
"));
            cases.Add(Combined("T-BIN-12", "Each key of the nasty set round-trips through SET, GET, KEYS, and SCAN", NastyRoundTrip(), ScanNastyAsync));
            cases.Add(target == TestTargetEnum.Durable
                ? new TestCaseDescriptor(_BaseId, "T-BIN-13", "T-BIN-13: NUL keys are refused (F15); the rest of the nasty set keeps its exact bytes in the extents rows", NulKeysDurableAsync)
                : Skip("T-BIN-13", "NUL keys in Durable, including the extents row bytes", "Durable only"));
            cases.Add(P("T-BIN-14", "Keys differing in one invalid byte", @"
SET ""{p}a\x80b"" one
SET ""{p}a\x81b"" two
SET ""{p}\xc3"" three
SET ""{p}\xc3\xa9"" four
SET ""{p}\xc3\xa9\x80"" five
GET ""{p}a\x80b""
GET ""{p}a\x81b""
GET ""{p}\xc3""
GET ""{p}\xc3\xa9""
GET ""{p}\xc3\xa9\x80""
@unordered KEYS {p}*
"));
            cases.Add(P("T-BIN-15", "MSET and MGET over the whole set", "MSET " + Pairs() + "\nMGET " + String.Join(" ", _Nasty) + " {p}missing\n@unordered KEYS {p}*\n"));
            cases.Add(P("T-BIN-16", "DEL of the whole set in one call", "MSET " + Pairs() + "\nDEL " + String.Join(" ", _Nasty) + " {p}missing\nKEYS {p}*\nDEL " + String.Join(" ", _Nasty) + "\n"));
            cases.Add(P("T-BIN-17", "EXISTS counts, duplicates included", "MSET " + Pairs() + "\nEXISTS " + String.Join(" ", _Nasty) + "\nEXISTS " + _Nasty[4] + " " + _Nasty[4] + " " + _Nasty[5] + " {p}missing\nDEL " + _Nasty[4] + "\nEXISTS " + String.Join(" ", _Nasty) + "\n"));
            cases.Add(P("T-BIN-18", "TYPE per type on a binary key", @"
SET ""{p}\xff\x1fs"" v
HSET ""{p}\xff\x1fh"" f v
RPUSH ""{p}\xff\x1fl"" a
SADD ""{p}\xff\x1ft"" a
ZADD ""{p}\xff\x1fz"" 1 a
XADD ""{p}\xff\x1fx"" 1-1 f v
PFADD ""{p}\xff\x1fp"" a
TYPE ""{p}\xff\x1fs""
TYPE ""{p}\xff\x1fh""
TYPE ""{p}\xff\x1fl""
TYPE ""{p}\xff\x1ft""
TYPE ""{p}\xff\x1fz""
TYPE ""{p}\xff\x1fx""
TYPE ""{p}\xff\x1fp""
TYPE ""{p}\xff\x1fmissing""
TYPE ""{p}\xff""
"));
            cases.Add(P("T-BIN-19", "OBJECT ENCODING, OBJECT FREQ, and OBJECT REFCOUNT on binary keys", @"
SET ""{p}\x80i"" 123
SET ""{p}\x80e"" short
SET ""{p}\x80r"" aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
HSET ""{p}\x80h"" f v
RPUSH ""{p}\x80l"" a
SADD ""{p}\x80t"" 1
ZADD ""{p}\x80z"" 1 a
OBJECT ENCODING ""{p}\x80i""
OBJECT ENCODING ""{p}\x80e""
OBJECT ENCODING ""{p}\x80r""
OBJECT ENCODING ""{p}\x80h""
OBJECT ENCODING ""{p}\x80l""
OBJECT ENCODING ""{p}\x80t""
OBJECT ENCODING ""{p}\x80z""
OBJECT ENCODING ""{p}\x80missing""
OBJECT REFCOUNT ""{p}\x80e""
"));
            cases.Add(target == TestTargetEnum.Memory
                ? Direct("T-BIN-20", "MEMORY USAGE of a binary key matches a text key with the same bytes count and returns to nil after DEL", MemoryUsageAsync)
                : Skip("T-BIN-20", "MEMORY USAGE and Memory accounting for a binary key", "Memory only"));

            // T-BIN-21 to T-BIN-60: families.
            cases.Add(P("T-BIN-21", "Strings: APPEND, SETRANGE, GETRANGE, LCS across two binary keys, MSETNX, GETDEL, SET ... GET", @"
SET ""{p}\xff\x01"" ohmytext
SET ""{p}\x80\x02"" mynewtext
LCS ""{p}\xff\x01"" ""{p}\x80\x02""
LCS ""{p}\xff\x01"" ""{p}\x80\x02"" LEN
LCS ""{p}\xff\x01"" ""{p}\x80\x02"" IDX MINMATCHLEN 2 WITHMATCHLEN
APPEND ""{p}\xff\x01"" ""\x00\xff""
APPEND ""{p}\xc3"" abc
SETRANGE ""{p}\xc3"" 5 xyz
GETRANGE ""{p}\xc3"" 0 -1
STRLEN ""{p}\xc3""
MSETNX ""{p}\xe2\x82"" 1 ""{p}\xe2\x82\xac"" 2
MSETNX ""{p}\xe2\x82"" 3 ""{p}\xf0"" 4
MGET ""{p}\xe2\x82"" ""{p}\xe2\x82\xac"" ""{p}\xf0""
SET ""{p}\xe2\x82"" new GET
GETDEL ""{p}\xe2\x82""
GETDEL ""{p}\xe2\x82""
SET ""{p}\xed\xa0\x80"" v NX
SET ""{p}\xed\xa0\x80"" w NX GET
SET ""{p}\xed\xa0\x80"" w XX GET
GETEX ""{p}\xed\xa0\x80"" PX 100000
GETSET ""{p}\xed\xa0\x80"" z
SETNX ""{p}\xed\xa0\x80"" q
"));
            cases.Add(P("T-BIN-22", "Strings: counters and floats on binary keys", @"
INCR ""{p}\x1f""
INCRBY ""{p}\x1f"" 41
DECR ""{p}\x1f""
DECRBY ""{p}\x1f"" 2
INCRBYFLOAT ""{p}\x1ff"" 1.5
GET ""{p}\x1f""
GET ""{p}\x1ff""
SETEX ""{p}\x1fe"" 100 v
PSETEX ""{p}\x1fe2"" 100000 v
@near=1 TTL ""{p}\x1fe""
@near=1000 PTTL ""{p}\x1fe2""
SUBSTR ""{p}\x1ff"" 0 1
"));
            cases.Add(P("T-BIN-23", "Bits: SETBIT, BITCOUNT, BITPOS, BITFIELD, and BITOP into a binary destination", @"
SETBIT ""{p}\xff\xfe"" 7 1
SETBIT ""{p}\x80\x81"" 0 1
GETBIT ""{p}\xff\xfe"" 7
BITCOUNT ""{p}\xff\xfe""
BITPOS ""{p}\x80\x81"" 1
BITOP OR ""{p}\xc0\x80dest"" ""{p}\xff\xfe"" ""{p}\x80\x81""
BITOP AND ""{p}\xc0\x80and"" ""{p}\xff\xfe"" ""{p}\x80\x81""
BITOP NOT ""{p}\xc0\x80not"" ""{p}\xff\xfe""
GET ""{p}\xc0\x80dest""
GET ""{p}\xc0\x80and""
GET ""{p}\xc0\x80not""
BITFIELD ""{p}\xe2\x82"" SET u8 0 255 GET u4 0 INCRBY u8 8 3
BITFIELD_RO ""{p}\xe2\x82"" GET u8 0
"));
            cases.Add(P("T-BIN-24", "HyperLogLog: PFADD, PFCOUNT over several binary keys, PFMERGE into a binary destination", @"
PFADD ""{p}\xff\x1fh1"" a b c
PFADD ""{p}\x80\x1fh2"" c d e
PFCOUNT ""{p}\xff\x1fh1""
PFCOUNT ""{p}\xff\x1fh1"" ""{p}\x80\x1fh2""
PFMERGE ""{p}\xef\xbf\xbd"" ""{p}\xff\x1fh1"" ""{p}\x80\x1fh2""
PFCOUNT ""{p}\xef\xbf\xbd""
GET ""{p}\xef\xbf\xbd""
TYPE ""{p}\xef\xbf\xbd""
"));
            cases.Add(P("T-BIN-25", "Keys: RENAME and RENAMENX between binary keys", @"
SET ""{p}\xff"" v
RENAME ""{p}\xff"" ""{p}\x80""
EXISTS ""{p}\xff""
GET ""{p}\x80""
SET ""{p}\xef\xbf\xbd"" other
RENAMENX ""{p}\x80"" ""{p}\xef\xbf\xbd""
RENAMENX ""{p}\x80"" ""{p}\x1f""
GET ""{p}\x1f""
RENAME ""{p}\x1f"" ""{p}\x1f""
RENAME ""{p}\xfe"" ""{p}\x1f""
HSET ""{p}\xc3h"" f v
RENAME ""{p}\xc3h"" ""{p}\xc3\xa9h""
HGETALL ""{p}\xc3\xa9h""
@unordered KEYS {p}*
"));
            RedisScript copyMove = RedisScript.Parse("T-BIN-26", @"
SET ""{p}\xff"" v
COPY ""{p}\xff"" ""{p}\x80""
COPY ""{p}\xff"" ""{p}\x80""
COPY ""{p}\xff"" ""{p}\x80"" REPLACE
GET ""{p}\x80""
COPY ""{p}\xff"" ""{p}\xff"" DB 10
MOVE ""{p}\x80"" 10
EXISTS ""{p}\x80""
SELECT 10
GET ""{p}\xff""
GET ""{p}\x80""
MOVE ""{p}\x80"" 9
SELECT 9
GET ""{p}\x80""
");
            cases.Add(RedisParityRunner.Case(_BaseId, "T-BIN-26", "T-BIN-26: Keys: COPY and MOVE with binary keys, across databases", copyMove));
            cases.Add(P("T-BIN-27", "Keys: EXPIRE, TTL, PERSIST, EXPIRETIME, TOUCH, UNLINK on binary keys", @"
SET ""{p}\x1f\xff"" v
EXPIRE ""{p}\x1f\xff"" 100
@near=1 TTL ""{p}\x1f\xff""
PEXPIRE ""{p}\x1f\xff"" 200000 GT
@near=1000 PTTL ""{p}\x1f\xff""
EXPIREAT ""{p}\x1f\xff"" 4102444800
EXPIRETIME ""{p}\x1f\xff""
PEXPIRETIME ""{p}\x1f\xff""
PERSIST ""{p}\x1f\xff""
TTL ""{p}\x1f\xff""
TOUCH ""{p}\x1f\xff"" ""{p}\x80"" ""{p}\x1f\xff""
SET ""{p}\x80"" w
UNLINK ""{p}\x1f\xff"" ""{p}\x80"" ""{p}\xfe""
EXISTS ""{p}\x1f\xff"" ""{p}\x80""
TTL ""{p}\x80""
"));
            RedisScript randomKey = RedisScript.Parse("T-BIN-28", @"
SET ""{p}\xff\x1f\x80"" v
RANDOMKEY
DEL ""{p}\xff\x1f\x80""
RANDOMKEY
");
            randomKey.EmptyKey = true;
            cases.Add(RedisParityRunner.Case(_BaseId, "T-BIN-28", "T-BIN-28: Keys: RANDOMKEY on a one-key database returns the binary key (database 13, under the empty-key lock)", randomKey));
            cases.Add(P("T-BIN-29", "KEYS patterns over bytes: *, ? (one byte), [\\x80-\\xff], and escaped metacharacters", @"
SET ""{p}caf\xc3\xa9"" 1
SET ""{p}cafe"" 2
SET ""{p}caf\xff"" 3
SET ""{p}a*b"" 4
SET ""{p}a?b"" 5
SET ""{p}a[b"" 6
SET ""{p}axb"" 7
@unordered KEYS {p}*
@unordered KEYS {p}caf?
@unordered KEYS {p}caf??
@unordered KEYS ""{p}caf[\x80-\xff]*""
@unordered KEYS ""{p}caf\xc3*""
@unordered KEYS ""{p}caf\xc3?""
@unordered KEYS {p}a\*b
@unordered KEYS {p}a\?b
@unordered KEYS {p}a\[b
@unordered KEYS {p}a?b
@unordered KEYS ""{p}[^c]*""
"));
            cases.Add(Direct("T-BIN-30", "SCAN MATCH over bytes to completion, on both servers, for *, ?, ??, a byte class, and a byte prefix ending inside a character", ScanPatternsAsync));
            cases.Add(Direct("T-BIN-31", "SCAN TYPE with binary keys of every core type, on both servers", ScanTypeAsync));
            cases.Add(P("T-BIN-32", "SORT with BY and GET patterns holding binary bytes", @"
RPUSH ""{p}\xff\x1flist"" 1 2 3
SET ""{p}\x80w_1"" 30
SET ""{p}\x80w_2"" 10
SET ""{p}\x80w_3"" 20
SET ""{p}\xc3\xa9o_1"" one
SET ""{p}\xc3\xa9o_2"" two
SET ""{p}\xc3\xa9o_3"" three
HSET ""{p}\xe2\x82h_1"" f a
HSET ""{p}\xe2\x82h_2"" f b
HSET ""{p}\xe2\x82h_3"" f c
SORT ""{p}\xff\x1flist"" BY ""{p}\x80w_*""
SORT ""{p}\xff\x1flist"" BY ""{p}\x80w_*"" GET ""{p}\xc3\xa9o_*"" GET #
SORT ""{p}\xff\x1flist"" BY nosort GET ""{p}\xe2\x82h_*->f""
SORT ""{p}\xff\x1flist"" BY ""{p}\x80w_*"" DESC GET ""{p}\xc3\xa9o_*"" STORE ""{p}\xed\xa0\x80dst""
LRANGE ""{p}\xed\xa0\x80dst"" 0 -1
SORT_RO ""{p}\xff\x1flist"" BY ""{p}\x80w_*"" GET ""{p}\xc3\xa9o_*""
"));
            cases.Add(P("T-BIN-33", "DUMP and RESTORE of every core type at a binary key", @"
SET ""{p}\xffs"" hello
HSET ""{p}\xffh"" f v g w
RPUSH ""{p}\xffl"" a b c
SADD ""{p}\xfft"" x y
ZADD ""{p}\xffz"" 1 a 2 b
XADD ""{p}\xffx"" 1-1 f v
PFADD ""{p}\xffp"" a b
DUMP ""{p}\xffs""
DUMP ""{p}\xffh""
DUMP ""{p}\xffl""
DUMP ""{p}\xfft""
DUMP ""{p}\xffz""
DUMP ""{p}\xffp""
DUMP ""{p}\xffmissing""
"));
            cases.Add(Direct("T-BIN-34", "RESTORE of each DUMP payload at another binary key reads back the same on both servers, and a time series DUMP is byte-equal to Redis", RestoreAsync));
            cases.Add(P("T-BIN-35", "Hashes on binary keys: HSET, HGETALL, HSCAN, HINCRBY, HRANDFIELD count", @"
HSET ""{p}\x1f\xff"" f1 v1 f2 v2 ""\xff"" ""\x80""
HGET ""{p}\x1f\xff"" ""\xff""
@pairs HGETALL ""{p}\x1f\xff""
HLEN ""{p}\x1f\xff""
HINCRBY ""{p}\x1f\xff"" n 5
HINCRBYFLOAT ""{p}\x1f\xff"" n 1.5
HDEL ""{p}\x1f\xff"" f1 nope
HEXISTS ""{p}\x1f\xff"" f2
HSETNX ""{p}\x1f\xff"" f2 x
@unordered HKEYS ""{p}\x1f\xff""
HSTRLEN ""{p}\x1f\xff"" f2
HMGET ""{p}\x1f\xff"" f2 n missing
@len HRANDFIELD ""{p}\x1f\xff"" 2
"));
            cases.Add(P("T-BIN-36", "Hashes on binary keys with field expiry", @"
HSET ""{p}\xc0\x80"" a 1 b 2 c 3
HEXPIRE ""{p}\xc0\x80"" 100 FIELDS 2 a b
@len HTTL ""{p}\xc0\x80"" FIELDS 3 a b c
HPEXPIRE ""{p}\xc0\x80"" 100000 FIELDS 1 c
@len HPTTL ""{p}\xc0\x80"" FIELDS 1 c
HPERSIST ""{p}\xc0\x80"" FIELDS 1 a
HTTL ""{p}\xc0\x80"" FIELDS 1 a
HEXPIRETIME ""{p}\xc0\x80"" FIELDS 1 missing
HGETDEL ""{p}\xc0\x80"" FIELDS 1 b
HGETEX ""{p}\xc0\x80"" PERSIST FIELDS 1 c
HSETEX ""{p}\xc0\x80"" FNX EX 100 FIELDS 1 d 4
@len HTTL ""{p}\xc0\x80"" FIELDS 1 d
@pairs HGETALL ""{p}\xc0\x80""
"));
            cases.Add(P("T-BIN-37", "Lists on binary keys: LPUSH, RPUSH, LMOVE, RPOPLPUSH, LRANGE, LPOS", @"
RPUSH ""{p}\xff\x01"" a b c d
LPUSH ""{p}\x80\x02"" z
LMOVE ""{p}\xff\x01"" ""{p}\x80\x02"" LEFT RIGHT
LMOVE ""{p}\xff\x01"" ""{p}\xff\x01"" RIGHT LEFT
RPOPLPUSH ""{p}\xff\x01"" ""{p}\xe2\x82""
LRANGE ""{p}\xff\x01"" 0 -1
LRANGE ""{p}\x80\x02"" 0 -1
LRANGE ""{p}\xe2\x82"" 0 -1
LPOS ""{p}\x80\x02"" a
LINDEX ""{p}\x80\x02"" -1
LLEN ""{p}\xe2\x82""
LPUSHX ""{p}\xfe"" x
RPUSHX ""{p}\xe2\x82"" y
LINSERT ""{p}\xe2\x82"" BEFORE y w
LSET ""{p}\xe2\x82"" 0 q
LREM ""{p}\xe2\x82"" 0 w
LTRIM ""{p}\xe2\x82"" 0 0
LRANGE ""{p}\xe2\x82"" 0 -1
"));
            cases.Add(P("T-BIN-38", "Lists on binary keys: LMPOP and BLMPOP across keys, BLMOVE and BLPOP served at once", @"
RPUSH ""{p}\x80b"" 1 2 3
LMPOP 3 ""{p}\xffa"" ""{p}\x80b"" ""{p}\xc3c"" LEFT COUNT 2
BLMPOP 1 2 ""{p}\xffa"" ""{p}\x80b"" RIGHT
RPUSH ""{p}\xffa"" x y
BLMOVE ""{p}\xffa"" ""{p}\xc3c"" LEFT LEFT 1
BLPOP ""{p}\xfe"" ""{p}\xffa"" 1
BRPOP ""{p}\xc3c"" 1
BRPOPLPUSH ""{p}\xffa"" ""{p}\xc3c"" 1
LMPOP 2 ""{p}\xffa"" ""{p}\xc3c"" LEFT
"));
            cases.Add(P("T-BIN-39", "Sets on binary keys: SADD, SMOVE, SISMEMBER, SMISMEMBER, SCARD, SPOP count", @"
SADD ""{p}\x1fs"" a b c ""\xff""
SADD ""{p}\xff\x1f"" c d
SMOVE ""{p}\x1fs"" ""{p}\xff\x1f"" a
SMOVE ""{p}\x1fs"" ""{p}\xff\x1f"" missing
SISMEMBER ""{p}\xff\x1f"" a
SMISMEMBER ""{p}\x1fs"" a b ""\xff""
SCARD ""{p}\x1fs""
@unordered SMEMBERS ""{p}\x1fs""
@unordered SMEMBERS ""{p}\xff\x1f""
SREM ""{p}\x1fs"" ""\xff""
@len SPOP ""{p}\x1fs"" 1
"));
            cases.Add(P("T-BIN-40", "Sets on binary keys: SINTERSTORE, SUNIONSTORE, SDIFFSTORE, SINTERCARD, SINTER, SUNION, SDIFF", @"
SADD ""{p}\xe2\x82a"" 1 2 3 4
SADD ""{p}\xe2\x82\xacb"" 3 4 5
SINTERSTORE ""{p}\xf0\x9f\x98\x80i"" ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb""
SUNIONSTORE ""{p}\xf0\x9f\x98\x80u"" ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb""
SDIFFSTORE ""{p}\xf0\x9f\x98\x80d"" ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb"" ""{p}\xfe""
SINTERCARD 2 ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb"" LIMIT 1
@unordered SMEMBERS ""{p}\xf0\x9f\x98\x80i""
@unordered SMEMBERS ""{p}\xf0\x9f\x98\x80u""
@unordered SMEMBERS ""{p}\xf0\x9f\x98\x80d""
@unordered SINTER ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb""
@unordered SUNION ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb""
@unordered SDIFF ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb""
"));
            cases.Add(P("T-BIN-41", "Sorted sets on binary keys: ZADD, ZRANGE, ZSCORE, ZINCRBY, ZRANK, ZMPOP, BZPOPMIN served at once", @"
ZADD ""{p}\xff\x80"" 1 a 2 b 3 c
ZADD ""{p}\x80\xff"" 5 x
ZRANGE ""{p}\xff\x80"" 0 -1 WITHSCORES
ZSCORE ""{p}\xff\x80"" b
ZINCRBY ""{p}\xff\x80"" 10 a
ZRANK ""{p}\xff\x80"" a
ZREVRANGE ""{p}\xff\x80"" 0 0
ZMPOP 2 ""{p}\xfe"" ""{p}\xff\x80"" MIN COUNT 1
BZPOPMIN ""{p}\xfe"" ""{p}\x80\xff"" 1
BZMPOP 1 2 ""{p}\xfe"" ""{p}\xff\x80"" MAX
ZCARD ""{p}\xff\x80""
"));
            cases.Add(P("T-BIN-42", "Sorted sets on binary keys: ZUNIONSTORE, ZINTERSTORE, ZDIFFSTORE, ZRANGESTORE, ZINTERCARD", @"
ZADD ""{p}\xc3a"" 1 a 2 b 3 c
ZADD ""{p}\xc3\xa9b"" 10 b 20 c 30 d
ZUNIONSTORE ""{p}\xed\xa0\x80u"" 2 ""{p}\xc3a"" ""{p}\xc3\xa9b"" WEIGHTS 1 2
ZINTERSTORE ""{p}\xed\xa0\x80i"" 2 ""{p}\xc3a"" ""{p}\xc3\xa9b"" AGGREGATE MAX
ZDIFFSTORE ""{p}\xed\xa0\x80d"" 2 ""{p}\xc3a"" ""{p}\xc3\xa9b""
ZRANGESTORE ""{p}\xed\xa0\x80r"" ""{p}\xc3\xa9b"" 0 1
ZINTERCARD 2 ""{p}\xc3a"" ""{p}\xc3\xa9b""
ZRANGE ""{p}\xed\xa0\x80u"" 0 -1 WITHSCORES
ZRANGE ""{p}\xed\xa0\x80i"" 0 -1 WITHSCORES
ZRANGE ""{p}\xed\xa0\x80d"" 0 -1 WITHSCORES
ZRANGE ""{p}\xed\xa0\x80r"" 0 -1 WITHSCORES
ZUNION 2 ""{p}\xc3a"" ""{p}\xc3\xa9b"" WITHSCORES
"));
            cases.Add(P("T-BIN-43", "Geo on binary keys: GEOADD, GEOPOS, GEODIST, GEOSEARCH, GEOSEARCHSTORE into a binary destination", @"
GEOADD ""{p}\xff\x1fg"" 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
GEODIST ""{p}\xff\x1fg"" Palermo Catania km
GEOPOS ""{p}\xff\x1fg"" Palermo nope
GEOSEARCH ""{p}\xff\x1fg"" FROMLONLAT 15 37 BYRADIUS 200 km ASC
GEOSEARCHSTORE ""{p}\x80\x1fdst"" ""{p}\xff\x1fg"" FROMLONLAT 15 37 BYRADIUS 200 km ASC COUNT 1
ZRANGE ""{p}\x80\x1fdst"" 0 -1
GEOSEARCHSTORE ""{p}\x80\x1fdist"" ""{p}\xff\x1fg"" FROMMEMBER Palermo BYBOX 400 400 km ASC STOREDIST
ZRANGE ""{p}\x80\x1fdist"" 0 -1
GEORADIUS ""{p}\xff\x1fg"" 15 37 200 km STORE ""{p}\xe2\x82r""
TYPE ""{p}\xe2\x82r""
"));
            cases.Add(P("T-BIN-44", "Streams on binary keys: XADD, XRANGE, XLEN, XREAD over several binary keys", @"
XADD ""{p}\xff\x01"" 1-1 f v
XADD ""{p}\xff\x01"" 2-1 g w
XADD ""{p}\x80\x02"" 5-1 h x
XADD ""{p}\xc3\xa9"" 7-0 i y
XLEN ""{p}\xff\x01""
XRANGE ""{p}\xff\x01"" - +
XREVRANGE ""{p}\x80\x02"" + - COUNT 1
XREAD COUNT 10 STREAMS ""{p}\xff\x01"" ""{p}\x80\x02"" ""{p}\xc3\xa9"" 0 0 0
XREAD STREAMS ""{p}\xff\x01"" ""{p}\xfe"" 1-1 0
XREAD BLOCK 100 STREAMS ""{p}\xff\x01"" ""{p}\x80\x02"" 0 0
XTRIM ""{p}\xff\x01"" MAXLEN 1
XDEL ""{p}\xff\x01"" 2-1
XLEN ""{p}\xff\x01""
"));
            cases.Add(P("T-BIN-45", "Streams on binary keys: consumer groups and XREADGROUP over several binary keys", @"
XADD ""{p}\xe2\x82a"" 1-1 f v
XADD ""{p}\xe2\x82\xacb"" 2-1 g w
XGROUP CREATE ""{p}\xe2\x82a"" grp 0
XGROUP CREATE ""{p}\xe2\x82\xacb"" grp 0
XGROUP CREATE ""{p}\xfe"" grp 0
XGROUP CREATE ""{p}\xfe"" grp 0 MKSTREAM
XREADGROUP GROUP grp alice COUNT 5 STREAMS ""{p}\xe2\x82a"" ""{p}\xe2\x82\xacb"" > >
XPENDING ""{p}\xe2\x82a"" grp
XACK ""{p}\xe2\x82a"" grp 1-1
XCLAIM ""{p}\xe2\x82\xacb"" grp bob 0 2-1 JUSTID
XINFO GROUPS ""{p}\xe2\x82\xacb""
@mask=seen-time,active-time,idle,inactive XINFO CONSUMERS ""{p}\xe2\x82\xacb"" grp
XGROUP DESTROY ""{p}\xfe"" grp
"));
            cases.Add(P("T-BIN-45B", "Streams: NOGROUP errors name a binary key as Redis does (raw bytes, up to the first NUL)", @"
XREADGROUP GROUP g c STREAMS ""{p}\x00s"" >
XREADGROUP GROUP g c STREAMS ""{p}\xff\x80"" >
XPENDING ""{p}k\x00k"" g
XPENDING ""{p}\xc3\xa9\xed\xa0\x80"" g
XADD ""{p}\xff\x80"" 1-1 f v
XGROUP CREATECONSUMER ""{p}\xff\x80"" nog c
XINFO CONSUMERS ""{p}\xff\x80"" nog
XREADGROUP GROUP ""g\x00x"" c STREAMS ""{p}\xff\x80"" >
"));
            cases.Add(P("T-BIN-46", "JSON on binary keys: JSON.SET, JSON.GET, JSON.MSET, JSON.MGET, JSON.TYPE, JSON.NUMINCRBY", @"
JSON.SET ""{p}\xff\x1fj1"" $ ""{\""a\"":1,\""b\"":[1,2]}""
JSON.SET ""{p}\x80\x1fj2"" $ ""{\""a\"":2}""
JSON.GET ""{p}\xff\x1fj1""
JSON.GET ""{p}\xff\x1fj1"" $.a
JSON.MGET ""{p}\xff\x1fj1"" ""{p}\x80\x1fj2"" ""{p}\xfe"" $.a
JSON.MSET ""{p}\xc3\xa9j3"" $ ""[1]"" ""{p}\x80\x1fj2"" $.c ""\""x\""""
JSON.MGET ""{p}\xc3\xa9j3"" ""{p}\x80\x1fj2"" $
JSON.TYPE ""{p}\xff\x1fj1"" $.b
JSON.NUMINCRBY ""{p}\xff\x1fj1"" $.a 2
JSON.ARRAPPEND ""{p}\xff\x1fj1"" $.b 3
JSON.DEL ""{p}\x80\x1fj2"" $.c
JSON.GET ""{p}\x80\x1fj2""
TYPE ""{p}\xff\x1fj1""
"));
            cases.Add(P("T-BIN-47", "Bloom on binary keys", @"
BF.RESERVE ""{p}\xff\x1fb"" 0.01 100
BF.ADD ""{p}\xff\x1fb"" a
BF.MADD ""{p}\xff\x1fb"" b c
BF.EXISTS ""{p}\xff\x1fb"" a
BF.MEXISTS ""{p}\xff\x1fb"" a z
BF.INSERT ""{p}\x80\x1fb"" ITEMS x y
BF.CARD ""{p}\x80\x1fb""
BF.INFO ""{p}\xff\x1fb"" ITEMS
TYPE ""{p}\x80\x1fb""
"));
            cases.Add(P("T-BIN-48", "Cuckoo on binary keys", @"
CF.RESERVE ""{p}\xff\x1fc"" 100
CF.ADD ""{p}\xff\x1fc"" a
CF.ADDNX ""{p}\xff\x1fc"" a
CF.INSERT ""{p}\x80\x1fc"" ITEMS x y x
CF.EXISTS ""{p}\x80\x1fc"" x
CF.COUNT ""{p}\x80\x1fc"" x
CF.DEL ""{p}\x80\x1fc"" x
CF.MEXISTS ""{p}\xff\x1fc"" a b
TYPE ""{p}\xff\x1fc""
"));
            cases.Add(P("T-BIN-49", "Count-min on binary keys, CMS.MERGE into a binary destination", @"
CMS.INITBYDIM ""{p}\xff\x1fm1"" 100 5
CMS.INITBYDIM ""{p}\x80\x1fm2"" 100 5
CMS.INITBYDIM ""{p}\xc3\xa9dst"" 100 5
CMS.INCRBY ""{p}\xff\x1fm1"" a 3 b 1
CMS.INCRBY ""{p}\x80\x1fm2"" a 2
CMS.MERGE ""{p}\xc3\xa9dst"" 2 ""{p}\xff\x1fm1"" ""{p}\x80\x1fm2"" WEIGHTS 1 2
CMS.QUERY ""{p}\xc3\xa9dst"" a b c
CMS.INFO ""{p}\xc3\xa9dst""
"));
            cases.Add(P("T-BIN-50", "Top-K on binary keys", @"
TOPK.RESERVE ""{p}\xff\x1fk"" 3 50 4 0.9
TOPK.ADD ""{p}\xff\x1fk"" a b a c a
TOPK.INCRBY ""{p}\xff\x1fk"" b 5
TOPK.QUERY ""{p}\xff\x1fk"" a b z
TOPK.LIST ""{p}\xff\x1fk""
TOPK.INFO ""{p}\xff\x1fk""
TYPE ""{p}\xff\x1fk""
"));
            cases.Add(P("T-BIN-51", "t-digest on binary keys, TDIGEST.MERGE into a binary destination", @"
TDIGEST.CREATE ""{p}\xff\x1ft1""
TDIGEST.CREATE ""{p}\x80\x1ft2""
TDIGEST.ADD ""{p}\xff\x1ft1"" 1 2 3
TDIGEST.ADD ""{p}\x80\x1ft2"" 10 20
TDIGEST.MERGE ""{p}\xc3\xa9dst"" 2 ""{p}\xff\x1ft1"" ""{p}\x80\x1ft2""
TDIGEST.MIN ""{p}\xc3\xa9dst""
TDIGEST.MAX ""{p}\xc3\xa9dst""
TDIGEST.QUANTILE ""{p}\xc3\xa9dst"" 0.5
TDIGEST.CDF ""{p}\xc3\xa9dst"" 2
TYPE ""{p}\xc3\xa9dst""
"));
            RedisScript tsRules = RedisScript.Parse("T-BIN-52", @"
TS.CREATE ""{p}\xff\x1fsrc""
TS.CREATE ""{p}\x80\x1fdst""
TS.CREATE ""{p}\xc3\xa9dst2""
TS.CREATERULE ""{p}\xff\x1fsrc"" ""{p}\x80\x1fdst"" AGGREGATION sum 10
TS.CREATERULE ""{p}\xff\x1fsrc"" ""{p}\xc3\xa9dst2"" AGGREGATION max 10
TS.CREATERULE ""{p}\xff\x1fsrc"" ""{p}\xfe"" AGGREGATION max 10
TS.ADD ""{p}\xff\x1fsrc"" 1 1
TS.ADD ""{p}\xff\x1fsrc"" 2 2
TS.ADD ""{p}\xff\x1fsrc"" 11 5
TS.RANGE ""{p}\x80\x1fdst"" - +
TS.RANGE ""{p}\xc3\xa9dst2"" - +
@mask=memoryUsage TS.INFO ""{p}\xff\x1fsrc""
@mask=memoryUsage TS.INFO ""{p}\x80\x1fdst""
TS.DELETERULE ""{p}\xff\x1fsrc"" ""{p}\xc3\xa9dst2""
@mask=memoryUsage TS.INFO ""{p}\xff\x1fsrc""
TS.MADD ""{p}\xff\x1fsrc"" 21 1 ""{p}\x80\x1fdst"" 21 2
");
            tsRules.Database = 0;
            cases.Add(RedisParityRunner.Case(_BaseId, "T-BIN-52", "T-BIN-52: Time series: TS.CREATERULE from and to binary keys, TS.INFO rule and source bytes (database 0)", tsRules));
            RedisScript tsRename = RedisScript.Parse("T-BIN-53", @"
TS.CREATE ""{p}\xff\x1fa""
TS.CREATE ""{p}\x80\x1fb""
TS.CREATERULE ""{p}\xff\x1fa"" ""{p}\x80\x1fb"" AGGREGATION avg 10
RENAME ""{p}\x80\x1fb"" ""{p}\xed\xa0\x80b""
@mask=memoryUsage TS.INFO ""{p}\xff\x1fa""
RENAME ""{p}\xff\x1fa"" ""{p}\xe2\x82a""
@mask=memoryUsage TS.INFO ""{p}\xed\xa0\x80b""
TS.ADD ""{p}\xe2\x82a"" 1 4
TS.ADD ""{p}\xe2\x82a"" 20 4
TS.RANGE ""{p}\xed\xa0\x80b"" - +
");
            tsRename.Database = 0;
            cases.Add(RedisParityRunner.Case(_BaseId, "T-BIN-53", "T-BIN-53: Time series: RENAME of binary source and destination keys re-points the rules (database 0)", tsRename));
            cases.Add(P("T-BIN-54", "Time series: TS.MRANGE, TS.MGET, and TS.QUERYINDEX order across keys differing in case and high bytes", @"
TS.CREATE {p}B LABELS g {p}
TS.CREATE {p}a LABELS g {p}
TS.CREATE ""{p}\xff"" LABELS g {p}
TS.CREATE ""{p}\xc3\xa9"" LABELS g {p}
TS.CREATE ""{p}\x1f"" LABELS g {p}
TS.CREATE {p}A LABELS g {p}
TS.ADD {p}B 1 1
TS.ADD {p}a 1 2
TS.ADD ""{p}\xff"" 1 3
TS.ADD ""{p}\xc3\xa9"" 1 4
TS.ADD ""{p}\x1f"" 1 5
TS.ADD {p}A 1 6
TS.QUERYINDEX g={p}
TS.MGET FILTER g={p}
TS.MRANGE - + FILTER g={p}
TS.MREVRANGE - + WITHLABELS FILTER g={p}
TS.MRANGE - + FILTER g={p} GROUPBY g REDUCE sum
"));
            cases.Add(P("T-BIN-55", "Vector sets on binary keys", @"
VADD ""{p}\xff\x1fv"" VALUES 3 1 0 0 a
VADD ""{p}\xff\x1fv"" VALUES 3 0 1 0 b
VADD ""{p}\xff\x1fv"" VALUES 3 0.9 0.1 0 ""\xff""
VCARD ""{p}\xff\x1fv""
VDIM ""{p}\xff\x1fv""
VSIM ""{p}\xff\x1fv"" ELE a WITHSCORES
VISMEMBER ""{p}\xff\x1fv"" ""\xff""
VREM ""{p}\xff\x1fv"" b
VCARD ""{p}\xff\x1fv""
TYPE ""{p}\xff\x1fv""
RENAME ""{p}\xff\x1fv"" ""{p}\x80\x1fv""
VCARD ""{p}\x80\x1fv""
"));
            cases.Add(FtsParity.Case(_BaseId, "T-BIN-56", "Query Engine: PREFIX with high bytes and a prefix ending inside a character; document ids in FT.SEARCH", RedisScript.Parse("T-BIN-56", @"
FT.CREATE {p}idx1 ON HASH PREFIX 1 ""{p}caf\xc3"" SCHEMA t TEXT n NUMERIC
FT.CREATE {p}idx2 ON HASH PREFIX 2 ""{p}\xff"" ""{p}\x80"" SCHEMA t TEXT
HSET ""{p}caf\xc3\xa9"" t hello n 1
HSET ""{p}caf\xc3\xa8"" t hello n 2
HSET ""{p}cafe"" t hello n 3
HSET ""{p}\xff\x1fdoc"" t world
HSET ""{p}\x80doc"" t world
HSET ""{p}\xfedoc"" t world
FT.SEARCH {p}idx1 hello SORTBY n
FT.SEARCH {p}idx1 hello NOCONTENT SORTBY n DESC
@unordered FT.SEARCH {p}idx2 world NOCONTENT
DEL ""{p}caf\xc3\xa9""
FT.SEARCH {p}idx1 hello NOCONTENT SORTBY n
")));
            cases.Add(FtsParity.Case(_BaseId, "T-BIN-57", "Query Engine: FT.AGGREGATE LOAD @__key with binary document ids", RedisScript.Parse("T-BIN-57", @"
FT.CREATE {p}idx ON HASH PREFIX 2 ""{p}\xff\xfe"" ""{p}caf\xc3"" SCHEMA n NUMERIC SORTABLE
HSET ""{p}\xff\xfea"" n 1
HSET ""{p}caf\xc3\xa9"" n 2
FT.AGGREGATE {p}idx * LOAD 1 @__key SORTBY 2 @n ASC
")));
            cases.Add(Direct("T-BIN-58", "Query Engine: FT.INFO index_definition prefixes carry the prefix bytes exactly, on both servers", FtInfoPrefixesAsync));
            cases.Add(MultiConnectionScript.Case(_BaseId, "T-BIN-59", "T-BIN-59: MULTI/EXEC on binary keys, and WATCH on a binary key aborts after another connection writes it", @"
a MULTI
a SET ""{p}\xff\x1f"" v
a INCR ""{p}\x80\x1f""
a GET ""{p}\xff\x1f""
a EXEC
a WATCH ""{p}\xff\x1f"" ""{p}\xef\xbf\xbd""
b SET ""{p}\xef\xbf\xbd"" other
a MULTI
a SET ""{p}\xff\x1f"" w
a EXEC
a GET ""{p}\xff\x1f""
a WATCH ""{p}\xff\x1f""
b SET ""{p}\xff"" unrelated
a MULTI
a SET ""{p}\xff\x1f"" x
a EXEC
a GET ""{p}\xff\x1f""
"));
            cases.Add(P("T-BIN-60", "COMMAND GETKEYS and GETKEYSANDFLAGS return the binary key bytes", @"
COMMAND GETKEYS SET ""{p}\xff\x00"" v
COMMAND GETKEYS MSET ""{p}\xff"" 1 ""{p}\x80"" 2
COMMAND GETKEYS LMOVE ""{p}\xc3"" ""{p}\xc3\xa9"" LEFT RIGHT
COMMAND GETKEYS ZUNIONSTORE ""{p}\xed\xa0\x80"" 2 ""{p}\x00"" ""{p}\xfe""
COMMAND GETKEYS XREAD STREAMS ""{p}\xff"" ""{p}\x80"" 0 0
COMMAND GETKEYS SORT ""{p}\xff"" STORE ""{p}\x80""
COMMAND GETKEYSANDFLAGS LMOVE ""{p}\xc3"" ""{p}\xc3\xa9"" LEFT RIGHT
"));

            // T-BIN-94: the differential fuzzer with the binary key alphabet (M24-13, M24-14).
            cases.Add(Fuzz());

            return cases;
        }

        private static TestCaseDescriptor Fuzz()
        {
            string id = "T-BIN-94";
            int commands = RespDifferentialFuzzSuite.CommandsPerSeed();
            IReadOnlyList<int> seeds = RespDifferentialFuzzSuite.Seeds();
            string name = id + ": Differential fuzz with the binary key alphabet: " + commands.ToString(CultureInfo.InvariantCulture) + " commands per seed over "
                + seeds.Count.ToString(CultureInfo.InvariantCulture) + " seeds, RESP2 and RESP3, match Redis (PEPPERX_FUZZ_COMMANDS sets the count)";
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(_BaseId, id, name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            // Built for the Durable target; TestTarget.Retarget lifts this skip for the Memory target.
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(_BaseId, id, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(_BaseId, id, name, async ct =>
            {
                for (int i = 0; i < seeds.Count; i++)
                {
                    int protocol = i % 2 == 0 ? 2 : 3;
                    await RespDifferentialFuzzSuite.RunSeedAsync(seeds[i], protocol, commands, true, ct).ConfigureAwait(false);
                }
            });
        }

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RedisParityRunner.Case(_BaseId, id, id + ": " + name, RedisScript.Parse(id, script));
        }

        private static TestCaseDescriptor Skip(string id, string name, string reason)
        {
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        private static TestCaseDescriptor Direct(string id, string name, Func<string, string, CancellationToken, Task> body)
        {
            if (!RedisReference.IsAvailable()) return Skip(id, name, RedisReference.SkipReason);
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(RedisReference.Endpoint, "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            });
        }

        private static TestCaseDescriptor Combined(string id, string name, string script, Func<string, string, CancellationToken, Task> body)
        {
            if (!RedisReference.IsAvailable()) return Skip(id, name, RedisReference.SkipReason);
            RedisScript parsed = RedisScript.Parse(id, script);
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
            {
                await RedisParityRunner.CheckAsync(parsed, ct).ConfigureAwait(false);
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(RedisReference.Endpoint, "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            });
        }

        private static string Pairs()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _Nasty.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(_Nasty[i]).Append(" v").Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string NastyRoundTrip()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _Nasty.Length; i++) sb.Append("SET ").Append(_Nasty[i]).Append(" v").Append(i.ToString(CultureInfo.InvariantCulture)).Append('\n');
            for (int i = 0; i < _Nasty.Length; i++) sb.Append("GET ").Append(_Nasty[i]).Append('\n');
            for (int i = 0; i < _Nasty.Length; i++) sb.Append("STRLEN ").Append(_Nasty[i]).Append('\n');
            sb.Append("@unordered KEYS {p}*\n");
            return sb.ToString();
        }

        private static byte[] Key(string prefix, byte[] tail)
        {
            byte[] head = Encoding.ASCII.GetBytes(prefix);
            byte[] all = new byte[head.Length + tail.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(tail, 0, all, head.Length, tail.Length);
            return all;
        }

        private static byte[] B(string ascii)
        {
            return Encoding.ASCII.GetBytes(ascii);
        }

        private static string Prefix()
        {
            return "bin" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
        }

        private static async Task<RawResp> OpenAsync(string endpoint, int database, int protocol, CancellationToken token)
        {
            RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private static async Task CleanAsync(string endpoint, string prefix, int database)
        {
            try
            {
                using (RawResp client = await OpenAsync(endpoint, database, 2, CancellationToken.None).ConfigureAwait(false))
                {
                    List<string> keys = await ScanAllAsync(client, Key(prefix, B("*")), null).ConfigureAwait(false);
                    if (keys.Count == 0) return;
                    byte[][] del = new byte[keys.Count + 1][];
                    del[0] = B("DEL");
                    for (int i = 0; i < keys.Count; i++) del[i + 1] = Encoding.Latin1.GetBytes(keys[i]);
                    await client.CommandAsync(del).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Best effort: every key carries a unique prefix.
            }
        }

        // SCAN to completion with small pages; keys come back as Latin-1 strings (one char per byte), sorted.
        private static async Task<List<string>> ScanAllAsync(RawResp client, byte[] pattern, string? type)
        {
            List<string> keys = new List<string>();
            string cursor = "0";
            int rounds = 0;
            do
            {
                List<byte[]> args = new List<byte[]> { B("SCAN"), B(cursor), B("MATCH"), pattern, B("COUNT"), B("3") };
                if (type != null)
                {
                    args.Add(B("TYPE"));
                    args.Add(B(type));
                }
                RespWireNode page = RespWireNode.Parse(await client.CommandAsync(args.ToArray()).ConfigureAwait(false));
                if (page.Children.Count < 2) throw new Exception("Unexpected SCAN reply " + RedisParityRunner.Escape(page.Wire));
                cursor = page.Children[0].Text;
                foreach (RespWireNode k in page.Children[1].Children) keys.Add(k.Text);
                if (++rounds > 100000) throw new Exception("SCAN did not complete");
            }
            while (cursor != "0");
            keys.Sort(StringComparer.Ordinal);
            List<string> distinct = new List<string>();
            for (int i = 0; i < keys.Count; i++)
            {
                if (i == 0 || keys[i] != keys[i - 1]) distinct.Add(keys[i]);
            }
            return distinct;
        }

        private static string Show(List<string> keys)
        {
            List<string> shown = new List<string>();
            foreach (string k in keys) shown.Add(RedisParityRunner.Escape(k.Replace("\0", "\\0")));
            return "[" + String.Join(", ", shown) + "]";
        }

        private static async Task ScanNastyAsync(string redis, string pepperx, CancellationToken token)
        {
            foreach (string endpoint in new string[] { redis, pepperx })
            {
                string prefix = Prefix();
                try
                {
                    using (RawResp client = await OpenAsync(endpoint, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                    {
                        List<string> expected = new List<string>();
                        foreach (byte[] tail in _NastyBytes)
                        {
                            byte[] key = Key(prefix, tail);
                            await client.CommandAsync(new byte[][] { B("SET"), key, B("v") }).ConfigureAwait(false);
                            expected.Add(Encoding.Latin1.GetString(key));
                        }
                        expected.Sort(StringComparer.Ordinal);
                        List<string> scanned = await ScanAllAsync(client, Key(prefix, B("*")), null).ConfigureAwait(false);
                        Check.Equal(Show(expected), Show(scanned), "SCAN MATCH prefix* on " + endpoint + " returns every nasty key with its exact bytes");
                    }
                }
                finally
                {
                    await CleanAsync(endpoint, prefix, RedisParityRunner.Database).ConfigureAwait(false);
                }
            }
        }

        private static async Task ScanPatternsAsync(string redis, string pepperx, CancellationToken token)
        {
            byte[][] tails = new byte[][]
            {
                B("cafe"), new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 }, new byte[] { 0x63, 0x61, 0x66, 0xFF }, new byte[] { 0x63, 0x61, 0x66, 0xC3 },
                new byte[] { 0x63, 0x61, 0x66, 0xE2, 0x82, 0xAC }, new byte[] { 0x1F, 0x80 }, new byte[] { 0xFF, 0xFE }, B("a*b"), B("axb")
            };
            byte[][] patterns = new byte[][]
            {
                B("*"), B("caf?"), B("caf??"), new byte[] { 0x63, 0x61, 0x66, 0x5B, 0x80, 0x2D, 0xFF, 0x5D, 0x2A }, new byte[] { 0x63, 0x61, 0x66, 0xC3, 0x2A },
                new byte[] { 0x63, 0x61, 0x66, 0xC3, 0x3F }, new byte[] { 0x1F, 0x2A }, new byte[] { 0xFF, 0x3F }, B("a\\*b"), B("a?b"), B("[^c]*")
            };
            string prefixR = Prefix();
            string prefixP = Prefix();
            try
            {
                using (RawResp r = await OpenAsync(redis, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                using (RawResp p = await OpenAsync(pepperx, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                {
                    foreach (byte[] tail in tails)
                    {
                        await r.CommandAsync(new byte[][] { B("SET"), Key(prefixR, tail), B("v") }).ConfigureAwait(false);
                        await p.CommandAsync(new byte[][] { B("SET"), Key(prefixP, tail), B("v") }).ConfigureAwait(false);
                    }
                    foreach (byte[] pattern in patterns)
                    {
                        List<string> fromRedis = Strip(await ScanAllAsync(r, Key(prefixR, pattern), null).ConfigureAwait(false), prefixR);
                        List<string> fromPx = Strip(await ScanAllAsync(p, Key(prefixP, pattern), null).ConfigureAwait(false), prefixP);
                        Check.Equal(Show(fromRedis), Show(fromPx), "SCAN MATCH " + RedisParityRunner.Escape(Encoding.Latin1.GetString(pattern)));
                    }
                }
            }
            finally
            {
                await CleanAsync(redis, prefixR, RedisParityRunner.Database).ConfigureAwait(false);
                await CleanAsync(pepperx, prefixP, RedisParityRunner.Database).ConfigureAwait(false);
            }
        }

        private static List<string> Strip(List<string> keys, string prefix)
        {
            List<string> stripped = new List<string>();
            foreach (string k in keys) stripped.Add(k.StartsWith(prefix, StringComparison.Ordinal) ? k.Substring(prefix.Length) : k);
            return stripped;
        }

        private static async Task ScanTypeAsync(string redis, string pepperx, CancellationToken token)
        {
            string prefixR = Prefix();
            string prefixP = Prefix();
            string[][] writes = new string[][]
            {
                new string[] { "SET", "s", "v" }, new string[] { "HSET", "h", "f", "v" }, new string[] { "RPUSH", "l", "a" }, new string[] { "SADD", "t", "a" },
                new string[] { "ZADD", "z", "1", "a" }, new string[] { "XADD", "x", "1-1", "f", "v" }
            };
            try
            {
                using (RawResp r = await OpenAsync(redis, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                using (RawResp p = await OpenAsync(pepperx, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                {
                    foreach (string[] w in writes)
                    {
                        foreach (byte[] tail in new byte[][] { new byte[] { 0xFF, 0x1F }, new byte[] { 0x80 } })
                        {
                            byte[][] rArgs = new byte[w.Length][];
                            byte[][] pArgs = new byte[w.Length][];
                            for (int i = 0; i < w.Length; i++)
                            {
                                rArgs[i] = i == 1 ? Key(prefixR, Concat(tail, B(w[1]))) : B(w[i]);
                                pArgs[i] = i == 1 ? Key(prefixP, Concat(tail, B(w[1]))) : B(w[i]);
                            }
                            await r.CommandAsync(rArgs).ConfigureAwait(false);
                            await p.CommandAsync(pArgs).ConfigureAwait(false);
                        }
                    }
                    foreach (string type in new string[] { "string", "hash", "list", "set", "zset", "stream" })
                    {
                        List<string> fromRedis = Strip(await ScanAllAsync(r, Key(prefixR, B("*")), type).ConfigureAwait(false), prefixR);
                        List<string> fromPx = Strip(await ScanAllAsync(p, Key(prefixP, B("*")), type).ConfigureAwait(false), prefixP);
                        Check.Equal(Show(fromRedis), Show(fromPx), "SCAN TYPE " + type);
                        Check.Equal(2, fromPx.Count, "two keys of type " + type);
                    }
                }
            }
            finally
            {
                await CleanAsync(redis, prefixR, RedisParityRunner.Database).ConfigureAwait(false);
                await CleanAsync(pepperx, prefixP, RedisParityRunner.Database).ConfigureAwait(false);
            }
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] all = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, all, 0, a.Length);
            Buffer.BlockCopy(b, 0, all, a.Length, b.Length);
            return all;
        }

        // T-BIN-13: keys holding NUL at the start, middle, and end are refused, since 0.7.0 a key must be a file path (F15);
        // the rest of the nasty set is stored in extents.object_key with its exact bytes, and each reads back by those bytes.
        private static async Task NulKeysDurableAsync(CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, token).ConfigureAwait(false);
            string prefix = Prefix();
            string endpoint = "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture);
            try
            {
                using (RawResp client = await OpenAsync(endpoint, 0, 2, token).ConfigureAwait(false))
                {
                    for (int i = 0; i < _NulTails.Length; i++)
                    {
                        string reply = await client.CommandAsync(new byte[][] { B("SET"), Key(prefix, _NulTails[i]), B("n" + i.ToString(CultureInfo.InvariantCulture)) }).ConfigureAwait(false);
                        Check.True(reply.StartsWith("-ERR invalid key ", StringComparison.Ordinal), "SET NUL key " + i.ToString(CultureInfo.InvariantCulture) + ": " + reply);
                    }
                    for (int i = 0; i < _NastyBytes.Length; i++)
                    {
                        string reply = await client.CommandAsync(new byte[][] { B("SET"), Key(prefix, _NastyBytes[i]), B("v" + i.ToString(CultureInfo.InvariantCulture)) }).ConfigureAwait(false);
                        Check.Equal("+OK\r\n", reply, "SET nasty key " + i.ToString(CultureInfo.InvariantCulture));
                    }
                    for (int i = 0; i < _NastyBytes.Length; i++)
                    {
                        string reply = await client.CommandAsync(new byte[][] { B("GET"), Key(prefix, _NastyBytes[i]) }).ConfigureAwait(false);
                        string expected = "v" + i.ToString(CultureInfo.InvariantCulture);
                        Check.Equal("$" + expected.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + expected + "\r\n", reply, "GET nasty key " + i.ToString(CultureInfo.InvariantCulture));
                    }
                }

                // The rows hold the bytes exactly: compare every stored key under the prefix with the nasty set.
                List<string> stored = new List<string>();
                await using (Npgsql.NpgsqlConnection conn = new Npgsql.NpgsqlConnection(server.Settings!.Database.BuildConnectionString()))
                {
                    await conn.OpenAsync(token).ConfigureAwait(false);
                    await using (Npgsql.NpgsqlCommand cmd = new Npgsql.NpgsqlCommand(
                        "SELECT object_key FROM extents WHERE state = 'Active' AND substring(object_key from 1 for @n) = @p ORDER BY object_key;", conn))
                    {
                        byte[] head = B(prefix);
                        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("n", head.Length));
                        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("p", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = head });
                        await using (Npgsql.NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false)) stored.Add(Convert.ToHexString(reader.GetFieldValue<byte[]>(0)));
                        }
                    }
                }

                List<string> expectedRows = new List<string>();
                foreach (byte[] tail in _NastyBytes) expectedRows.Add(Convert.ToHexString(Key(prefix, tail)));
                expectedRows.Sort(StringComparer.Ordinal);
                Check.Equal(String.Join(",", expectedRows), String.Join(",", stored), "extents.object_key bytes (byte order)");
            }
            finally
            {
                await CleanAsync(endpoint, prefix, 0).ConfigureAwait(false);
            }
        }

        private static async Task MemoryUsageAsync(string redis, string pepperx, CancellationToken token)
        {
            string prefix = Prefix();
            try
            {
                using (RawResp p = await OpenAsync(pepperx, RedisParityRunner.Database, 2, token).ConfigureAwait(false))
                {
                    // Two escaped bytes and two ASCII bytes are two chars each in the in-process key string.
                    byte[] binary = Key(prefix, new byte[] { 0xFF, 0x80 });
                    byte[] text = Key(prefix, B("ab"));
                    await p.CommandAsync(new byte[][] { B("SET"), binary, B("value") }).ConfigureAwait(false);
                    await p.CommandAsync(new byte[][] { B("SET"), text, B("value") }).ConfigureAwait(false);
                    string usageBinary = await p.CommandAsync(new byte[][] { B("MEMORY"), B("USAGE"), binary }).ConfigureAwait(false);
                    string usageText = await p.CommandAsync(new byte[][] { B("MEMORY"), B("USAGE"), text }).ConfigureAwait(false);
                    Check.True(usageBinary.StartsWith(":", StringComparison.Ordinal), "MEMORY USAGE of a binary key is an integer: " + RedisParityRunner.Escape(usageBinary));
                    Check.Equal(usageText, usageBinary, "a binary key is accounted as a text key of the same length");
                    await p.CommandAsync(new byte[][] { B("DEL"), binary }).ConfigureAwait(false);
                    string gone = await p.CommandAsync(new byte[][] { B("MEMORY"), B("USAGE"), binary }).ConfigureAwait(false);
                    Check.True(gone == "$-1\r\n" || gone == "_\r\n", "MEMORY USAGE after DEL is nil: " + RedisParityRunner.Escape(gone));
                }
            }
            finally
            {
                await CleanAsync(pepperx, prefix, RedisParityRunner.Database).ConfigureAwait(false);
            }
        }

        private static async Task RestoreAsync(string redis, string pepperx, CancellationToken token)
        {
            string[][] writes = new string[][]
            {
                new string[] { "SET", "s", "hello" }, new string[] { "HSET", "h", "f", "v" }, new string[] { "RPUSH", "l", "a", "b" },
                new string[] { "SADD", "t", "x" }, new string[] { "ZADD", "z", "1", "a" }, new string[] { "XADD", "x", "1-1", "f", "v" },
                new string[] { "PFADD", "p", "a" }, new string[] { "JSON.SET", "j", "$", "{\"a\":1}" }, new string[] { "TS.CREATE", "ts" }
            };
            Dictionary<string, string> readBack = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "s", "GET" }, { "h", "HGETALL" }, { "l", "LRANGE" }, { "t", "SMEMBERS" }, { "z", "ZRANGE" }, { "x", "XRANGE" }, { "p", "PFCOUNT" }, { "j", "JSON.GET" }, { "ts", "TS.RANGE" }
            };
            // One prefix on both servers, so the time series payloads (which embed the key) compare byte for byte.
            string prefix = Prefix();
            string?[] tsDumps = new string?[2];
            foreach (string endpoint in new string[] { redis, pepperx })
            {
                try
                {
                    using (RawResp c = await OpenAsync(endpoint, 0, 2, token).ConfigureAwait(false))
                    {
                        foreach (string[] w in writes)
                        {
                            byte[] key = Key(prefix, Concat(new byte[] { 0xFF, 0x1F, 0x80 }, B(w[1])));
                            byte[] copy = Key(prefix, Concat(new byte[] { 0xC3, 0xA9 }, B(w[1])));
                            byte[][] args = new byte[w.Length][];
                            for (int i = 0; i < w.Length; i++) args[i] = i == 1 ? key : Encoding.UTF8.GetBytes(w[i]);
                            await c.CommandAsync(args).ConfigureAwait(false);
                            if (w[1] == "ts") await c.CommandAsync(new byte[][] { B("TS.ADD"), key, B("1"), B("2.5") }).ConfigureAwait(false);

                            string dump = await c.CommandAsync(new byte[][] { B("DUMP"), key }).ConfigureAwait(false);
                            RespWireNode node = RespWireNode.Parse(dump);
                            Check.Equal('$', node.Type, "DUMP of " + w[1] + " on " + endpoint + " is a bulk string");
                            byte[] payload = Encoding.Latin1.GetBytes(node.Text);
                            string restored = await c.CommandAsync(new byte[][] { B("RESTORE"), copy, B("0"), payload }).ConfigureAwait(false);
                            Check.Equal("+OK\r\n", restored, "RESTORE of " + w[1] + " at a binary key on " + endpoint);

                            string verb = readBack[w[1]];
                            List<byte[]> read = new List<byte[]> { B(verb), copy };
                            if (verb == "LRANGE" || verb == "ZRANGE") { read.Add(B("0")); read.Add(B("-1")); }
                            if (verb == "XRANGE" || verb == "TS.RANGE") { read.Add(B("-")); read.Add(B("+")); }
                            List<byte[]> original = new List<byte[]>(read);
                            original[1] = key;
                            string a = await c.CommandAsync(original.ToArray()).ConfigureAwait(false);
                            string b = await c.CommandAsync(read.ToArray()).ConfigureAwait(false);
                            Check.Equal(a, b, "the restored " + w[1] + " reads the same as the original on " + endpoint);

                            if (w[1] == "ts")
                            {
                                // The time series module value embeds the key name: compare the payload with Redis's.
                                tsDumps[endpoint == redis ? 0 : 1] = node.Text;
                            }
                        }
                    }
                }
                finally
                {
                    await CleanAsync(endpoint, prefix, 0).ConfigureAwait(false);
                }
            }
            Check.Equal(RedisParityRunner.Escape(tsDumps[0] ?? "(none)"), RedisParityRunner.Escape(tsDumps[1] ?? "(none)"), "a time series DUMP at a binary key is byte-equal to Redis's");
        }

        private static async Task FtInfoPrefixesAsync(string redis, string pepperx, CancellationToken token)
        {
            foreach (string endpoint in new string[] { redis, pepperx })
            {
                await FtInfoPrefixesAsync(endpoint, token).ConfigureAwait(false);
            }
        }

        private static async Task FtInfoPrefixesAsync(string endpoint, CancellationToken token)
        {
            string prefix = Prefix();
            using (RawResp p = await OpenAsync(endpoint, 0, 2, token).ConfigureAwait(false))
            {
                byte[] name = B(prefix + "idx");
                // RediSearch replies prefixes as C strings, so a NUL would truncate them on Redis: keep NUL out.
                byte[] pfx1 = Key(prefix, new byte[] { 0xFF, 0xFE });
                byte[] pfx2 = Key(prefix, new byte[] { 0x63, 0x61, 0x66, 0xC3 });
                try
                {
                    string created = await p.CommandAsync(new byte[][] { B("FT.CREATE"), name, B("ON"), B("HASH"), B("PREFIX"), B("2"), pfx1, pfx2, B("SCHEMA"), B("n"), B("NUMERIC") }).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", created, "FT.CREATE with binary prefixes on " + endpoint);
                    string info = await p.CommandAsync(new byte[][] { B("FT.INFO"), name }).ConfigureAwait(false);
                    string expected = "*2\r\n+" + Encoding.Latin1.GetString(pfx1) + "\r\n+" + Encoding.Latin1.GetString(pfx2) + "\r\n";
                    string expectedBulk = "*2\r\n$" + pfx1.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + Encoding.Latin1.GetString(pfx1) + "\r\n$" + pfx2.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + Encoding.Latin1.GetString(pfx2) + "\r\n";
                    Check.True(info.Contains(expected, StringComparison.Ordinal) || info.Contains(expectedBulk, StringComparison.Ordinal), "FT.INFO prefixes hold the exact bytes on " + endpoint + ": " + RedisParityRunner.Escape(info));
                }
                finally
                {
                    await p.CommandAsync(new byte[][] { B("FT.DROPINDEX"), name }).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
