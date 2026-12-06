namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.Vectors;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: vector sets (<c>vectorset</c>). Vectors captured from Redis 8.12.1 with
    /// <c>tests/rdb/capture_rdb_vectorsets.py</c> (<c>Fixtures/rdb/modules-vectorsets.json</c>).
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-VectorSets

        // Sets whose graph depends on history (deletes, updates) rather than on the elements and their levels.
        private static readonly HashSet<string> _VectorSetHistory = new HashSet<string>(StringComparer.Ordinal) { "deleted", "updated" };

        private static readonly Lazy<JsonDocument> _VectorSetFixture = new Lazy<JsonDocument>(() => LoadJsonFixture("Fixtures/rdb/modules-vectorsets.json"));

        private static void AddVectorSetModuleCases(List<TestCaseDescriptor> cases)
        {
            List<JsonElement> vectors = new List<JsonElement>();
            try
            {
                foreach (JsonElement v in _VectorSetFixture.Value.RootElement.GetProperty("vectors").EnumerateArray()) vectors.Add(v);
            }
            catch (Exception e)
            {
                cases.Add(Fixed("T-RDB-60-08", "Vector set fixture loads", () => throw new InvalidOperationException("Fixture failed to load: " + e.Message)));
                return;
            }

            foreach (JsonElement v in vectors)
            {
                string n = v.GetProperty("name").GetString()!;
                bool det = !_VectorSetHistory.Contains(n);
                cases.Add(Fixed("T-RDB-60-08-" + n, "Vector set " + n + ": Redis's DUMP decodes to what the set reads back" + (det ? " and PepperX encodes it byte-identical" : " and PepperX's encoding round trips"), () =>
                {
                    byte[] dump = Convert.FromHexString(v.GetProperty("dump").GetString()!);
                    VectorSetEnvelope env = (VectorSetEnvelope)RdbValueCodec.Default.Decode(dump).Envelope!;
                    CheckVectorSet(v, env, n);
                    byte[] mine = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env));
                    if (det) Check.Equal(Hex(dump), Hex(mine), "payload");
                    VectorSetEnvelope back = (VectorSetEnvelope)RdbValueCodec.Default.Decode(mine).Envelope!;
                    CheckVectorSet(v, back, n + " round trip");
                }));
            }

            cases.Add(Fixed("T-RDB-60-08-80", "A vector set envelope without stored vectors or ids (a JSON envelope) encodes a loadable payload", () =>
            {
                VectorSetEnvelope env = new VectorSetEnvelope { Dimensions = 3, Quantization = VectorQuantizationEnum.Q8, M = 16 };
                for (int i = 0; i < 40; i++)
                {
                    env.Entries.Add(new VectorSetEntry { Element = B("j" + i), Vector = new float[] { i, 1, -i * 0.5f }, Attributes = i % 3 == 0 ? B("{\"i\":" + i + "}") : null });
                }
                byte[] payload = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env));
                VectorSetEnvelope back = (VectorSetEnvelope)RdbValueCodec.Default.Decode(payload).Envelope!;
                Check.Equal(40, back.Entries.Count, "count");
                VectorSet? set = VectorSetEnvelopeCodec.FromEnvelope(back);
                Check.NotNull(set, "set");
                Check.Equal(40L, set!.Count, "set count");
                Check.Equal(14L, set.AttributeCount, "attributes");
            }));

            AddVectorSetInvalidCases(cases, vectors);

            foreach (JsonElement v in vectors)
            {
                string n = v.GetProperty("name").GetString()!;
                bool det = !_VectorSetHistory.Contains(n);
                cases.Add(Diff("T-RDB-60-08-90-" + n, "Vector set " + n + ": PepperX's payload restores into Redis and answers as the set Redis built", async () =>
                {
                    await VectorSetDiffAsync(v, det).ConfigureAwait(false);
                }));
            }
        }

        private static void CheckVectorSet(JsonElement v, VectorSetEnvelope env, string label)
        {
            Check.Equal(v.GetProperty("card").GetInt64(), (long)env.Entries.Count, label + " card");
            Check.Equal(v.GetProperty("dim").GetInt32(), env.Dimensions, label + " dim");
            Dictionary<string, JsonElement> info = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            JsonElement[] flat = new List<JsonElement>(v.GetProperty("info").EnumerateArray()).ToArray();
            for (int i = 0; i + 1 < flat.Length; i += 2) info[flat[i].GetString()!] = flat[i + 1];
            Check.Equal(info["quant-type"].GetString()!, VectorQuantizer.RedisName(env.Quantization), label + " quantization");
            Check.Equal(info["hnsw-m"].GetInt32(), env.M, label + " M");
            Check.Equal(info["projection-input-dim"].GetInt32(), env.ProjectionInputDimension, label + " projection");

            Dictionary<string, VectorSetEntry> byElement = new Dictionary<string, VectorSetEntry>(StringComparer.Ordinal);
            foreach (VectorSetEntry e in env.Entries) byElement[Encoding.Latin1.GetString(e.Element)] = e;
            foreach (JsonElement el in v.GetProperty("elements").EnumerateArray())
            {
                string name = el[0].GetString()!;
                VectorSetEntry? entry;
                Check.True(byElement.TryGetValue(name, out entry), label + " has " + name);
                int k = 0;
                foreach (JsonElement c in el[1].EnumerateArray())
                {
                    float expected = (float)Double.Parse(c.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                    Check.Equal(expected, entry!.Vector[k], label + " " + name + "[" + k + "]");
                    k++;
                }
                string? attr = el[2].ValueKind == JsonValueKind.Null ? null : el[2].GetString();
                Check.Equal(attr ?? "<none>", entry!.Attributes == null ? "<none>" : Encoding.Latin1.GetString(entry.Attributes), label + " " + name + " attributes");
            }
        }

        private static void AddVectorSetInvalidCases(List<TestCaseDescriptor> cases, List<JsonElement> vectors)
        {
            JsonElement? baseVector = null;
            foreach (JsonElement v in vectors)
            {
                if (v.GetProperty("name").GetString() == "q8_small") baseVector = v;
            }
            if (baseVector == null) return;
            byte[] good = Convert.FromHexString(baseVector.Value.GetProperty("dump").GetString()!);

            Dictionary<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>> edits = VectorSetEdits();
            int editNumber = 1;
            foreach (KeyValuePair<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>> edit in edits)
            {
                string name = edit.Key;
                Func<List<RdbModuleItem>, List<RdbModuleItem>> change = edit.Value;
                cases.Add(Fixed("T-RDB-60-08-70-" + (editNumber++).ToString("D2", CultureInfo.InvariantCulture), "A vector set payload with " + name + " is refused", () =>
                {
                    byte[] bad = EditModulePayload(good, change);
                    ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(bad), name);
                }));
            }

            cases.Add(Diff("T-RDB-60-08-71", "Redis refuses the same edited vector set payloads", async () =>
            {
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    string key = "trdb:m11f:vs:bad:" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    try
                    {
                        foreach (KeyValuePair<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>> edit in edits)
                        {
                            byte[] bad = EditModulePayload(good, edit.Value);
                            string reply = await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("0"), bad, B("REPLACE") }).ConfigureAwait(false);
                            Check.Equal("-" + RdbValueCodec.BadDataFormatError + "\r\n", reply, edit.Key);
                        }
                        Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("0"), EditModulePayload(good, items => items), B("REPLACE") }).ConfigureAwait(false), "unedited");
                    }
                    finally
                    {
                        await c.CommandAsync("DEL", key).ConfigureAwait(false);
                    }
                }
            }));
        }

        /// <summary>
        /// Edits of the q8_small payload (dimension 3, 5 nodes, no attributes): the first node's items start at index 4
        /// (element, vector, params count, params).
        /// </summary>
        private static Dictionary<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>> VectorSetEdits()
        {
            Dictionary<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>> edits = new Dictionary<string, Func<List<RdbModuleItem>, List<RdbModuleItem>>>(StringComparer.Ordinal);
            edits["zero dimension"] = items => Replace(items, 0, RdbModuleItem.Unsigned(0));
            edits["an unknown quantization"] = items => Replace(items, 2, RdbModuleItem.Unsigned((16UL << 8) | 3));
            edits["a short vector"] = items => Replace(items, 5, RdbModuleItem.FromBytes(new byte[] { 1, 2 }));
            edits["a newer node serialization"] = items => Replace(items, 8, RdbModuleItem.Unsigned(2UL << 24));
            edits["a level of 16"] = items => Replace(items, 8, RdbModuleItem.Unsigned((1UL << 24) | 16));
            edits["more links than capacity"] = items => Replace(items, 10, RdbModuleItem.Unsigned(49));
            edits["a self link"] = items => Replace(items, 11, RdbModuleItem.Unsigned((ulong)items[7].Integer));
            edits["an unknown link"] = items => Replace(items, 11, RdbModuleItem.Unsigned(999));
            edits["a missing count"] = items => Replace(items, 1, RdbModuleItem.Unsigned(6));
            edits["a trailing item"] = items =>
            {
                List<RdbModuleItem> copy = new List<RdbModuleItem>(items);
                copy.Add(RdbModuleItem.Unsigned(1));
                return copy;
            };
            edits["a non-reciprocal link"] = items =>
            {
                // Drop the first node's first level-0 link (and fix its counts): the neighbor still links back.
                List<RdbModuleItem> copy = new List<RdbModuleItem>(items);
                ulong paramCount = (ulong)copy[6].Integer;
                ulong numLinks = (ulong)copy[9].Integer;
                if (numLinks == 0) throw new InvalidOperationException("The fixture node has no links.");
                copy.RemoveAt(11);
                copy[9] = RdbModuleItem.Unsigned(numLinks - 1);
                copy[6] = RdbModuleItem.Unsigned(paramCount - 1);
                ulong worst = (ulong)copy[11 + (int)numLinks - 1].Integer;
                copy[11 + (int)numLinks - 1] = RdbModuleItem.Unsigned(worst & 0xffffffff00000000UL);
                return copy;
            };
            return edits;
        }

        private static List<RdbModuleItem> Replace(List<RdbModuleItem> items, int index, RdbModuleItem item)
        {
            List<RdbModuleItem> copy = new List<RdbModuleItem>(items);
            copy[index] = item;
            return copy;
        }

        private static byte[] EditModulePayload(byte[] payload, Func<List<RdbModuleItem>, List<RdbModuleItem>> change)
        {
            RdbValueCodec itemsOnly = new RdbValueCodec { MapModules = false };
            RdbModuleValue module = itemsOnly.Decode(payload).Module!;
            RdbModuleValue edited = new RdbModuleValue { TypeName = module.TypeName, EncodingVersion = module.EncodingVersion, Items = change(module.Items) };
            return itemsOnly.Encode(RdbValue.FromModule(edited));
        }

        private static async Task VectorSetDiffAsync(JsonElement v, bool det)
        {
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            string original = "trdb:m11f:vs:orig:" + suffix;
            string restored = "trdb:m11f:vs:mine:" + suffix;
            using (RawResp c = await SelectAsync().ConfigureAwait(false))
            {
                try
                {
                    foreach (JsonElement cmd in v.GetProperty("commands").EnumerateArray())
                    {
                        List<string> args = new List<string>();
                        int i = 0;
                        foreach (JsonElement a in cmd.EnumerateArray())
                        {
                            args.Add(a.GetString()!);
                            if (i == 0) args.Add(original);
                            i++;
                        }
                        string reply = await c.CommandAsync(args.ToArray()).ConfigureAwait(false);
                        Check.True(!reply.StartsWith("-", StringComparison.Ordinal), "replay " + String.Join(" ", args) + ": " + reply);
                    }

                    byte[] redisDump = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", original).ConfigureAwait(false)));
                    VectorSetEnvelope env = (VectorSetEnvelope)RdbValueCodec.Default.Decode(redisDump).Envelope!;
                    byte[] mine = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env));
                    Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(restored), B("0"), mine, B("REPLACE") }).ConfigureAwait(false), "restore");

                    foreach (string command in new string[] { "VCARD", "VDIM" })
                    {
                        Check.Equal(await c.CommandAsync(command, original).ConfigureAwait(false), await c.CommandAsync(command, restored).ConfigureAwait(false), command);
                    }
                    string infoA = await c.CommandAsync("VINFO", original).ConfigureAwait(false);
                    string infoB = await c.CommandAsync("VINFO", restored).ConfigureAwait(false);
                    Check.Equal(StripVinfoUid(infoA), StripVinfoUid(infoB), "VINFO");
                    foreach (JsonElement el in v.GetProperty("elements").EnumerateArray())
                    {
                        string e = el[0].GetString()!;
                        foreach (string command in new string[] { "VEMB", "VGETATTR" })
                        {
                            Check.Equal(await c.CommandAsync(command, original, e).ConfigureAwait(false), await c.CommandAsync(command, restored, e).ConfigureAwait(false), command + " " + e);
                        }
                        if (det)
                        {
                            Check.Equal(SortedLines(await c.CommandAsync("VLINKS", original, e, "WITHSCORES").ConfigureAwait(false)), SortedLines(await c.CommandAsync("VLINKS", restored, e, "WITHSCORES").ConfigureAwait(false)), "VLINKS " + e);
                        }
                    }
                    string first = v.GetProperty("elements")[0][0].GetString()!;
                    Check.Equal(
                        await c.CommandAsync("VSIM", original, "ELE", first, "WITHSCORES", "COUNT", "10", "TRUTH").ConfigureAwait(false),
                        await c.CommandAsync("VSIM", restored, "ELE", first, "WITHSCORES", "COUNT", "10", "TRUTH").ConfigureAwait(false), "VSIM TRUTH");
                    if (det)
                    {
                        Check.Equal(
                            await c.CommandAsync("VSIM", original, "ELE", first, "WITHSCORES", "COUNT", "10").ConfigureAwait(false),
                            await c.CommandAsync("VSIM", restored, "ELE", first, "WITHSCORES", "COUNT", "10").ConfigureAwait(false), "VSIM");
                    }

                    // Loading reverses Redis's node list and sorts links by address, so the dump of the restored set is
                    // compared by its nodes.
                    byte[] again = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", restored).ConfigureAwait(false)));
                    VectorSetEnvelope back = (VectorSetEnvelope)RdbValueCodec.Default.Decode(again).Envelope!;
                    Check.Equal(DescribeNodes(env), DescribeNodes(back), "nodes of the restored set");
                }
                finally
                {
                    await c.CommandAsync("DEL", original, restored).ConfigureAwait(false);
                }
            }
        }

        private static string DescribeNodes(VectorSetEnvelope env)
        {
            List<string> nodes = new List<string>();
            foreach (VectorSetEntry e in env.Entries)
            {
                nodes.Add(Hex(e.Element) + "/" + e.NodeId + "/" + e.Level + "/" + Hex(e.Quants!) + "/" + BitConverter.SingleToUInt32Bits(e.L2) + "/" + BitConverter.SingleToUInt32Bits(e.Range) + "/" + (e.Attributes == null ? "-" : Hex(e.Attributes)));
            }
            nodes.Sort(StringComparer.Ordinal);
            return String.Join(";", nodes);
        }

        private static string SortedLines(string reply)
        {
            List<string> lines = new List<string>(reply.Split("\r\n"));
            lines.Sort(StringComparer.Ordinal);
            return String.Join("|", lines);
        }

        private static string StripVinfoUid(string reply)
        {
            // vset-uid is a per-process counter; everything else must match.
            int at = reply.IndexOf("vset-uid", StringComparison.Ordinal);
            if (at < 0) return reply;
            int lineEnd = reply.IndexOf("\r\n", at, StringComparison.Ordinal);
            int valueEnd = reply.IndexOf("\r\n", lineEnd + 2, StringComparison.Ordinal);
            return reply.Substring(0, at) + reply.Substring(valueEnd + 2);
        }

        #endregion
    }
}
