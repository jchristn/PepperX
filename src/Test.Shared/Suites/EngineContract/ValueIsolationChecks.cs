namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using Touchstone.Core;

    /// <summary>
    /// Envelope isolation for every enveloped type (T-ENG-136 and T-ENG-137): the engine never keeps an object the
    /// caller passed to <see cref="IValueEngine.ValueReplaceAsync"/> and never hands out one it keeps from
    /// <see cref="IValueEngine.ValueReadAsync"/>. Each type is set up with commands and fingerprinted with read
    /// commands; then the caller changes an envelope in place (its byte arrays, vectors, and lists) or the engine
    /// writes the key, and the other side must not move.
    /// </summary>
    internal static class ValueIsolationChecks
    {
        #region Private-Members

        private sealed class Kind
        {
            internal string Name = String.Empty;
            internal string[][] Setup = Array.Empty<string[]>();
            internal string[][] Probe = Array.Empty<string[]>();
            internal string[] Write = Array.Empty<string>();
            internal Action<ValueEnvelope>? Mutate = null;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read direction: changing a read envelope never reaches the stored value, and writing the key after a read
        /// never reaches the envelope.
        /// </summary>
        /// <param name="e">Engine.</param>
        /// <param name="c">Context.</param>
        /// <param name="prefix">Key prefix of the calling case.</param>
        /// <param name="t">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ReadAsync(IDataTypeEngine e, DataTypeContext c, string prefix, CancellationToken t)
        {
            foreach (Kind kind in Kinds())
            {
                string a = prefix + kind.Name + ":a";
                string original = await SetUpAsync(e, c, kind, a, t).ConfigureAwait(false);

                if (kind.Mutate != null)
                {
                    ValueEnvelope read = await ReadEnvelopeAsync(e, c, a, kind, t).ConfigureAwait(false);
                    kind.Mutate(read);
                    Check.Equal(original, await ProbeAsync(e, c, kind, a, t).ConfigureAwait(false), kind.Name + ": changing a read envelope leaves the stored value alone");
                }

                ValueEnvelope before = await ReadEnvelopeAsync(e, c, a, kind, t).ConfigureAwait(false);
                await RunAsync(e, c, kind.Write, a, t).ConfigureAwait(false);
                Check.True(original != await ProbeAsync(e, c, kind, a, t).ConfigureAwait(false), kind.Name + ": the write changes the key");
                string copy = prefix + kind.Name + ":r";
                await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = copy, Envelope = before }, t).ConfigureAwait(false);
                Check.Equal(original, await ProbeAsync(e, c, kind, copy, t).ConfigureAwait(false), kind.Name + ": writing the key after a read leaves the read envelope alone");
            }
        }

        /// <summary>
        /// Replace direction: changing an envelope after replacing a key with it never reaches the stored value, and
        /// writing the key afterwards never reaches the envelope (so it can be written again, as COPY would).
        /// </summary>
        /// <param name="e">Engine.</param>
        /// <param name="c">Context.</param>
        /// <param name="prefix">Key prefix of the calling case.</param>
        /// <param name="t">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ReplaceAsync(IDataTypeEngine e, DataTypeContext c, string prefix, CancellationToken t)
        {
            foreach (Kind kind in Kinds())
            {
                string a = prefix + kind.Name + ":a";
                string original = await SetUpAsync(e, c, kind, a, t).ConfigureAwait(false);

                if (kind.Mutate != null)
                {
                    string b = prefix + kind.Name + ":b";
                    ValueEnvelope given = await ReadEnvelopeAsync(e, c, a, kind, t).ConfigureAwait(false);
                    await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = b, Envelope = given }, t).ConfigureAwait(false);
                    Check.Equal(original, await ProbeAsync(e, c, kind, b, t).ConfigureAwait(false), kind.Name + ": a replace stores the envelope's value");
                    kind.Mutate(given);
                    Check.Equal(original, await ProbeAsync(e, c, kind, b, t).ConfigureAwait(false), kind.Name + ": changing the envelope after a replace leaves the stored value alone");
                }

                string d = prefix + kind.Name + ":d";
                string f = prefix + kind.Name + ":f";
                ValueEnvelope reused = await ReadEnvelopeAsync(e, c, a, kind, t).ConfigureAwait(false);
                await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = d, Envelope = reused }, t).ConfigureAwait(false);
                await RunAsync(e, c, kind.Write, d, t).ConfigureAwait(false);
                Check.True(original != await ProbeAsync(e, c, kind, d, t).ConfigureAwait(false), kind.Name + ": the write changes the replaced key");
                await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = f, Envelope = reused }, t).ConfigureAwait(false);
                Check.Equal(original, await ProbeAsync(e, c, kind, f, t).ConfigureAwait(false), kind.Name + ": writing a replaced key leaves the envelope alone, so it writes the same value again");
            }
        }

        #endregion

        #region Private-Methods

        private static List<Kind> Kinds()
        {
            List<Kind> kinds = new List<Kind>();

            kinds.Add(new Kind
            {
                Name = "hash",
                Setup = new[] { new[] { "HSET", "{k}", "a", "1", "b", "2" } },
                Probe = new[] { new[] { "HMGET", "{k}", "a", "b", "Z" }, new[] { "HLEN", "{k}" } },
                Write = new[] { "HSET", "{k}", "a", "changed" },
                Mutate = env =>
                {
                    HashEnvelope h = (HashEnvelope)env;
                    foreach (HashFieldEntry field in h.Fields)
                    {
                        Fill(field.Field);
                        Fill(field.Value);
                    }
                    h.Fields.Add(new HashFieldEntry(new byte[] { (byte)'n' }, new byte[] { (byte)'n' }));
                }
            });

            kinds.Add(new Kind
            {
                Name = "list",
                Setup = new[] { new[] { "RPUSH", "{k}", "x", "y" } },
                Probe = new[] { new[] { "LRANGE", "{k}", "0", "-1" } },
                Write = new[] { "LSET", "{k}", "0", "changed" },
                Mutate = env =>
                {
                    ListEnvelope l = (ListEnvelope)env;
                    foreach (byte[] element in l.Elements) Fill(element);
                    l.Elements.Add(new byte[] { (byte)'n' });
                }
            });

            kinds.Add(new Kind
            {
                Name = "set",
                Setup = new[] { new[] { "SADD", "{k}", "p", "q" } },
                Probe = new[] { new[] { "SMISMEMBER", "{k}", "p", "q", "Z", "n" }, new[] { "SCARD", "{k}" } },
                Write = new[] { "SADD", "{k}", "r" },
                Mutate = env =>
                {
                    SetEnvelope s = (SetEnvelope)env;
                    foreach (byte[] member in s.Members) Fill(member);
                    s.Members.Add(new byte[] { (byte)'n' });
                }
            });

            kinds.Add(new Kind
            {
                Name = "zset",
                Setup = new[] { new[] { "ZADD", "{k}", "1", "m", "2", "n" } },
                Probe = new[] { new[] { "ZRANGE", "{k}", "0", "-1", "WITHSCORES" } },
                Write = new[] { "ZADD", "{k}", "5", "m" },
                Mutate = env =>
                {
                    SortedSetEnvelope z = (SortedSetEnvelope)env;
                    foreach (SortedSetEntry entry in z.Entries) Fill(entry.Member);
                    z.Entries.Add(new SortedSetEntry(new byte[] { (byte)'o' }, 9));
                }
            });

            kinds.Add(new Kind
            {
                Name = "stream",
                Setup = new[]
                {
                    new[] { "XADD", "{k}", "1-1", "f", "v" },
                    new[] { "XGROUP", "CREATE", "{k}", "g", "0" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "{k}", ">" }
                },
                Probe = new[] { new[] { "XRANGE", "{k}", "-", "+" }, new[] { "XPENDING", "{k}", "g" }, new[] { "XLEN", "{k}" } },
                Write = new[] { "XADD", "{k}", "2-1", "f", "w" },
                Mutate = env =>
                {
                    StreamEnvelope x = (StreamEnvelope)env;
                    foreach (StreamEntry entry in x.Entries)
                    {
                        foreach (byte[] part in entry.Fields) Fill(part);
                    }
                    foreach (StreamGroupSnapshot group in x.Groups)
                    {
                        Fill(group.Name);
                        foreach (byte[] consumer in group.Consumers) Fill(consumer);
                        foreach (StreamPendingEntry pending in group.PendingEntries)
                        {
                            Fill(pending.Consumer);
                            pending.DeliveryCount = 99;
                        }
                    }
                    x.Entries.Clear();
                }
            });

            kinds.Add(new Kind
            {
                Name = "json",
                Setup = new[] { new[] { "JSON.SET", "{k}", "$", "{\"a\":1,\"b\":[1,2]}" } },
                Probe = new[] { new[] { "JSON.GET", "{k}" } },
                Write = new[] { "JSON.SET", "{k}", "$.a", "2" },
                Mutate = env =>
                {
                    JsonEnvelope j = (JsonEnvelope)env;
                    for (int i = 0; i < j.Document.Length; i++) if (j.Document[i] == (byte)'1') j.Document[i] = (byte)'7';
                }
            });

            kinds.Add(new Kind
            {
                Name = "series",
                Setup = new[] { new[] { "TS.CREATE", "{k}", "LABELS", "l", "v" }, new[] { "TS.ADD", "{k}", "1", "1" }, new[] { "TS.ADD", "{k}", "2", "2" } },
                Probe = new[] { new[] { "TS.RANGE", "{k}", "-", "+" } },
                Write = new[] { "TS.ADD", "{k}", "3", "3" },
                Mutate = env =>
                {
                    TimeSeriesEnvelope s = (TimeSeriesEnvelope)env;
                    s.Samples.Clear();
                    s.Samples.Add(new TimeSeriesSample(9, 9));
                    s.Meta.Labels.Clear();
                    s.Meta.RetentionMs = 1;
                }
            });

            kinds.Add(new Kind
            {
                Name = "vset",
                Setup = new[]
                {
                    new[] { "VADD", "{k}", "VALUES", "2", "1", "0", "a", "SETATTR", "{\"x\":1}" },
                    new[] { "VADD", "{k}", "VALUES", "2", "0", "1", "b" }
                },
                Probe = new[] { new[] { "VEMB", "{k}", "a" }, new[] { "VGETATTR", "{k}", "a" }, new[] { "VCARD", "{k}" }, new[] { "VISMEMBER", "{k}", "b" } },
                Write = new[] { "VSETATTR", "{k}", "a", "{\"x\":2}" },
                Mutate = env =>
                {
                    VectorSetEnvelope v = (VectorSetEnvelope)env;
                    foreach (VectorSetEntry entry in v.Entries)
                    {
                        Fill(entry.Element);
                        for (int i = 0; i < entry.Vector.Length; i++) entry.Vector[i] = 0.25f;
                        if (entry.Attributes != null) Fill(entry.Attributes);
                        if (entry.Quants != null) Fill(entry.Quants);
                    }
                }
            });

            // Sketches are opaque objects; the engine copies them both ways. The write-after checks catch a shared
            // sketch (the M19 finding: a replaced Bloom filter kept the caller's sketch, so a later BF.ADD changed it).
            kinds.Add(new Kind
            {
                Name = "bloom",
                Setup = new[] { new[] { "BF.ADD", "{k}", "a" } },
                Probe = new[] { new[] { "BF.MEXISTS", "{k}", "a", "b" }, new[] { "BF.CARD", "{k}" } },
                Write = new[] { "BF.ADD", "{k}", "b" }
            });

            kinds.Add(new Kind
            {
                Name = "cuckoo",
                Setup = new[] { new[] { "CF.ADD", "{k}", "a" } },
                Probe = new[] { new[] { "CF.COUNT", "{k}", "a" }, new[] { "CF.COUNT", "{k}", "b" } },
                Write = new[] { "CF.ADD", "{k}", "b" }
            });

            kinds.Add(new Kind
            {
                Name = "cms",
                Setup = new[] { new[] { "CMS.INITBYDIM", "{k}", "100", "5" }, new[] { "CMS.INCRBY", "{k}", "a", "1" } },
                Probe = new[] { new[] { "CMS.QUERY", "{k}", "a", "b" } },
                Write = new[] { "CMS.INCRBY", "{k}", "b", "3" }
            });

            kinds.Add(new Kind
            {
                Name = "topk",
                Setup = new[] { new[] { "TOPK.RESERVE", "{k}", "3" }, new[] { "TOPK.ADD", "{k}", "a" } },
                Probe = new[] { new[] { "TOPK.LIST", "{k}", "WITHCOUNT" } },
                Write = new[] { "TOPK.INCRBY", "{k}", "b", "5" }
            });

            kinds.Add(new Kind
            {
                Name = "tdigest",
                Setup = new[] { new[] { "TDIGEST.CREATE", "{k}" }, new[] { "TDIGEST.ADD", "{k}", "1", "2" } },
                Probe = new[] { new[] { "TDIGEST.MIN", "{k}" }, new[] { "TDIGEST.MAX", "{k}" } },
                Write = new[] { "TDIGEST.ADD", "{k}", "100" }
            });

            return kinds;
        }

        private static async Task<string> SetUpAsync(IDataTypeEngine e, DataTypeContext c, Kind kind, string key, CancellationToken t)
        {
            foreach (string[] command in kind.Setup)
            {
                string reply = await RunAsync(e, c, command, key, t).ConfigureAwait(false);
                Check.False(reply.StartsWith("-", StringComparison.Ordinal), kind.Name + " setup " + command[0] + ": " + reply);
            }
            return await ProbeAsync(e, c, kind, key, t).ConfigureAwait(false);
        }

        private static async Task<ValueEnvelope> ReadEnvelopeAsync(IDataTypeEngine e, DataTypeContext c, string key, Kind kind, CancellationToken t)
        {
            ValueReadResult read = await e.ValueReadAsync(c, new ValueReadRequest { Key = key }, t).ConfigureAwait(false);
            Check.NotNull(read.Envelope, kind.Name + " reads as an envelope");
            return read.Envelope!;
        }

        private static async Task<string> ProbeAsync(IDataTypeEngine e, DataTypeContext c, Kind kind, string key, CancellationToken t)
        {
            List<string> replies = new List<string>();
            foreach (string[] command in kind.Probe) replies.Add(await RunAsync(e, c, command, key, t).ConfigureAwait(false));
            return String.Join("|", replies);
        }

        private static Task<string> RunAsync(IDataTypeEngine e, DataTypeContext c, string[] command, string key, CancellationToken t)
        {
            string[] args = new string[command.Length];
            for (int i = 0; i < args.Length; i++) args[i] = command[i] == "{k}" ? key : command[i];
            return EngineScript.ExecuteAsync(e, c, args, t);
        }

        private static void Fill(byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)'Z';
        }

        #endregion
    }
}
