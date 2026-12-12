namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// Vector set commands (<see cref="IVectorSetEngine"/>) in Memory mode. The value is a
    /// <see cref="MemoryVectorSetValue"/> whose <see cref="MemoryVectorSetValue.Graph"/> is the
    /// <see cref="VectorSet"/>; the commands are <see cref="VectorSetOperations"/>. Writers hold the key lock and the
    /// value's write lock; readers resolve the key under the key lock, take the read lock, release the key lock, and
    /// then search, so any number of searches run at once on one key.
    /// </summary>
    internal sealed class MemoryVectorSetOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryVectorSetOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// <c>VADD</c>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the element is new.</returns>
        internal async Task<BooleanResult> AddAsync(DataTypeContext context, VectorAddRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemoryVectorSetValue? value = _Core.Lookup<MemoryVectorSetValue>(container, request.Key, out entry);
                if (value == null || entry == null || value.Graph == null)
                {
                    VectorSet? created = null;
                    BooleanResult first = VectorSetOperations.Add(ref created, request);
                    MemoryVectorSetValue fresh = new MemoryVectorSetValue { Graph = created };
                    MemoryEntry inserted = _Core.Insert(container, request.Key, fresh, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "vadd");
                    return first;
                }

                // The graph changes in place: in a versioned container it is cloned first (D10, V24).
                _Core.PrepareChange(container, entry);
                long reserved = _Core.Reserve(GrowthEstimate(value.Graph, request.Element.Length, request.Attributes));
                BooleanResult result;
                try
                {
                    value.Access.EnterWriteLock();
                    try
                    {
                        VectorSet? set = value.Graph;
                        result = VectorSetOperations.Add(ref set, request);
                    }
                    finally
                    {
                        value.Access.ExitWriteLock();
                    }
                }
                catch (Exception)
                {
                    _Core.Store.ReleaseBytes(reserved);
                    throw;
                }

                _Core.Settle(container, entry, reserved);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, "vadd");
                return result;
            }
        }

        /// <summary>
        /// <c>VREM</c>; removing the last element deletes the key.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the element was removed.</returns>
        internal async Task<BooleanResult> RemoveAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryVectorSetValue? value = _Core.Lookup<MemoryVectorSetValue>(held.Container, request.Key, out entry);
                if (value == null || entry == null || value.Graph == null) return new BooleanResult { Value = false };

                _Core.PrepareChange(held.Container, entry);
                BooleanResult result;
                value.Access.EnterWriteLock();
                try
                {
                    VectorSet? set = value.Graph;
                    result = VectorSetOperations.Remove(ref set, request);
                }
                finally
                {
                    value.Access.ExitWriteLock();
                }

                if (!result.Value) _Core.DiscardChange(held.Container, entry);

                if (result.Value)
                {
                    MemoryContainer container = held.Container!;
                    bool alive = _Core.Settle(container, entry, 0);
                    if (alive) _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "vrem");
                    // Redis publishes nothing when VREM removes the last element (the key goes away silently).
                    if (!alive) _Core.PublishDeleted(container, entry, "vrem");
                }
                return result;
            }
        }

        /// <summary>
        /// <c>VSETATTR</c>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the element exists.</returns>
        internal async Task<BooleanResult> SetAttributeAsync(DataTypeContext context, VectorSetAttributeRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryVectorSetValue? value = _Core.Lookup<MemoryVectorSetValue>(held.Container, request.Key, out entry);
                if (value == null || entry == null || value.Graph == null) return new BooleanResult { Value = false };

                _Core.PrepareChange(held.Container, entry);
                long reserved = _Core.Reserve(request.Attributes.Length);
                BooleanResult result;
                value.Access.EnterWriteLock();
                try
                {
                    result = VectorSetOperations.SetAttribute(value.Graph, request);
                }
                finally
                {
                    value.Access.ExitWriteLock();
                }

                MemoryContainer container = held.Container!;
                if (!result.Value) _Core.DiscardChange(container, entry);
                _Core.Settle(container, entry, reserved);
                if (result.Value)
                {
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "vsetattr");
                }
                return result;
            }
        }

        /// <summary>
        /// Run a read command against the key's set (null when the key is missing), concurrently with other readers.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="key">Key.</param>
        /// <param name="read">The command over the set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<T> ReadAsync<T>(DataTypeContext context, string key, Func<VectorSet?, T> read, CancellationToken token)
        {
            MemoryVectorSetValue? value;
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                value = _Core.ReadLookup<MemoryVectorSetValue>(held.Shared, held.Container, key, out entry);
                _Core.Accessed(context, entry);
                if (value == null || value.Graph == null) return read(null);
                value.Access.EnterReadLock();
            }

            try
            {
                return read(value.Graph);
            }
            finally
            {
                value.Access.ExitReadLock();
            }
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Bytes to reserve before a <c>VADD</c> into an existing set: the element as accounted, with links to up to
        /// twice <c>M</c> neighbors on level 0 and their links back. The write settles the exact difference.
        /// </summary>
        private static long GrowthEstimate(VectorSet set, int elementLength, byte[]? attributes)
        {
            int links = 4 * set.M;
            return MemoryAccountant.VectorElementBytes(elementLength, set.Graph.QuantBytes, attributes != null ? attributes.Length : 0, links);
        }

        #endregion
    }
}
