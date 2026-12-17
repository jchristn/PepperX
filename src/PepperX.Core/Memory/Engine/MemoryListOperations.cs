namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for lists (<see cref="IListEngine"/>), over <see cref="MemoryEngineCore"/>. A list
    /// emptied by any operation is deleted. Blocking commands arrive as their non-blocking try.
    /// </summary>
    internal sealed class MemoryListOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryListOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IListEngine.ListPushAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            bool left = request.End == ListEndEnum.Left;
            // Redis notifies lpush or rpush for LPUSHX and RPUSHX too.
            string command = left ? "lpush" : "rpush";
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, !request.OnlyIfExists, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(container, request.Key, out entry);
                if (list == null || entry == null)
                {
                    if (request.OnlyIfExists || container == null) return result;
                    MemoryListValue created = new MemoryListValue();
                    foreach (byte[] element in request.Elements) Push(created, element, left);
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, command);
                    result.Count = created.Count;
                    return result;
                }

                long growth = 0;
                foreach (byte[] element in request.Elements) growth += MemoryAccountant.ListElementBytes(element.Length);
                _Core.PrepareChange(container, entry);
                long reserved = _Core.Reserve(growth);
                foreach (byte[] element in request.Elements) Push(list, element, left);
                result.Count = list.Count;
                _Core.Settle(container!, entry, reserved);
                _Core.Touched(entry);
                _Core.PublishModified(container!, entry, command);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token)
        {
            ListElementsResult result = new ListElementsResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(held.Container, request.Key, out entry);
                if (list == null || entry == null) return result;
                result.Exists = true;
                long count = request.Count.HasValue ? request.Count.Value : 1;
                if (count <= 0) return result;
                bool left = request.End == ListEndEnum.Left;
                _Core.PrepareChange(held.Container, entry);
                PopInto(list, left, count, result.Elements);
                Finish(held.Container!, entry, left ? "lpop" : "rpop");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMultiPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token)
        {
            ListMultiPopResult result = new ListMultiPopResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                bool left = request.End == ListEndEnum.Left;
                foreach (string key in request.Keys)
                {
                    MemoryEntry? entry;
                    MemoryListValue? list = _Core.Lookup<MemoryListValue>(container, key, out entry);
                    if (list == null || entry == null || list.Count == 0) continue;
                    result.Key = key;
                    _Core.PrepareChange(container, entry);
                    PopInto(list, left, request.Count < 1 ? 1 : request.Count, result.Elements);
                    Finish(container, entry, left ? "lpop" : "rpop");
                    return result;
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.ReadLookup<MemoryListValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (list != null) result.Count = list.Count;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token)
        {
            ListElementsResult result = new ListElementsResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.ReadLookup<MemoryListValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (list == null) return result;
                result.Exists = true;
                long start;
                long stop;
                if (!Normalize(list.Count, request.Start, request.Stop, out start, out stop)) return result;
                for (long i = start; i <= stop; i++) result.Elements.Add(list.Get((int)i));
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListIndexAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token)
        {
            ListElementResult result = new ListElementResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.ReadLookup<MemoryListValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (list == null) return result;
                if (request.IndexError != null) throw new CommandException(request.IndexError);
                long index = request.Index < 0 ? list.Count + request.Index : request.Index;
                if (index >= 0 && index < list.Count) result.Element = list.Get((int)index);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(held.Container, request.Key, out entry);
                if (list == null || entry == null) throw new CommandException(RedisErrors.NoSuchKey);
                if (request.IndexError != null) throw new CommandException(request.IndexError);
                long index = request.Index < 0 ? list.Count + request.Index : request.Index;
                if (index < 0 || index >= list.Count) throw new CommandException(RedisErrors.IndexOutOfRange);
                long growth = request.Element.Length - list.Get((int)index).Length;
                _Core.PrepareChange(held.Container, entry);
                long reserved = growth > 0 ? _Core.Reserve(growth) : 0;
                list.Set((int)index, request.Element);
                _Core.Settle(held.Container!, entry, reserved);
                _Core.Touched(entry);
                _Core.PublishModified(held.Container!, entry, "lset");
                return new OkResult();
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListInsertAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(held.Container, request.Key, out entry);
                if (list == null || entry == null) return result;
                int pivot = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list.Get(i).AsSpan().SequenceEqual(request.Pivot))
                    {
                        pivot = i;
                        break;
                    }
                }

                if (pivot < 0)
                {
                    result.Count = -1;
                    return result;
                }

                _Core.PrepareChange(held.Container, entry);
                long reserved = _Core.Reserve(MemoryAccountant.ListElementBytes(request.Element.Length));
                list.Insert(request.Before ? pivot : pivot + 1, request.Element);
                result.Count = list.Count;
                _Core.Settle(held.Container!, entry, reserved);
                _Core.Touched(entry);
                _Core.PublishModified(held.Container!, entry, "linsert");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(held.Container, request.Key, out entry);
                if (list == null || entry == null) return result;
                long limit = request.Count == 0 ? Int64.MaxValue : Math.Abs(request.Count);
                long removed = 0;
                _Core.PrepareChange(held.Container, entry);
                if (request.Count >= 0)
                {
                    int i = 0;
                    while (i < list.Count && removed < limit)
                    {
                        if (list.Get(i).AsSpan().SequenceEqual(request.Element))
                        {
                            list.RemoveAt(i);
                            removed++;
                        }
                        else
                        {
                            i++;
                        }
                    }
                }
                else
                {
                    for (int i = list.Count - 1; i >= 0 && removed < limit; i--)
                    {
                        if (list.Get(i).AsSpan().SequenceEqual(request.Element))
                        {
                            list.RemoveAt(i);
                            removed++;
                        }
                    }
                }

                result.Count = removed;
                if (removed > 0) Finish(held.Container!, entry, "lrem");
                else _Core.DiscardChange(held.Container, entry);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListTrimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.Lookup<MemoryListValue>(held.Container, request.Key, out entry);
                if (list == null || entry == null) return new OkResult();
                long start;
                long stop;
                int before = list.Count;
                bool inRange = Normalize(list.Count, request.Start, request.Stop, out start, out stop);
                // Only a trim that removes something is a change (and a version, D10).
                if (!inRange || start > 0 || stop < list.Count - 1) _Core.PrepareChange(held.Container, entry);
                if (!inRange)
                {
                    while (list.Count > 0) list.PopTail();
                }
                else
                {
                    long tail = list.Count - 1 - stop;
                    for (long i = 0; i < tail; i++) list.PopTail();
                    for (long i = 0; i < start; i++) list.PopHead();
                }

                if (list.Count != before) Finish(held.Container!, entry, "ltrim");
                return new OkResult();
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token)
        {
            ListPositionResult result = new ListPositionResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryListValue? list = _Core.ReadLookup<MemoryListValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (list == null) return result;
                long want = request.Count.HasValue ? (request.Count.Value == 0 ? Int64.MaxValue : request.Count.Value) : 1;
                long skip = Math.Abs(request.Rank) - 1;
                bool forward = request.Rank > 0;
                long scanned = 0;
                int count = list.Count;
                for (int n = 0; n < count && result.Positions.Count < want; n++)
                {
                    if (request.MaxLength > 0 && scanned >= request.MaxLength) break;
                    scanned++;
                    int index = forward ? n : count - 1 - n;
                    if (!list.Get(index).AsSpan().SequenceEqual(request.Element)) continue;
                    if (skip > 0)
                    {
                        skip--;
                        continue;
                    }

                    result.Positions.Add(index);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token)
        {
            ListElementResult result = new ListElementResult();
            List<byte[]>? moved = await MoveAsync(context, request.Source, request.Destination, request.From, request.To, ListMoveCountModeEnum.One, 1, ListMoveOrderEnum.OneByOne, token).ConfigureAwait(false);
            if (moved != null && moved.Count > 0) result.Element = moved[0];
            return result;
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMoveManyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token)
        {
            ListElementsResult result = new ListElementsResult();
            List<byte[]>? moved = await MoveAsync(context, request.Source, request.Destination, request.From, request.To, request.CountMode, request.Count, request.Order, token).ConfigureAwait(false);
            if (moved != null && moved.Count > 0)
            {
                result.Exists = true;
                result.Elements = moved;
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private async Task<List<byte[]>?> MoveAsync(DataTypeContext context, string source, string destination, ListEndEnum from, ListEndEnum to, ListMoveCountModeEnum mode, long count, ListMoveOrderEnum order, CancellationToken token)
        {
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return null;
            List<string> keys = new List<string> { source, destination };
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemoryListValue? sourceList = _Core.Lookup<MemoryListValue>(container, source, out sourceEntry);
                if (sourceList == null || sourceEntry == null) return null;
                bool same = String.Equals(source, destination, StringComparison.Ordinal);
                MemoryEntry? destinationEntry = null;
                MemoryListValue? destinationList = same ? sourceList : _Core.Lookup<MemoryListValue>(container, destination, out destinationEntry);
                if (same) destinationEntry = sourceEntry;

                int length = sourceList.Count;
                long n;
                if (mode == ListMoveCountModeEnum.One) n = 1;
                else if (mode == ListMoveCountModeEnum.UpTo) n = Math.Min(count, length);
                else n = count;
                if (n < 1 || n > length) return null;

                bool fromLeft = from == ListEndEnum.Left;
                bool toLeft = to == ListEndEnum.Left;

                // The moved elements in source order, then in the order they end up in the destination (the reply).
                List<byte[]> block = new List<byte[]>((int)n);
                int first = fromLeft ? 0 : length - (int)n;
                for (int i = 0; i < n; i++) block.Add(sourceList.Get(first + i));
                List<byte[]> moved = new List<byte[]>(block);
                if (order == ListMoveOrderEnum.OneByOne)
                {
                    bool reverse = (!fromLeft) ^ toLeft;
                    if (reverse) moved.Reverse();
                }

                long growth = 0;
                foreach (byte[] element in moved) growth += MemoryAccountant.ListElementBytes(element.Length);

                // The source and the destination each get one version (one when they are the same key).
                _Core.PrepareChange(container, sourceEntry);
                if (!same && destinationList != null) _Core.PrepareChange(container, destinationEntry);

                MemoryEntry? created = null;
                long reserved = 0;
                if (destinationList == null)
                {
                    MemoryListValue fresh = new MemoryListValue();
                    foreach (byte[] element in moved) fresh.PushTail(element);
                    created = _Core.Insert(container, destination, fresh, _Core.DefaultExpiry(container));
                }
                else
                {
                    reserved = _Core.Reserve(growth);
                }

                for (int i = 0; i < n; i++)
                {
                    if (fromLeft) sourceList.PopHead();
                    else sourceList.PopTail();
                }

                if (destinationList != null)
                {
                    if (toLeft)
                    {
                        for (int i = moved.Count - 1; i >= 0; i--) destinationList.PushHead(moved[i]);
                    }
                    else
                    {
                        foreach (byte[] element in moved) destinationList.PushTail(element);
                    }
                }

                string popCommand = fromLeft ? "lpop" : "rpop";
                string pushCommand = toLeft ? "lpush" : "rpush";
                if (same)
                {
                    _Core.Settle(container, sourceEntry, reserved);
                    _Core.Touched(sourceEntry);
                    // Redis notifies the push on the destination before the pop on the source.
                    _Core.PublishModified(container, sourceEntry, pushCommand);
                    _Core.PublishModified(container, sourceEntry, popCommand);
                    return moved;
                }

                if (created != null)
                {
                    _Core.PublishModified(container, created, pushCommand);
                }
                else
                {
                    _Core.Settle(container, destinationEntry!, reserved);
                    _Core.Touched(destinationEntry!);
                    _Core.PublishModified(container, destinationEntry!, pushCommand);
                }
                Finish(container, sourceEntry, popCommand);

                return moved;
            }
        }

        private void Finish(MemoryContainer container, MemoryEntry entry, string command)
        {
            bool alive = _Core.Settle(container, entry, 0);
            if (alive) _Core.Touched(entry);
            _Core.PublishModified(container, entry, command);
            if (!alive) _Core.PublishDeleted(container, entry, "del");
        }

        private static void Push(MemoryListValue list, byte[] element, bool left)
        {
            if (left) list.PushHead(element);
            else list.PushTail(element);
        }

        private static void PopInto(MemoryListValue list, bool left, long count, List<byte[]> output)
        {
            for (long i = 0; i < count && list.Count > 0; i++) output.Add(left ? list.PopHead() : list.PopTail());
        }

        private static bool Normalize(int length, long start, long stop, out long first, out long last)
        {
            if (start < 0) start = length + start;
            if (stop < 0) stop = length + stop;
            if (start < 0) start = 0;
            first = start;
            last = stop;
            if (start > stop || start >= length) return false;
            if (last >= length) last = length - 1;
            return true;
        }

        #endregion
    }
}
