namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: JSON (<c>ReJSON-RL</c>). Vectors captured from Redis 8.12.1 with
    /// <c>tests/rdb/capture_rdb_json.py</c> (<c>Fixtures/rdb/modules-json.json</c>).
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-Json

        private static readonly Lazy<JsonDocument> _JsonFixture = new Lazy<JsonDocument>(() => LoadJsonFixture("Fixtures/rdb/modules-json.json"));

        private static JsonDocument LoadJsonFixture(string resource)
        {
            using (Stream s = OpenResource(resource))
            {
                return JsonDocument.Parse(s);
            }
        }

        private static string JsonGet(JsonEnvelope envelope)
        {
            return JsonFormatter.Serialize(JsonDocumentCodec.Decode(envelope.Document));
        }

        private static void AddJsonModuleCases(List<TestCaseDescriptor> cases)
        {
            List<JsonElement> vectors = new List<JsonElement>();
            List<JsonElement> legacy = new List<JsonElement>();
            try
            {
                foreach (JsonElement v in _JsonFixture.Value.RootElement.GetProperty("vectors").EnumerateArray()) vectors.Add(v);
                foreach (JsonElement v in _JsonFixture.Value.RootElement.GetProperty("legacy").EnumerateArray()) legacy.Add(v);
            }
            catch (Exception e)
            {
                cases.Add(Fixed("T-RDB-60-01", "JSON fixture loads", () => throw new InvalidOperationException("Fixture failed to load: " + e.Message)));
                return;
            }

            foreach (JsonElement v in vectors)
            {
                string n = v.GetProperty("name").GetString()!;
                string dump = v.GetProperty("dump").GetString()!;
                string get = v.GetProperty("get").GetString()!;
                bool det = v.GetProperty("det").GetBoolean();
                cases.Add(Fixed("T-RDB-60-01-" + n, "JSON " + n + ": Redis's DUMP decodes to its JSON.GET text" + (det ? " and PepperX encodes it byte-identical" : " and PepperX's encoding round trips"), () =>
                {
                    RdbValue value = RdbValueCodec.Default.Decode(Convert.FromHexString(dump));
                    JsonEnvelope? env = value.Envelope as JsonEnvelope;
                    Check.NotNull(env, "envelope");
                    if (n != "fpha_bf16") Check.Equal(get, JsonGet(env!), "document");
                    else Check.Equal("[1.5,2.09375,3.703125]", Encoding.UTF8.GetString(env!.Document), "bfloat16 values");
                    byte[] mine = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env!));
                    if (det) Check.Equal(dump.ToUpperInvariant(), Hex(mine), "payload");
                    JsonEnvelope back = (JsonEnvelope)RdbValueCodec.Default.Decode(mine).Envelope!;
                    Check.Equal(Encoding.UTF8.GetString(env!.Document), Encoding.UTF8.GetString(back.Document), "round trip");
                }));
            }

            foreach (JsonElement v in legacy)
            {
                string n = v.GetProperty("name").GetString()!;
                string payload = v.GetProperty("payload").GetString()!;
                bool accepted = v.GetProperty("accepted").GetBoolean();
                string expected = accepted ? v.GetProperty("get").GetString()! : String.Empty;
                cases.Add(Fixed("T-RDB-60-01-L-" + n, "JSON encoding " + n + (accepted ? " loads as Redis loads it" : " is refused as Redis refuses it"), () =>
                {
                    if (accepted)
                    {
                        RdbValue value = RdbValueCodec.Default.Decode(Convert.FromHexString(payload));
                        Check.Equal(expected, JsonGet((JsonEnvelope)value.Envelope!), "document");
                    }
                    else
                    {
                        ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(Convert.FromHexString(payload)), n);
                    }
                }));
            }

            cases.Add(Fixed("T-RDB-60-01-90", "JSON payloads of deep and wide documents round trip", () =>
            {
                StringBuilder deep = new StringBuilder();
                for (int i = 0; i < 100; i++) deep.Append("{\"k\":[");
                deep.Append("1.25");
                for (int i = 0; i < 100; i++) deep.Append("]}");
                StringBuilder wide = new StringBuilder("{");
                for (int i = 0; i < 3000; i++)
                {
                    if (i > 0) wide.Append(',');
                    wide.Append("\"f").Append(i).Append("\":[").Append(i).Append(',').Append(-i).Append("]");
                }
                wide.Append('}');
                foreach (string doc in new string[] { deep.ToString(), wide.ToString() })
                {
                    byte[] payload = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(new JsonEnvelope { Document = Encoding.UTF8.GetBytes(doc) }));
                    JsonEnvelope back = (JsonEnvelope)RdbValueCodec.Default.Decode(payload).Envelope!;
                    Check.Equal(doc, Encoding.UTF8.GetString(back.Document), "document");
                }
            }));

            cases.Add(Diff("T-RDB-60-01-91", "PepperX's JSON payloads restore into Redis, read back identically, and dump back the same", async () =>
            {
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    string key = "trdb:m11f:js:diff:" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    try
                    {
                        foreach (JsonElement v in vectors)
                        {
                            string n = v.GetProperty("name").GetString()!;
                            string get = v.GetProperty("get").GetString()!;
                            bool det = v.GetProperty("det").GetBoolean();
                            RdbValue decoded = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("dump").GetString()!));
                            byte[] mine = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(decoded.Envelope!));
                            Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("0"), mine, B("REPLACE") }).ConfigureAwait(false), "restore " + n);
                            string redisGet = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("JSON.GET", key).ConfigureAwait(false))));
                            if (n != "fpha_bf16") Check.Equal(get, redisGet, "JSON.GET " + n);
                            else Check.Equal(JsonGet((JsonEnvelope)decoded.Envelope!), redisGet, "JSON.GET " + n + " (half precision)");
                            if (det)
                            {
                                string redisDump = await c.CommandAsync("DUMP", key).ConfigureAwait(false);
                                Check.Equal(Hex(mine), Hex(Encoding.Latin1.GetBytes(Bulk(redisDump))), "DUMP " + n);
                            }
                        }
                    }
                    finally
                    {
                        await c.CommandAsync("DEL", key).ConfigureAwait(false);
                    }
                }
            }));
        }

        #endregion
    }
}
