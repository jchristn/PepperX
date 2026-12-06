namespace Test.Shared.Suites.Parsing
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-BIT: bitmaps and bitfields (<c>SETBIT</c>, <c>GETBIT</c>, <c>BITCOUNT</c>, <c>BITPOS</c>, <c>BITOP</c>,
    /// <c>BITFIELD</c>, <c>BITFIELD_RO</c>, <c>BITRANGEINTARRAY</c>).
    /// </summary>
    internal static class BitParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-BIT-01", "Bit commands build their requests", () =>
            {
                BitSetRequest set = ParserKit.Request<BitSetRequest>("setbit", "k", "4294967295", "1");
                Check.Equal(4294967295L, set.Offset, "SETBIT offset at the 512 MB limit");
                Check.True(set.Value, "SETBIT value");
                Check.Equal(7L, ParserKit.Request<BitGetRequest>("GETBIT", "k", "7").Offset, "GETBIT");

                BitCountRequest count = ParserKit.Request<BitCountRequest>("BITCOUNT", "k");
                Check.False(count.Start.HasValue || count.End.HasValue, "BITCOUNT whole string");
                count = ParserKit.Request<BitCountRequest>("BITCOUNT", "k", "-2", "-1", "bit");
                Check.Equal(-2L, count.Start!.Value, "BITCOUNT start");
                Check.Equal(-1L, count.End!.Value, "BITCOUNT end");
                Check.True(count.BitUnit, "BITCOUNT BIT");

                BitPositionRequest pos = ParserKit.Request<BitPositionRequest>("BITPOS", "k", "0", "3");
                Check.Equal(0, pos.Bit, "BITPOS bit");
                Check.Equal(3L, pos.Start!.Value, "BITPOS start");
                Check.False(pos.End.HasValue, "BITPOS no end");
                pos = ParserKit.Request<BitPositionRequest>("BITPOS", "k", "1", "0", "9", "BYTE");
                Check.Equal(9L, pos.End!.Value, "BITPOS end");
                Check.False(pos.BitUnit, "BITPOS BYTE");

                BitOperationRequest op = ParserKit.Request<BitOperationRequest>("BITOP", "andor", "d", "x", "y");
                Check.Equal(BitOpEnum.AndOr, op.Operation, "BITOP ANDOR");
                Check.Equal("d", op.Destination, "destination");
                Check.Equal(2, op.Sources.Count, "sources");
                Check.Equal(3, op.GetKeys().Count, "keys");
                Check.Equal(BitOpEnum.One, ParserKit.Request<BitOperationRequest>("BITOP", "ONE", "d", "x").Operation, "BITOP ONE with one source");
                Check.Equal(BitOpEnum.Not, ParserKit.Request<BitOperationRequest>("BITOP", "not", "d", "x").Operation, "BITOP NOT");

                BitFieldRequest field = ParserKit.Request<BitFieldRequest>("BITFIELD", "k", "GET", "u8", "#2", "OVERFLOW", "fail", "SET", "i64", "0", "-1", "overflow", "SAT", "INCRBY", "i5", "100", "7");
                Check.False(field.ReadOnly, "BITFIELD is not read-only");
                Check.Equal(3, field.Operations.Count, "operations");
                Check.Equal(BitFieldOpKindEnum.Get, field.Operations[0].Kind, "GET");
                Check.Equal(16UL, field.Operations[0].Offset, "#2 of u8 is bit 16");
                Check.False(field.Operations[0].Type.Signed, "u8 unsigned");
                Check.Equal(8, field.Operations[0].Type.Bits, "u8 width");
                Check.Equal(BitFieldOverflowEnum.Wrap, field.Operations[0].Overflow, "default WRAP");
                Check.Equal(BitFieldOpKindEnum.Set, field.Operations[1].Kind, "SET");
                Check.Equal(-1L, field.Operations[1].Value, "SET value");
                Check.Equal(BitFieldOverflowEnum.Fail, field.Operations[1].Overflow, "OVERFLOW FAIL applies to later operations");
                Check.Equal(BitFieldOverflowEnum.Sat, field.Operations[2].Overflow, "OVERFLOW SAT");
                Check.Equal(7L, field.Operations[2].Value, "INCRBY increment");
                Check.Equal(0, ParserKit.Request<BitFieldRequest>("BITFIELD", "k").Operations.Count, "BITFIELD with no operations");
                Check.True(ParserKit.Request<BitFieldRequest>("BITFIELD_RO", "k", "GET", "i8", "0").ReadOnly, "BITFIELD_RO");

                BitRangeIntArrayRequest range = ParserKit.Request<BitRangeIntArrayRequest>("BITRANGEINTARRAY", "k", "-5", "-1", "bit", "limit", "3", "zeros", "BYTE");
                Check.Equal(-5L, range.Start, "start");
                Check.Equal(-1L, range.End, "end");
                Check.False(range.BitUnit, "the last unit wins");
                Check.Equal(3L, range.Limit!.Value, "LIMIT");
                Check.True(range.Zeros, "ZEROS");
            }));

            cases.Add(ParserKit.Diff("T-PRS-BIT-02", "Bit command errors match Redis", async r =>
            {
                string k = r.Key("e");
                string d = r.Key("d");
                string[][] errors = new string[][]
                {
                    new string[] { "SETBIT", k, "-1", "1" },
                    new string[] { "SETBIT", k, "abc", "1" },
                    new string[] { "SETBIT", k, "4294967296", "1" },
                    new string[] { "SETBIT", k, "abc", "abc" },
                    new string[] { "SETBIT", k, "0", "2" },
                    new string[] { "SETBIT", k, "0", "-1" },
                    new string[] { "SETBIT", k, "0", "abc" },
                    new string[] { "GETBIT", k, "-1" },
                    new string[] { "GETBIT", k, "4294967296" },
                    new string[] { "GETBIT", k, "01" },
                    new string[] { "BITCOUNT", k, "1" },
                    new string[] { "BITCOUNT", k, "a", "b" },
                    new string[] { "BITCOUNT", k, "0", "b" },
                    new string[] { "BITCOUNT", k, "0", "1", "FOO" },
                    new string[] { "BITCOUNT", k, "a", "1", "FOO" },
                    new string[] { "BITCOUNT", k, "0", "a", "FOO" },
                    new string[] { "BITCOUNT", k, "0", "1", "BIT", "x" },
                    new string[] { "BITPOS", k, "2" },
                    new string[] { "BITPOS", k, "-1" },
                    new string[] { "BITPOS", k, "a" },
                    new string[] { "BITPOS", k, "1", "a" },
                    new string[] { "BITPOS", k, "1", "0", "a" },
                    new string[] { "BITPOS", k, "1", "0", "1", "FOO" },
                    new string[] { "BITPOS", k, "1", "0", "a", "FOO" },
                    new string[] { "BITPOS", k, "1", "a", "1", "FOO" },
                    new string[] { "BITPOS", k, "1", "0", "1", "BIT", "x" },
                    new string[] { "BITPOS", k, "2", "0", "1", "FOO" },
                    new string[] { "BITOP", "FOO", d, k },
                    new string[] { "BITOP", "NOT", d, k, k },
                    new string[] { "BITOP", "DIFF", d, k },
                    new string[] { "BITOP", "diff1", d, k },
                    new string[] { "BITOP", "andor", d, k },
                    new string[] { "BITFIELD", k, "GET" },
                    new string[] { "BITFIELD", k, "GET", "i8" },
                    new string[] { "BITFIELD", k, "GET", "x8", "0" },
                    new string[] { "BITFIELD", k, "GET", "u64", "0" },
                    new string[] { "BITFIELD", k, "GET", "i65", "0" },
                    new string[] { "BITFIELD", k, "GET", "i0", "0" },
                    new string[] { "BITFIELD", k, "GET", "u+8", "0" },
                    new string[] { "BITFIELD", k, "GET", "u08", "0" },
                    new string[] { "BITFIELD", k, "GET", "I8", "0" },
                    new string[] { "BITFIELD", k, "GET", "U8", "0" },
                    new string[] { "BITFIELD", k, "GET", "u8", "-1" },
                    new string[] { "BITFIELD", k, "GET", "u8", "#-1" },
                    new string[] { "BITFIELD", k, "GET", "u8", "#" },
                    new string[] { "BITFIELD", k, "GET", "u8", "" },
                    new string[] { "BITFIELD", k, "GET", "u8", "4294967296" },
                    new string[] { "BITFIELD", k, "GET", "u8", "#536870912" },
                    new string[] { "BITFIELD", k, "GET", "u8", "#9223372036854775807" },
                    new string[] { "BITFIELD", k, "GET", "i64", "#144115188075855872" },
                    new string[] { "BITFIELD", k, "SET", "u8", "0" },
                    new string[] { "BITFIELD", k, "SET", "u8", "0", "abc" },
                    new string[] { "BITFIELD", k, "INCRBY", "u8", "0", "x" },
                    new string[] { "BITFIELD", k, "OVERFLOW" },
                    new string[] { "BITFIELD", k, "OVERFLOW", "FOO" },
                    new string[] { "BITFIELD", k, "FOO" },
                    new string[] { "BITFIELD", k, "GET", "u8", "0", "FOO" },
                    new string[] { "BITFIELD", k, "GET", "x8", "0", "FOO" },
                    new string[] { "BITFIELD_RO", k, "SET", "u8", "0", "1" },
                    new string[] { "BITFIELD_RO", k, "INCRBY", "u8", "0", "1" },
                    new string[] { "BITFIELD_RO", k, "GET", "u8", "0", "SET", "x8", "0", "1" },
                    new string[] { "BITFIELD_RO", k, "SET", "u8", "0", "x" },
                    new string[] { "BITRANGEINTARRAY", k, "a", "1" },
                    new string[] { "BITRANGEINTARRAY", k, "0", "a" },
                    new string[] { "BITRANGEINTARRAY", k, "0", "-1", "FOO" },
                    new string[] { "BITRANGEINTARRAY", k, "0", "-1", "LIMIT" },
                    new string[] { "BITRANGEINTARRAY", k, "0", "-1", "LIMIT", "a" },
                    new string[] { "BITRANGEINTARRAY", k, "0", "-1", "LIMIT", "-1" }
                };
                foreach (string[] a in errors) await r.SameError(a);
                Check.Equal(":0\r\n", await r.Run("EXISTS", k, d), "no error case wrote a key");
            }));

            cases.Add(ParserKit.Diff("T-PRS-BIT-03", "Bit command replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("b");
                string d = r.Key("d");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k, d);
                    await r.SameReply(p, ParserKit.Map<BitSetRequest, BitValueResult>(ParserKit.Parse("SETBIT", k, "1", "1"), new BitValueResult { Bit = 0 }, p), "SETBIT", k, "1", "1");
                    await r.SameReply(p, ParserKit.Map<BitGetRequest, BitValueResult>(ParserKit.Parse("GETBIT", k, "1"), new BitValueResult { Bit = 1 }, p), "GETBIT", k, "1");
                    await r.SameReply(p, ParserKit.Map<BitCountRequest, CountResult>(ParserKit.Parse("BITCOUNT", k, "0", "-1", "BIT"), new CountResult { Count = 1 }, p), "BITCOUNT", k, "0", "-1", "BIT");
                    await r.SameReply(p, ParserKit.Map<BitPositionRequest, CountResult>(ParserKit.Parse("BITPOS", k, "1"), new CountResult { Count = 1 }, p), "BITPOS", k, "1");
                    await r.SameReply(p, ParserKit.Map<BitPositionRequest, CountResult>(ParserKit.Parse("BITPOS", k, "1", "1"), new CountResult { Count = -1 }, p), "BITPOS", k, "1", "1");
                    await r.SameReply(p, ParserKit.Map<BitOperationRequest, CountResult>(ParserKit.Parse("BITOP", "NOT", d, k), new CountResult { Count = 1 }, p), "BITOP", "NOT", d, k);
                    BitFieldResult values = new BitFieldResult { Values = new List<long?> { 64, null, 3 } };
                    await r.SameReply(p, ParserKit.Map<BitFieldRequest, BitFieldResult>(ParserKit.Parse("BITFIELD", k, "GET", "u8", "0", "OVERFLOW", "FAIL", "INCRBY", "u2", "0", "7", "OVERFLOW", "SAT", "INCRBY", "u2", "0", "7"), values, p),
                        "BITFIELD", k, "GET", "u8", "0", "OVERFLOW", "FAIL", "INCRBY", "u2", "0", "7", "OVERFLOW", "SAT", "INCRBY", "u2", "0", "7");
                    await r.SameReply(p, ParserKit.Map<BitFieldRequest, BitFieldResult>(ParserKit.Parse("BITFIELD_RO", k), new BitFieldResult(), p), "BITFIELD_RO", k);
                    await r.SameReply(p, ParserKit.Map<BitFieldRequest, BitFieldResult>(ParserKit.Parse("BITFIELD_RO", k, "GET", "u2", "0"), new BitFieldResult { Values = new List<long?> { 3 } }, p), "BITFIELD_RO", k, "GET", "u2", "0");
                    BitOffsetsResult offsets = new BitOffsetsResult { Offsets = new List<long> { 0, 1 } };
                    await r.SameReply(p, ParserKit.Map<BitRangeIntArrayRequest, BitOffsetsResult>(ParserKit.Parse("BITRANGEINTARRAY", k, "0", "-1"), offsets, p), "BITRANGEINTARRAY", k, "0", "-1");
                    await r.SameReply(p, ParserKit.Map<BitRangeIntArrayRequest, BitOffsetsResult>(ParserKit.Parse("BITRANGEINTARRAY", k, "0", "-1", "LIMIT", "0"), new BitOffsetsResult(), p), "BITRANGEINTARRAY", k, "0", "-1", "LIMIT", "0");
                }
            }));
        }
    }
}
