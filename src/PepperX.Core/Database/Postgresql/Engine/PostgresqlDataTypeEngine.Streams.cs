namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Stream entry operations of the Durable engine: <c>XADD</c>, <c>XTRIM</c>, <c>XLEN</c>, <c>XRANGE</c>,
    /// <c>XDEL</c>, <c>XDELEX</c>, <c>XSETID</c>, and <c>XREAD</c>. Ids are generated under the key's lock from the
    /// <c>stream_meta</c> row and the command clock, so they increase strictly across nodes. A stream is never
    /// deleted for being empty.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-StreamEntries

        private const string _XAddZeroId = "ERR The ID specified in XADD must be greater than 0-0";
        private const string _XAddTooSmall = "ERR The ID specified in XADD is equal or smaller than the target stream top item";
        private const string _XAddExhausted = "ERR The stream has exhausted the last possible ID, unable to add more items";
        private const string _XSetIdTooSmall = "ERR The ID specified in XSETID is smaller than the target stream top item";
        private const string _XSetIdEntriesAdded = "ERR The entries_added specified in XSETID is smaller than the target stream length";
        private const string _XSetIdBelowMaxDeleted = "ERR The ID specified in XSETID is smaller than the provided max_deleted_entry_id";
        private const string _XSetIdBelowCurrentMaxDeleted = "ERR The ID specified in XSETID is smaller than current max_deleted_entry_id";

        #endregion

        #region Public-Methods-Streams

        /// <inheritdoc/>
        public Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.IdMode == StreamIdModeEnum.Explicit && request.Id == StreamId.Min) throw new CommandException(_XAddZeroId);
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null)
                {
                    if (request.NoMakeStream) return new StreamAddResult();
                    extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Stream, null, true, token).ConfigureAwait(false);
                }

                StreamMeta meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                if (meta.LastId == StreamId.Max) throw new CommandException(_XAddExhausted);
                StreamId id = NextStreamId(meta.LastId, request, s.NowMs);

                await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                long bytes = await Pg.Streams.AddEntryAsync(s.Connection, s.Transaction, extent.Id, new StreamEntry(id, request.Fields.ToArray()), token).ConfigureAwait(false);
                meta.LastId = id;
                meta.EntriesAdded++;
                await WriteStreamMetaAsync(s, extent, meta, token).ConfigureAwait(false);
                s.Changed(context.Container, extent, 1, bytes, "xadd");
                if (request.Trim != null) await TrimStreamAsync(s, context.Container, extent, request.Trim, request.Policy, "xadd", token).ConfigureAwait(false);
                return new StreamAddResult { Id = id };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                long removed = await TrimStreamAsync(s, context.Container, extent, request.Trim, request.Policy, "xtrim", token).ConfigureAwait(false);
                return new CountResult { Count = removed };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                return new CountResult { Count = extent == null ? 0 : s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                StreamEntriesResult result = new StreamEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.KeyExists = true;
                if (request.Count.HasValue && request.Count.Value <= 0) return result;
                if (request.Start > request.End) return result;
                result.Entries = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, request.Start, request.End, request.Count, request.Reverse, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                StreamMeta meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                long deleted = 0;
                foreach (StreamId id in request.Ids)
                {
                    if (await DeleteStreamEntryAsync(s, context.Container, extent, meta, id, "xdel", token).ConfigureAwait(false)) deleted++;
                }
                if (deleted > 0) await WriteStreamMetaAsync(s, extent, meta, token).ConfigureAwait(false);
                return new CountResult { Count = deleted };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                StreamCodesResult result = new StreamCodesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (StreamId id in request.Ids) result.Codes.Add(-1);
                    return result;
                }

                StreamMeta meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                bool any = false;
                foreach (StreamId id in request.Ids)
                {
                    long code = await DeleteWithPolicyAsync(s, context.Container, extent, meta, id, request.Policy, "xdel", token).ConfigureAwait(false);
                    if (code == 1) any = true;
                    result.Codes.Add(code);
                }
                if (any) await WriteStreamMetaAsync(s, extent, meta, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.MaxDeletedId.HasValue && request.LastId < request.MaxDeletedId.Value) throw new CommandException(_XSetIdBelowMaxDeleted);
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null) throw new CommandException(RedisErrors.NoSuchKey);
                StreamMeta meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                if (request.LastId < meta.MaxDeletedId) throw new CommandException(_XSetIdBelowCurrentMaxDeleted);
                long length = s.PendingCount(extent);
                if (length > 0)
                {
                    StreamEntry? last = await StreamEdgeEntryAsync(s, extent, true, token).ConfigureAwait(false);
                    if (last != null && request.LastId < last.Id) throw new CommandException(_XSetIdTooSmall);
                }
                if (request.EntriesAdded.HasValue && length > request.EntriesAdded.Value) throw new CommandException(_XSetIdEntriesAdded);

                meta.LastId = request.LastId;
                if (request.EntriesAdded.HasValue) meta.EntriesAdded = request.EntriesAdded.Value;
                if (request.MaxDeletedId.HasValue && request.MaxDeletedId.Value != StreamId.Min) meta.MaxDeletedId = request.MaxDeletedId.Value;
                // XSETID changes the stream's metadata, which is content (D10).
                await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                await WriteStreamMetaAsync(s, extent, meta, token).ConfigureAwait(false);
                s.Changed(context.Container, extent, 0, 0, "xsetid");
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                StreamReadResult result = new StreamReadResult();
                StreamReadBudget budget = new StreamReadBudget(request.MaxCount, request.MaxSize);
                foreach (StreamReadPosition position in request.Positions)
                {
                    Extent? extent = await s.GetTypedAsync(context.Container, position.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                    List<StreamEntry> entries = new List<StreamEntry>();
                    StreamId resolved = position.Id;
                    if (position.Kind == StreamReadStartKindEnum.NewEntries)
                    {
                        resolved = extent == null ? StreamId.Min : (await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false)).LastId;
                    }
                    else if (position.Kind == StreamReadStartKindEnum.LastEntry)
                    {
                        resolved = StreamId.Min;
                        if (extent != null)
                        {
                            StreamEntry? last = await StreamEdgeEntryAsync(s, extent, true, token).ConfigureAwait(false);
                            if (last != null)
                            {
                                resolved = last.Id;
                                if (budget.Take(1, request.Count) > 0) entries.Add(last);
                            }
                            else
                            {
                                resolved = (await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false)).LastId;
                            }
                        }
                    }
                    else if (extent != null)
                    {
                        StreamId start;
                        long limit = budget.Take(Int64.MaxValue, request.Count);
                        if (limit > 0 && position.Id.TryIncrement(out start) && position.Id != StreamId.Max)
                        {
                            entries = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, start, StreamId.Max, limit == Int64.MaxValue ? (long?)null : limit, false, token).ConfigureAwait(false);
                        }
                    }

                    result.ResolvedIds.Add(resolved);
                    List<StreamEntry> accepted = budget.Accept(entries);
                    if (accepted.Count == 0) continue;
                    StreamReadStream stream = new StreamReadStream { Key = position.Key };
                    foreach (StreamEntry entry in accepted) stream.Items.Add(new StreamReadItem { Id = entry.Id, Fields = new List<byte[]>(entry.Fields) });
                    result.Streams.Add(stream);
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-StreamEntries

        private static StreamId NextStreamId(StreamId last, StreamAddRequest request, long nowMs)
        {
            StreamId id;
            if (request.IdMode == StreamIdModeEnum.Auto)
            {
                if (!StreamId.TryNext(last, nowMs < 0 ? 0UL : (ulong)nowMs, out id)) throw new CommandException(_XAddExhausted);
                return id;
            }
            if (request.IdMode == StreamIdModeEnum.AutoSequence)
            {
                if (last.Ms == request.Id.Ms)
                {
                    if (last.Seq == UInt64.MaxValue) throw new CommandException(_XAddTooSmall);
                    id = new StreamId(last.Ms, last.Seq + 1);
                }
                else
                {
                    id = new StreamId(request.Id.Ms, 0);
                }
            }
            else
            {
                id = request.Id;
            }
            if (id <= last) throw new CommandException(_XAddTooSmall);
            return id;
        }

        /// <summary>
        /// Delete one entry under a reference policy; returns the <c>XDELEX</c> code (-1 no such entry, 1 deleted,
        /// 2 kept because a group still references it).
        /// </summary>
        private async Task<long> DeleteWithPolicyAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, StreamMeta meta, StreamId id, StreamReferencePolicyEnum policy, string command, CancellationToken token)
        {
            if (policy == StreamReferencePolicyEnum.Acked)
            {
                StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, id, token).ConfigureAwait(false);
                if (entry == null) return -1;
                if (await IsStreamEntryReferencedAsync(s, extent, id, token).ConfigureAwait(false)) return 2;
            }
            bool deleted = await DeleteStreamEntryAsync(s, container, extent, meta, id, command, token).ConfigureAwait(false);
            if (!deleted) return -1;
            if (policy == StreamReferencePolicyEnum.DelRef) await DeleteStreamPendingAllGroupsAsync(s, extent, id, token).ConfigureAwait(false);
            return 1;
        }

        #endregion

        #region Private-Classes-StreamEntries

        /// <summary>
        /// The <c>MAXCOUNT</c> and <c>MAXSIZE</c> budget of one read across its streams. <c>MAXSIZE</c> counts the
        /// bytes of fields and values; the read stops once the total reaches it, after at least one entry.
        /// </summary>
        private sealed class StreamReadBudget
        {
            private long? _CountLeft;
            private readonly long? _MaxSize;
            private long _Bytes;
            private bool _Full;

            /// <summary>Instantiate.</summary>
            /// <param name="maxCount">Entries in total at most, or null.</param>
            /// <param name="maxSize">Bytes at most, or null.</param>
            public StreamReadBudget(long? maxCount, long? maxSize)
            {
                _CountLeft = maxCount;
                _MaxSize = maxSize;
            }

            /// <summary>
            /// How many entries one stream may fetch: the smallest of a wanted number, the per-stream count, and the
            /// total left (0 once the budget is spent).
            /// </summary>
            /// <param name="wanted">Wanted.</param>
            /// <param name="perStream">Per-stream count, or null.</param>
            /// <returns>Limit.</returns>
            public long Take(long wanted, long? perStream)
            {
                if (_Full) return 0;
                long limit = wanted;
                if (perStream.HasValue && perStream.Value > 0) limit = Math.Min(limit, perStream.Value);
                if (_CountLeft.HasValue) limit = Math.Min(limit, _CountLeft.Value);
                return Math.Max(0, limit);
            }

            /// <summary>
            /// Accept fetched entries in order until the budget is spent.
            /// </summary>
            /// <param name="entries">Entries.</param>
            /// <returns>Accepted entries.</returns>
            public List<StreamEntry> Accept(List<StreamEntry> entries)
            {
                List<StreamEntry> accepted = new List<StreamEntry>();
                foreach (StreamEntry entry in entries)
                {
                    if (!Accept(entry.Fields)) break;
                    accepted.Add(entry);
                }
                return accepted;
            }

            /// <summary>
            /// Accept one entry's fields if the budget allows.
            /// </summary>
            /// <param name="fields">Fields, or null for a deleted entry (free).</param>
            /// <returns>True when accepted.</returns>
            public bool Accept(IReadOnlyList<byte[]>? fields)
            {
                if (_Full) return false;
                if (_CountLeft.HasValue)
                {
                    if (_CountLeft.Value <= 0)
                    {
                        _Full = true;
                        return false;
                    }
                    _CountLeft = _CountLeft.Value - 1;
                    if (_CountLeft.Value == 0) _Full = true;
                }
                if (_MaxSize.HasValue && fields != null)
                {
                    for (int i = 0; i < fields.Count; i++) _Bytes += fields[i].Length;
                    if (_Bytes >= _MaxSize.Value) _Full = true;
                }
                return true;
            }
        }

        #endregion
    }
}
