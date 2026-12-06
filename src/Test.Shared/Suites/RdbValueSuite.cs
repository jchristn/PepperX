namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB: Redis's <c>DUMP</c> payload (D36, M11F-01). Vectors captured once from Redis 8.12.1
    /// (<c>Fixtures/rdb/vectors.json</c>) must decode to the values that built them; PepperX's encoding of each value
    /// must be byte-identical to Redis's wherever Redis is deterministic; legacy encodings Redis still accepts must
    /// decode; and, against the live reference Redis, a PepperX payload must <c>RESTORE</c> and dump back the same.
    /// </summary>
    public static class RdbValueSuite
    {
        private const string Suite = "RdbValue";

        private static readonly Lazy<JsonDocument> _Fixture = new Lazy<JsonDocument>(LoadFixture);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddPrimitiveCases(cases);
            AddVectorCases(cases);
            AddErrorCases(cases);
            AddParserCases(cases);
            AddDifferentialCases(cases);
            AddSkippedCases(cases);
            return new TestSuiteDescriptor(Suite, "RDB value codec, DUMP and RESTORE (T-RDB)", cases);
        }

        #region Primitives

        private static void AddPrimitiveCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-RDB-01", "CRC-64 Jones check value and Redis's DUMP trailer", () =>
            {
                Check.Equal(0xe9c6d914c4b8d9caUL, Crc64.Compute(Encoding.ASCII.GetBytes("123456789")), "check value");
                byte[] hello = Convert.FromHexString("000568656c6c6f1100f4c8c8e2893f62b6");
                Check.Equal(Hex(hello), Hex(RdbValueCodec.Default.EncodeString(B("hello"))), "DUMP of 'hello'");
            }));

            cases.Add(Fixed("T-RDB-02", "LZF compresses exactly as Redis's lzf_compress and decompresses", () =>
            {
                byte[] payload = RdbValueCodec.Default.EncodeString(Repeat((byte)'a', 100));
                Check.Equal("00C3094064016161E0570001616111007F19A2935C66B0CD", Hex(payload), "DUMP of 100 'a'");
                Random rnd = new Random(7);
                for (int n = 0; n < 200; n++)
                {
                    byte[] data = new byte[rnd.Next(1, 3000)];
                    for (int i = 0; i < data.Length; i++) data[i] = (byte)(rnd.Next(4) == 0 ? rnd.Next(256) : 'a' + rnd.Next(3));
                    byte[]? c = LzfCodec.CompressForRdb(data);
                    if (c == null) continue;
                    Check.Equal(Hex(data), Hex(LzfCodec.Decompress(c, data.Length)), "round trip " + n);
                }
            }));

            cases.Add(Fixed("T-RDB-03", "Listpack integer and string forms round trip at every width boundary", () =>
            {
                List<byte[]> items = new List<byte[]>();
                foreach (long v in new long[] { 0, 127, 128, -1, -4096, 4095, 4096, -32768, 32767, 32768, -8388608, 8388607, 8388608, Int32.MinValue, Int32.MaxValue, 1L + Int32.MaxValue, Int64.MinValue, Int64.MaxValue })
                {
                    items.Add(B(v.ToString(CultureInfo.InvariantCulture)));
                }
                foreach (int len in new int[] { 0, 1, 63, 64, 4095, 4096, 70000 }) items.Add(Repeat((byte)'s', len));
                items.Add(B("01"));
                items.Add(B("-0"));
                items.Add(B("9223372036854775808"));
                byte[] lp = ListpackCodec.Encode(items);
                List<ListpackEntry> back = ListpackCodec.Decode(lp);
                Check.Equal(items.Count, back.Count, "count");
                for (int i = 0; i < items.Count; i++) Check.Equal(Hex(items[i]), Hex(back[i].ToBytes()), "item " + i);
                Check.True(back[0].IsInteger && !back[items.Count - 3].IsInteger, "integer detection");
            }));

            cases.Add(Fixed("T-RDB-04", "Intset picks the narrowest width and rejects unsorted input", () =>
            {
                Check.Equal(2, BitConverter.ToInt32(IntsetCodec.Encode(new long[] { 1, -7, 32767 }), 0), "16-bit");
                Check.Equal(4, BitConverter.ToInt32(IntsetCodec.Encode(new long[] { 1, 70000 }), 0), "32-bit");
                Check.Equal(8, BitConverter.ToInt32(IntsetCodec.Encode(new long[] { 1, 5000000000 }), 0), "64-bit");
                List<long> back = IntsetCodec.Decode(IntsetCodec.Encode(new long[] { 9, -3, 4 }));
                Check.Equal("-3,4,9", String.Join(",", back), "sorted");
                byte[] bad = Convert.FromHexString("020000000200000009000300");
                Check.Throws<RdbFormatException>(() => IntsetCodec.Decode(bad), "unsorted");
            }));

            cases.Add(Fixed("T-RDB-05", "Module type ids encode and decode (9 chars of 6 bits, 10-bit version)", () =>
            {
                int ver;
                Check.Equal("ReJSON-RL", RdbValueCodec.DecodeModuleId(0x45e25238df912c04UL, out ver), "ReJSON-RL id from Redis's DUMP");
                Check.Equal(4, ver, "encver");
                foreach (string name in new string[] { "ReJSON-RL", "MBbloom--", "MBbloomCF", "CMSk-TYPE", "TopK-TYPE", "TDIS-TYPE", "TSDB-TYPE", "vectorset" })
                {
                    ulong id = RdbValueCodec.EncodeModuleId(name, 3);
                    Check.Equal(name, RdbValueCodec.DecodeModuleId(id, out ver), name);
                    ValueTypeEnum t;
                    Check.True(RdbValue.TryGetModuleValueType(name, out t), name + " maps to a value type");
                }
            }));

            cases.Add(Fixed("T-RDB-06", "Module items survive a payload round trip", () =>
            {
                RdbModuleValue m = new RdbModuleValue { TypeName = "ReJSON-RL", EncodingVersion = 3 };
                m.Items.Add(RdbModuleItem.Unsigned(7));
                m.Items.Add(RdbModuleItem.Signed(-5));
                m.Items.Add(RdbModuleItem.FromDouble(2.5));
                m.Items.Add(RdbModuleItem.FromFloat(0.5f));
                m.Items.Add(RdbModuleItem.FromBytes(B("{\"a\":1}")));
                RdbValue back = RdbValueCodec.Default.Decode(RdbValueCodec.Default.Encode(RdbValue.FromModule(m)));
                Check.NotNull(back.Module, "module");
                Check.Equal(ValueTypeEnum.Json, back.ValueType, "type");
                Check.Equal(5, back.Module!.Items.Count, "items");
                Check.Equal(Hex(B("{\"a\":1}")), Hex(back.Module.Items[4].Bytes), "string item");
                Check.Equal(2.5, back.Module.Items[2].Double, "double item");
                Check.Equal(-5L, (long)back.Module.Items[1].Integer, "signed item");
            }));

            cases.Add(Fixed("T-RDB-07", "Compact listpack back-length is accepted only for RDB versions 14 and 15", () =>
            {
                // A 16378-byte string has a 5-byte 32-bit header: 16383 encoded bytes, whose back-length is 3 bytes,
                // or the 2 bytes 7F FF Redis 8.8 to 8.10 wrote.
                byte[] element = Repeat((byte)0x6b, 16378);
                byte[] regular = ListpackCodec.Encode(new List<byte[]> { element });
                Check.Equal(6 + 16383 + 3 + 1, regular.Length, "regular size");
                byte[] compact = new byte[regular.Length - 1];
                Buffer.BlockCopy(regular, 0, compact, 0, 6 + 16383);
                compact[6 + 16383] = 0x7f;
                compact[6 + 16384] = 0xff;
                compact[compact.Length - 1] = 0xff;
                BitConverter.GetBytes((uint)compact.Length).CopyTo(compact, 0);
                Check.Equal(1, ListpackCodec.Decode(regular).Count, "regular");
                Check.Equal(1, ListpackCodec.Decode(regular, true).Count, "regular with the compact flag");
                Check.Equal(Hex(element), Hex(ListpackCodec.Decode(compact, true)[0].ToBytes()), "compact accepted");
                Check.Throws<RdbFormatException>(() => ListpackCodec.Decode(compact), "compact refused outside 14 and 15");
                byte[] body = new byte[compact.Length + 4];
                body[0] = (byte)RdbObjectTypeEnum.SetListpack;
                body[1] = 0x80;
                body[2] = (byte)(compact.Length >> 24);
                body[3] = (byte)(compact.Length >> 16);
                body[4] = (byte)(compact.Length >> 8);
                body[5] = (byte)compact.Length;
                Array.Resize(ref body, 6 + compact.Length);
                Buffer.BlockCopy(compact, 0, body, 6, compact.Length);
                Check.Equal(1L, RdbValueCodec.Default.DecodeBody(body, 14).Envelope!.Count, "RDB 14 payload");
                Check.Throws<RdbFormatException>(() => RdbValueCodec.Default.DecodeBody(body, 17), "RDB 17 payload");
            }));
        }

        #endregion

        #region Vectors

        private static void AddVectorCases(List<TestCaseDescriptor> cases)
        {
            List<string> names = new List<string>();
            try
            {
                foreach (JsonElement v in _Fixture.Value.RootElement.GetProperty("vectors").EnumerateArray()) names.Add(v.GetProperty("name").GetString()!);
            }
            catch (Exception e)
            {
                cases.Add(Fixed("T-RDB-10", "Fixture loads", () => throw new InvalidOperationException("Fixture failed to load: " + e.Message)));
                return;
            }

            foreach (string name in names)
            {
                string n = name;
                cases.Add(Fixed("T-RDB-10-" + n, "Redis's DUMP decodes to the value (" + n + ")", () =>
                {
                    JsonElement v = Vector(n);
                    RdbValue decoded = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("dump").GetString()!));
                    Check.Equal(Expected(v), Describe(decoded), "decoded value");
                }));

                bool det = Vector(n).GetProperty("det").GetBoolean();
                cases.Add(Fixed("T-RDB-20-" + n, (det ? "PepperX encodes byte-identical to Redis (" : "PepperX encoding round trips (") + n + ")", () =>
                {
                    JsonElement v = Vector(n);
                    RdbValue decoded = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("dump").GetString()!));
                    byte[] mine = RdbValueCodec.Default.Encode(decoded);
                    if (v.GetProperty("det").GetBoolean())
                    {
                        Check.Equal(v.GetProperty("dump").GetString()!.ToUpperInvariant(), Hex(mine), "payload");
                    }
                    else
                    {
                        Check.Equal(Expected(v), Describe(RdbValueCodec.Default.Decode(mine)), "round trip");
                    }
                }));

                if (Vector(n).TryGetProperty("legacy", out JsonElement _))
                {
                    cases.Add(Fixed("T-RDB-30-" + n, "Legacy encoding Redis accepts decodes (" + n + ")", () =>
                    {
                        JsonElement v = Vector(n);
                        RdbValue decoded = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("legacy").GetString()!));
                        Check.Equal(Expected(v), Describe(decoded), "decoded legacy value");
                    }));
                }
            }
        }

        #endregion

        #region Errors

        private static void AddErrorCases(List<TestCaseDescriptor> cases)
        {
            byte[] good = RdbValueCodec.Default.EncodeString(B("x"));

            cases.Add(Fixed("T-RDB-40", "A wrong checksum is rejected; a zero checksum is accepted", () =>
            {
                byte[] bad = (byte[])good.Clone();
                bad[bad.Length - 1] ^= 1;
                ExpectError(RdbValueCodec.VersionOrChecksumError, () => RdbValueCodec.Default.Decode(bad));
                byte[] zero = (byte[])good.Clone();
                for (int i = zero.Length - 8; i < zero.Length; i++) zero[i] = 0;
                Check.Equal(Hex(B("x")), Hex(RdbValueCodec.Default.Decode(zero).StringValue!), "zero CRC");
                Check.Equal(FixtureError("crc_bad"), RdbValueCodec.VersionOrChecksumError, "Redis's text");
                Check.Equal("OK", FixtureError("crc_zero"), "Redis accepts a zero CRC");
            }));

            cases.Add(Fixed("T-RDB-41", "A newer RDB version and a short payload are rejected", () =>
            {
                RdbValueCodec v18 = new RdbValueCodec { RdbVersion = 18 };
                ExpectError(RdbValueCodec.VersionOrChecksumError, () => RdbValueCodec.Default.Decode(v18.EncodeString(B("x"))));
                ExpectError(RdbValueCodec.VersionOrChecksumError, () => RdbValueCodec.Default.Decode(new byte[] { 0, 1, 120, 17, 0, 0, 0 }));
                Check.Equal(RdbValueCodec.VersionOrChecksumError, FixtureError("ver18"), "Redis, version 18");
                Check.Equal(RdbValueCodec.VersionOrChecksumError, FixtureError("short"), "Redis, short");
                RdbValueCodec old = new RdbValueCodec { RdbVersion = 9 };
                Check.Equal(Hex(B("x")), Hex(RdbValueCodec.Default.Decode(old.EncodeString(B("x"))).StringValue!), "older version accepted");
            }));

            cases.Add(Fixed("T-RDB-42", "Malformed values give ERR Bad data format", () =>
            {
                Check.Equal(RdbValueCodec.BadDataFormatError, FixtureError("empty_list"), "Redis, empty list");
                Check.Equal(RdbValueCodec.BadDataFormatError, FixtureError("unknown_type"), "Redis, unknown type");
                Check.Equal(RdbValueCodec.BadDataFormatError, FixtureError("dup_set"), "Redis, duplicate set member");
                Check.Equal("OK", FixtureError("trailing"), "Redis ignores bytes after the value");
                Check.Equal(Hex(B("x")), Hex(RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 0, 1, 120, 0 })).StringValue!), "PepperX ignores them too");
                ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 18, 0 })));
                ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 36, 1, 120 })));
                ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 0, 5, 120 })));
                ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 2, 2, 1, 120, 1, 120 })));
                ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(RdbValueCodec.Default.AppendFooter(new byte[] { 243, 0 })));
            }));
        }

        #endregion

        #region Parser

        private static void AddParserCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-RDB-45", "DUMP and RESTORE parse with their own entry point and arity", () =>
            {
                DataTypeCommand? cmd;
                Check.True(DumpCommandParser.TryParse(new string[] { "dump", "k" }, out cmd) && cmd != null, "DUMP");
                Check.False(DumpCommandParser.TryParse(new string[] { "GET", "k" }, out cmd), "other command");
                ExpectError("ERR wrong number of arguments for 'dump' command", () => DumpCommandParser.TryParse(new string[] { "DUMP" }, out cmd));
                ExpectError("ERR wrong number of arguments for 'restore' command", () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0" }, out cmd));
                Check.True(DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "replace", "ABSTTL", "IDLETIME", "5" }, out cmd), "options");
            }));

            cases.Add(Fixed("T-RDB-46", "RESTORE option errors match Redis", () =>
            {
                DataTypeCommand? cmd;
                ExpectError("ERR syntax error", () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "BOGUS" }, out cmd));
                ExpectError("ERR syntax error", () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "IDLETIME", "1", "FREQ", "1" }, out cmd));
                ExpectError("ERR syntax error", () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "FREQ" }, out cmd));
                ExpectError(RestoreRequest.InvalidIdleTimeError, () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "IDLETIME", "-1" }, out cmd));
                ExpectError(RestoreRequest.InvalidFrequencyError, () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "FREQ", "256" }, out cmd));
                ExpectError("ERR value is not an integer or out of range", () => DumpCommandParser.TryParse(new string[] { "RESTORE", "k", "0", "p", "FREQ", "x" }, out cmd));
            }));

            cases.Add(Fixed("T-RDB-47", "RESTORE checks BUSYKEY, then the TTL, then the payload, then TTL overflow", () =>
            {
                byte[] good = RdbValueCodec.Default.EncodeString(B("v"));
                RestoreRequest bad = Restore("abc", good, false);
                ExpectError(RestoreRequest.BusyKeyError, () => bad.Prepare(true, 1000));
                ExpectError("ERR value is not an integer or out of range", () => bad.Prepare(false, 1000));
                ExpectError(RestoreRequest.InvalidTtlError, () => Restore("-1", good, false).Prepare(false, 1000));
                byte[] corrupt = (byte[])good.Clone();
                corrupt[corrupt.Length - 1] ^= 1;
                ExpectError(RestoreRequest.BusyKeyError, () => Restore("-1", corrupt, false).Prepare(true, 1000));
                ExpectError(RestoreRequest.InvalidTtlError, () => Restore("-1", corrupt, true).Prepare(true, 1000));
                ExpectError(RdbValueCodec.VersionOrChecksumError, () => Restore("5", corrupt, true).Prepare(true, 1000));
                ExpectError(RdbValueCodec.VersionOrChecksumError, () => Restore(Int64.MaxValue.ToString(CultureInfo.InvariantCulture), corrupt, false).Prepare(false, 1000));
                ExpectError("ERR invalid expire time in 'restore' command", () => Restore(Int64.MaxValue.ToString(CultureInfo.InvariantCulture), good, false).Prepare(false, 1000));
                RestorePlan plan = Restore("100", good, true).Prepare(true, 5000);
                Check.Equal(5100L, plan.ExpiresUnixMs!.Value, "relative TTL");
                Check.False(plan.AlreadyExpired, "not expired");
                RestoreRequest abs = Restore("4000", good, true);
                abs.AbsoluteTtl = true;
                Check.True(abs.Prepare(false, 5000).AlreadyExpired, "ABSTTL in the past");
                Check.False(Restore("0", good, false).Prepare(false, 5000).ExpiresUnixMs.HasValue, "TTL 0 means none");
            }));

            cases.Add(Fixed("T-RDB-48", "DUMP replies a bulk string or nil, RESTORE +OK, in RESP2 and RESP3", () =>
            {
                KeyRequest k = new KeyRequest { Key = "k" };
                CommandReply nil = DumpReplies.Dump(k, new DumpResult(), ReplyProtocolEnum.Resp2);
                CommandReply bulk = DumpReplies.Dump(k, new DumpResult { Payload = new byte[] { 1, 2 } }, ReplyProtocolEnum.Resp3);
                Check.Equal(CommandReply.Nil.ToString(), nil.ToString(), "nil");
                Check.Equal(CommandReply.BulkOrNil(new byte[] { 1, 2 }).ToString(), bulk.ToString(), "bulk");
                Check.Equal(CommandReply.Ok.ToString(), DumpReplies.Restore(new RestoreRequest(), new OkResult(), ReplyProtocolEnum.Resp2).ToString(), "OK");
            }));
        }

        private static RestoreRequest Restore(string ttl, byte[] payload, bool replace)
        {
            List<string> args = new List<string> { "RESTORE", "k", ttl, "p" };
            if (replace) args.Add("REPLACE");
            DataTypeCommand? cmd;
            DumpCommandParser.TryParse(args.ToArray(), out cmd);
            RestoreRequest r = (RestoreRequest)cmd!.Request;
            r.Payload = payload;
            return r;
        }

        #endregion

        #region Differential

        private static void AddDifferentialCases(List<TestCaseDescriptor> cases)
        {
            List<string> names = new List<string>();
            try
            {
                foreach (JsonElement v in _Fixture.Value.RootElement.GetProperty("vectors").EnumerateArray()) names.Add(v.GetProperty("name").GetString()!);
            }
            catch (Exception)
            {
                return;
            }

            foreach (string name in names)
            {
                string n = name;

                // Redis drops idempotent-producer records older than stream-idmp-duration (100 s by default)
                // when it loads a stream, so a captured IDMP vector cannot round-trip through a live Redis
                // after that window. Its decode and byte-identical encode cases still run offline.
                if (n.Contains("idmp", StringComparison.Ordinal)) continue;

                cases.Add(Diff("T-RDB-50-" + n, "PepperX's payload restores into Redis and dumps back (" + n + ")", async () =>
                {
                    JsonElement v = Vector(n);
                    RdbValue value = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("dump").GetString()!));
                    byte[] mine = RdbValueCodec.Default.Encode(value);
                    string key = Key(n);
                    using (RawResp c = await SelectAsync().ConfigureAwait(false))
                    {
                        try
                        {
                            string reply = await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("0"), mine }).ConfigureAwait(false);
                            Check.Equal("+OK\r\n", reply, "RESTORE");
                            byte[] back = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", key).ConfigureAwait(false)));
                            if (v.GetProperty("det").GetBoolean()) Check.Equal(Hex(mine), Hex(back), "Redis dumps PepperX's bytes back");
                            Check.Equal(Expected(v), Describe(RdbValueCodec.Default.Decode(back)), "value read back");
                        }
                        finally
                        {
                            await c.CommandAsync("DEL", key).ConfigureAwait(false);
                        }
                    }
                }));
            }

            cases.Add(Diff("T-RDB-51", "RESTORE error texts and order match the live Redis", async () =>
            {
                string key = Key("errors");
                byte[] good = RdbValueCodec.Default.EncodeString(B("v"));
                byte[] bad = (byte[])good.Clone();
                bad[bad.Length - 1] ^= 1;
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    try
                    {
                        await c.CommandAsync("SET", key, "x").ConfigureAwait(false);
                        List<byte[][]> commands = new List<byte[][]>
                        {
                            new byte[][] { B("RESTORE"), B(key), B("abc"), bad },
                            new byte[][] { B("RESTORE"), B(key), B("abc"), bad, B("REPLACE") },
                            new byte[][] { B("RESTORE"), B(key), B("-5"), bad, B("REPLACE") },
                            new byte[][] { B("RESTORE"), B(key), B("5"), bad, B("REPLACE") },
                            new byte[][] { B("RESTORE"), B(key), B(Int64.MaxValue.ToString(CultureInfo.InvariantCulture)), good, B("REPLACE") },
                            new byte[][] { B("RESTORE"), B(key), B("0"), good, B("REPLACE"), B("IDLETIME"), B("-1") },
                            new byte[][] { B("RESTORE"), B(key), B("0"), good, B("FREQ"), B("300") },
                            new byte[][] { B("RESTORE"), B(key), B("0"), good, B("FREQ"), B("1"), B("IDLETIME"), B("1") },
                            new byte[][] { B("RESTORE"), B(key), B("0"), good, B("BOGUS") },
                            new byte[][] { B("RESTORE"), B(key), B("0"), RdbValueCodec.Default.AppendFooter(new byte[] { 18, 0 }), B("REPLACE") }
                        };
                        foreach (byte[][] args in commands)
                        {
                            string redis = (await c.CommandAsync(args).ConfigureAwait(false)).TrimEnd('\r', '\n');
                            string mine = PepperXRestoreError(args, true);
                            Check.Equal(redis, mine, String.Join(" ", ArgsText(args)));
                        }
                    }
                    finally
                    {
                        await c.CommandAsync("DEL", key).ConfigureAwait(false);
                    }
                }
            }));

            cases.Add(Diff("T-RDB-52", "RESTORE with an expired ABSTTL replies OK and leaves no key", async () =>
            {
                string key = Key("expired");
                byte[] good = RdbValueCodec.Default.EncodeString(B("v"));
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    try
                    {
                        Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("1000"), good, B("ABSTTL") }).ConfigureAwait(false), "OK");
                        Check.Equal(":0\r\n", await c.CommandAsync("EXISTS", key).ConfigureAwait(false), "no key");
                        RestoreRequest r = Restore("1000", good, false);
                        r.AbsoluteTtl = true;
                        Check.True(r.Prepare(false, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).AlreadyExpired, "PepperX plan");
                    }
                    finally
                    {
                        await c.CommandAsync("DEL", key).ConfigureAwait(false);
                    }
                }
            }));
        }

        private static string PepperXRestoreError(byte[][] args, bool keyExists)
        {
            try
            {
                List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>();
                foreach (byte[] a in args) list.Add(a);
                DataTypeCommand? cmd;
                DumpCommandParser.TryParse(new PepperX.Core.DataTypes.Parsing.CommandArguments(list), out cmd);
                ((RestoreRequest)cmd!.Request).Prepare(keyExists, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                return "+OK";
            }
            catch (CommandException e)
            {
                return "-" + e.Message;
            }
        }

        private static List<string> ArgsText(byte[][] args)
        {
            List<string> r = new List<string>();
            foreach (byte[] a in args) r.Add(a.Length > 20 ? "<payload>" : Encoding.Latin1.GetString(a));
            return r;
        }

        #endregion

        #region Skipped

        private static void AddSkippedCases(List<TestCaseDescriptor> cases)
        {
            string[][] modules = new string[][]
            {
                new string[] { "JSON", "M11A" },
                new string[] { "Bloom filter", "M11B" },
                new string[] { "Cuckoo filter", "M11B" },
                new string[] { "Count-min sketch", "M11B" },
                new string[] { "Top-K", "M11B" },
                new string[] { "t-digest", "M11B" },
                new string[] { "time series", "M11C" },
                new string[] { "vector set", "M11D" }
            };
            int i = 1;
            foreach (string[] m in modules)
            {
                string reason = "Needs the " + m[0] + " library (" + m[1] + ")";
                cases.Add(Skipped("T-RDB-60-" + i.ToString("D2", CultureInfo.InvariantCulture), m[0] + " module value decodes and encodes byte-identical to Redis", reason));
                i++;
            }
            string engine = "Needs engine integration (M11F-02)";
            cases.Add(Skipped("T-RDB-70", "DUMP through the Memory and Durable engines equals Redis's DUMP of the same value", engine));
            cases.Add(Skipped("T-RDB-71", "RESTORE into both engines (REPLACE, ABSTTL, BUSYKEY, expired TTL deletes) reads back identically", engine));
            cases.Add(Skipped("T-RDB-72", "RESTORE IDLETIME and FREQ set OBJECT IDLETIME and OBJECT FREQ", engine));
            cases.Add(Skipped("T-RDB-73", "RESTORE keyspace events (restore, del on expired REPLACE)", engine));
            cases.Add(Skipped("T-RDB-74", "Set-member and hash-field expiries and stream consumer state survive RESTORE in both engines", engine));
        }

        #endregion

        #region Describe

        private static string Expected(JsonElement v)
        {
            string kind = v.GetProperty("kind").GetString()!;
            JsonElement val = v.GetProperty("value");
            StringBuilder sb = new StringBuilder();
            switch (kind)
            {
                case "string":
                    sb.Append("string ").Append(val.GetProperty("bytes").GetString()!.ToUpperInvariant());
                    break;
                case "list":
                    sb.Append("list");
                    foreach (JsonElement e in val.GetProperty("elements").EnumerateArray()) sb.Append(' ').Append(e.GetString()!.ToUpperInvariant());
                    break;
                case "set":
                    {
                        List<string> members = new List<string>();
                        Dictionary<string, long> ttl = new Dictionary<string, long>(StringComparer.Ordinal);
                        foreach (JsonProperty p in val.GetProperty("ttl").EnumerateObject()) ttl[p.Name.ToUpperInvariant()] = p.Value.GetInt64();
                        foreach (JsonElement e in val.GetProperty("members").EnumerateArray())
                        {
                            string m = e.GetString()!.ToUpperInvariant();
                            long t;
                            members.Add(ttl.TryGetValue(m, out t) ? m + "@" + t.ToString(CultureInfo.InvariantCulture) : m);
                        }
                        members.Sort(StringComparer.Ordinal);
                        sb.Append("set ").Append(String.Join(" ", members));
                        break;
                    }
                case "zset":
                    {
                        List<SortedSetEntry> entries = new List<SortedSetEntry>();
                        foreach (JsonElement e in val.GetProperty("entries").EnumerateArray())
                        {
                            entries.Add(new SortedSetEntry(Convert.FromHexString(e[0].GetString()!), ParseScore(e[1].GetString()!)));
                        }
                        entries.Sort(SortedSetEntry.Compare);
                        sb.Append("zset");
                        foreach (SortedSetEntry e in entries) sb.Append(' ').Append(Hex(e.Member)).Append('=').Append(e.Score.ToString("R", CultureInfo.InvariantCulture));
                        break;
                    }
                case "hash":
                    {
                        List<string> fields = new List<string>();
                        foreach (JsonElement e in val.GetProperty("fields").EnumerateArray())
                        {
                            fields.Add(e[0].GetString()!.ToUpperInvariant() + "=" + e[1].GetString()!.ToUpperInvariant() + "@" + e[2].GetInt64().ToString(CultureInfo.InvariantCulture));
                        }
                        fields.Sort(StringComparer.Ordinal);
                        sb.Append("hash ").Append(String.Join(" ", fields));
                        break;
                    }
                case "stream":
                    sb.Append(ExpectedStream(val));
                    break;
            }
            return sb.ToString();
        }

        private static string ExpectedStream(JsonElement val)
        {
            StringBuilder sb = new StringBuilder("stream");
            foreach (JsonElement e in val.GetProperty("entries").EnumerateArray())
            {
                sb.Append(' ').Append(e[0].GetString());
                foreach (JsonElement f in e[1].EnumerateArray()) sb.Append(',').Append(f.GetString()!.ToUpperInvariant());
            }
            sb.Append(" last=").Append(val.GetProperty("lastId").GetString());
            sb.Append(" maxdel=").Append(val.GetProperty("maxDeletedId").GetString());
            sb.Append(" added=").Append(val.GetProperty("entriesAdded").GetInt64());
            List<string> groups = new List<string>();
            foreach (JsonElement g in val.GetProperty("groups").EnumerateArray())
            {
                StringBuilder gs = new StringBuilder();
                gs.Append(" group ").Append(g.GetProperty("name").GetString()!.ToUpperInvariant());
                gs.Append(" last=").Append(g.GetProperty("lastId").GetString());
                JsonElement er = g.GetProperty("entriesRead");
                gs.Append(" read=").Append(er.ValueKind == JsonValueKind.Null ? "nil" : er.GetInt64().ToString(CultureInfo.InvariantCulture));
                List<string> pending = new List<string>();
                foreach (JsonElement p in g.GetProperty("pending").EnumerateArray())
                {
                    pending.Add(p[0].GetString() + "/" + p[1].GetString()!.ToUpperInvariant() + "/" + p[2].GetInt64() + "/" + p[3].GetInt64());
                }
                gs.Append(" pel=").Append(String.Join(";", pending));
                List<string> consumers = new List<string>();
                foreach (JsonElement c in g.GetProperty("consumers").EnumerateArray())
                {
                    consumers.Add(c[0].GetString()!.ToUpperInvariant() + "/" + c[1].GetInt64() + "/" + c[2].GetInt64());
                }
                consumers.Sort(StringComparer.Ordinal);
                gs.Append(" consumers=").Append(String.Join(";", consumers));
                groups.Add(gs.ToString());
            }
            groups.Sort(StringComparer.Ordinal);
            foreach (string g in groups) sb.Append(g);
            if (val.TryGetProperty("idmp", out JsonElement idmp) && idmp.ValueKind == JsonValueKind.Object)
            {
                sb.Append(" idmp=").Append(idmp.GetProperty("duration").GetInt64()).Append('/').Append(idmp.GetProperty("max").GetInt64());
                List<string> producers = new List<string>();
                foreach (JsonElement p in idmp.GetProperty("producers").EnumerateArray())
                {
                    StringBuilder ps = new StringBuilder(p[0].GetString()!.ToUpperInvariant());
                    foreach (JsonElement e in p[1].EnumerateArray()) ps.Append(',').Append(e[0].GetString()!.ToUpperInvariant()).Append(':').Append(e[1].GetString());
                    producers.Add(ps.ToString());
                }
                producers.Sort(StringComparer.Ordinal);
                sb.Append(' ').Append(String.Join(";", producers));
                sb.Append(" iids=").Append(idmp.GetProperty("added").GetInt64()).Append('/').Append(idmp.GetProperty("dups").GetInt64());
            }
            return sb.ToString();
        }

        private static string Describe(RdbValue v)
        {
            StringBuilder sb = new StringBuilder();
            if (v.ValueType == ValueTypeEnum.String)
            {
                return "string " + Hex(v.StringValue!);
            }
            switch (v.Envelope)
            {
                case ListEnvelope l:
                    sb.Append("list");
                    foreach (byte[] e in l.Elements) sb.Append(' ').Append(Hex(e));
                    break;
                case SetEnvelope s:
                    {
                        List<string> members = new List<string>();
                        foreach (byte[] m in s.Members)
                        {
                            long? t = v.GetSetMemberExpiry(m);
                            members.Add(t.HasValue ? Hex(m) + "@" + t.Value.ToString(CultureInfo.InvariantCulture) : Hex(m));
                        }
                        members.Sort(StringComparer.Ordinal);
                        sb.Append("set ").Append(String.Join(" ", members));
                        break;
                    }
                case SortedSetEnvelope z:
                    sb.Append("zset");
                    foreach (SortedSetEntry e in z.Entries) sb.Append(' ').Append(Hex(e.Member)).Append('=').Append(e.Score.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case HashEnvelope h:
                    {
                        List<string> fields = new List<string>();
                        foreach (HashFieldEntry f in h.Fields)
                        {
                            long t = f.ExpiresUtc.HasValue ? new DateTimeOffset(f.ExpiresUtc.Value).ToUnixTimeMilliseconds() : 0;
                            fields.Add(Hex(f.Field) + "=" + Hex(f.Value) + "@" + t.ToString(CultureInfo.InvariantCulture));
                        }
                        fields.Sort(StringComparer.Ordinal);
                        sb.Append("hash ").Append(String.Join(" ", fields));
                        break;
                    }
                case StreamEnvelope x:
                    sb.Append(DescribeStream(x, v.Stream!));
                    break;
            }
            return sb.ToString();
        }

        private static string DescribeStream(StreamEnvelope x, RdbStreamMetadata meta)
        {
            StringBuilder sb = new StringBuilder("stream");
            foreach (StreamEntry e in x.Entries)
            {
                sb.Append(' ').Append(e.Id.ToString());
                foreach (byte[] f in e.Fields) sb.Append(',').Append(Hex(f));
            }
            sb.Append(" last=").Append(x.LastId.ToString());
            sb.Append(" maxdel=").Append(x.MaxDeletedId.ToString());
            sb.Append(" added=").Append(x.EntriesAdded);
            List<string> groups = new List<string>();
            foreach (StreamGroupSnapshot g in x.Groups)
            {
                StringBuilder gs = new StringBuilder();
                gs.Append(" group ").Append(Hex(g.Name));
                gs.Append(" last=").Append(g.LastDeliveredId.ToString());
                gs.Append(" read=").Append(g.EntriesRead.HasValue ? g.EntriesRead.Value.ToString(CultureInfo.InvariantCulture) : "nil");
                List<string> pending = new List<string>();
                foreach (StreamPendingEntry p in g.PendingEntries) pending.Add(p.Id.ToString() + "/" + Hex(p.Consumer) + "/" + p.DeliveredUnixMs + "/" + p.DeliveryCount);
                gs.Append(" pel=").Append(String.Join(";", pending));
                List<string> consumers = new List<string>();
                foreach (RdbStreamConsumer c in meta.Consumers)
                {
                    if (!c.Group.AsSpan().SequenceEqual(g.Name)) continue;
                    consumers.Add(Hex(c.Name) + "/" + c.SeenUnixMs + "/" + c.ActiveUnixMs);
                }
                consumers.Sort(StringComparer.Ordinal);
                gs.Append(" consumers=").Append(String.Join(";", consumers));
                groups.Add(gs.ToString());
            }
            groups.Sort(StringComparer.Ordinal);
            foreach (string g in groups) sb.Append(g);
            if (meta.IdmpProducers.Count > 0 || meta.IidsAdded > 0)
            {
                sb.Append(" idmp=").Append(meta.IdmpDurationSeconds).Append('/').Append(meta.IdmpMaxEntries);
                List<string> producers = new List<string>();
                foreach (RdbStreamIdmpProducer p in meta.IdmpProducers)
                {
                    StringBuilder ps = new StringBuilder(Hex(p.ProducerId));
                    foreach (RdbStreamIdmpEntry e in p.Entries) ps.Append(',').Append(Hex(e.Iid)).Append(':').Append(e.Id.ToString());
                    producers.Add(ps.ToString());
                }
                producers.Sort(StringComparer.Ordinal);
                sb.Append(' ').Append(String.Join(";", producers));
                sb.Append(" iids=").Append(meta.IidsAdded).Append('/').Append(meta.IidsDuplicates);
            }
            return sb.ToString();
        }

        private static double ParseScore(string s)
        {
            if (s == "inf" || s == "+inf") return Double.PositiveInfinity;
            if (s == "-inf") return Double.NegativeInfinity;
            return Double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        #endregion

        #region Helpers

        private static JsonDocument LoadFixture()
        {
            using (Stream s = OpenResource("Fixtures/rdb/vectors.json"))
            {
                return JsonDocument.Parse(s);
            }
        }

        private static Stream OpenResource(string resource)
        {
            Assembly assembly = typeof(RdbValueSuite).Assembly;
            Stream? stream = assembly.GetManifestResourceStream(resource);
            if (stream != null) return stream;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (String.Equals(name.Replace('\\', '/'), resource, StringComparison.Ordinal))
                {
                    Stream? found = assembly.GetManifestResourceStream(name);
                    if (found != null) return found;
                }
            }
            throw new FileNotFoundException("Fixture resource not found: " + resource);
        }

        private static JsonElement Vector(string name)
        {
            foreach (JsonElement v in _Fixture.Value.RootElement.GetProperty("vectors").EnumerateArray())
            {
                if (v.GetProperty("name").GetString() == name) return v;
            }
            throw new InvalidOperationException("No vector " + name);
        }

        private static string FixtureError(string name)
        {
            string s = _Fixture.Value.RootElement.GetProperty("errors").GetProperty(name).GetString()!;
            return s;
        }

        private static void ExpectError(string expected, Action action, string label = "", string? alternative = null)
        {
            try
            {
                action();
            }
            catch (CommandException e)
            {
                if (alternative != null && e.Message == alternative) return;
                Check.Equal(expected, e.Message, "error " + label);
                return;
            }
            throw new InvalidOperationException("Expected error '" + expected + "' " + label);
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor Diff(string id, string name, Func<Task> body)
        {
            if (!RedisReference.IsAvailable())
            {
                return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            }
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async _ => await body().ConfigureAwait(false));
        }

        private static TestCaseDescriptor Skipped(string id, string name, string reason)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        private static async Task<RawResp> SelectAsync()
        {
            RawResp c = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false);
            await c.CommandAsync("SELECT", "15").ConfigureAwait(false);
            return c;
        }

        private static string Key(string name)
        {
            return "trdb:a31d:" + name + ":" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string Bulk(string reply)
        {
            if (!reply.StartsWith("$", StringComparison.Ordinal)) throw new InvalidOperationException("Expected a bulk reply: " + reply.TrimEnd());
            int nl = reply.IndexOf("\r\n", StringComparison.Ordinal);
            int len = Int32.Parse(reply.Substring(1, nl - 1), CultureInfo.InvariantCulture);
            return reply.Substring(nl + 2, len);
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static byte[] Repeat(byte b, int n)
        {
            byte[] r = new byte[n];
            for (int i = 0; i < n; i++) r[i] = b;
            return r;
        }

        private static string Hex(byte[] b)
        {
            return Convert.ToHexString(b);
        }

        #endregion
    }
}
