namespace PepperX.Core.DataTypes.Streams
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the stream commands from their typed results, for RESP2 and RESP3. The
    /// only place these replies are formatted, so both engines reply identically. Maps (the <c>XINFO</c> replies
    /// and the RESP3 <c>XREAD</c> reply) are flattened to arrays by the RESP2 writer.
    /// </summary>
    public static class StreamReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>XADD</c>: the new id as a bulk string, or null when <c>NOMKSTREAM</c> found no stream.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(StreamAddRequest request, StreamAddResult result, ReplyProtocolEnum protocol)
        {
            return result.Id.HasValue ? Id(result.Id.Value) : CommandReply.Nil;
        }

        /// <summary>
        /// An integer count (<c>XLEN</c>, <c>XDEL</c>, <c>XTRIM</c>, <c>XACK</c>, <c>XNACK</c>, <c>XGROUP DESTROY</c>,
        /// <c>XGROUP CREATECONSUMER</c>, <c>XGROUP DELCONSUMER</c>).
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count<TRequest>(TRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>OK</c> (<c>XSETID</c>, <c>XGROUP CREATE</c>, <c>XGROUP SETID</c>).
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Ok<TRequest>(TRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>XRANGE</c>, <c>XREVRANGE</c>: an array of <c>[id, [field, value, ...]]</c>; a null array for
        /// <c>COUNT 0</c> (or a negative count) on an existing stream.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Range(StreamRangeRequest request, StreamEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (request.Count.HasValue && request.Count.Value == 0 && result.KeyExists) return CommandReply.NilArray;
            return Entries(result.Entries);
        }

        /// <summary>
        /// <c>XDELEX</c>, <c>XACKDEL</c>: an array of per-id integer codes.
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Codes<TRequest>(TRequest request, StreamCodesResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Codes.Count);
            foreach (long code in result.Codes) items.Add(CommandReply.Int(code));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>XREAD</c>: a null array when no stream had entries; otherwise per stream its entries, as an array of
        /// <c>[key, entries]</c> in RESP2 and a map from key to entries in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Read(StreamReadRequest request, StreamReadResult result, ReplyProtocolEnum protocol)
        {
            return ReadReply(result, protocol);
        }

        /// <summary>
        /// <c>XREADGROUP</c>: as <see cref="Read"/>. A history read lists every requested stream (possibly empty); an
        /// entry deleted since delivery is <c>[id, null array]</c>; with <c>CLAIM</c>, entries read with <c>&gt;</c>
        /// also carry their idle time and delivery count.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ReadGroup(StreamReadGroupRequest request, StreamReadResult result, ReplyProtocolEnum protocol)
        {
            return ReadReply(result, protocol);
        }

        /// <summary>
        /// <c>XPENDING key group</c>: <c>[count, min-id, max-id, [[consumer, count-as-bulk], ...]]</c>, or
        /// <c>[0, null, null, null array]</c> when nothing is pending.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply PendingSummary(StreamGroupRequest request, StreamPendingSummaryResult result, ReplyProtocolEnum protocol)
        {
            if (result.Count == 0 || !result.MinId.HasValue || !result.MaxId.HasValue)
            {
                return CommandReply.Arr(CommandReply.Zero, CommandReply.Nil, CommandReply.Nil, CommandReply.NilArray);
            }
            List<CommandReply> consumers = new List<CommandReply>(result.Consumers.Count);
            foreach (StreamPendingConsumer c in result.Consumers)
            {
                consumers.Add(CommandReply.Arr(CommandReply.Bulk(c.Consumer), CommandReply.Bulk(c.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            }
            return CommandReply.Arr(CommandReply.Int(result.Count), Id(result.MinId.Value), Id(result.MaxId.Value), CommandReply.Arr(consumers));
        }

        /// <summary>
        /// <c>XPENDING key group [IDLE n] start end count [consumer]</c>: an array of
        /// <c>[id, consumer, idle-ms, delivery-count]</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply PendingRange(StreamPendingRangeRequest request, StreamPendingRangeResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Entries.Count);
            foreach (StreamPendingItem p in result.Entries)
            {
                items.Add(CommandReply.Arr(Id(p.Id), CommandReply.Bulk(p.Consumer), CommandReply.Int(p.IdleMs), CommandReply.Int(p.DeliveryCount)));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>XCLAIM</c>: the claimed entries, or their ids with <c>JUSTID</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Claim(StreamClaimRequest request, StreamClaimResult result, ReplyProtocolEnum protocol)
        {
            return request.JustId ? Ids(result.Ids) : Entries(result.Entries);
        }

        /// <summary>
        /// <c>XAUTOCLAIM</c>: <c>[next-start, entries-or-ids, deleted-ids]</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply AutoClaim(StreamAutoClaimRequest request, StreamAutoClaimResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Arr(Id(result.NextStart), request.JustId ? Ids(result.Ids) : Entries(result.Entries), Ids(result.DeletedIds));
        }

        /// <summary>
        /// <c>XINFO STREAM [FULL]</c>: a map of the stream's fields (a flat array in RESP2).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Info(StreamInfoRequest request, StreamInfoResult result, ReplyProtocolEnum protocol)
        {
            List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>();
            Add(map, "length", CommandReply.Int(result.Length));
            Add(map, "radix-tree-keys", CommandReply.Int(result.RadixTreeKeys));
            Add(map, "radix-tree-nodes", CommandReply.Int(result.RadixTreeNodes));
            Add(map, "last-generated-id", Id(result.LastGeneratedId));
            Add(map, "max-deleted-entry-id", Id(result.MaxDeletedEntryId));
            Add(map, "entries-added", CommandReply.Int(result.EntriesAdded));
            Add(map, "recorded-first-entry-id", Id(result.RecordedFirstEntryId));
            Add(map, "idmp-duration", CommandReply.Int(result.IdmpDuration));
            Add(map, "idmp-maxsize", CommandReply.Int(result.IdmpMaxSize));
            Add(map, "pids-tracked", CommandReply.Int(result.PidsTracked));
            Add(map, "iids-tracked", CommandReply.Int(result.IidsTracked));
            Add(map, "iids-added", CommandReply.Int(result.IidsAdded));
            Add(map, "iids-duplicates", CommandReply.Int(result.IidsDuplicates));
            if (!request.Full)
            {
                Add(map, "groups", CommandReply.Int(result.GroupCount));
                Add(map, "first-entry", result.FirstEntry != null ? Entry(result.FirstEntry) : CommandReply.Nil);
                Add(map, "last-entry", result.LastEntry != null ? Entry(result.LastEntry) : CommandReply.Nil);
                return CommandReply.MapOf(map);
            }
            Add(map, "entries", Entries(result.Entries));
            List<CommandReply> groups = new List<CommandReply>(result.Groups.Count);
            foreach (StreamGroupFullInfo g in result.Groups)
            {
                List<KeyValuePair<CommandReply, CommandReply>> gm = new List<KeyValuePair<CommandReply, CommandReply>>();
                Add(gm, "name", CommandReply.Bulk(g.Name));
                Add(gm, "last-delivered-id", Id(g.LastDeliveredId));
                Add(gm, "entries-read", g.EntriesRead.HasValue ? CommandReply.Int(g.EntriesRead.Value) : CommandReply.Nil);
                Add(gm, "lag", g.Lag.HasValue ? CommandReply.Int(g.Lag.Value) : CommandReply.Nil);
                Add(gm, "pel-count", CommandReply.Int(g.PelCount));
                Add(gm, "nacked-count", CommandReply.Int(g.NackedCount));
                List<CommandReply> pending = new List<CommandReply>(g.Pending.Count);
                foreach (StreamPendingEntry p in g.Pending)
                {
                    pending.Add(CommandReply.Arr(Id(p.Id), CommandReply.Bulk(p.Consumer), CommandReply.Int(p.DeliveredUnixMs), CommandReply.Int(p.DeliveryCount)));
                }
                Add(gm, "pending", CommandReply.Arr(pending));
                List<CommandReply> consumers = new List<CommandReply>(g.Consumers.Count);
                foreach (StreamConsumerFullInfo c in g.Consumers)
                {
                    List<KeyValuePair<CommandReply, CommandReply>> cm = new List<KeyValuePair<CommandReply, CommandReply>>();
                    Add(cm, "name", CommandReply.Bulk(c.Name));
                    Add(cm, "seen-time", CommandReply.Int(c.SeenTimeUnixMs));
                    Add(cm, "active-time", CommandReply.Int(c.ActiveTimeUnixMs));
                    Add(cm, "pel-count", CommandReply.Int(c.PelCount));
                    List<CommandReply> cp = new List<CommandReply>(c.Pending.Count);
                    foreach (StreamPendingEntry p in c.Pending)
                    {
                        cp.Add(CommandReply.Arr(Id(p.Id), CommandReply.Int(p.DeliveredUnixMs), CommandReply.Int(p.DeliveryCount)));
                    }
                    Add(cm, "pending", CommandReply.Arr(cp));
                    consumers.Add(CommandReply.MapOf(cm));
                }
                Add(gm, "consumers", CommandReply.Arr(consumers));
                groups.Add(CommandReply.MapOf(gm));
            }
            Add(map, "groups", CommandReply.Arr(groups));
            return CommandReply.MapOf(map);
        }

        /// <summary>
        /// <c>XINFO GROUPS</c>: an array of per-group maps.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply GroupInfo(KeyRequest request, StreamGroupInfoResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Groups.Count);
            foreach (StreamGroupInfo g in result.Groups)
            {
                List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>();
                Add(map, "name", CommandReply.Bulk(g.Name));
                Add(map, "consumers", CommandReply.Int(g.Consumers));
                Add(map, "pending", CommandReply.Int(g.Pending));
                Add(map, "last-delivered-id", Id(g.LastDeliveredId));
                Add(map, "entries-read", g.EntriesRead.HasValue ? CommandReply.Int(g.EntriesRead.Value) : CommandReply.Nil);
                Add(map, "lag", g.Lag.HasValue ? CommandReply.Int(g.Lag.Value) : CommandReply.Nil);
                items.Add(CommandReply.MapOf(map));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>XINFO CONSUMERS</c>: an array of per-consumer maps.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ConsumerInfo(StreamGroupRequest request, StreamConsumerInfoResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Consumers.Count);
            foreach (StreamConsumerInfo c in result.Consumers)
            {
                List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>();
                Add(map, "name", CommandReply.Bulk(c.Name));
                Add(map, "pending", CommandReply.Int(c.Pending));
                Add(map, "idle", CommandReply.Int(c.IdleMs));
                Add(map, "inactive", CommandReply.Int(c.InactiveMs));
                items.Add(CommandReply.MapOf(map));
            }
            return CommandReply.Arr(items);
        }

        #endregion

        #region Private-Methods

        private static CommandReply Id(StreamId id)
        {
            return CommandReply.Bulk(id.ToString());
        }

        private static CommandReply Ids(IReadOnlyList<StreamId> ids)
        {
            List<CommandReply> items = new List<CommandReply>(ids.Count);
            foreach (StreamId id in ids) items.Add(Id(id));
            return CommandReply.Arr(items);
        }

        private static CommandReply Fields(IReadOnlyList<byte[]> fields)
        {
            List<CommandReply> items = new List<CommandReply>(fields.Count);
            foreach (byte[] f in fields) items.Add(CommandReply.Bulk(f));
            return CommandReply.Arr(items);
        }

        private static CommandReply Entry(StreamEntry entry)
        {
            return CommandReply.Arr(Id(entry.Id), Fields(entry.Fields));
        }

        private static CommandReply Entries(IReadOnlyList<StreamEntry> entries)
        {
            List<CommandReply> items = new List<CommandReply>(entries.Count);
            foreach (StreamEntry e in entries) items.Add(Entry(e));
            return CommandReply.Arr(items);
        }

        private static CommandReply Item(StreamReadItem item)
        {
            CommandReply fields = item.Fields != null ? Fields(item.Fields) : CommandReply.NilArray;
            if (item.HasClaimInfo) return CommandReply.Arr(Id(item.Id), fields, CommandReply.Int(item.IdleMs), CommandReply.Int(item.DeliveryCount));
            return CommandReply.Arr(Id(item.Id), fields);
        }

        private static CommandReply ReadReply(StreamReadResult result, ReplyProtocolEnum protocol)
        {
            if (result.Streams.Count == 0) return CommandReply.NilArray;
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>(result.Streams.Count);
                foreach (StreamReadStream s in result.Streams) map.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(s.Key), Items(s)));
                return CommandReply.MapOf(map);
            }
            List<CommandReply> arr = new List<CommandReply>(result.Streams.Count);
            foreach (StreamReadStream s in result.Streams) arr.Add(CommandReply.Arr(CommandReply.Bulk(s.Key), Items(s)));
            return CommandReply.Arr(arr);
        }

        private static CommandReply Items(StreamReadStream stream)
        {
            List<CommandReply> items = new List<CommandReply>(stream.Items.Count);
            foreach (StreamReadItem i in stream.Items) items.Add(Item(i));
            return CommandReply.Arr(items);
        }

        private static void Add(List<KeyValuePair<CommandReply, CommandReply>> map, string name, CommandReply value)
        {
            map.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(name), value));
        }

        #endregion
    }
}
