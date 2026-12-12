namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using Touchstone.Core;

    /// <summary>
    /// T-ENG cases for <see cref="IValueEngine"/>. These operations have no Redis command, so they are called
    /// directly on the engine with typed checks; commands set values up and read them back.
    /// </summary>
    internal static class ValueEngineCases
    {
        #region Public-Members

        /// <summary>Why the value cases are engine-only.</summary>
        internal const string Reason = "IValueEngine has no Redis command; the operation is called directly with typed checks";

        /// <summary>2100-01-01T00:00:00Z, the far expiry the scripts use (4102444800).</summary>
        internal static readonly DateTime Far = new DateTime(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        #endregion

        #region Public-Methods

        internal static void Add(List<EngineCase> cases)
        {
            EngineCase read = new EngineCase("T-ENG-136", "ValueReadAsync", "envelopes are ordered and paged with the total count, strings and missing keys have none, expiries are reported, and a read envelope is the caller's own copy for every type, as are the byte arrays of typed calls by a caller that does not share buffers", Reason);
            read.TypedBody = ReadAsync;
            cases.Add(read);

            EngineCase readVersion = new EngineCase("T-ENG-136a", "ValueReadVersionAsync", "reads a version by its version ID (null when unversioned) as its envelope, and nothing for an unknown version ID or a missing key", Reason);
            readVersion.TypedBody = ReadVersionAsync;
            cases.Add(readVersion);

            EngineCase restoreVersion = new EngineCase("T-ENG-136b", "ValueRestoreVersionAsync", "finds a structured version by its version ID and restores it when it still exists, and finds nothing for an unknown version ID", Reason);
            restoreVersion.TypedBody = RestoreVersionAsync;
            cases.Add(restoreVersion);

            EngineCase replace = new EngineCase("T-ENG-137", "ValueReplaceAsync", "replaces a value of any type with an envelope's value and expiry, honours NoOverwrite, deletes for an empty envelope, and keeps nothing the caller passed in", Reason);
            replace.TypedBody = ReplaceAsync;
            cases.Add(replace);

            EngineCase version = new EngineCase("T-ENG-138", "ValueVersionAsync", "the version changes on every write and not on reads, and a deleted or recreated key never looks unchanged to a watch", Reason);
            version.TypedBody = VersionAsync;
            cases.Add(version);
        }

        #endregion

        #region Private-Methods

        private static async Task TypedIsolationAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string p = "teng:136t:";
            Check.False(c.SharesBuffers, "an engine caller does not share buffers by default");

            // In: the caller changes the arrays it passed after each write.
            byte[] value = Bytes("value");
            await e.StringSetAsync(c, new StringSetRequest { Key = p + "s", Value = value }, t).ConfigureAwait(false);
            value[0] = (byte)'X';
            byte[] field = Bytes("field");
            byte[] fieldValue = Bytes("fv");
            await e.HashSetAsync(c, new HashSetRequest { Key = p + "h", Fields = new List<HashFieldEntry> { new HashFieldEntry(field, fieldValue) } }, t).ConfigureAwait(false);
            field[0] = (byte)'X';
            fieldValue[0] = (byte)'X';
            byte[] member = Bytes("member");
            await e.SetAddAsync(c, new SetMembersRequest { Key = p + "set", Members = new List<byte[]> { member } }, t).ConfigureAwait(false);
            member[0] = (byte)'X';
            byte[] element = Bytes("element");
            await e.ListPushAsync(c, new ListPushRequest { Key = p + "l", Elements = new List<byte[]> { element } }, t).ConfigureAwait(false);
            element[0] = (byte)'X';

            await ProbeTypedAsync(e, c, p, t).ConfigureAwait(false);

            // Out: the caller changes the arrays it got back.
            StringValueResult got = await e.StringGetAsync(c, new KeyRequest { Key = p + "s" }, t).ConfigureAwait(false);
            got.Value![0] = (byte)'Y';
            HashValuesResult hv = await e.HashGetAsync(c, new HashFieldsRequest { Key = p + "h", Fields = new List<byte[]> { Bytes("field") } }, t).ConfigureAwait(false);
            hv.Values[0]![0] = (byte)'Y';
            SetMembersResult members = await e.SetMembersAsync(c, new KeyRequest { Key = p + "set" }, t).ConfigureAwait(false);
            members.Members[0][0] = (byte)'Y';
            ListElementsResult range = await e.ListRangeAsync(c, new ListRangeRequest { Key = p + "l", Start = 0, Stop = -1 }, t).ConfigureAwait(false);
            range.Elements[0][0] = (byte)'Y';

            await ProbeTypedAsync(e, c, p, t).ConfigureAwait(false);

            // The RESP handler's shared buffers: same answers, no copies needed.
            DataTypeContext shared = c.Clone();
            shared.SharesBuffers = true;
            Check.True(c.Clone().SharesBuffers == false && shared.Clone().SharesBuffers, "Clone keeps SharesBuffers");
            await e.SetAddAsync(shared, new SetMembersRequest { Key = p + "set", Members = new List<byte[]> { Bytes("second") } }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, shared, ":2\r\n", t, "SCARD", p + "set").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "DEL", p + "s").ConfigureAwait(false);
        }

        private static async Task ProbeTypedAsync(IDataTypeEngine e, DataTypeContext c, string p, CancellationToken t)
        {
            await EngineScript.ExpectAsync(e, c, "$5\r\nvalue\r\n", t, "GET", p + "s").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "%1\r\n$5\r\nfield\r\n$2\r\nfv\r\n", t, "HGETALL", p + "h").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "SISMEMBER", p + "set", "member").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "*1\r\n$7\r\nelement\r\n", t, "LRANGE", p + "l", "0", "-1").ConfigureAwait(false);
        }

        private static async Task ReadAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            await TypedIsolationAsync(e, c, t).ConfigureAwait(false);
            string p = "teng:136:";
            await EngineScript.ExpectAsync(e, c, ":3\r\n", t, "RPUSH", p + "l", "a", "b", "c").ConfigureAwait(false);
            ValueReadResult list = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "l" }, t).ConfigureAwait(false);
            Check.True(list.Exists, "list exists");
            Check.Equal(ValueTypeEnum.List, list.ValueType, "list type");
            Check.True(list.ExpiresUtc == null, "list has no expiry");
            ListEnvelope? le = list.Envelope as ListEnvelope;
            Check.NotNull(le, "list envelope");
            Check.Equal("a,b,c", Join(le!.Elements), "list elements in position order");
            Check.Equal(3L, le.Count, "list count");
            Check.False(le.Truncated, "list not truncated");

            ValueReadResult page = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "l", Offset = 1, Count = 1 }, t).ConfigureAwait(false);
            ListEnvelope pe = (ListEnvelope)page.Envelope!;
            Check.Equal("b", Join(pe.Elements), "page of one after one");
            Check.Equal(3L, pe.Count, "page keeps the total count");
            Check.False(pe.Truncated, "a requested count is not truncation");

            ValueReadResult limited = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "l", MaxRenderMembers = 2 }, t).ConfigureAwait(false);
            ListEnvelope lim = (ListEnvelope)limited.Envelope!;
            Check.Equal("a,b", Join(lim.Elements), "render limit cuts the page");
            Check.True(lim.Truncated, "render limit sets Truncated");

            await EngineScript.ExpectAsync(e, c, ":2\r\n", t, "HSET", p + "h", "b", "2", "a", "1").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "*1\r\n:1\r\n", t, "HEXPIREAT", p + "h", "4102444800", "FIELDS", "1", "a").ConfigureAwait(false);
            HashEnvelope he = (HashEnvelope)(await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "h" }, t).ConfigureAwait(false)).Envelope!;
            Check.Equal(2, he.Fields.Count, "hash fields");
            Check.Equal("a", Text(he.Fields[0].Field), "hash fields ordered by bytes");
            Check.Equal("1", Text(he.Fields[0].Value), "hash value");
            Check.Equal((DateTime?)Far, he.Fields[0].ExpiresUtc, "field expiry");
            Check.True(he.Fields[1].ExpiresUtc == null, "field without expiry");

            await EngineScript.ExpectAsync(e, c, ":3\r\n", t, "SADD", p + "s", "c", "a", "b").ConfigureAwait(false);
            SetEnvelope se = (SetEnvelope)(await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "s" }, t).ConfigureAwait(false)).Envelope!;
            Check.Equal("a,b,c", Join(se.Members), "set members ordered by bytes");

            await EngineScript.ExpectAsync(e, c, ":3\r\n", t, "ZADD", p + "z", "2", "b", "1", "c", "1", "a").ConfigureAwait(false);
            SortedSetEnvelope ze = (SortedSetEnvelope)(await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "z" }, t).ConfigureAwait(false)).Envelope!;
            Check.Equal(3, ze.Entries.Count, "sorted set entries");
            Check.Equal("a", Text(ze.Entries[0].Member), "score then member order (first)");
            Check.Equal("c", Text(ze.Entries[1].Member), "score then member order (second)");
            Check.Equal(2.0, ze.Entries[2].Score, "score");

            await EngineScript.ExpectAsync(e, c, "$3\r\n1-1\r\n", t, "XADD", p + "x", "1-1", "f", "v").ConfigureAwait(false);
            ValueReadResult stream = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "x" }, t).ConfigureAwait(false);
            Check.Equal(ValueTypeEnum.Stream, stream.ValueType, "stream type");
            StreamEnvelope? xe = stream.Envelope as StreamEnvelope;
            Check.NotNull(xe, "stream envelope");
            Check.Equal(1L, xe!.PresentCount(), "stream entries");

            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", p + "str", "hello", "EXAT", "4102444800").ConfigureAwait(false);
            ValueReadResult str = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "str" }, t).ConfigureAwait(false);
            Check.True(str.Exists, "string exists");
            Check.Equal(ValueTypeEnum.String, str.ValueType, "string type");
            Check.True(str.Envelope == null, "strings are not enveloped");
            Check.Equal((DateTime?)Far, str.ExpiresUtc, "key expiry");

            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "PFADD", p + "hll", "a").ConfigureAwait(false);
            Check.Equal(ValueTypeEnum.String, (await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "hll" }, t).ConfigureAwait(false)).ValueType, "a HyperLogLog is a string");

            ValueReadResult missing = await e.ValueReadAsync(c, new ValueReadRequest { Key = p + "missing" }, t).ConfigureAwait(false);
            Check.False(missing.Exists, "missing key");
            Check.True(missing.Envelope == null, "missing key has no envelope");

            // Every enveloped type: a read envelope is the caller's own copy.
            await ValueIsolationChecks.ReadAsync(e, c, p + "iso:", t).ConfigureAwait(false);
        }

        private static async Task ReplaceAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string p = "teng:137:";
            string k = p + "k";
            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", k, "old").ConfigureAwait(false);
            HashEnvelope hash = new HashEnvelope();
            hash.Fields.Add(new HashFieldEntry(Bytes("a"), Bytes("1")));
            hash.Fields.Add(new HashFieldEntry(Bytes("b"), Bytes("2"), Far));
            ValueReplaceResult r1 = await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = k, Envelope = hash, ExpiresUtc = Far }, t).ConfigureAwait(false);
            Check.False(r1.Deleted, "hash written");
            Check.Equal(2L, r1.MemberCount, "member count");
            await EngineScript.ExpectAsync(e, c, "+hash\r\n", t, "TYPE", k).ConfigureAwait(false);
            await EngineScript.ExpectUnorderedAsync(e, c, "%2\r\n$1\r\na\r\n$1\r\n1\r\n$1\r\nb\r\n$1\r\n2\r\n", t, "HGETALL", k).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":4102444800\r\n", t, "EXPIRETIME", k).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "*2\r\n:-1\r\n:4102444800\r\n", t, "HEXPIRETIME", k, "FIELDS", "2", "a", "b").ConfigureAwait(false);

            ListEnvelope list = new ListEnvelope();
            list.Elements.Add(Bytes("x"));
            list.Elements.Add(Bytes("y"));
            await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = k, Envelope = list }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "*2\r\n$1\r\nx\r\n$1\r\ny\r\n", t, "LRANGE", k, "0", "-1").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":-1\r\n", t, "EXPIRETIME", k).ConfigureAwait(false);

            SortedSetEnvelope zset = new SortedSetEnvelope();
            zset.Entries.Add(new SortedSetEntry(Bytes("m"), 1.5));
            await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = k, Envelope = zset }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ",1.5\r\n", t, "ZSCORE", k, "m").ConfigureAwait(false);

            SetEnvelope set = new SetEnvelope();
            set.Members.Add(Bytes("q"));
            bool refused = false;
            try
            {
                await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = k, Envelope = set, NoOverwrite = true }, t).ConfigureAwait(false);
            }
            catch (ObjectAlreadyExistsException)
            {
                refused = true;
            }
            Check.True(refused, "NoOverwrite refuses an existing key with ObjectAlreadyExistsException");
            await EngineScript.ExpectAsync(e, c, "+zset\r\n", t, "TYPE", k).ConfigureAwait(false);
            await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = p + "n", Envelope = set, NoOverwrite = true }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "~1\r\n$1\r\nq\r\n", t, "SMEMBERS", p + "n").ConfigureAwait(false);

            ValueReplaceResult gone = await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = k, Envelope = new ListEnvelope() }, t).ConfigureAwait(false);
            Check.True(gone.Deleted, "an envelope with no members deletes the key");
            await EngineScript.ExpectAsync(e, c, ":0\r\n", t, "EXISTS", k).ConfigureAwait(false);

            // Every enveloped type: the engine keeps nothing the caller passed in.
            await ValueIsolationChecks.ReplaceAsync(e, c, p + "iso:", t).ConfigureAwait(false);
        }

        private static async Task ReadVersionAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string h = "teng:136a:h";
            ValueReplaceResult written = await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = h, Envelope = TwoFields() }, t).ConfigureAwait(false);
            Check.True(!String.IsNullOrEmpty(written.VersionId), "the write names its version ID (null when unversioned)");

            ValueReadResult byId = await e.ValueReadVersionAsync(c, new ValueVersionReadRequest { Key = h, VersionId = written.VersionId! }, t).ConfigureAwait(false);
            Check.True(byId.Exists, "the version is found");
            Check.Equal(ValueTypeEnum.Hash, byId.ValueType, "hash");
            Check.Equal(2L, byId.Envelope?.PresentCount() ?? -1, "both fields");

            ValueReadResult unknown = await e.ValueReadVersionAsync(c, new ValueVersionReadRequest { Key = h, VersionId = VersionIdGenerator.Generate() }, t).ConfigureAwait(false);
            Check.False(unknown.Exists, "an unknown version ID is not found");
            Check.False(unknown.IsDeleteMarker, "and is not a marker");
            ValueReadResult missing = await e.ValueReadVersionAsync(c, new ValueVersionReadRequest { Key = "teng:136a:missing", VersionId = written.VersionId! }, t).ConfigureAwait(false);
            Check.False(missing.Exists, "a missing key has no versions");
        }

        private static async Task RestoreVersionAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string h = "teng:136b:h";
            ValueReplaceResult written = await e.ValueReplaceAsync(c, new ValueReplaceRequest { Key = h, Envelope = TwoFields() }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "HDEL", h, "a").ConfigureAwait(false);

            ValueRestoreVersionResult restored = await e.ValueRestoreVersionAsync(c, new ValueRestoreVersionRequest { Key = h, VersionId = written.VersionId! }, t).ConfigureAwait(false);
            Check.True(restored.Found, "the version is found");
            Check.Equal(ValueTypeEnum.Hash, restored.ValueType, "hash");
            Check.True(restored.Restored, "and restored");
            // Versioned, the ID names the value before HDEL; unversioned, the null version is the current value.
            string expected = VersionIdGenerator.IsNullVersion(written.VersionId) ? "_\r\n" : "$1\r\n1\r\n";
            await EngineScript.ExpectAsync(e, c, expected, t, "HGET", h, "a").ConfigureAwait(false);

            ValueRestoreVersionResult unknown = await e.ValueRestoreVersionAsync(c, new ValueRestoreVersionRequest { Key = h, VersionId = VersionIdGenerator.Generate() }, t).ConfigureAwait(false);
            Check.False(unknown.Found, "an unknown version ID is not found");
        }

        private static HashEnvelope TwoFields()
        {
            HashEnvelope envelope = new HashEnvelope();
            envelope.Fields.Add(new HashFieldEntry(Encoding.UTF8.GetBytes("a"), Encoding.UTF8.GetBytes("1")));
            envelope.Fields.Add(new HashFieldEntry(Encoding.UTF8.GetBytes("b"), Encoding.UTF8.GetBytes("2")));
            return envelope;
        }

        private static async Task VersionAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string p = "teng:138:";
            string k = p + "k";
            KeyVersionResult none = await Version(e, c, k, t).ConfigureAwait(false);
            Check.False(none.Exists, "missing key");

            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", k, "a").ConfigureAwait(false);
            KeyVersionResult v1 = await Version(e, c, k, t).ConfigureAwait(false);
            Check.True(v1.Exists, "exists after SET");
            Check.Equal(ValueTypeEnum.String, v1.ValueType, "string type");
            await EngineScript.ExpectAsync(e, c, "$1\r\na\r\n", t, "GET", k).ConfigureAwait(false);
            KeyVersionResult afterRead = await Version(e, c, k, t).ConfigureAwait(false);
            Check.Equal(v1.Version, afterRead.Version, "a read does not change the version");
            Check.True(new DataTypeWatch(c.Container, k, v1).IsUnchanged(afterRead), "a watch survives a read");

            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", k, "b").ConfigureAwait(false);
            KeyVersionResult v2 = await Version(e, c, k, t).ConfigureAwait(false);
            Check.True(v2.Version > v1.Version, "a write increases the version");
            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "EXPIREAT", k, "4102444800").ConfigureAwait(false);
            KeyVersionResult v3 = await Version(e, c, k, t).ConfigureAwait(false);
            Check.True(v3.Version > v2.Version, "an expiry change increases the version (Redis WATCH sees EXPIRE)");

            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "DEL", k).ConfigureAwait(false);
            Check.False((await Version(e, c, k, t).ConfigureAwait(false)).Exists, "missing after DEL");
            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", k, "b").ConfigureAwait(false);
            KeyVersionResult recreated = await Version(e, c, k, t).ConfigureAwait(false);
            Check.False(new DataTypeWatch(c.Container, k, v3).IsUnchanged(recreated), "a deleted and recreated key does not look unchanged");

            await EngineScript.ExpectAsync(e, c, ":1\r\n", t, "RPUSH", p + "l", "x").ConfigureAwait(false);
            KeyVersionResult l1 = await Version(e, c, p + "l", t).ConfigureAwait(false);
            Check.Equal(ValueTypeEnum.List, l1.ValueType, "list type");
            await EngineScript.ExpectAsync(e, c, ":2\r\n", t, "RPUSH", p + "l", "y").ConfigureAwait(false);
            Check.True((await Version(e, c, p + "l", t).ConfigureAwait(false)).Version > l1.Version, "a member write increases the version");

            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", p + "e", "v", "PXAT", "1").ConfigureAwait(false);
            Check.False((await Version(e, c, p + "e", t).ConfigureAwait(false)).Exists, "an expired key reads as missing");
        }

        private static Task<KeyVersionResult> Version(IDataTypeEngine e, DataTypeContext c, string key, CancellationToken t)
        {
            return e.ValueVersionAsync(c, new KeyRequest { Key = key }, t);
        }

        private static byte[] Bytes(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static string Text(byte[] b)
        {
            return Encoding.UTF8.GetString(b);
        }

        private static string Join(List<byte[]> items)
        {
            List<string> parts = new List<string>();
            foreach (byte[] b in items) parts.Add(Text(b));
            return String.Join(",", parts);
        }

        #endregion
    }
}
