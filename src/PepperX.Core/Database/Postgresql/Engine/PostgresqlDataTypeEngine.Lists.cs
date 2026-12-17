namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Lists operations of the Durable engine. Elements live in <c>list_items</c> at sparse positions (see
    /// <c>PostgresqlDataTypeEngine.ListPositions.cs</c>); reads by index use <c>ORDER BY position OFFSET</c> and never
    /// load the whole list. A list emptied by any operation is deleted when the command ends.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Lists

        /// <inheritdoc/>
        public Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null)
                {
                    if (request.OnlyIfExists) return new CountResult { Count = 0 };
                    extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.List, null, true, token).ConfigureAwait(false);
                }

                bool atHead = request.End == ListEndEnum.Left;
                List<byte[]> run = new List<byte[]>(request.Elements);
                if (atHead) run.Reverse();
                await ListPlaceRunAsync(s, context.Container, extent, run, atHead, atHead ? "lpush" : "rpush", token).ConfigureAwait(false);
                return new CountResult { Count = s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListElementsResult result = new ListElementsResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.Exists = true;
                result.Elements = await ListPopCoreAsync(s, context.Container, extent, request.Count ?? 1, request.End == ListEndEnum.Right, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListMultiPopResult result = new ListMultiPopResult();
                foreach (string key in request.Keys)
                {
                    Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.List, token).ConfigureAwait(false);
                    if (extent == null || s.PendingCount(extent) == 0) continue;
                    result.Key = key;
                    result.Elements = await ListPopCoreAsync(s, context.Container, extent, Math.Max(1, request.Count), request.End == ListEndEnum.Right, token).ConfigureAwait(false);
                    break;
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                return new CountResult { Count = extent == null ? 0 : s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListElementsResult result = new ListElementsResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.Exists = true;

                long length = s.PendingCount(extent);
                long start = request.Start < 0 ? request.Start + length : request.Start;
                long stop = request.Stop < 0 ? request.Stop + length : request.Stop;
                if (start < 0) start = 0;
                if (start > stop || start >= length) return result;
                if (stop >= length) stop = length - 1;

                List<ListItem> items = await Pg.Lists.RangeAsync(s.Connection, s.Transaction, extent.Id, start, stop - start + 1, false, token).ConfigureAwait(false);
                foreach (ListItem item in items) result.Elements.Add(item.Value);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListElementResult result = new ListElementResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return result;
                if (request.IndexError != null) throw new CommandException(request.IndexError);
                ListItem? item = await ListGetByIndexAsync(s, extent, request.Index, token).ConfigureAwait(false);
                result.Element = item?.Value;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) throw new CommandException(RedisErrors.NoSuchKey);
                if (request.IndexError != null) throw new CommandException(request.IndexError);
                ListItem? item = await ListGetByIndexAsync(s, extent, request.Index, token).ConfigureAwait(false);
                if (item == null) throw new CommandException(RedisErrors.IndexOutOfRange);
                await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                long? prior = await Pg.Lists.SetValueAsync(s.Connection, s.Transaction, extent.Id, item.Position, request.Element, token).ConfigureAwait(false);
                long priorBytes = prior ?? PostgresqlMemberBytes.ListElement(item.Value);
                s.Changed(context.Container, extent, 0, PostgresqlMemberBytes.ListElement(request.Element) - priorBytes, "lset");
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                long? position = await ListAllocateBesideAsync(s, extent, request.Pivot, request.Before, token).ConfigureAwait(false);
                if (!position.HasValue) return new CountResult { Count = -1 };
                await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                await Pg.Lists.InsertAsync(s.Connection, s.Transaction, extent.Id, position.Value, request.Element, token).ConfigureAwait(false);
                s.Changed(context.Container, extent, 1, PostgresqlMemberBytes.ListElement(request.Element), "linsert");
                return new CountResult { Count = s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                bool fromTail = request.Count < 0;
                long? limit = null;
                if (request.Count > 0) limit = request.Count;
                else if (request.Count < 0 && request.Count != Int64.MinValue) limit = -request.Count;
                // LREM of an element the list does not hold changes nothing and keeps no version (D10).
                if (!await s.WouldCopyAsync(context.Container, extent, token).ConfigureAwait(false)
                    || (await Pg.Lists.FirstPositionOfAsync(s.Connection, s.Transaction, extent.Id, request.Element, token).ConfigureAwait(false)).HasValue)
                {
                    await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                }
                MemberCountResult removed = await Pg.Lists.RemoveMatchesAsync(s.Connection, s.Transaction, extent.Id, request.Element, limit, fromTail, token).ConfigureAwait(false);
                if (removed.Count > 0) s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "lrem");
                return new CountResult { Count = removed.Count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return new OkResult();

                long length = s.PendingCount(extent);
                long start = request.Start < 0 ? request.Start + length : request.Start;
                long stop = request.Stop < 0 ? request.Stop + length : request.Stop;
                if (start < 0) start = 0;

                long low = 1;
                long high = 0;
                long kept = 0;
                if (start <= stop && start < length)
                {
                    if (stop >= length) stop = length - 1;
                    kept = stop - start + 1;
                    ListItem? first = await Pg.Lists.GetAtAsync(s.Connection, s.Transaction, extent.Id, start, false, token).ConfigureAwait(false);
                    ListItem? last = await Pg.Lists.GetAtAsync(s.Connection, s.Transaction, extent.Id, length - 1 - stop, true, token).ConfigureAwait(false);
                    if (first != null && last != null)
                    {
                        low = first.Position;
                        high = last.Position;
                    }
                }

                if (kept < length) await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                MemberCountResult removed = await Pg.Lists.DeleteOutsideAsync(s.Connection, s.Transaction, extent.Id, low, high, token).ConfigureAwait(false);
                if (removed.Count > 0) s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "ltrim");
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListPositionResult result = new ListPositionResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (extent == null) return result;

                bool fromTail = request.Rank < 0;
                long skip = fromTail ? -(request.Rank + 1) : request.Rank - 1;
                long? maxLength = request.MaxLength > 0 ? request.MaxLength : (long?)null;
                long? limit = 1;
                if (request.Count.HasValue) limit = request.Count.Value == 0 ? (long?)null : request.Count.Value;

                List<long> indexes = await Pg.Lists.MatchesAsync(s.Connection, s.Transaction, extent.Id, request.Element, fromTail, maxLength, skip, limit, token).ConfigureAwait(false);
                long length = s.PendingCount(extent);
                foreach (long i in indexes) result.Positions.Add(fromTail ? length - 1 - i : i);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListElementResult result = new ListElementResult();
                Extent? source = await s.GetTypedAsync(context.Container, request.Source, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (source == null || s.PendingCount(source) == 0) return result;
                Extent? destination = await ListMoveDestinationAsync(s, context.Container, source, request.Destination, token).ConfigureAwait(false);

                List<byte[]> popped = await ListPopCoreAsync(s, context.Container, source, 1, request.From == ListEndEnum.Right, token).ConfigureAwait(false);
                if (popped.Count == 0) return result;
                if (destination == null) destination = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.List, null, true, token).ConfigureAwait(false);

                bool atHead = request.To == ListEndEnum.Left;
                await ListPlaceRunAsync(s, context.Container, destination, popped, atHead, atHead ? "lpush" : "rpush", token).ConfigureAwait(false);
                s.ChangeBefore(destination, source);
                result.Element = popped[0];
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ListElementsResult result = new ListElementsResult();
                Extent? source = await s.GetTypedAsync(context.Container, request.Source, ValueTypeEnum.List, token).ConfigureAwait(false);
                if (source == null) return result;
                long length = s.PendingCount(source);
                if (length == 0) return result;
                Extent? destination = await ListMoveDestinationAsync(s, context.Container, source, request.Destination, token).ConfigureAwait(false);

                long wanted = request.CountMode == ListMoveCountModeEnum.One ? 1 : Math.Max(1, request.Count);
                if (request.CountMode == ListMoveCountModeEnum.Exactly && length < wanted) return result;

                bool fromTail = request.From == ListEndEnum.Right;
                bool atHead = request.To == ListEndEnum.Left;
                List<byte[]> popped = await ListPopCoreAsync(s, context.Container, source, Math.Min(wanted, length), fromTail, token).ConfigureAwait(false);
                if (popped.Count == 0) return result;

                // The run as it will read in the destination, head first. In bulk the popped elements keep their
                // source order; one by one each lands on the destination end in turn.
                List<byte[]> run = new List<byte[]>(popped);
                bool reverse = request.Order == ListMoveOrderEnum.Bulk ? fromTail : atHead;
                if (reverse) run.Reverse();

                if (destination == null) destination = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.List, null, true, token).ConfigureAwait(false);
                await ListPlaceRunAsync(s, context.Container, destination, run, atHead, atHead ? "lpush" : "rpush", token).ConfigureAwait(false);
                s.ChangeBefore(destination, source);
                result.Exists = true;
                result.Elements = run;
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Lists

        /// <summary>
        /// Pop up to a number of elements from one end, recording the change. Returns them in pop order.
        /// </summary>
        private async Task<List<byte[]>> ListPopCoreAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, long count, bool fromTail, CancellationToken token)
        {
            List<byte[]> elements = new List<byte[]>();
            if (count <= 0) return elements;
            if (s.PendingCount(extent) > 0) await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
            List<ListItem> items = await Pg.Lists.PopAsync(s.Connection, s.Transaction, extent.Id, count, fromTail, token).ConfigureAwait(false);
            long bytes = 0;
            foreach (ListItem item in items)
            {
                elements.Add(item.Value);
                bytes += PostgresqlMemberBytes.ListElement(item.Value);
            }
            if (items.Count > 0) s.Changed(container, extent, -items.Count, -bytes, fromTail ? "rpop" : "lpop");
            return elements;
        }

        /// <summary>
        /// The element at a Redis index (negative counts from the tail), or null out of range.
        /// </summary>
        private Task<ListItem?> ListGetByIndexAsync(PostgresqlEngineSession s, Extent extent, long index, CancellationToken token)
        {
            if (index < 0)
            {
                if (index == Int64.MinValue) return Task.FromResult<ListItem?>(null);
                return Pg.Lists.GetAtAsync(s.Connection, s.Transaction, extent.Id, -index - 1, true, token);
            }
            return Pg.Lists.GetAtAsync(s.Connection, s.Transaction, extent.Id, index, false, token);
        }

        /// <summary>
        /// The destination row of a move (the source row itself when the keys match), null when it does not exist.
        /// </summary>
        /// <exception cref="CommandException">WRONGTYPE when the destination holds another type.</exception>
        private static async Task<Extent?> ListMoveDestinationAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent source, string destination, CancellationToken token)
        {
            if (String.Equals(source.Key, destination, StringComparison.Ordinal)) return source;
            return await s.GetTypedAsync(container, destination, ValueTypeEnum.List, token).ConfigureAwait(false);
        }

        #endregion
    }
}
