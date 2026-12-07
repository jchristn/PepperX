namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-BIT: bitmaps and bitfields over RESP (per target): parity scripts against the pinned Redis for
    /// <c>SETBIT</c>, <c>GETBIT</c>, <c>BITCOUNT</c>, <c>BITPOS</c>, every <c>BITOP</c> operation of Redis 8.12,
    /// <c>BITFIELD</c>, <c>BITFIELD_RO</c>, and <c>WRONGTYPE</c>, plus concurrent <c>SETBIT</c> on two Durable nodes
    /// (or many connections to the Memory server).
    /// </summary>
    public static class RespBitSuite
    {
        private const string SuiteId = "RespBits";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(P("T-BIT-01", "SETBIT and GETBIT at offset 0", @"
SETBIT {p}k 0 1
GETBIT {p}k 0
GET {p}k
SETBIT {p}k 0 0
GETBIT {p}k 0
STRLEN {p}k
"));
            cases.Add(P("T-BIT-02", "SETBIT and GETBIT at offsets 7 and 8 (byte boundary)", @"
SETBIT {p}k 7 1
GET {p}k
SETBIT {p}k 8 1
GET {p}k
GETBIT {p}k 7
GETBIT {p}k 8
GETBIT {p}k 9
STRLEN {p}k
"));
            cases.Add(P("T-BIT-03", "SETBIT and GETBIT at offset 1023 pads with zero bytes", @"
SETBIT {p}k 1023 1
STRLEN {p}k
GETBIT {p}k 1023
GETBIT {p}k 1022
GETBIT {p}k 1024
GETRANGE {p}k 120 127
"));
            cases.Add(P("T-BIT-04", "SETBIT and GETBIT at offset 65535 on an existing value", @"
SET {p}k ""\xff\x00""
SETBIT {p}k 65535 1
STRLEN {p}k
GETBIT {p}k 0
GETBIT {p}k 8
GETBIT {p}k 65535
SETBIT {p}k 3 0
GETRANGE {p}k 0 1
"));
            cases.Add(P("T-BIT-05", "GETBIT at the largest offset and past the end", @"
SET {p}k a
GETBIT {p}k 4294967295
GETBIT {p}k 1
GETBIT {p}k 2
GETBIT {p}missing 4294967295
SETBIT {p}k 1 1
GET {p}k
"));
            cases.Add(P("T-BIT-06", "SETBIT errors", @"
SETBIT {p}k 0 2
SETBIT {p}k 0 -1
SETBIT {p}k 0 a
SETBIT {p}k -1 1
SETBIT {p}k 4294967296 1
SETBIT {p}k abc 1
SETBIT {p}k 1.5 1
SETBIT {p}k 0
EXISTS {p}k
"));
            cases.Add(P("T-BIT-07", "GETBIT errors and SETBIT's old bit", @"
GETBIT {p}k -1
GETBIT {p}k 4294967296
GETBIT {p}k x
GETBIT {p}k
SETBIT {p}k 5 1
SETBIT {p}k 5 1
SETBIT {p}k 5 0
SETBIT {p}k 5 0
"));

            cases.Add(P("T-BIT-08", "BITCOUNT of a whole value", @"
SET {p}k foobar
BITCOUNT {p}k
BITCOUNT {p}missing
SET {p}e """"
BITCOUNT {p}e
SET {p}f ""\xff\xff\xff\xff\xff\xff\xff\xff\xff""
BITCOUNT {p}f
"));
            cases.Add(P("T-BIT-09", "BITCOUNT with byte ranges", @"
SET {p}k foobar
BITCOUNT {p}k 0 0
BITCOUNT {p}k 1 1
BITCOUNT {p}k 1 -2
BITCOUNT {p}k -100 100
BITCOUNT {p}k 5 2
BITCOUNT {p}k 0 -1 BYTE
BITCOUNT {p}k -1 -1 byte
BITCOUNT {p}missing 0 -1
"));
            cases.Add(P("T-BIT-10", "BITCOUNT with bit ranges", @"
SET {p}k foobar
BITCOUNT {p}k 5 30 BIT
BITCOUNT {p}k 0 -1 BIT
BITCOUNT {p}k -10 -1 BIT
BITCOUNT {p}k 7 7 BIT
BITCOUNT {p}k 47 1000 bit
BITCOUNT {p}k 30 5 BIT
"));
            cases.Add(P("T-BIT-11", "BITCOUNT errors", @"
SET {p}k foobar
BITCOUNT {p}k 0
BITCOUNT {p}k 0 1 BITS
BITCOUNT {p}k a 1
BITCOUNT {p}k 0 1 BIT x
BITCOUNT {p}k 0 9223372036854775808
BITCOUNT {p}missing 0
BITCOUNT
"));

            cases.Add(P("T-BIT-12", "BITPOS for a set bit", @"
SET {p}k ""\x00\x0f\xff""
BITPOS {p}k 1
SET {p}z ""\x00\x00""
BITPOS {p}z 1
BITPOS {p}missing 1
"));
            cases.Add(P("T-BIT-13", "BITPOS for a clear bit", @"
SET {p}k ""\xff\xf0\x00""
BITPOS {p}k 0
SET {p}f ""\xff\xff""
BITPOS {p}f 0
BITPOS {p}missing 0
"));
            cases.Add(P("T-BIT-14", "BITPOS with a start", @"
SET {p}k ""\x00\xff\xf0""
BITPOS {p}k 1 2
BITPOS {p}k 0 1
BITPOS {p}k 1 -1
BITPOS {p}k 1 10
BITPOS {p}k 0 -100
"));
            cases.Add(P("T-BIT-15", "BITPOS with a start and an end", @"
SET {p}f ""\xff\xff\xff""
BITPOS {p}f 0 0 -1
BITPOS {p}f 0 0
BITPOS {p}f 0 1 1
SET {p}k ""\x00\xff\xf0""
BITPOS {p}k 1 0 0
BITPOS {p}k 1 2 -1
BITPOS {p}k 0 2 1
"));
            cases.Add(P("T-BIT-16", "BITPOS in BYTE units", @"
SET {p}k ""\x00\xff\xf0""
BITPOS {p}k 1 0 -1 BYTE
BITPOS {p}k 0 1 2 byte
BITPOS {p}k 1 -1 -1 BYTE
"));
            cases.Add(P("T-BIT-17", "BITPOS in BIT units", @"
SET {p}k ""\x00\xff\xf0""
BITPOS {p}k 1 7 15 BIT
BITPOS {p}k 0 8 19 BIT
BITPOS {p}k 0 8 23 BIT
BITPOS {p}k 1 20 23 BIT
BITPOS {p}k 1 -5 -1 BIT
BITPOS {p}k 0 9 8 BIT
"));
            cases.Add(P("T-BIT-18", "BITPOS errors", @"
SET {p}k a
BITPOS {p}k 2
BITPOS {p}k -1
BITPOS {p}k x
BITPOS {p}k 1 a
BITPOS {p}k 1 0 1 BITS
BITPOS {p}k 1 0 1 BIT x
BITPOS {p}k
"));
            cases.Add(P("T-BIT-19", "BITPOS on an empty value and BITRANGEINTARRAY", @"
SET {p}e """"
BITPOS {p}e 0
BITPOS {p}e 1
BITPOS {p}e 0 0 -1
SET {p}k ""\x81\x00\x0f""
BITRANGEINTARRAY {p}k 0 -1
BITRANGEINTARRAY {p}k 0 -1 BIT
BITRANGEINTARRAY {p}k 0 2 BYTE LIMIT 3
BITRANGEINTARRAY {p}k 0 7 BIT ZEROS
BITRANGEINTARRAY {p}missing 0 -1
"));

            AddBitOp(cases);

            cases.Add(P("T-BIT-32", "BITOP NOT takes exactly one source", @"
SET {p}a x
SET {p}b y
BITOP NOT {p}d {p}a {p}b
BITOP NOT {p}d
EXISTS {p}d
BITOP NOT {p}d {p}a
GET {p}d
"));

            AddBitField(cases);

            cases.Add(P("T-BIT-43", "BITFIELD_RO", @"
SET {p}k ""\x81\xff""
BITFIELD_RO {p}k GET u8 0 GET i4 4 GET u1 15
BITFIELD_RO {p}k GET u8 #1
BITFIELD_RO {p}k
BITFIELD_RO {p}missing GET i16 0
BITFIELD_RO {p}k SET u8 0 1
BITFIELD_RO {p}k INCRBY u8 0 1
BITFIELD_RO {p}k OVERFLOW SAT GET u8 0
BITFIELD_RO {p}k GET u64 0
"));

            cases.Add(P("T-BIT-44", "WRONGTYPE from every bit command", @"
RPUSH {p}l a
SET {p}s abc
SETBIT {p}l 0 1
GETBIT {p}l 0
BITCOUNT {p}l
BITCOUNT {p}l 0 -1
BITPOS {p}l 1
BITOP AND {p}d {p}s {p}l
BITOP NOT {p}d {p}l
BITOP OR {p}l {p}s
TYPE {p}l
GET {p}l
BITFIELD {p}l GET u8 0
BITFIELD {p}l SET u8 0 1
BITFIELD_RO {p}l GET u8 0
BITRANGEINTARRAY {p}l 0 -1
"));

            cases.Add(RespFamilyCases.Contention(SuiteId, "T-BIT-45", "Concurrent SETBIT from two nodes sets every bit", 32, async (n, ct) =>
            {
                string k = n.Key("b");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    for (int j = 0; j < 16; j++)
                    {
                        string r = await n.Run(i, ct, "SETBIT", k, (j * 32 + i).ToString(CultureInfo.InvariantCulture), "1");
                        Check.Equal(":0\r\n", r, "each bit is set once");
                    }
                });
                Check.Equal(512L, RespFamilyCases.Int(await n.Run(0, ct, "BITCOUNT", k)), "every bit set");
                Check.Equal(64L, RespFamilyCases.Int(await n.Run(1, ct, "STRLEN", k)), "length");
                await RespFamilyCases.Parallel(32, async i =>
                {
                    for (int j = 0; j < 8; j++) RespFamilyCases.Ok(await n.Run(i, ct, "SETBIT", k, (j * 64 + i * 2).ToString(CultureInfo.InvariantCulture), "0"));
                });
                Check.Equal(256L, RespFamilyCases.Int(await n.Run(0, ct, "BITCOUNT", k)), "every clear landed");
                Check.Equal(0L, RespFamilyCases.Int(await n.Run(1, ct, "BITPOS", k, "0")), "bit 0 cleared");
            }));

            return new TestSuiteDescriptor(SuiteId, "RESP bits (T-BIT)", cases);
        }

        private static void AddBitOp(List<TestCaseDescriptor> cases)
        {
            // Each operation with equal lengths, unequal lengths, and a missing source.
            string[] ops = new string[] { "AND", "OR", "XOR", "DIFF", "DIFF1", "ANDOR", "ONE" };
            int id = 20;
            foreach (string op in ops)
            {
                cases.Add(P("T-BIT-" + id.ToString(CultureInfo.InvariantCulture), "BITOP " + op + " with equal and unequal lengths and missing keys", @"
SET {p}a ""\xf0\x0f\xaa""
SET {p}b ""\xcc\x33\x55""
SET {p}c ""\xff""
SET {p}e """"
BITOP " + op + @" {p}d {p}a {p}b
GET {p}d
BITOP " + op + @" {p}d {p}a {p}b {p}c
GET {p}d
BITOP " + op + @" {p}d {p}c {p}a
GET {p}d
BITOP " + op + @" {p}d {p}a {p}missing
GET {p}d
BITOP " + op + @" {p}d {p}a {p}e {p}b
GET {p}d
BITOP " + op + @" {p}d {p}missing {p}missing2
EXISTS {p}d
"));
                id++;
            }

            cases.Add(P("T-BIT-27", "BITOP NOT", @"
SET {p}a ""\xf0\x0f\xaa""
BITOP NOT {p}d {p}a
GET {p}d
BITOP NOT {p}d {p}missing
EXISTS {p}d
SET {p}e """"
BITOP NOT {p}d {p}e
EXISTS {p}d
BITOP not {p}a {p}a
GET {p}a
"));
            cases.Add(P("T-BIT-28", "BITOP with a single source copies or transforms it", @"
SET {p}a ""\xf0\x0f""
BITOP AND {p}d {p}a
GET {p}d
BITOP OR {p}d {p}a
GET {p}d
BITOP XOR {p}d {p}a
GET {p}d
BITOP ONE {p}d {p}a
GET {p}d
BITOP DIFF {p}d {p}a
BITOP DIFF1 {p}d {p}a
BITOP ANDOR {p}d {p}a
"));
            cases.Add(P("T-BIT-29", "BITOP with every source missing deletes the destination", @"
SET {p}d old
EXPIRE {p}d 100
BITOP AND {p}d {p}x {p}y
EXISTS {p}d
SET {p}d old
BITOP OR {p}d {p}x
EXISTS {p}d
"));
            cases.Add(P("T-BIT-30", "BITOP overwrites a destination of another type and clears its TTL", @"
SET {p}a ab
SET {p}b cd
HSET {p}d f v
BITOP XOR {p}d {p}a {p}b
TYPE {p}d
GET {p}d
SET {p}t v EX 100
BITOP AND {p}t {p}a {p}b
TTL {p}t
BITOP OR {p}a {p}a {p}b
GET {p}a
"));
            cases.Add(P("T-BIT-31", "BITOP errors", @"
SET {p}a ab
BITOP FOO {p}d {p}a
BITOP AND {p}d
BITOP
HSET {p}h f v
BITOP AND {p}d {p}a {p}h
BITOP NOT {p}d {p}h
EXISTS {p}d
"));
        }

        private static void AddBitField(List<TestCaseDescriptor> cases)
        {
            cases.Add(P("T-BIT-33", "BITFIELD GET and SET with u8 and i8", @"
BITFIELD {p}k SET u8 0 255 GET u8 0 GET i8 0
BITFIELD {p}k SET i8 8 -128 GET i8 8 GET u8 8
GET {p}k
BITFIELD {p}k GET u8 100
BITFIELD {p}missing GET u8 0
EXISTS {p}missing
"));
            cases.Add(P("T-BIT-34", "BITFIELD types from 1 to 64 bits", @"
BITFIELD {p}k SET u1 0 1 SET i1 1 -1 SET u7 2 100 SET i5 9 -9
BITFIELD {p}k GET u1 0 GET i1 1 GET u7 2 GET i5 9
BITFIELD {p}k SET u63 64 9223372036854775807 GET u63 64
BITFIELD {p}k SET i64 128 -9223372036854775808 GET i64 128
BITFIELD {p}k SET i64 192 9223372036854775807 GET i64 192 GET u32 192 GET i32 224
BITFIELD {p}k GET u16 3 GET i16 3 GET u13 5
STRLEN {p}k
"));
            cases.Add(P("T-BIT-35", "BITFIELD # offsets", @"
BITFIELD {p}k SET u8 #0 10 SET u8 #1 20 SET u8 #2 30
BITFIELD {p}k GET u8 #0 GET u8 #1 GET u8 #2 GET u16 #1
BITFIELD {p}k SET i4 #3 -2 GET i4 #3 GET u4 12
GET {p}k
BITFIELD {p}k GET u8 #-1
BITFIELD {p}k GET u8 #x
"));
            cases.Add(P("T-BIT-36", "BITFIELD INCRBY wraps by default", @"
BITFIELD {p}k SET u8 0 250 INCRBY u8 0 10
BITFIELD {p}k INCRBY u8 0 -20
BITFIELD {p}k SET i8 8 120 INCRBY i8 8 10 INCRBY i8 8 -300
BITFIELD {p}k OVERFLOW WRAP INCRBY u2 16 5
BITFIELD {p}k INCRBY i64 32 9223372036854775807 INCRBY i64 32 2
BITFIELD {p}k INCRBY u63 96 9223372036854775807 INCRBY u63 96 1
"));
            cases.Add(P("T-BIT-37", "BITFIELD OVERFLOW SAT", @"
BITFIELD {p}k OVERFLOW SAT SET u8 0 300 GET u8 0
BITFIELD {p}k OVERFLOW SAT INCRBY u8 0 100 INCRBY u8 0 -300
BITFIELD {p}k OVERFLOW SAT SET i8 8 -500 INCRBY i8 8 1000
BITFIELD {p}k OVERFLOW SAT INCRBY i64 16 9223372036854775807 INCRBY i64 16 9223372036854775807
BITFIELD {p}k OVERFLOW SAT INCRBY u4 100 20
"));
            cases.Add(P("T-BIT-38", "BITFIELD OVERFLOW FAIL", @"
BITFIELD {p}k OVERFLOW FAIL SET u8 0 300
BITFIELD {p}k SET u8 0 200 OVERFLOW FAIL INCRBY u8 0 100 GET u8 0
BITFIELD {p}k OVERFLOW FAIL INCRBY i8 8 -129 INCRBY i8 8 -128
BITFIELD {p}k OVERFLOW FAIL INCRBY u2 20 3 INCRBY u2 20 1
GET {p}k
BITFIELD {p}new OVERFLOW FAIL SET u8 0 999
EXISTS {p}new
"));
            cases.Add(P("T-BIT-39", "BITFIELD rejects u64 and other bad types", @"
BITFIELD {p}k GET u64 0
BITFIELD {p}k SET u64 0 1
BITFIELD {p}k INCRBY u64 0 1
BITFIELD {p}k GET i65 0
BITFIELD {p}k GET u0 0
BITFIELD {p}k GET x8 0
BITFIELD {p}k GET 8 0
BITFIELD {p}k GET i0 0
EXISTS {p}k
"));
            cases.Add(P("T-BIT-40", "BITFIELD mixes operations and overflow modes in one call", @"
BITFIELD {p}k SET u4 0 15 INCRBY u4 0 1 OVERFLOW SAT INCRBY u4 0 100 OVERFLOW FAIL INCRBY u4 0 1 OVERFLOW WRAP INCRBY u4 0 1 GET u4 0
BITFIELD {p}k overflow sat incrby i4 4 -100 get i4 4 set i4 4 3
GET {p}k
"));
            cases.Add(P("T-BIT-41", "BITFIELD argument errors", @"
BITFIELD {p}k GET u8
BITFIELD {p}k SET u8 0
BITFIELD {p}k INCRBY u8 0
BITFIELD {p}k GET u8 -1
BITFIELD {p}k GET u8 4294967296
BITFIELD {p}k SET u8 0 abc
BITFIELD {p}k OVERFLOW MAYBE GET u8 0
BITFIELD {p}k FOO
BITFIELD {p}k GET u8 0 SET
EXISTS {p}k
"));
            cases.Add(P("T-BIT-42", "BITFIELD with no operations, GET-only on a missing key, and with a TTL", @"
BITFIELD {p}k
EXISTS {p}k
BITFIELD {p}k GET u8 0 GET i16 8
EXISTS {p}k
SET {p}t ""\x01"" EX 100
BITFIELD {p}t SET u8 8 7
@near=1 TTL {p}t
GET {p}t
BITFIELD {p}t OVERFLOW SAT
"));
        }

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RespFamilyCases.Parity(SuiteId, id, name, script);
        }
    }
}
